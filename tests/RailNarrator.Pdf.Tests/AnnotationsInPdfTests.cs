using System.Text;
using RailNarrator.Domain;
using RailNarrator.Pdf.Annotations;
using RailNarrator.TestFixtures;
using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailNarrator.Pdf.Tests;

/// <summary>The reader's annotations in their own PDF, and the document staying the same one (ADR-0024).</summary>
public sealed class AnnotationsInPdfTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rn-inpdf-").FullName;
    private readonly ReviewAnnotationStore _store;
    private readonly DocumentIdentities _ids;

    public AnnotationsInPdfTests()
    {
        _store = new ReviewAnnotationStore(Path.Combine(_dir, "data"));
        _ids = new DocumentIdentities(_store);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Pdf(string name = "paper.pdf", string line = "The estimator is consistent under weak conditions.")
        => SyntheticPdf.WriteSingleColumn(Path.Combine(_dir, name), [line, "Its variance is bounded."], pageCount: 2);

    private static string Hash(string path) => CacheKey.Sha256HexOfFile(path);

    /// <summary>A document opened as the application opens it.</summary>
    private ReviewDocument Open(string pdf, string? author = "Me", ReviewAnnotationStore? store = null, DocumentIdentities? ids = null)
    {
        var document = (store ?? _store).Load((ids ?? _ids).Resolve(pdf), pdf).Document;
        AnnotationsInPdf.TakeFrom(document, AnnotationsInPdf.Read(pdf, document.Pdf), author);
        return document;
    }

    private static ReviewSession Session(ReviewDocument document, string author = "Me") => new(document) { Author = author };

    private PdfWriteResult Write(ReviewDocument document, string pdf)
    {
        document.Pdf = document.Pdf with { Place = AnnotationPlace.InPdf };
        Task.Run(() => _store.SaveAsync(document)).Wait();
        var result = AnnotationsInPdf.Write(AnnotationsInPdf.Prepare(document, pdf), _store, _ids);
        document.Pdf = result.State;
        return result;
    }

    private static List<Annotation> InFile(string pdf)
        => [.. AnnotatedPdfExport.ReadExisting(pdf).Pages.OrderBy(p => p.Key).SelectMany(p => p.Value)];

    private static readonly ReviewTarget Sentence = new("s0", "u0",
        [new ReviewTargetPage(0, [new HighlightRect(71, 86, 200, 12)], [])], "The estimator is consistent", 1);

    /// <summary>What another program does: the whole file saved again, a co-reviewer's note added.</summary>
    private static void SaveElsewhere(string pdf, Action<AnnotationFile>? change = null, Annotation? add = null)
    {
        byte[] bytes = File.ReadAllBytes(pdf);
        var file = new PdfAnnotationReader().Read(bytes);
        change?.Invoke(file);
        if (add is not null)
        {
            if (!file.Pages.TryGetValue(0, out var page)) file.Pages[0] = page = [];
            page.Add(add);
        }
        File.WriteAllBytes(pdf, new PdfAnnotationWriter().WriteReconciled(bytes, file));
    }

    private static TextNoteAnnotation Colleague() => new()
    {
        NativeId = "colleague-1", X = 300, Y = 300, Contents = "I disagree.", Author = "A Colleague", Color = "#00FF00",
        CreatedUtc = DateTimeOffset.UtcNow.AddDays(-3), ModifiedUtc = DateTimeOffset.UtcNow.AddDays(-3),
    };

    [Fact]
    public void NotesGoIntoThePdf_WhichStaysTheSameDocument()
    {
        string pdf = Pdf(), id = Hash(pdf);
        string pages = DocumentIdentities.Fingerprint(File.ReadAllBytes(pdf));
        var document = Open(pdf);
        var session = Session(document);
        session.Highlight(Sentence, "Under which conditions?");
        session.AddNote(1, 500, 100, "Cite the original.");
        session.AddText(1, 72, 600, 180, 40, "No units", "#000000");
        session.AddRectangle(1, 60, 80, 200, 60, "#0066FF", 2);
        session.AddStroke(1, [new PointF(100, 300), new PointF(140, 320), new PointF(180, 300)], "#FF0000", 2);

        var result = Write(document, pdf);

        Assert.True(result.Changed);
        Assert.Equal((5, 0), (result.Count, result.Left));
        Assert.Equal(5, InFile(pdf).Count);
        Assert.NotEqual(id, Hash(pdf));
        Assert.Equal(id, _ids.Resolve(pdf));
        Assert.Equal(pages, DocumentIdentities.Fingerprint(File.ReadAllBytes(pdf)));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));

        // Opened again: the same notes, none taken for the PDF's own, nothing left to write.
        var again = Open(pdf);
        again.SetPdfAnnotations(AnnotatedPdfExport.ReadExisting(pdf));
        Assert.Equal(5, AnnotationsInPdf.Ids(again.File).Count);
        Assert.Empty(again.AllPdfAnnotations);
        Assert.Null(again.Earlier);
        Assert.False(AnnotationsInPdf.IsBehind(again, pdf));
        string before = Hash(pdf);
        Assert.False(Write(again, pdf).Changed);
        Assert.Equal(before, Hash(pdf));
    }

    [Fact]
    public void AChangeAndADeletionReachThePdf_AndSoDoesUndoingTheDeletion()
    {
        string pdf = Pdf();
        var document = Open(pdf);
        var session = Session(document);
        session.Highlight(Sentence, "First thought");
        var highlight = document.File.Pages[0][0];
        session.AddNote(1, 500, 100, "Cite the original.");
        Write(document, pdf);

        session.SetNote(highlight, "Second thought");
        session.Delete(document.File.Pages[1][0]);
        Write(document, pdf);
        Assert.Equal("Second thought", Assert.Single(InFile(pdf)).Contents);

        session.Undo();
        Write(document, pdf);
        Assert.Equal(2, InFile(pdf).Count);
    }

    [Fact]
    public async Task ADeletionThatNeverReachedThePdfIsNotUndoneByOpeningIt()
    {
        string pdf = Pdf();
        var document = Open(pdf);
        var session = Session(document);
        session.AddNote(0, 500, 100, "Gone");
        Write(document, pdf);
        session.Delete(document.File.Pages[0][0]);
        await _store.SaveAsync(document);   // …and the application stops here

        var again = Open(pdf);
        again.SetPdfAnnotations(AnnotatedPdfExport.ReadExisting(pdf));
        Assert.Empty(AnnotationsInPdf.Ids(again.File));
        Assert.Empty(again.AllPdfAnnotations);
        Assert.True(AnnotationsInPdf.IsBehind(again, pdf));
        Write(again, pdf);
        Assert.Empty(InFile(pdf));
    }

    [Fact]
    public void OtherPeoplesAnnotationsStayAsTheyAre()
    {
        string pdf = Pdf();
        SaveElsewhere(pdf, add: Colleague());
        var unnamed = Colleague();
        unnamed.NativeId = null;
        SaveElsewhere(pdf, add: unnamed);
        var document = Open(pdf);
        var session = Session(document);
        session.AddNote(0, 500, 100, "Mine");
        Write(document, pdf);
        session.Delete(document.File.Pages[0][0]);
        Write(document, pdf);

        Assert.All(InFile(pdf), a => Assert.Equal(("A Colleague", "I disagree."), (a.Author, a.EffectiveContents)));
        Assert.Equal(2, InFile(pdf).Count);
    }

    [Fact]
    public void AFileSavedAgainByAnotherProgramIsStillTheDocument_AndItsNewerNotesAreTaken()
    {
        string pdf = Pdf(), id = Hash(pdf);
        var document = Open(pdf);
        Session(document).Highlight(Sentence, "Before");
        Write(document, pdf);

        // The line at its end is gone, and this computer has never seen the bytes: the pages say it.
        SaveElsewhere(pdf, file =>
        {
            file.Pages[0][0].Contents = "Changed in RailReader2";
            file.Pages[0][0].ModifiedUtc = DateTimeOffset.UtcNow.AddMinutes(5);
        }, Colleague());

        Assert.Equal(id, _ids.Resolve(pdf));
        var again = Open(pdf);
        // Core stamps the time of an edit made in place itself; a highlight is made again with ours.
        Assert.Equal("Changed in RailReader2", Assert.Single(again.File.Pages[0]).Contents);
        again.SetPdfAnnotations(AnnotatedPdfExport.ReadExisting(pdf));
        Assert.Equal("A Colleague", Assert.Single(again.PdfAnnotations(0)).Author);
        Assert.Single(again.Links);
        Assert.False(AnnotationsInPdf.IsBehind(again, pdf));
    }

    [Fact]
    public void AChangeMadeElsewhereWhileItIsOpenIsNotUndone_AndIsLearntOnOpening()
    {
        string pdf = Pdf();
        var document = Open(pdf);
        var session = Session(document);
        session.Highlight(Sentence, "Before");
        Write(document, pdf);
        SaveElsewhere(pdf, file =>
        {
            file.Pages[0][0].Contents = "Changed elsewhere";
            file.Pages[0][0].ModifiedUtc = DateTimeOffset.UtcNow.AddMinutes(5);
        });

        session.AddNote(1, 500, 100, "Another");
        Write(document, pdf);

        Assert.Equal(["Changed elsewhere", "Another"], InFile(pdf).Select(a => a.EffectiveContents));
        Assert.Equal("Changed elsewhere", Open(pdf).File.Pages[0][0].Contents);
    }

    [Fact]
    public void ANoteDeletedElsewhereIsKeptHere()
    {
        string pdf = Pdf();
        var document = Open(pdf);
        Session(document).AddNote(0, 500, 100, "Mine");
        Write(document, pdf);
        SaveElsewhere(pdf, file => file.Pages[0].Clear());
        Assert.Empty(InFile(pdf));
        Assert.Single(Open(pdf).File.Pages[0]);
    }

    [Fact]
    public void OnAnotherComputerTheFileSaysWhichDocumentItIs_AndTheReadersNotesAreTheirsAgain()
    {
        string pdf = Pdf(), id = Hash(pdf);
        var document = Open(pdf);
        Session(document).AddNote(0, 500, 100, "Mine");
        Session(document, "Someone").AddNote(1, 500, 100, "Someone else's, also from Rail Narrator");
        Write(document, pdf);

        var store = new ReviewAnnotationStore(Path.Combine(_dir, "other-computer"));
        var ids = new DocumentIdentities(store);
        Assert.Equal(id, ids.Resolve(pdf));
        var there = Open(pdf, store: store, ids: ids);
        Assert.Empty(there.File.Pages);   // not asked yet: shown as the PDF's own
        Assert.Single(AnnotationsInPdf.ReadersOwn(there, AnnotatedPdfExport.ReadExisting(pdf), "Me"));

        there.Pdf = there.Pdf with { Place = AnnotationPlace.InPdf };
        Assert.True(AnnotationsInPdf.TakeFrom(there, AnnotationsInPdf.Read(pdf, there.Pdf), "Me").Changed);
        var mine = Assert.Single(there.File.Pages[0]);
        Session(there).SetNote(mine, "Mine, changed there");
        var result = AnnotationsInPdf.Write(AnnotationsInPdf.Prepare(there, pdf), store, ids);
        Assert.Equal(1, result.Count);
        Assert.Equal(["Mine, changed there", "Someone else's, also from Rail Narrator"], InFile(pdf).Select(a => a.EffectiveContents));
    }

    [Fact]
    public void TheLineAtTheEndHoldsOnlyForTheBytesBeforeIt()
    {
        string id = new('a', 64);
        string path = Path.Combine(_dir, "stamped.pdf");
        byte[] stamped = DocumentIdentities.Stamp(File.ReadAllBytes(Pdf()), id);
        File.WriteAllBytes(path, stamped);
        Assert.Equal(id, _ids.Resolve(path));

        byte[] edited = [.. stamped];
        edited[200] ^= 1;
        File.WriteAllBytes(path, edited);
        Assert.Equal(Hash(path), _ids.Resolve(path));

        File.WriteAllBytes(path, [.. stamped, .. "1 0 obj\nendobj\n%%EOF\n"u8]);
        Assert.Equal(Hash(path), _ids.Resolve(path));
    }

    [Fact]
    public void ARevisedPaperAtThePathIsAnotherDocument_AndIsNotWrittenInto()
    {
        string pdf = Pdf(), id = Hash(pdf);
        var document = Open(pdf);
        var session = Session(document);
        session.AddNote(0, 500, 100, "Mine");
        Write(document, pdf);
        Pdf(line: "The estimator is inconsistent, it turns out.");
        string revised = Hash(pdf);

        session.AddNote(0, 500, 200, "Another");
        Assert.Throws<PdfNotWrittenException>(() => Write(document, pdf));
        Assert.Equal(revised, Hash(pdf));
        Assert.Equal(revised, _ids.Resolve(pdf));
        Assert.Equal(id, Open(pdf).Earlier?.DocumentContentHash);
    }

    [Fact]
    public void ADotAnotherProgramDrewSurvivesAWrite()
    {
        string pdf = Path.Combine(_dir, "dot.pdf");
        File.WriteAllBytes(pdf, PdfWithInk("[[101 101]]"));
        var document = Open(pdf);
        Session(document).AddNote(0, 100, 100, "Mine");
        Write(document, pdf);
        var dot = Assert.Single(InFile(pdf).OfType<FreehandAnnotation>());
        Assert.Equal("dot", dot.NativeId);
        Assert.Single(dot.Points);
        Assert.Single(InFile(pdf).OfType<TextNoteAnnotation>());
    }

    [Fact]
    public void APenMarkOfSeveralStrokesKeepsThem()
    {
        string pdf = Path.Combine(_dir, "strokes.pdf");
        File.WriteAllBytes(pdf, PdfWithInk("[[50 50 60 60] [101 101] [70 70 80 80 90 70]]"));
        var document = Open(pdf);
        Session(document).AddNote(0, 100, 100, "Mine");
        Write(document, pdf);
        var ink = Assert.Single(InFile(pdf).OfType<FreehandAnnotation>());
        Assert.Equal([2, 1, 3], ink.Strokes().Select(s => s.Length));

        var move = AnnotationMove.Begin(ink, 0, 0)!;
        move.To(20, 20);
        Assert.Equal([2, 1, 3], ink.Strokes().Select(s => s.Length));
        Assert.Equal([2, 1, 3], Assert.IsType<FreehandAnnotation>(ReviewAnnotationJson.Clone(ink)).Strokes().Select(s => s.Length));
    }

    [Fact]
    public void APenMarkWithNoPointsIsNotRead_ButStaysInTheFile()
    {
        string pdf = Path.Combine(_dir, "empty.pdf");
        File.WriteAllBytes(pdf, PdfWithInk("[]"));
        Assert.Empty(InFile(pdf));
        var document = Open(pdf);
        Session(document).AddNote(0, 100, 100, "Mine");
        Write(document, pdf);
        Assert.Single(InFile(pdf));
        Assert.Contains("(dot)", Encoding.Latin1.GetString(File.ReadAllBytes(pdf)));
    }

    [Fact]
    public void ALinkToThePdfStaysALink_AndItsPermissionsStay()
    {
        if (OperatingSystem.IsWindows()) return;   // links and modes are the point
        string pdf = Pdf();
        File.SetUnixFileMode(pdf, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        string link = Path.Combine(_dir, "link.pdf");
        File.CreateSymbolicLink(link, pdf);
        var document = Open(link);
        Session(document).AddNote(0, 500, 100, "Mine");
        Write(document, link);
        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Single(InFile(pdf));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(pdf));
    }

    [Fact]
    public void AnAnnotatedCopyOfAPdfThatHoldsTheNotesHasThemOnce()
    {
        string pdf = Pdf();
        var document = Open(pdf);
        var session = Session(document);
        session.AddNote(0, 500, 100, "Mine");
        Write(document, pdf);
        session.AddNote(0, 500, 300, "Since then");
        string copy = Path.Combine(_dir, "copy.pdf");
        AnnotatedPdfExport.Write(pdf, document, copy);
        Assert.Equal(["Mine", "Since then"], InFile(copy).Select(a => a.EffectiveContents).Order());
    }

    [Fact]
    public async Task TheExtractionIsStampedAndCachedUnderTheDocumentsId()
    {
        string pdf = Pdf(), id = Hash(pdf);
        var document = Open(pdf);
        Session(document).AddNote(0, 500, 100, "Mine");
        Write(document, pdf);
        var request = new ExtractionRequest(pdf, null, null, new ExtractionOptions("model-free", OcrPolicy.Off, 800, false, "test"), new NarrationFilterSettings()) { DocumentId = _ids.Resolve(pdf) };
        using var source = new RailReaderExtractionSource();
        Assert.Equal(id, (await source.ExtractAsync(request)).Identity.DocumentContentHash);
    }

    [Fact]
    public void WhatIsInThePdfIsKeptAndReadBack()
    {
        var state = new PdfState(AnnotationPlace.Beside, ["a", "b"])
        {
            FileHash = "f", Path = "/p", NotesHash = "n", Fingerprint = "1:0:x", FileLength = 12, Writes = 3,
            Marks = new Dictionary<string, PdfMark> { ["a"] = new(1, 2, "d"), ["c"] = new(1, 0, null) }, Deleted = ["c"],
        };
        _store.SavePdfState("0123", state);
        var read = _store.Load("0123", null).Document.Pdf;
        Assert.Equal(state with { Written = read.Written, Marks = read.Marks, Deleted = read.Deleted }, read);
        Assert.Equal(state.Marks, read.Marks);
        Assert.Equal(state.Deleted, read.Deleted);
        Assert.Equal(state.Written, read.Written);
    }

    /// <summary>One page with a named pen mark of a single point.</summary>
    private static byte[] PdfWithInk(string strokes)
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots [4 0 R] >>",
            $"<< /Type /Annot /Subtype /Ink /NM (dot) /Rect [100 100 102 102] /InkList {strokes} /C [1 0 0] >>",
        ];
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
