using RailNarrator.Domain;
using RailNarrator.Speech;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// A paraphrase followed on the page (ParaphraseLinks): the words it keeps of the page are linked
/// to those words, what it says between them to the part of the page between them, and the
/// aligner times it as it times any passage.
/// </summary>
public sealed class FollowingTests
{
    private static readonly IReadOnlySet<string> NoEquations = new HashSet<string>();

    /// <summary>A passage as printed: each word of <paramref name="text"/> linked to the anchor given for it.</summary>
    private static NarrationSegment Printed(string text, params string[] anchorPerWord)
    {
        var words = SpokenWord.Tokenize(text);
        Assert.Equal(words.Count, anchorPerWord.Length);
        var links = words.Select((w, i) => new SourceLink(w.Range, [anchorPerWord[i]])).ToList();
        return new NarrationSegment("s1", ["u1"], ReadingUnitKind.Prose, text, "en", links, MathMode.Interpret,
            ScriptProvenance.PendingInterpretation, [], 1);
    }

    private static string[] Words(int count, string prefix = "w") => Enumerable.Range(0, count).Select(i => $"{prefix}{i}").ToArray();

    /// <summary>The link of the word <paramref name="word"/> of <paramref name="spoken"/> (its first occurrence).</summary>
    private static SourceLink LinkOf(IReadOnlyList<SourceLink> links, string spoken, string word)
    {
        var at = SpokenWord.Tokenize(spoken).First(w => w.Text == word).Range;
        return Assert.Single(links, l => l.SpokenRange.Overlaps(at));
    }

    [Fact]
    public void TheWordsItKeeps_AreLinkedToTheirWords_AndTheMathsBetween_ToTheMathsAsARegion()
    {
        // "ξt" is one word of the page, read as printed "xi t".
        var printed = Printed("where the innovations xi t are random variables", "w0", "w1", "w2", "m", "m", "w5", "w6", "w7");
        const string spoken = "where the innovations, the shocks at time t, are random variables";

        var links = ParaphraseLinks.Map(printed, spoken, NoEquations);

        Assert.Equal(["w2"], LinkOf(links, spoken, "innovations").AnchorIds);
        Assert.False(LinkOf(links, spoken, "innovations").About);
        var shocks = LinkOf(links, spoken, "shocks");
        Assert.Equal(["m"], shocks.AnchorIds);
        Assert.True(shocks.About);
        Assert.Same(shocks, LinkOf(links, spoken, "time"));   // one region for the whole explanation
        Assert.Equal(["w7"], LinkOf(links, spoken, "variables").AnchorIds);
        // Every word said is linked, in order.
        Assert.All(SpokenWord.Tokenize(spoken), w => Assert.Contains(links, l => l.SpokenRange.Overlaps(w.Range)));
        Assert.Equal(links.OrderBy(l => l.SpokenRange.Start), links);
    }

    [Fact]
    public void ALeadIn_IsFollowedWordByWord_ThenTheEquationIsTheRegionOfItsExplanation()
    {
        // The planner's lead-in: the sentence as printed, then the announcement linked to the equation.
        var printed = Printed("In particular Linton and Mammen proposed an algorithm of the form an equation follows",
            [.. Words(11), "eq", "eq", "eq"]);
        var equation = new HashSet<string> { "eq" };
        const string spoken = "In particular, Linton and Mammen proposed an algorithm in which the variance is a weighted sum of past values.";

        var links = ParaphraseLinks.Map(printed, spoken, equation);

        Assert.Equal(["w2"], LinkOf(links, spoken, "Linton").AnchorIds);
        Assert.Equal(["w7"], LinkOf(links, spoken, "algorithm").AnchorIds);
        var rest = LinkOf(links, spoken, "variance");
        Assert.True(rest.About);
        // What lies after "algorithm" on the page: the words not said, and the equation.
        Assert.Equal(["w8", "w9", "w10", "eq"], rest.AnchorIds);
        Assert.Equal(spoken.TrimEnd('.').Length, rest.SpokenRange.End);
    }

    [Fact]
    public void TheRegionAfterAKeptWord_IsNotLitWithThatWord()
    {
        // "alone:" is one word of the page; its colon follows the word "alone" in the printed reading.
        const string text = "the observations alone: y t equals lambda";
        var words = SpokenWord.Tokenize(text);
        var links = new List<SourceLink>
        {
            new(words[0].Range, ["w0"]), new(words[1].Range, ["w1"]),
            new(TextRange.FromBounds(words[2].Range.Start, words[2].Range.End + 1), ["w2"]),
            new(TextRange.FromBounds(words[3].Range.Start, words[^1].Range.End), ["eq"]),
        };
        var printed = new NarrationSegment("s1", ["u1"], ReadingUnitKind.Prose, text, "en", links, MathMode.Interpret,
            ScriptProvenance.PendingInterpretation, [], 1);
        const string spoken = "the observations alone, where the forecast is a weighted sum";

        var mapped = ParaphraseLinks.Map(printed, spoken, new HashSet<string> { "eq" });

        Assert.Equal(["eq"], LinkOf(mapped, spoken, "forecast").AnchorIds);
    }

    [Fact]
    public void AWordSaidWhereThePageHasNothingBetween_HoldsTheWordBefore()
    {
        var printed = Printed("an iterative algorithm for nonparametric models", Words(6));
        const string spoken = "an iterative algorithm for a nonparametric models";

        var links = ParaphraseLinks.Map(printed, spoken, NoEquations);

        var a = LinkOf(links, spoken, "a");
        Assert.Equal(["w3"], a.AnchorIds);   // "for"
        Assert.False(a.About);
    }

    [Fact]
    public void AnEquationsWordsAreNeverMatched_SoAnEquationAloneIsLinkedWhole()
    {
        // A display equation's fallback is its announcement; a reading of it by rule has words too.
        var printed = Printed("sigma t squared equals the sum", "eq", "eq", "eq", "eq", "eq", "eq");
        const string spoken = "sigma t squared equals the sum over past lags of the squared returns";

        var links = ParaphraseLinks.Map(printed, spoken, new HashSet<string> { "eq" });

        var link = Assert.Single(links);
        Assert.True(link.About);
        Assert.Equal(new TextRange(0, spoken.Length), link.SpokenRange);
        Assert.Equal(["eq"], link.AnchorIds);
    }

    [Fact]
    public void ShortWordsMatchedAlone_AreNotTrusted()
    {
        // "the", "of" and the letters of subscripts are in every passage: matched alone, they
        // moved the highlight back to a word read long before.
        var printed = Printed("the mapping of rho i j t to r i j t", Words(12));
        const string spoken = "for each pair the partial correlation is i given j of the rest";

        var links = ParaphraseLinks.Map(printed, spoken, NoEquations);

        Assert.True(Assert.Single(links).About);
    }

    [Fact]
    public void OneLongWordMatched_IsTrusted()
    {
        var printed = Printed("a semiparametric model", Words(3));
        const string spoken = "Yang proposed a class of semiparametric GARCH models";

        var links = ParaphraseLinks.Map(printed, spoken, NoEquations);

        Assert.Equal(["w1"], LinkOf(links, spoken, "semiparametric").AnchorIds);
        Assert.False(LinkOf(links, spoken, "semiparametric").About);
    }

    [Fact]
    public void AnEarlierParaphrase_IsMatchedByTheWordsItKept_NotByWhatItSaidAbout()
    {
        // A regenerated passage is matched against the paraphrase it replaces.
        var printed = Printed("where the innovations xi t are random variables", "w0", "w1", "w2", "m", "m", "w5", "w6", "w7");
        const string first = "where the innovations, the shocks, are random variables";
        var earlier = printed with { SpokenText = first, SourceLinks = ParaphraseLinks.Map(printed, first, NoEquations),
            Provenance = ScriptProvenance.ModelGenerated };
        const string second = "where the innovations, which are the shocks, are random variables";

        var links = ParaphraseLinks.Map(earlier, second, NoEquations);

        Assert.Equal(["w2"], LinkOf(links, second, "innovations").AnchorIds);
        var shocks = LinkOf(links, second, "shocks");
        Assert.True(shocks.About);
        Assert.Equal(["m"], shocks.AnchorIds);
    }

    // ---- through the resolver and the coordinator ------------------------------------------

    private sealed class FakeInterpreter(string words) : IMathInterpreter
    {
        public string Revision => "fake/1";
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<MathInterpretationResult> InterpretAsync(MathInterpretationRequest request, CancellationToken ct = default)
            => Task.FromResult(new MathInterpretationResult(words, [], []));
    }

    private const string Line = "where the innovations ξt are random variables with unit variance.";
    private const string Interpretation = "where the innovations, the shocks at each time, are random variables with unit variance.";

    /// <summary>A plan of one sentence with maths in it, left for interpretation, with an anchor per printed word.</summary>
    private static async Task<NarrationPlan> PendingPlan()
    {
        var snapshot = SyntheticNarration.Snapshot([new SyntheticNarration.LineSpec(Line, 100)]);
        var units = new ReadingUnitBuilder().Build(snapshot);
        var plan = await new NarrationPlanner().BuildPlanAsync(snapshot, units, NarrationFilterSettings.Default);
        var segment = Assert.Single(plan.Segments);
        return plan with { Segments = [segment with { Provenance = ScriptProvenance.PendingInterpretation }] };
    }

    private static MathInterpretationResolver Resolver()
        => new(new FakeInterpreter(Interpretation), options: new NarrationPlannerOptions(MathMode: MathMode.Interpret, InterpretMaths: true));

    [Fact]
    public async Task AnInterpretedSentence_IsLinkedToThePrintedWordsItKeeps()
    {
        var plan = await PendingPlan();
        var pending = plan.Segments[0];

        var resolved = await Resolver().ResolveAsync(plan, pending);

        Assert.Equal(ScriptProvenance.ModelGenerated, resolved.Provenance);
        Assert.True(NarrationCoordinator.FollowsThePage(resolved));
        // "variance" is linked to the anchor the printed reading has for "variance".
        Assert.Equal(LinkOf(pending.SourceLinks, pending.SpokenText, "variance").AnchorIds,
            LinkOf(resolved.SourceLinks, resolved.SpokenText, "variance").AnchorIds);
        var shocks = LinkOf(resolved.SourceLinks, resolved.SpokenText, "shocks");
        Assert.True(shocks.About);
        Assert.Equal(pending.SourceLinks.Where(l => l.SpokenRange.Overlaps(
                TextRange.FromBounds(pending.SpokenText.IndexOf("innovations", StringComparison.Ordinal) + "innovations".Length,
                    pending.SpokenText.IndexOf(" are ", StringComparison.Ordinal))))
            .SelectMany(l => l.AnchorIds).Distinct(), shocks.AnchorIds);
    }

    /// <summary>An aligner that times each word of the script twelve thousand frames after the last.</summary>
    private sealed class StepAligner : IForcedAligner
    {
        public int Calls;
        public string Revision => "step/1";
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task WarmUpAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<WordAlignment> AlignAsync(ReadOnlyMemory<byte> pcm, AudioFormat format, string script, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new WordAlignment(SpokenWord.Tokenize(script)
                .Select((w, i) => new AlignedWord(w.Range, i * 12000, i * 12000 + 3000, 0.9)).ToArray(), []));
        }
    }

    [Fact]
    public async Task AnInterpretedSentence_IsTimed_ItsKeptWordsAsWords_AndItsExplanationAsOneRegion()
    {
        var plan = await PendingPlan();
        var aligner = new StepAligner();
        var tts = new FakeTtsProvider(new FakeTtsOptions(FixedFrameCount: 240_000));
        await using var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(), aligner: aligner, resolver: Resolver());
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();

        var words = SpokenWord.Tokenize(Interpretation);
        long At(string word) => words.First(w => w.Text == word).Index * 12000L + 1000;
        string id = plan.Segments[0].Id;
        await WaitUntil(() => coordinator.Scheduler!.Resolve(id, At("variance")).Granularity == CueGranularity.Word, "the words to be timed");

        var variance = coordinator.Scheduler!.Resolve(id, At("variance"));
        Assert.Equal(TimingProvenance.ForcedAlignment, variance.Provenance);
        var shocks = coordinator.Scheduler.Resolve(id, At("shocks"));
        Assert.Equal(CueGranularity.Phrase, shocks.Granularity);
        // "the shocks at each time" is one cue, from its first word to its last.
        var region = shocks.Cue!;
        Assert.Equal(region, coordinator.Scheduler.Resolve(id, At("each")).Cue);
        Assert.Equal(words.First(w => w.Text == "shocks").Index * 12000L - 12000, region.StartSample);
        Assert.DoesNotContain(variance.AnchorIds, region.AnchorIds.Contains);
    }

    [Fact]
    public async Task AParaphraseLinkedWhole_IsNotTimed()
    {
        var plan = await PendingPlan();
        var aligner = new StepAligner();
        var resolver = new MathInterpretationResolver(new FakeInterpreter("Each shock has mean zero and spread one."),
            options: new NarrationPlannerOptions(MathMode: MathMode.Interpret, InterpretMaths: true));
        var tts = new FakeTtsProvider(new FakeTtsOptions(FixedFrameCount: 240_000));
        await using var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(), aligner: aligner, resolver: resolver);
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        await WaitUntil(() => coordinator.Plan!.Segments[0].Provenance == ScriptProvenance.ModelGenerated, "the interpretation");
        await Task.Delay(200);

        Assert.Equal(0, aligner.Calls);
        Assert.Equal(CueGranularity.Sentence, coordinator.Scheduler!.Resolve(plan.Segments[0].Id, 1000).Granularity);
    }

    private static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, $"Timed out waiting for {what}.");
            await Task.Delay(10);
        }
    }
}
