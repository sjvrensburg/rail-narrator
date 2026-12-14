using RailNarrator.Domain;
using RailNarrator.Pdf.Annotations;
using RailReader.Core.Models;
using Xunit;
using static RailNarrator.TestFixtures.SyntheticNarration;

namespace RailNarrator.Pdf.Tests;

/// <summary>Overlapping marks of the same kind and colour are joined, as RailReader2 joins them (ADR-0014).</summary>
public sealed class MergeMarksTests
{
    private const string First = "The estimator is consistent.";
    private const string Second = "Its variance is bounded.";

    private sealed record Fixture(ReviewSession Session, ReviewDocument Document, PageTextIndex Page, ExtractionSnapshot Snapshot, NarrationPlan Plan)
    {
        public ReviewTarget Range(int start, int length) => ReviewTarget.ForRange(Plan, Snapshot, Page, new TextRange(start, length))!;

        public IReadOnlyList<Annotation> OnPage => Document.File.Pages.TryGetValue(0, out var list) ? list : [];
    }

    private static Fixture Make()
    {
        var page0 = Page(0, [new LineSpec(First, 100), new LineSpec(Second, 120)]);
        var snapshot = new ExtractionSnapshot(new ExtractionIdentity("deadbeefcafebabe", 1), CoordinateFrameId.DisplayedPagePoints(),
            ExtractionOptions.ModelFree, [page0]);
        var plan = Plan([ProseUnit("u0", First, Anchor("a0", 0, page0.Lines[0].Rect, new TextRange(0, First.Length)))]);
        var document = new ReviewDocument("0123", null);
        return new Fixture(new ReviewSession(document), document, PageTextIndex.Build(page0), snapshot, plan);
    }

    [Fact]
    public void AMarkMadeOverAnotherOfTheSameKindAndColourJoinsIt_AsOneStep()
    {
        var f = Make();
        var first = f.Session.Markup(f.Range(0, 13), AnnotationTool.Highlight, null, "#FFFF00", 0.35f);   // "The estimator"
        var joined = f.Session.Markup(f.Range(4, 12), AnnotationTool.Highlight, null, "#FFFF00", 0.35f,   // "estimator is"
            merge: true, pageText: f.Page);

        var only = Assert.Single(f.OnPage);
        Assert.Same(joined, only);
        Assert.NotEqual(first.NativeId, joined.NativeId);
        var link = Assert.Single(f.Document.Links.Values);
        Assert.Equal(joined.NativeId, link.NativeId);
        Assert.Equal([new LinkedRange(0, 0, 16)], link.Ranges);
        Assert.Equal("The estimator is", link.QuotedText);
        Assert.True(link.ByHand);
        var rect = Assert.Single(joined.Rects);
        Assert.InRange(rect.W, 15 * 5.5f, 18 * 5.5f);   // one box over all sixteen characters
        Assert.Same(joined, f.Session.Selected);

        // Undone, the first mark is as it was and the second was never made.
        f.Session.Undo();
        Assert.Same(first, Assert.Single(f.OnPage));
        Assert.Equal(first.NativeId, Assert.Single(f.Document.Links.Values).NativeId);
        f.Session.Redo();
        Assert.Same(joined, Assert.Single(f.OnPage));
    }

    [Fact]
    public void MarksOfAnotherKindOrColour_AndMarksThatOnlyMeet_AreLeftApart()
    {
        var f = Make();
        f.Session.Markup(f.Range(0, 13), AnnotationTool.Highlight, null, "#FFFF00", 0.35f);
        f.Session.Markup(f.Range(4, 12), AnnotationTool.Highlight, null, "#00A000", 0.35f, merge: true, pageText: f.Page);
        f.Session.Markup(f.Range(4, 12), AnnotationTool.Underline, null, "#FFFF00", 1f, merge: true, pageText: f.Page);
        // "consistent." starts where nothing yellow reaches; a mark from the very next character on only meets the first.
        f.Session.Markup(f.Range(13, 3), AnnotationTool.Highlight, null, "#FFFF00", 0.35f, merge: true, pageText: f.Page);
        Assert.Equal(4, f.OnPage.Count);
        Assert.Equal(4, f.Document.Links.Count);
    }

    [Fact]
    public void AMarkThatBridgesTwoJoinsBoth_AndTheOneNoteIsKept()
    {
        var f = Make();
        var left = f.Session.Markup(f.Range(0, 3), AnnotationTool.Highlight, "why consistent?", "#FFFF00", 0.35f);
        f.Session.Markup(f.Range(17, 11), AnnotationTool.Highlight, null, "#FFFF00", 0.35f);
        var joined = f.Session.Markup(f.Range(2, 17), AnnotationTool.Highlight, null, "#FFFF00", 0.35f, merge: true, pageText: f.Page);

        Assert.Same(joined, Assert.Single(f.OnPage));
        Assert.Equal("why consistent?", joined.Contents);
        Assert.Equal(First, f.Document.Links[joined.NativeId!].QuotedText);
        Assert.Equal("u0", f.Document.Links[joined.NativeId!].UnitId);
        Assert.NotEqual(left.NativeId, joined.NativeId);
    }

    [Fact]
    public void MarksWhoseNotesDifferAreNotJoined_AndTheReasonIsGiven()
    {
        var f = Make();
        var one = f.Session.Markup(f.Range(0, 13), AnnotationTool.Highlight, "first", "#FFFF00", 0.35f);
        var two = f.Session.Markup(f.Range(4, 12), AnnotationTool.Highlight, "second", "#FFFF00", 0.35f, merge: true, pageText: f.Page);
        Assert.Equal(2, f.OnPage.Count);
        Assert.Null(f.Session.MergeOverlapping(two, out var refusal, f.Page));
        Assert.Equal(ReviewSession.MergeRefusal.DifferentNotes, refusal);
        Assert.Null(f.Session.MergeOverlapping(one, out refusal, f.Page));
        Assert.Equal(0, f.Session.MergeOverlappingOnPage(0, f.Page));
    }

    [Fact]
    public void ThePagesMarksAreJoinedSetBySet_ARepliedToMarkKeepsItsReply()
    {
        var f = Make();
        var a = f.Session.Markup(f.Range(0, 13), AnnotationTool.Highlight, null, "#FFFF00", 0.35f);
        f.Session.Markup(f.Range(4, 12), AnnotationTool.Highlight, null, "#FFFF00", 0.35f);
        int second = First.Length + 1;   // the second line, after the line break
        f.Session.Markup(f.Range(second, 3), AnnotationTool.Underline, null, "#FF0000", 1f);
        f.Session.Markup(f.Range(second + 1, 12), AnnotationTool.Underline, null, "#FF0000", 1f);
        f.Session.Markup(f.Range(second + 16, 8), AnnotationTool.Underline, null, "#FF0000", 1f);   // apart from the other two
        var reply = new TextNoteAnnotation { X = 0, Y = 0, Text = "agreed", InReplyTo = a.NativeId, NativeId = Guid.NewGuid().ToString() };
        f.Document.File.Pages[0].Add(reply);

        Assert.Equal(2, f.Session.MergeOverlappingOnPage(0, f.Page));
        Assert.Equal(2, f.OnPage.OfType<UnderlineAnnotation>().Count());
        var highlight = Assert.Single(f.OnPage.OfType<HighlightAnnotation>());
        Assert.Equal(highlight.NativeId, reply.InReplyTo);
        Assert.Equal(3, f.Document.Links.Count);
        Assert.Null(f.Session.MergeOverlapping(highlight, out var refusal, f.Page));
        Assert.Equal(ReviewSession.MergeRefusal.NothingToMerge, refusal);
    }
}
