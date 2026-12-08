using RailNarrator.Domain;
using RailNarrator.Speech;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Domain.Tests;

public sealed class WordHighlightTests
{
    private static async Task<NarrationPlan> Plan(params string[] lines)
    {
        var snapshot = SyntheticNarration.Snapshot(lines.Select((text, i) => new SyntheticNarration.LineSpec(text, 100 + i * 20)).ToArray());
        var units = new ReadingUnitBuilder().Build(snapshot);
        return await new NarrationPlanner().BuildPlanAsync(snapshot, units, NarrationFilterSettings.Default);
    }

    /// <summary>
    /// Accent marks from maths fonts (U+02C6) and variation selectors (U+FE01) reach the script on
    /// their own. They are not words: nobody says them and no pronunciation dictionary has them, so
    /// counting them made every sentence holding one fall back to sentence highlighting.
    /// </summary>
    [Theory]
    [InlineData("is \u02C6 \uFE01", new[] { "is" })]
    [InlineData("rule: \u02C6\uFE01(x", new[] { "rule", "x" })]
    [InlineData("caf\u00E9 na\u0131ve don\u2019t", new[] { "caf\u00E9", "na\u0131ve", "don\u2019t" })]
    [InlineData("ggplot2 and 1c", new[] { "ggplot2", "and", "1c" })]
    public void TokensAreWordsWithALetterOrDigit(string escaped, string[] expected)
    {
        static string Unescape(string s) => System.Text.RegularExpressions.Regex.Unescape(s);
        var words = SpokenWord.Tokenize(Unescape(escaped));
        Assert.Equal(expected.Select(Unescape), words.Select(w => w.Text));
        Assert.Equal(Enumerable.Range(0, words.Count), words.Select(w => w.Index));
    }

    [Fact]
    public async Task RepeatedWordsHaveDifferentGeometry()
    {
        var plan = await Plan("The small dog saw the small dog.");
        var segment = Assert.Single(plan.Segments);
        var map = new SourceMap(plan);
        var dogs = SpokenWord.Tokenize(segment.SpokenText).Where(w => w.Text == "dog").ToArray();
        Assert.Equal(2, dogs.Length);
        var first = map.AnchorsForSpokenRange(segment.Id, dogs[0].Range);
        var second = map.AnchorsForSpokenRange(segment.Id, dogs[1].Range);
        Assert.NotEqual(Assert.Single(first), Assert.Single(second));
        Assert.True(map.HighlightRects(first, 0)[0].Right < map.HighlightRects(second, 0)[0].Left);
    }

    [Fact]
    public async Task ExpandedNumbersKeepTheOriginalNumberHighlighted()
    {
        var plan = await Plan("The measured value was 12.5 today.");
        var segment = Assert.Single(plan.Segments);
        Assert.Contains("twelve point five", segment.SpokenText);
        var map = new SourceMap(plan);
        var words = SpokenWord.Tokenize(segment.SpokenText).Where(w => new[] { "twelve", "point", "five" }.Contains(w.Text)).ToArray();
        Assert.Equal(3, words.Length);
        var anchors = words.Select(w => Assert.Single(map.AnchorsForSpokenRange(segment.Id, w.Range))).ToArray();
        Assert.Single(anchors.Distinct());
    }

    [Fact]
    public async Task LigaturesAndDehyphenationPreserveWordRectsAcrossLines()
    {
        var plan = await Plan("The ofﬁce has infor-", "mation about this topic.");
        var segment = Assert.Single(plan.Segments);
        var map = new SourceMap(plan);
        var words = SpokenWord.Tokenize(segment.SpokenText);
        var office = Assert.Single(words, w => w.Text == "office");
        Assert.Single(map.AnchorsForSpokenRange(segment.Id, office.Range));
        var information = Assert.Single(words, w => w.Text == "information");
        var rects = map.HighlightRects(map.AnchorsForSpokenRange(segment.Id, information.Range), 0);
        Assert.Equal(2, rects.Count);
        Assert.True(rects[0].Bottom < rects[1].Top);
    }

    [Fact]
    public async Task CompleteWordCoverageAcceptsPausesButMissingWordsFallBack()
    {
        var plan = await Plan("Go home.");
        var segment = Assert.Single(plan.Segments);
        var map = new SourceMap(plan);
        var cues = SpokenWord.Tokenize(segment.SpokenText).Select((w, i) => new TimedCue(
            i * 12000 + 1000, i * 12000 + 3000, w.Range, map.AnchorsForSpokenRange(segment.Id, w.Range), CueGranularity.Word, null, [])).ToArray();
        var checkedCues = TimedCueValidator.Validate(cues, 24000, segment.SpokenText, map.KnownAnchorIds, provenance: TimingProvenance.ForcedAlignment);
        Assert.True(checkedCues.IsUsable);
        Assert.True(checkedCues.CoverageFraction < 0.2);
        var scheduler = new CueScheduler(plan);
        var asset = SyntheticNarration.Clip(segment.Id, 24000, timings: cues);
        scheduler.AttachClip(asset, cues);
        Assert.Empty(scheduler.Resolve(segment.Id, 0).AnchorIds);
        Assert.Equal(CueGranularity.Word, scheduler.Resolve(segment.Id, 2000).Granularity);
        scheduler.AttachClip(asset, [cues[0]]);
        Assert.Equal(CueGranularity.Sentence, scheduler.Resolve(segment.Id, 20000).Granularity);
    }

    [Fact]
    public async Task CoordinatorAlignsAndReusesAudioWhenAlignerRevisionChanges()
    {
        var plan = await Plan("Go home.");
        var store = new InMemorySpeechAssetStore();
        var tts = new FakeTtsProvider(new FakeTtsOptions(FixedFrameCount: 24000));
        var aligner = new TestAligner();
        async Task Run()
        {
            var transport = new FakeAudioTransport();
            await using var coordinator = new NarrationCoordinator(tts, transport, store, aligner: aligner);
            await coordinator.LoadPlanAsync(plan);
            await coordinator.PlayAsync();
            Assert.Single(transport.Loaded);
            // Word timing arrives after the passage is playable (it does not hold playback up).
            await WaitUntil(() => coordinator.Scheduler!.Resolve(plan.Segments[0].Id, 2000).Granularity == CueGranularity.Word,
                "word timing to attach");
        }
        await Run();
        int syntheses = tts.SynthesizeCount;
        int alignments = aligner.Calls;
        await Run();
        Assert.Equal(syntheses, tts.SynthesizeCount);
        Assert.Equal(alignments, aligner.Calls);
        aligner.Revision = "test/2";
        await Run();
        Assert.Equal(syntheses, tts.SynthesizeCount);
        Assert.Equal(alignments + 1, aligner.Calls);
    }

    [Fact]
    public async Task DisablingWordHighlightingAlsoDisablesCachedWordCues()
    {
        var plan = await Plan("Go home.");
        var store = new InMemorySpeechAssetStore();
        var tts = new FakeTtsProvider(new FakeTtsOptions(FixedFrameCount: 24000));
        var aligner = new TestAligner();
        await using (var first = new NarrationCoordinator(tts, new FakeAudioTransport(), store, aligner: aligner))
        {
            await first.LoadPlanAsync(plan);
            await first.PlayAsync();
        }
        int calls = aligner.Calls;
        await using var disabled = new NarrationCoordinator(tts, new FakeAudioTransport(), store,
            options: new NarrationCoordinatorOptions(RequestTimings: false), aligner: aligner);
        await disabled.LoadPlanAsync(plan);
        await disabled.PlayAsync();
        Assert.Equal(calls, aligner.Calls);
        Assert.Equal(CueGranularity.Sentence, disabled.Scheduler!.Resolve(plan.Segments[0].Id, 2000).Granularity);
    }

    [Fact]
    public async Task BrokenAlignmentAvailabilityProbeCannotPreventSpeech()
    {
        var plan = await Plan("Go home.");
        await using var coordinator = new NarrationCoordinator(new FakeTtsProvider(), new FakeAudioTransport(),
            aligner: new TestAligner { FailProbe = true });
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        Assert.Equal(PlaybackState.Playing, coordinator.Snapshot.State);
        Assert.Equal(CueGranularity.Sentence, coordinator.Scheduler!.Resolve(plan.Segments[0].Id, 2000).Granularity);
    }

    [Fact]
    public async Task AlignmentFailurePreservesPlaybackAndReportsCoarseHighlighting()
    {
        var plan = await Plan("Go home.");
        var transport = new FakeAudioTransport();
        var aligner = new TestAligner { Fail = true };
        await using var coordinator = new NarrationCoordinator(new FakeTtsProvider(), transport, aligner: aligner);
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        Assert.Equal(PlaybackState.Playing, coordinator.Snapshot.State);
        await WaitUntil(() => aligner.Calls > 0 && coordinator.Scheduler!.Resolve(plan.Segments[0].Id, 2000).Diagnostics
            .Any(d => d.Contains("alignment unavailable", StringComparison.OrdinalIgnoreCase)), "the failure to be reported");
        Assert.Equal(CueGranularity.Sentence, coordinator.Scheduler!.Resolve(plan.Segments[0].Id, 2000).Granularity);
    }

    /// <summary>
    /// The first alignment of a session starts the aligner, 23 to 56 s on the reference machine;
    /// a passage waiting for its words to be timed stopped reading mid-paragraph. It plays at once,
    /// highlighted whole, and its words are highlighted from when their timing arrives.
    /// </summary>
    [Fact]
    public async Task APassagePlays_WithoutWaitingForItsWordsToBeTimed()
    {
        var plan = await Plan("Go home.");
        var transport = new FakeAudioTransport();
        var aligner = new TestAligner { Hold = new TaskCompletionSource() };
        await using var coordinator = new NarrationCoordinator(new FakeTtsProvider(new FakeTtsOptions(FixedFrameCount: 24000)), transport, aligner: aligner);
        await coordinator.LoadPlanAsync(plan);

        var play = coordinator.PlayAsync();
        Assert.True(await Task.WhenAny(play, Task.Delay(5000)) == play, "Play waited for word alignment");
        Assert.Single(transport.Loaded);
        Assert.Equal(CueGranularity.Sentence, coordinator.Scheduler!.Resolve(plan.Segments[0].Id, 2000).Granularity);

        aligner.Hold.SetResult();
        await WaitUntil(() => coordinator.Scheduler!.Resolve(plan.Segments[0].Id, 2000).Granularity == CueGranularity.Word,
            "word timing to attach");
    }

    [Fact]
    public async Task LoadingADocument_StartsTheAligner_BeforeAnyPassageNeedsIt()
    {
        var plan = await Plan("Go home.");
        var aligner = new TestAligner();
        await using var coordinator = new NarrationCoordinator(new FakeTtsProvider(), new FakeAudioTransport(), aligner: aligner);
        await coordinator.LoadPlanAsync(plan);
        await WaitUntil(() => aligner.WarmUps == 1, "the aligner to be warmed up");
        await coordinator.LoadPlanAsync(plan);
        await Task.Delay(100);
        Assert.Equal(1, aligner.WarmUps);   // once a session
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

    // ---- one source of word timing: the aligner (ADR-0018) ---------------------------------

    /// <summary>A word cue for every word of the text the engine was given, as an engine that times its own words reports them.</summary>
    private static IReadOnlyList<TimedCue> EngineWords(string text, long frames)
        => SpokenWord.Tokenize(text).Select((w, i) => new TimedCue(i * 2000L, i * 2000L + 1800, w.Range, [], CueGranularity.Word, null, [])).ToArray();

    [Fact]
    public async Task AnEnginesOwnWordCues_AreNotUsed_TheAlignerTimesThePassage()
    {
        var plan = await Plan("The small dog saw the small dog today.");
        var tts = new FakeTtsProvider(new FakeTtsOptions(EmitTimings: true, TimingFactory: EngineWords));
        var transport = new FakeAudioTransport();
        var aligner = new TestAligner();
        await using var coordinator = new NarrationCoordinator(tts, transport, aligner: aligner);
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        for (int i = 0; i < 300 && transport.Loaded.Count == 0; i++) await Task.Delay(10);
        // The aligner runs after the passage can be played.
        for (int i = 0; i < 300 && aligner.Calls == 0; i++) await Task.Delay(10);

        // What the transport was given when the passage became playable: no word of the engine's.
        Assert.DoesNotContain(Assert.Single(transport.Loaded).Asset.Timings, c => c.Granularity == CueGranularity.Word);
        Assert.Equal(1, aligner.Calls);
        Assert.Equal(1, aligner.WarmUps);
    }

    [Fact]
    public async Task WhileTheAlignerStarts_ThePassagesAheadAreStillPrepared_AndNoneIsAlignedBeforeItIsUp()
    {
        var plan = await Plan("The first sentence is read aloud here.", "A second sentence follows it closely.", "And a third one ends the page.");
        var tts = new FakeTtsProvider();
        var transport = new FakeAudioTransport();
        var aligner = new TestAligner { WarmUpHold = new TaskCompletionSource() };
        await using var coordinator = new NarrationCoordinator(tts, transport, aligner: aligner);

        await coordinator.LoadPlanAsync(plan);
        // The warm-up begins on the thread pool: on a slow machine the fake engine finished every
        // passage before it had run, and the count read 0 (Windows CI).
        for (int i = 0; i < 300 && (tts.SynthesizeCount < plan.SegmentCount || aligner.WarmUps == 0); i++) await Task.Delay(10);

        Assert.Equal(plan.SegmentCount, tts.SynthesizeCount);
        Assert.Equal(1, aligner.WarmUps);
        Assert.Equal(0, aligner.Calls);

        aligner.WarmUpHold.SetResult();
        for (int i = 0; i < 300 && aligner.Calls < plan.SegmentCount; i++) await Task.Delay(10);
        Assert.Equal(plan.SegmentCount, aligner.Calls);
        Assert.True(aligner.WarmedBeforeFirstCall, "An alignment was asked of an aligner that had not finished starting.");
    }

    private sealed class MemoryStore : ISpeechAssetStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (SpeechAsset Asset, byte[] Pcm)> _items = new(StringComparer.Ordinal);
        public IReadOnlyList<SpeechAsset> Assets => _items.Values.Select(v => v.Asset).ToList();
        public Task<SpeechAsset?> TryGetAsync(string assetId, CancellationToken ct = default)
            => Task.FromResult(_items.TryGetValue(assetId, out var v) ? v.Asset : null);
        public Task StoreAsync(SpeechAsset asset, ReadOnlyMemory<byte> pcm, CancellationToken ct = default)
        {
            _items[asset.Id] = (asset, pcm.ToArray());
            return Task.CompletedTask;
        }
        public Task<ReadOnlyMemory<byte>?> TryLoadPcmAsync(string assetId, CancellationToken ct = default)
            => Task.FromResult(_items.TryGetValue(assetId, out var v) ? (ReadOnlyMemory<byte>?)v.Pcm : null);
        public Task InvalidateAsync(string documentContentHash, CancellationToken ct = default) { _items.Clear(); return Task.CompletedTask; }
    }

    /// <summary>A cached passage already timed by this aligner on this audio is not aligned again.</summary>
    [Fact]
    public async Task ACachedPassageAlreadyAligned_IsNotAlignedAgain()
    {
        var plan = await Plan("The small dog saw the small dog today.");
        var store = new MemoryStore();
        // Long enough for every word the test aligner places, twelve thousand frames apart.
        var tts = new FakeTtsProvider(new FakeTtsOptions(FixedFrameCount: 240_000));

        // A first session aligns the passage and stores the timing with it.
        var first = new TestAligner();
        await using (var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(), store, aligner: first))
        {
            await coordinator.LoadPlanAsync(plan);
            await WaitUntil(() => store.Assets.Any(a => a.TimingProvenance == TimingProvenance.ForcedAlignment), "the aligned passage to be stored");
        }

        var second = new TestAligner();
        var transport = new FakeAudioTransport();
        await using var again = new NarrationCoordinator(tts, transport, store, aligner: second);
        await again.LoadPlanAsync(plan);
        await again.PlayAsync();
        Assert.Equal(TimingProvenance.ForcedAlignment, Assert.Single(transport.Loaded).Asset.TimingProvenance);
        await Task.Delay(200);

        Assert.Equal(0, second.Calls);
    }

    private sealed class TestAligner : IForcedAligner
    {
        public string Revision { get; set; } = "test/1";
        public int Calls;
        public bool Fail;
        public bool FailProbe;
        public TaskCompletionSource? Hold;
        public int WarmUps;
        public Task<bool> IsAvailableAsync(CancellationToken ct = default)
            => FailProbe ? throw new IOException("test unavailable") : Task.FromResult(true);
        /// <summary>Set to make the start-up last until it is released, as the real worker's does for half a minute.</summary>
        public TaskCompletionSource? WarmUpHold;
        public bool WarmedBeforeFirstCall = true;
        private volatile bool _warm;
        public async Task WarmUpAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref WarmUps);
            if (WarmUpHold is { } hold) await hold.Task.WaitAsync(ct);
            _warm = true;
        }
        public async Task<WordAlignment> AlignAsync(ReadOnlyMemory<byte> pcm, AudioFormat format, string script, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref Calls) == 1) WarmedBeforeFirstCall = _warm;
            if (Hold is { } hold) await hold.Task.WaitAsync(ct);
            if (Fail) throw new InvalidDataException("test mismatch");
            return new WordAlignment(SpokenWord.Tokenize(script).Select((w, i) => new AlignedWord(w.Range, i * 12000, i * 12000 + 3000)).ToArray(), []);
        }
    }
}
