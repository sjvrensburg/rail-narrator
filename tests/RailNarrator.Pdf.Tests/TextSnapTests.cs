using RailNarrator.Domain;
using RailNarrator.Pdf.Annotations;
using Xunit;
using static RailNarrator.TestFixtures.SyntheticNarration;

namespace RailNarrator.Pdf.Tests;

/// <summary>A drag over text widened to whole words or whole sentences (setting <c>MarkupSnap</c>, ADR-0014).</summary>
public sealed class TextSnapTests
{
    private static string Slice(string text, TextRange r) => text.Substring(r.Start, r.Length);

    [Fact]
    public void ADragInsideWordsTakesTheWholeWords()
    {
        const string text = "The estimator is consistent.";
        int from = text.IndexOf("timator", StringComparison.Ordinal), to = text.IndexOf("ons", StringComparison.Ordinal);
        Assert.Equal("estimator is consistent.", Slice(text, TextSnap.ToWords(text, TextRange.FromBounds(from, to))));
        Assert.Equal("estimator", Slice(text, TextSnap.ToWords(text, new TextRange(from, 1))));
        // Space dragged over at either end is not a word.
        int space = text.IndexOf(" is", StringComparison.Ordinal);
        Assert.Equal("is", Slice(text, TextSnap.ToWords(text, new TextRange(space, 3))));
    }

    [Fact]
    public void AWordHyphenatedAtALineEndIsOneWord()
    {
        string text = "the vari\u0002\nance of";
        int at = text.IndexOf("ri", StringComparison.Ordinal);
        Assert.Equal("vari\u0002\nance", Slice(text, TextSnap.ToWords(text, new TextRange(at, 1))));
        int after = text.IndexOf("nce", StringComparison.Ordinal);
        Assert.Equal("vari\u0002\nance", Slice(text, TextSnap.ToWords(text, new TextRange(after, 1))));
    }

    [Fact]
    public void ADragTouchingTwoSentencesTakesBothAndAnyBetween_AndTextNoSentenceReadsGoesByWords()
    {
        // Page text "aaa bbb. ccc ddd. eee fff." read as three sentences; "Running head" read by none.
        const string text = "aaa bbb. ccc ddd. eee fff. Running head";
        SourceAnchor A(string id, string s) => Anchor(id, 0, new PageRect(0, 0, 1, 1), new TextRange(text.IndexOf(s, StringComparison.Ordinal), s.Length));
        var u0 = ProseUnit("u0", "aaa bbb.", A("a0", "aaa bbb."));
        var u1 = ProseUnit("u1", "ccc ddd.", A("a1", "ccc ddd."));
        var u2 = ProseUnit("u2", "eee fff.", A("a2", "eee fff."));
        var plan = new NarrationPlan(
            new NarrationPlanHeader("p", new ExtractionIdentity("deadbeefcafebabe", 1), "en-GB", MathMode.Interpret,
                NarrationVersions.MathPrompt, null, NarrationFilterSettings.Default),
            [u0, u1, u2],
            [new NarrationSegment("s0", ["u0", "u1", "u2"], ReadingUnitKind.Prose, "x", "en-GB", [], MathMode.Interpret,
                ScriptProvenance.SourceVerbatim, [], 1)]);

        var identity = new ExtractionIdentity("deadbeefcafebabe", 1);
        var page = new PageSentences(plan, identity, 0);
        var drag = TextRange.FromBounds(text.IndexOf("bb", StringComparison.Ordinal), text.IndexOf("ee", StringComparison.Ordinal) + 1);
        Assert.Equal(["u0", "u1", "u2"], TextSnap.Sentences(plan, identity, 0, drag));
        Assert.Equal(["u0", "u1", "u2"], page.Sentences(drag));
        Assert.Equal("aaa bbb. ccc ddd. eee fff.", Slice(text, TextSnap.ToSentences(page, text, drag)));
        Assert.Empty(TextSnap.Sentences(plan, identity, 1, drag));
        // A plan whose offsets are into another extraction names no sentence here: its offsets index other text.
        Assert.Empty(TextSnap.Sentences(plan, identity with { ExtractionRevision = 2 }, 0, drag));
        Assert.Equal("bbb. ccc ddd. eee", Slice(text, TextSnap.ToSentences(new PageSentences(plan, identity with { ExtractionRevision = 2 }, 0), text, drag)));

        var head = new TextRange(text.IndexOf("nning", StringComparison.Ordinal), 2);
        Assert.Equal("Running", Slice(text, TextSnap.ToSentences(page, text, head)));
        Assert.Equal("aaa bbb. ccc ddd. eee fff. Running head", Slice(text, TextSnap.ToWords(text, TextRange.FromBounds(1, text.Length - 1))));
    }
}
