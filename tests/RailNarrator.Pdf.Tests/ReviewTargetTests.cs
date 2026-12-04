using RailNarrator.Domain;
using RailNarrator.Pdf.Annotations;
using RailNarrator.TestFixtures;
using RailReader.Core.Models;
using Xunit;
using static RailNarrator.TestFixtures.SyntheticNarration;

namespace RailNarrator.Pdf.Tests;

/// <summary>
/// What was just read, found on the page, and the notes and highlights made on it (ADR-0014).
/// </summary>
public sealed class ReviewTargetTests
{
    private static readonly ExtractionIdentity Identity = new("deadbeefcafebabe", 1);

    // Page 0: two sentences on lines 0 and 1 (one passage), and a sentence starting on line 2 that
    // continues on page 1, line 0. Page 1 also holds an equation with no text behind it.
    private const string Line0 = "The estimator is consistent.";
    private const string Line1 = "Its variance is bounded.";
    private const string Line2 = "Under weak conditions the";
    private const string Over = "test has power one.";

    private static (ExtractionSnapshot Snapshot, NarrationPlan Plan) Fixture()
    {
        var page0 = Page(0, [new LineSpec(Line0, 100), new LineSpec(Line1, 120), new LineSpec(Line2, 700)]);
        var page1 = Page(1, [new LineSpec(Over, 80)]);
        var snapshot = new ExtractionSnapshot(Identity, CoordinateFrameId.DisplayedPagePoints(), ExtractionOptions.ModelFree, [page0, page1]);

        SourceAnchor AnchorOf(string id, PageExtraction page, string text)
        {
            int start = page.Text.IndexOf(text, StringComparison.Ordinal);
            var line = page.Lines.Single(l => l.Text.Start == start);
            return Anchor(id, page.PageIndex, line.Rect, new TextRange(start, text.Length));
        }

        var u0 = ProseUnit("u0", Line0, AnchorOf("a0", page0, Line0));
        var u1 = ProseUnit("u1", Line1, AnchorOf("a1", page0, Line1));
        var a2 = AnchorOf("a2", page0, Line2);
        var a3 = AnchorOf("a3", page1, Over);
        var u2 = new ReadingUnit("u2", ReadingUnitKind.Prose, [a2, a3], Line2 + " " + Over, null, "", "", [], 0);
        var equation = Anchor("eq", 1, new PageRect(200, 300, 400, 340), charRange: null, ExtractionProvenance.VisualMath);
        var u3 = MathsUnit("u3", "x^2", equation);

        NarrationSegment Segment(string id, params ReadingUnit[] units) => new(id, units.Select(u => u.Id).ToList(), units[0].Kind,
            string.Join(" ", units.Select(u => u.OriginalText)), "en-GB",
            [new SourceLink(new TextRange(0, 1), units.SelectMany(u => u.AnchorIds).ToList())],
            MathMode.Interpret, ScriptProvenance.SourceVerbatim, [], 1);

        var plan = new NarrationPlan(
            new NarrationPlanHeader("plan", Identity, "en-GB", MathMode.Interpret, NarrationVersions.MathPrompt, null, NarrationFilterSettings.Default),
            [u0, u1, u2, u3],
            [Segment("s0", u0, u1), Segment("s1", u2), Segment("s2", u3)]);
        return (snapshot, plan);
    }

    private static ReviewTarget Find(string segment, IReadOnlyList<string>? cue, bool whole = false)
    {
        var (snapshot, plan) = Fixture();
        return ReviewTarget.Find(plan, snapshot, new PageTextCache(snapshot), segment, cue, whole)
            ?? throw new Xunit.Sdk.XunitException("no target");
    }

    [Fact]
    public void TheSentenceACueWasReadingIsTheTarget()
    {
        var target = Find("s0", ["a1"]);

        Assert.Equal("u1", target.UnitId);
        Assert.Equal(Line1, target.QuotedText);
        var page = Assert.Single(target.Pages);
        var box = Assert.Single(page.Rects);
        // Line 1's glyphs are at y = 120; the band takes its line's top from the anchors' line box,
        // which starts a point higher, as the narration's highlight does.
        Assert.Equal(119, box.Y);
        Assert.Equal(LeftMargin - 1, box.X);
        Assert.Equal([new LinkedRange(0, Line0.Length + 1, Line1.Length)], page.Ranges);
    }

    [Fact]
    public void WordSizedAnchorsAreJoinedIntoOneBandPerLine_NotAcrossAWordOfAnotherSentence()
    {
        // As a real paper's plan has them: a sentence's anchors one per word.
        var page = Page(0, [new LineSpec("Alpha beta gamma. Delta epsilon.", 100), new LineSpec("Zeta eta.", 120)]);
        var snapshot = new ExtractionSnapshot(Identity, CoordinateFrameId.DisplayedPagePoints(), ExtractionOptions.ModelFree, [page]);
        SourceAnchor Word(string id, string word, int from = 0)
        {
            int start = page.Text.IndexOf(word, from, StringComparison.Ordinal);
            var first = page.Chars.First(c => c.Index == start).Rect;
            var last = page.Chars.First(c => c.Index == start + word.Length - 1).Rect;
            return Anchor(id, 0, new PageRect(first.Left, first.Top, last.Right, last.Bottom), new TextRange(start, word.Length));
        }
        var first = new ReadingUnit("u0", ReadingUnitKind.Prose,
            [Word("w0", "Alpha"), Word("w1", "beta"), Word("w2", "gamma.")], "Alpha beta gamma.", null, "", "", [], 0);
        var second = new ReadingUnit("u1", ReadingUnitKind.Prose,
            [Word("w3", "Delta"), Word("w4", "epsilon."), Word("w5", "Zeta"), Word("w6", "eta.")], "Delta epsilon. Zeta eta.", null, "", "", [], 0);
        NarrationSegment Seg(string id, params ReadingUnit[] u) => new(id, u.Select(x => x.Id).ToList(), ReadingUnitKind.Prose, "x", "en-GB",
            [new SourceLink(new TextRange(0, 1), u.SelectMany(x => x.AnchorIds).ToList())], MathMode.Interpret, ScriptProvenance.SourceVerbatim, [], 1);
        var plan = new NarrationPlan(new NarrationPlanHeader("p", Identity, "en-GB", MathMode.Interpret, NarrationVersions.MathPrompt, null,
            NarrationFilterSettings.Default), [first, second], [Seg("s0", first, second)]);

        var sentence = ReviewTarget.Find(plan, snapshot, new PageTextCache(snapshot), "s0", ["w1"], wholePassage: false)!;
        var band = Assert.Single(sentence.Pages.Single().Rects);
        Assert.True(band.X < LeftMargin && band.X + band.W < page.Chars.First(c => c.Index == page.Text.IndexOf("Delta", StringComparison.Ordinal)).Rect.Left,
            "one band from Alpha to gamma., not reaching Delta");

        var passage = ReviewTarget.Find(plan, snapshot, new PageTextCache(snapshot), "s0", null, wholePassage: true)!;
        Assert.Equal(2, passage.Pages.Single().Rects.Count);   // one band per line
    }

    [Fact]
    public void TheWholePassageWhenAsked_AndWhenNoCueSaysWhichSentence()
    {
        foreach (var target in new[] { Find("s0", ["a1"], whole: true), Find("s0", cue: null) })
        {
            Assert.Null(target.UnitId);
            Assert.Equal(Line0 + " " + Line1, target.QuotedText);
            Assert.Equal([99f, 119f], Assert.Single(target.Pages).Rects.Select(r => r.Y));
        }
    }

    [Fact]
    public void APassageCueWithNoTimingInsideIt_IsTheWholePassage_NotItsLongestSentence()
    {
        // The whole-clip cue names every sentence's anchors; choosing the one with most of them
        // would put the note on whichever sentence is longest, not the one heard.
        var target = Find("s0", ["a0", "a1"]);

        Assert.Null(target.UnitId);
        Assert.Equal(Line0 + " " + Line1, target.QuotedText);
        var (_, plan) = Fixture();
        Assert.Null(ReviewTarget.HeardUnit(plan, "s0", ["a0", "a1"]));
        Assert.Equal("u1", ReviewTarget.HeardUnit(plan, "s0", ["a1"]));
        Assert.Equal("u2", ReviewTarget.HeardUnit(plan, "s1", null));   // a passage of one sentence is that sentence
    }

    [Fact]
    public void SentencesChosenByTheReader_OneIsASentence_AllOfAPassageIsThePassage_AnyOtherRunIsMarkedByHand()
    {
        var (snapshot, plan) = Fixture();
        var cache = new PageTextCache(snapshot);

        var one = ReviewTarget.ForUnits(plan, snapshot, cache, ["u1"])!;
        Assert.Equal(("s0", "u1", false), (one.SegmentId, one.UnitId, one.ByHand));

        var passage = ReviewTarget.ForUnits(plan, snapshot, cache, ["u0", "u1"])!;
        Assert.Equal(("s0", (string?)null, false), (passage.SegmentId, passage.UnitId, passage.ByHand));
        Assert.Equal(Find("s0", null).Pages.Single().Rects, passage.Pages.Single().Rects);

        // Into the next passage and over the page break: one target on both pages, never taken for s0's own mark.
        var run = ReviewTarget.ForUnits(plan, snapshot, cache, ["u1", "u2"])!;
        Assert.True(run.ByHand);
        Assert.Equal(("s0", (string?)null), (run.SegmentId, run.UnitId));
        Assert.Equal([0, 1], run.Pages.Select(p => p.PageIndex));
        Assert.Equal(Line1 + " " + Line2 + " " + Over, run.QuotedText);
        Assert.Equal(["u1", "u2"], run.UnitIds(plan, Identity));
        Assert.Equal(["u0", "u1"], passage.UnitIds(plan, Identity));
        Assert.Equal(["u1"], one.UnitIds(plan, Identity));

        Assert.Null(ReviewTarget.ForUnits(plan, snapshot, cache, ["nope"]));
    }

    [Fact]
    public void AMarkMovedToOtherSentencesKeepsItsNoteKindAndId_InOneUndoableStep()
    {
        var (snapshot, plan) = Fixture();
        var cache = new PageTextCache(snapshot);
        var (session, _) = Session(out var document);
        var made = session.Markup(Find("s0", ["a0"]), AnnotationTool.Underline, "Why?", "#00FF00", 1f);
        string id = made.NativeId!;

        var moved = session.Retarget(made, ReviewTarget.ForUnits(plan, snapshot, cache, ["u1", "u2"])!);

        Assert.Equal(id, moved.NativeId);
        Assert.IsType<UnderlineAnnotation>(moved);
        Assert.Equal(("Why?", "#00FF00"), (moved.Contents, moved.Color));
        Assert.Same(moved, session.Selected);
        Assert.Equal([0, 1], document.File.Pages.Where(p => p.Value.Count > 0).Select(p => p.Key).Order());
        var link = document.Links[id];
        Assert.Equal((id, Line1 + " " + Line2 + " " + Over, true), (link.GroupId, link.QuotedText, link.ByHand));
        Assert.Equal(2, document.Links.Count);
        Assert.Null(document.File.Pages[1].Single().Contents);   // the note is on the first page's

        session.Undo();
        var back = Assert.Single(document.File.Pages.SelectMany(p => p.Value));
        Assert.Same(made, back);
        Assert.Equal(("s0", "u0"), (document.Links[id].SegmentId, document.Links[id].UnitId));
        Assert.Single(document.Links);
    }

    [Fact]
    public void AMarkOverSeveralSentencesIsNotThePassagesOwnHighlight()
    {
        var (snapshot, plan) = Fixture();
        var (session, _) = Session(out _);
        session.Highlight(ReviewTarget.ForUnits(plan, snapshot, new PageTextCache(snapshot), ["u1", "u2"])!);

        Assert.Null(session.MadeOn(Find("s0", null)));
        Assert.Null(session.MadeOn(Find("s0", ["a1"])));
    }

    [Fact]
    public void WordsInsideAMarkAreCovered_OnEveryPage_AndWordsPartlyOutsideItAreNot()
    {
        var (snapshot, plan) = Fixture();
        var cache = new PageTextCache(snapshot);
        var (session, _) = Session(out _);
        ReviewTarget Units(params string[] ids) => ReviewTarget.ForUnits(plan, snapshot, cache, ids, byHand: true)!;
        var across = session.Markup(Units("u2"), AnnotationTool.Highlight, null, "#FFFF00", 0.4f);
        var first = session.Markup(Units("u0"), AnnotationTool.Highlight, null, "#FFFF00", 0.4f);

        // A sentence across a page break is one mark per page: covered by the group's first.
        Assert.Equal(2, Units("u2").Pages.Count);
        Assert.Same(across, session.CoveredBy(Units("u2")));
        Assert.Same(first, session.CoveredBy(Units("u0")));
        Assert.Null(session.CoveredBy(Units("u0", "u1")));   // the passage is only half marked
        Assert.Null(session.CoveredBy(Units("u1")));

        // A passage marked whole covers each of its sentences.
        var whole = session.Markup(Units("u0", "u1"), AnnotationTool.Underline, null, "#00FF00", 1f);
        Assert.Same(whole, session.CoveredBy(Units("u1")));
        Assert.Null(session.MadeOn(Units("u0", "u1")));   // by hand: not the passage's own highlight
    }

    [Fact]
    public void ASentenceAcrossAPageBreakIsOnBothPages()
    {
        var target = Find("s1", ["a2"]);

        Assert.Equal([0, 1], target.Pages.Select(p => p.PageIndex));
        Assert.Equal(699, Assert.Single(target.Pages[0].Rects).Y);
        Assert.Equal(79, Assert.Single(target.Pages[1].Rects).Y);
        Assert.Equal(Line2 + " " + Over, target.QuotedText);
    }

    [Fact]
    public void AnEquationWithNoTextBehindItIsBoxedByItsOwnRectangle()
    {
        var target = Find("s2", ["eq"]);

        var page = Assert.Single(target.Pages);
        Assert.Equal(new HighlightRect(200, 300, 200, 40), Assert.Single(page.Rects));
        Assert.Empty(page.Ranges);
    }

    [Fact]
    public void AnAnchorFromAnotherExtractionIsBoxedByItsRectanglesNotByOffsetsIntoThisOne()
    {
        var (snapshot, plan) = Fixture();
        var older = snapshot with { Identity = new ExtractionIdentity("deadbeefcafebabe", 2) };

        var target = ReviewTarget.Find(plan, older, new PageTextCache(older), "s0", ["a0"], wholePassage: false)!;

        var page = Assert.Single(target.Pages);
        Assert.Empty(page.Ranges);
        Assert.Equal(99, Assert.Single(page.Rects).Y);   // the line's rectangle, one point above the glyphs
    }

    [Fact]
    public void AQuoteJoinsAWordHyphenatedAtALineEnd_AsThePlannerDoes()
    {
        const string text = "The vari- ance of a test.";
        var unit = new ReadingUnit("u", ReadingUnitKind.Prose, [], text, null, "", "", [], 0)
        {
            LineBreakOffsets = [text.IndexOf("ance", StringComparison.Ordinal) - 1],
        };
        Assert.Equal("The variance of a test.", ReviewTarget.QuoteOf(unit));

        // A hyphen and a space that are not at a recorded line break stay as printed.
        Assert.Equal("pre- and post-test", ReviewTarget.QuoteOf(unit with { OriginalText = "pre- and post-test", LineBreakOffsets = [] }));
    }

    [Fact]
    public void APassageNotInThePlanHasNoTarget()
    {
        var (snapshot, plan) = Fixture();
        Assert.Null(ReviewTarget.Find(plan, snapshot, new PageTextCache(snapshot), "nope", null, false));
    }

    // ---- the session ------------------------------------------------------------------------

    private static (ReviewSession Session, int Changes) Session(out ReviewDocument document)
    {
        document = new ReviewDocument("0123", "/papers/p.pdf");
        return (new ReviewSession(document, () => new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero)), 0);
    }

    [Fact]
    public void ANoteOnASentenceIsAHighlightWithTheNoteAndALinkToThePassage()
    {
        var (session, _) = Session(out var document);
        int changes = 0;
        document.Changed += () => changes++;

        var made = session.Highlight(Find("s0", ["a1"]), "  Is this bound tight?  ");

        Assert.Equal("Is this bound tight?", made.Contents);
        Assert.Equal(0.35f, made.Opacity);
        Assert.Same(made, Assert.Single(document.File.Pages[0]));
        Assert.Same(made, session.Selected);
        var link = document.Links[made.NativeId!];
        Assert.Equal(("s0", "u1", Line1), (link.SegmentId, link.UnitId, link.QuotedText));
        Assert.Null(link.GroupId);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void ASentenceAcrossAPageBreakIsOneHighlightPerPage_KeptAndRemovedTogether()
    {
        var (session, _) = Session(out var document);

        var head = session.Highlight(Find("s1", ["a3"]), "Which conditions?");

        var second = Assert.Single(document.File.Pages[1]);
        Assert.Same(head, Assert.Single(document.File.Pages[0]));
        Assert.Null(second.Contents);
        Assert.Equal(head.NativeId, document.Links[second.NativeId!].GroupId);
        Assert.Same(head, session.Head(second));

        session.Delete(second);
        Assert.Empty(document.File.Pages[0]);
        Assert.Empty(document.File.Pages[1]);
        Assert.Empty(document.Links);
        Assert.Null(session.Selected);

        session.Undo();
        Assert.Single(document.File.Pages[0]);
        Assert.Single(document.File.Pages[1]);
        Assert.Equal(2, document.Links.Count);
    }

    [Fact]
    public void AnEditAndTheHighlightUndoAndRedoInOrder()
    {
        var (session, _) = Session(out var document);
        var made = session.Highlight(Find("s0", ["a0"]));
        Assert.Null(made.Contents);

        session.SetNote(made, "Define consistent.");
        Assert.Equal("Define consistent.", made.Contents);
        Assert.NotNull(made.ModifiedUtc);

        session.Undo();
        Assert.Null(made.Contents);
        Assert.Null(made.ModifiedUtc);
        session.Undo();
        Assert.Empty(document.File.Pages[0]);
        Assert.Empty(document.Links);
        Assert.False(session.CanUndo);

        session.Redo();
        session.Redo();
        Assert.Same(made, Assert.Single(document.File.Pages[0]));
        Assert.Equal("Define consistent.", made.Contents);
        Assert.Single(document.Links);
        Assert.False(session.CanRedo);
    }

    [Fact]
    public void WhatIsAlreadyMadeOnASentenceIsFound_NotTheSameWordsInAnotherScope()
    {
        var (session, _) = Session(out _);
        var sentence = Find("s0", ["a1"]);
        Assert.Null(session.MadeOn(sentence));

        var made = session.Highlight(sentence);
        Assert.Same(made, session.MadeOn(Find("s0", ["a1"])));
        Assert.Null(session.MadeOn(Find("s0", ["a0"])));               // the other sentence
        Assert.Null(session.MadeOn(Find("s0", ["a1"], whole: true)));  // the whole passage

        var across = session.Highlight(Find("s1", ["a2"]));
        Assert.Same(across, session.MadeOn(Find("s1", ["a3"])));       // the group's first, from either page

        session.Undo();
        Assert.Null(session.MadeOn(Find("s1", ["a2"])));
    }

    [Fact]
    public void ANewChangeClearsWhatCouldBeRedone_AndAnUnchangedNoteIsNoStep()
    {
        var (session, _) = Session(out _);
        var made = session.Highlight(Find("s0", ["a0"]), "one");
        session.SetNote(made, "one");
        session.SetNote(made, "  ");   // removes the note
        Assert.Null(made.Contents);
        session.Undo();
        Assert.Equal("one", made.Contents);

        session.Highlight(Find("s0", ["a1"]));
        Assert.False(session.CanRedo);
    }
}
