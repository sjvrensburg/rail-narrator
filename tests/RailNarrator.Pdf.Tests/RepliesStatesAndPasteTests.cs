using RailNarrator.Pdf.Annotations;
using RailNarrator.TestFixtures;
using RailReader.Core.Models;
using Xunit;

namespace RailNarrator.Pdf.Tests;

/// <summary>Replies, review states and copies of annotations, as RailReader2 has them (ADR-0014).</summary>
public sealed class RepliesStatesAndPasteTests
{
    private static (ReviewSession Session, ReviewDocument Document) Make()
    {
        var document = new ReviewDocument("0123", null);
        return (new ReviewSession(document) { Author = "Reader" }, document);
    }

    [Fact]
    public void AReplyNamesTheFirstNoteOfItsThread_AndIsUndoneAndRemovedWithIt()
    {
        var (session, document) = Make();
        var note = session.AddNote(2, 100, 200, "Is this right?");
        var first = session.Reply(note, " Yes, see Lemma 2. ")!;
        var second = session.Reply(first, "Then say so.")!;   // a reply to a reply stays in the same thread

        Assert.Equal(note.NativeId, first.InReplyTo);
        Assert.Equal(note.NativeId, second.InReplyTo);
        Assert.Equal("Yes, see Lemma 2.", first.EffectiveContents);
        Assert.Equal("Reader", first.Author);
        Assert.Equal([note, first, second], document.File.Pages[2]);
        Assert.Equal([first, second], session.RepliesTo(note));
        Assert.Same(note, session.ThreadRoot(second)!.Value.Root);
        Assert.Null(session.Reply(note, "  "));

        session.Undo();
        Assert.Equal([note, first], document.File.Pages[2]);
        session.Redo();
        session.Delete(note);
        Assert.Empty(document.File.Pages[2]);
        session.Undo();
        Assert.Equal(3, document.File.Pages[2].Count);
    }

    [Fact]
    public void AReviewersNoteInThePdfIsAnswered_ByAReplyKeptWithTheReadersOwn()
    {
        var (session, document) = Make();
        var theirs = new TextNoteAnnotation { X = 10, Y = 20, Contents = "Unclear.", NativeId = "nm-1", Source = AnnotationSource.InPdf };
        var nameless = new TextNoteAnnotation { X = 10, Y = 60, Contents = "No name.", Source = AnnotationSource.InPdf };
        var pdf = new AnnotationFile();
        pdf.Pages[4] = [theirs, nameless];
        document.SetPdfAnnotations(pdf);

        var reply = session.Reply(theirs, "Reworded in section 3.")!;
        Assert.Equal("nm-1", reply.InReplyTo);
        Assert.Same(reply, Assert.Single(document.File.Pages[4]));
        Assert.Equal([reply], session.RepliesTo(theirs));
        Assert.Equal("nm-1", theirs.NativeId);

        // A note of the PDF's with no /NM cannot be named, and is given no name here.
        Assert.Null(session.Reply(nameless, "Which one?"));
        Assert.Null(nameless.NativeId);
    }

    [Fact]
    public void AReviewStateIsSetAndUndone()
    {
        var (session, _) = Make();
        var note = session.AddNote(0, 10, 10, "Check the sign.");
        session.SetState(note, ReviewState.Completed);
        Assert.Equal(ReviewState.Completed, note.State);
        Assert.NotNull(note.ModifiedUtc);
        session.SetState(note, ReviewState.Completed);   // no step for no change
        session.Undo();
        Assert.Equal(ReviewState.None, note.State);
        session.Undo();
        Assert.Null(session.PageOf(note));
    }

    [Fact]
    public void ACopyIsPastedAsANewAnnotation_AsideOnItsOwnPage_WherePutOnAnother_AndInsideThePage()
    {
        var (session, document) = Make();
        var clipboard = new AnnotationClipboard();
        var box = session.AddRectangle(0, 100, 100, 50, 20, "#FF0000", 2f);
        var mark = new HighlightAnnotation { Rects = [new HighlightRect(0, 0, 10, 10)] };
        Assert.False(clipboard.Copy(document, 0, mark));
        Assert.False(clipboard.HasAnnotation);
        Assert.Null(session.Paste(clipboard, 0, 600, 800));
        Assert.True(clipboard.Copy(document, 0, box));

        session.Author = "Someone else";
        var one = Assert.IsType<RectAnnotation>(session.Paste(clipboard, 0, 600, 800));
        var two = Assert.IsType<RectAnnotation>(session.Paste(clipboard, 0, 600, 800));
        Assert.Equal((110f, 110f), (one.X, one.Y));
        Assert.Equal((120f, 120f), (two.X, two.Y));
        Assert.NotEqual(box.NativeId, one.NativeId);
        Assert.NotNull(one.NativeId);
        Assert.Equal("Someone else", one.Author);
        Assert.Equal("#FF0000", one.Color);
        Assert.Same(two, session.Selected);

        // On another page it goes where the original is; at a point, its corner goes there, kept inside the page.
        var other = Assert.IsType<RectAnnotation>(session.Paste(clipboard, 3, 600, 800));
        Assert.Equal((100f, 100f), (other.X, other.Y));
        var placed = Assert.IsType<RectAnnotation>(session.Paste(clipboard, 3, 600, 800, 590, 795));
        Assert.Equal((550f, 780f), (placed.X, placed.Y));

        // A change to the original after the copy does not change what is pasted; undo takes a paste away.
        session.Delete(box);
        Assert.NotNull(session.Paste(clipboard, 5, 600, 800));
        session.Undo();
        Assert.False(document.File.Pages.TryGetValue(5, out var list) && list.Count > 0);

        var stroke = session.AddStroke(1, [new PointF(10, 10), new PointF(30, 40)], "#000000", 2f);
        Assert.True(clipboard.Copy(document, 1, stroke));
        var copy = Assert.IsType<FreehandAnnotation>(session.Paste(clipboard, 1, 600, 800));
        Assert.Equal([new PointF(20, 20), new PointF(40, 50)], copy.Points);
    }

    [Fact]
    public void ARepliedNoteAndItsStateAreKeptInTheFile_InAnAnnotatedCopy_AndSaidInTheMarkdown()
    {
        var (session, document) = Make();
        var note = session.AddNote(0, 100, 120, "Cite the original.");
        var reply = session.Reply(note, "Added as reference 12.")!;
        session.SetState(reply, ReviewState.Completed);

        // The reader's file, as it is saved and read back.
        var read = ReviewAnnotationJson.Deserialize(ReviewAnnotationJson.Serialize(document.File))!;
        var savedReply = read.Pages[0].Single(a => a.NativeId == reply.NativeId);
        Assert.Equal(note.NativeId, savedReply.InReplyTo);
        Assert.Equal(ReviewState.Completed, savedReply.State);
        Assert.True(ReviewSession.IsReply(savedReply));
        Assert.False(ReviewSession.IsReply(read.Pages[0].Single(a => a.NativeId == note.NativeId)));

        // An annotated copy: the reply is a reply there too, read back with its state.
        string dir = Directory.CreateTempSubdirectory("rn-replies-").FullName;
        try
        {
            string pdf = SyntheticPdf.WriteSingleColumn(Path.Combine(dir, "paper.pdf"), ["The estimator is consistent."], pageCount: 1);
            string copy = Path.Combine(dir, "copy.pdf");
            Assert.Equal(2, AnnotatedPdfExport.Write(pdf, document, copy).Written);
            var inCopy = AnnotatedPdfExport.ReadExisting(copy).Pages.Values.SelectMany(p => p).ToList();
            var replyInCopy = inCopy.Single(a => a.InReplyTo is not null);
            Assert.Equal(note.NativeId, replyInCopy.InReplyTo);
            Assert.Equal("Added as reference 12.", replyInCopy.EffectiveContents);
            Assert.Equal(ReviewState.Completed, replyInCopy.State);

            // A co-reviewer's copy opened as the document: their notes are the PDF's, some with no
            // name. A reply to one of theirs is written without touching the rest of the page.
            var unnamed = new AnnotationFile();
            unnamed.Pages[0] = [new RectAnnotation { X = 300, Y = 300, W = 40, H = 20, Color = "#00AA00", StrokeWidth = 1 }];
            string theirs = Path.Combine(dir, "theirs.pdf");
            File.WriteAllBytes(theirs, new RailReader.Core.Services.PdfAnnotationWriter().AddAuthoredAnnotations(File.ReadAllBytes(copy), unnamed));
            var carried = AnnotatedPdfExport.ReadExisting(theirs);
            int before = carried.Pages[0].Count;
            var second = new ReviewDocument("4567", null);
            second.SetPdfAnnotations(carried);
            var answering = new ReviewSession(second) { Author = "Author" };
            var theirNote = carried.Pages[0].Single(a => a.NativeId == note.NativeId);
            var answer = answering.Reply(theirNote, "Done.")!;
            string answered = Path.Combine(dir, "answered.pdf");
            Assert.Equal(1, AnnotatedPdfExport.Write(theirs, second, answered).Written);
            var after = AnnotatedPdfExport.ReadExisting(answered).Pages[0];
            Assert.Equal(before + 1, after.Count);
            Assert.Equal(note.NativeId, after.Single(a => a.NativeId == answer.NativeId).InReplyTo);
            Assert.Equal(note.NativeId, after.Single(a => a.NativeId == reply.NativeId).InReplyTo);
            Assert.Single(after.OfType<RectAnnotation>());
        }
        finally { Directory.Delete(dir, recursive: true); }

        string md = ReviewMarkdown.Build("paper.pdf",
        [
            new ExportedNote(0, "Sticky note", "Note", "", "Cite the original.", "Reader", false),
            new ExportedNote(0, "Reply", null, "", "Added as reference 12.", "Reader", false) { State = "Completed" },
        ], new DateOnly(2026, 12, 14));
        Assert.Contains("**Reply · Completed** (Reader)\n\nAdded as reference 12.", md);
    }
}
