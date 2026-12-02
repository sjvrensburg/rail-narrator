using RailNarrator.Domain;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// A reopen takes a stored plan, units and all, before the pages are read, on the word of
/// <see cref="CacheKey.ForReadingUnits"/>. The key must move with every input of the unit builder, or
/// a plan built under other options is read as if it were current.
/// </summary>
public sealed class UnitsKeyTests
{
    private static readonly ReadingUnitBuilderOptions Options = new(NarrationFilterSettings.Default);

    [Fact]
    public void TheSameInputs_GiveTheSameKey()
        => Assert.Equal(CacheKey.ForReadingUnits("x", Options),
            CacheKey.ForReadingUnits("x", new ReadingUnitBuilderOptions(NarrationFilterSettings.Default)));

    public static TheoryData<string, ReadingUnitBuilderOptions> Changed => new()
    {
        { "x", Options with { SkipContents = false } },
        { "x", Options with { MaxUnitChars = 421 } },
        { "x", Options with { Filters = NarrationFilterSettings.Default with { IncludeReferences = true } } },
        { "x", Options with { Maths = new MathsDetectionOptions(ScriptSizeFraction: 0.8) } },
        { "x", Options with { PronunciationDictionary = new Dictionary<string, string> { ["GARCH"] = "garch" } } },
        { "x", Options with { Overrides = [new MathsRegionOverride(2, new PageRect(10, 20, 30, 40), true)] } },
        { "x", Options with { Overrides = [new MathsRegionOverride(2, new PageRect(10, 20, 30, 40), false)] } },
        { "y", Options },
    };

    [Theory]
    [MemberData(nameof(Changed))]
    public void AnyChangedInput_ChangesTheKey(string extractionKey, ReadingUnitBuilderOptions options)
        => Assert.NotEqual(CacheKey.ForReadingUnits("x", Options), CacheKey.ForReadingUnits(extractionKey, options));

    [Fact]
    public void TheDictionarysOrder_DoesNotChangeTheKey()
    {
        var a = new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" };
        var b = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" };
        Assert.Equal(CacheKey.ForReadingUnits("x", Options with { PronunciationDictionary = a }),
            CacheKey.ForReadingUnits("x", Options with { PronunciationDictionary = b }));
    }

    /// <summary>
    /// The key writes the options' scalar members by the record's own text, which prints a collection
    /// as its type name. A new collection option must be written out in the key by hand: this fails
    /// until it is.
    /// </summary>
    [Fact]
    public void EveryCollectionOption_IsWrittenOutByTheKey()
    {
        var collections = typeof(ReadingUnitBuilderOptions).GetProperties()
            .Where(p => p.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType))
            .Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(["Overrides", "PronunciationDictionary"], collections);
    }

    private static NarrationPlan Plan()
    {
        var anchor = SyntheticNarration.Anchor("a0", 0, new PageRect(72, 100, 300, 110));
        var units = new[] { SyntheticNarration.ProseUnit("u0", "Returns cluster in volatility.", anchor) };
        var plan = SyntheticNarration.Plan(units);
        var planner = new NarrationPlanner();
        return plan with
        {
            Header = plan.Header with
            {
                InputFingerprint = NarrationPlanner.ComputeInputFingerprint(planner.Options, NarrationFilterSettings.Default, units),
                UnitsKey = "units-key",
            },
        };
    }

    [Fact]
    public void APlan_MatchesWithoutPages_OnlyUnderItsKeyDocumentAndPlannerInputs()
    {
        var plan = Plan();
        var options = new NarrationPlanner().Options;
        var filters = NarrationFilterSettings.Default;
        string document = plan.Header.Extraction.DocumentContentHash;

        Assert.True(plan.MatchesWithoutPages(document, "units-key", options, filters));
        Assert.False(plan.MatchesWithoutPages(document, "other-key", options, filters));
        Assert.False(plan.MatchesWithoutPages("other-document", "units-key", options, filters));
        Assert.False(plan.MatchesWithoutPages(document, "units-key", options with { MathMode = MathMode.Explain }, filters));
        Assert.False(plan.MatchesWithoutPages(document, "units-key", options, filters with { IncludeCitations = true }));
        // A plan from before the key existed never matches: it is checked against the pages.
        var old = plan with { Header = plan.Header with { UnitsKey = "" } };
        Assert.False(old.MatchesWithoutPages(document, "", options, filters));
    }
}
