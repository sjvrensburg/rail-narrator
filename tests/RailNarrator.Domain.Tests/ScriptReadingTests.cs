using RailNarrator.Domain;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// A sentence with maths in it is read as printed when no language model is set up, and a text
/// layer sets subscripts on the line: "y1, . . . , yn" and "yˆt+1" were spoken "y1", "yn" and
/// "yˆt+one". With the scripts the unit builder found on the page (<see cref="ReadingUnit.Scripts"/>)
/// they are read as the rule reader reads a formula: "y sub one", "y hat sub t plus one".
/// </summary>
public sealed class ScriptReadingTests
{
    private static ScriptSpan Sub(string text, string script, int occurrence = 0, bool raised = false)
    {
        int at = -1;
        for (int k = 0; k <= occurrence; k++) at = text.IndexOf(script, at + 1, StringComparison.Ordinal);
        Assert.True(at >= 0, $"'{script}' is not in '{text}'");
        return new ScriptSpan(new TextRange(at, script.Length), raised);
    }

    private static string Spoken(string text, params ScriptSpan[] scripts)
        => TextNormaliser.ExpandForSpeech(text, scripts: scripts).Text;

    [Fact]
    public void SubscriptsAreReadAsSubscripts()
    {
        const string text = "observations y1, . . . , yn and";
        Assert.Equal("observations y sub one, . . . , y sub n and",
            Spoken(text, Sub(text, "1"), new ScriptSpan(new TextRange(text.IndexOf("yn", StringComparison.Ordinal) + 1, 1), false)));
    }

    [Fact]
    public void AHattedSymbolWithASubscript()
    {
        const string text = "a forecast yˆt+1 of the next value.";
        Assert.Equal("a forecast y hat sub t plus one of the next value.", Spoken(text, Sub(text, "t+1")));
    }

    [Fact]
    public void ASubscriptInsideACompactToken_IsReadAsASubscript()
    {
        // "et+1" is also what CompactMaths reads ("e t plus one"); the page says it is a subscript.
        const string text = "With et+1 = yt+1 we";
        Assert.Equal("With e sub t plus one = y sub t plus one we",
            Spoken(text, Sub(text, "t+1"), Sub(text, "t+1", occurrence: 1)));
    }

    [Fact]
    public void DigitsInASubscriptAreIndices() => Assert.Equal("the entry s sub one one is", Spoken("the entry s11 is", Sub("the entry s11 is", "11")));

    [Theory]
    [InlineData("the variance s2 of it", "2", "the variance s squared of it")]
    [InlineData("a volume x3 here", "3", "a volume x cubed here")]
    [InlineData("the term x4 here", "4", "the term x to the fourth power here")]
    [InlineData("old is λ(1 − λ) k , so", "k", "old is lambda(one − lambda) to the k-th power , so")]
    [InlineData("of order T−1/2 here", "−1/2", "of order T to the power minus one over two here")]
    public void SuperscriptsAreReadAsPowers(string text, string script, string expected)
        => Assert.Equal(expected, Spoken(text, Sub(text, script, raised: true)));

    [Fact]
    public void WithoutGeometry_AHatIsStillRead()
    {
        // No scripts known: the accent is read, and the token after it as CompactMaths reads it.
        Assert.Equal("a forecast y hat t plus one of", Spoken("a forecast yˆt+1 of"));
        Assert.Equal("its mean x bar is", Spoken("its mean x¯ is"));
    }

    [Fact]
    public void WithoutScripts_NothingChanges()
        => Assert.Equal("Print it on A4 paper.", Spoken("Print it on A4 paper."));

    [Fact]
    public void ThePlannerReadsAUnitsScriptsAndKeepsTheirSource()
    {
        const string text = "Suppose we have observations y1, . . . , yn and want a forecast yˆt+1 of the next value.";
        var anchor = SyntheticNarration.Anchor("a0", 0, new PageRect(72, 100, 500, 112));
        var unit = SyntheticNarration.ProseUnit("u0", text, anchor) with
        {
            ContainsMaths = true,
            Scripts =
            [
                Sub(text, "1"),
                new ScriptSpan(new TextRange(text.IndexOf("yn", StringComparison.Ordinal) + 1, 1), false),
                Sub(text, "t+1"),
            ],
        };

        var segment = new NarrationPlanner().BuildProseSegment(unit, 0);

        Assert.Equal("Suppose we have observations y sub one, . . . , y sub n and want a forecast y hat sub t plus one of the next value.",
            segment.SpokenText);
        Assert.All(segment.SourceLinks, l => Assert.True(l.SpokenRange.End <= segment.SpokenText.Length));
    }

    [Fact]
    public void EachWordOfAScriptMapsToTheCharactersItReads()
    {
        const string text = "a forecast yˆt+1 of";
        var spoken = TextNormaliser.ExpandForSpeech(text, scripts: [Sub(text, "t+1")]);
        TextRange Source(string word)
        {
            int at = spoken.Text.IndexOf(word, StringComparison.Ordinal);
            return spoken.ToSourceRange(new TextRange(at, word.Length))!.Value;
        }

        Assert.Equal("ˆ", text.Substring(Source("hat").Start, Source("hat").Length));
        Assert.Equal("+", text.Substring(Source("plus").Start, Source("plus").Length));
        Assert.Equal("1", text.Substring(Source("one").Start, Source("one").Length));
        Assert.Equal("t", text.Substring(Source("sub").Start, Source("sub").Length));
    }
}
