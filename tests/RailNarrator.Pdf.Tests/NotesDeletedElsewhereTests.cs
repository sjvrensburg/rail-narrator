using System.Text;
using RailNarrator.Pdf.Annotations;
using RailNarrator.TestFixtures;
using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailNarrator.Pdf.Tests;

/// <summary>
/// A note missing from the PDF: deleted in another program, or lost when that program saved the copy
/// it had read before the note was written (ADR-0024). Losing a note nobody deleted is the failure
/// that matters.
/// </summary>
public sealed class NotesDeletedElsewhereTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rn-elsewhere-").FullName;
    private int _worlds;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private World New() => new(Path.Combine(_root, $"{_worlds++}"));

    [Fact]
    public void DeletedWhereALaterNoteStands_IsTakenOut_AndCanBeBroughtBack()
    {
        var w = New();
        w.Add(0, "Gone"); w.Write();
        w.Add(0, "Later"); w.Write();
        var window = w.Window(); window.Delete("Gone"); window.Save();
        string saved = w.FileHash();

        w.Open();
        Assert.Equal((1, 0, 0), w.News());
        Assert.Equal(["Later"], w.Notes());
        Assert.True(AnnotationsInPdf.HoldsNotes(w.Document));   // no reason to write the PDF
        Assert.Equal(saved, w.FileHash());

        w.Open();   // kept on disk, and asked about no more
        Assert.Equal((0, 0, 0), w.News());
        Assert.Equal(["Later"], w.Notes());
        Assert.True(w.Session.BringBackDeletedElsewhere());
        Assert.Empty(w.Document.DeletedElsewhere);
        w.Write();
        Assert.Equal(["Gone", "Later"], w.InFile());
        w.Open();
        Assert.Equal((0, 0, 0), w.News());
        Assert.Equal(["Gone", "Later"], w.Notes());
    }

    [Fact]
    public void TakingOutAndBringingBackAreUndone()
    {
        var w = New();
        w.Add(0, "Gone"); w.Add(0, "Stays"); w.Write();
        var window = w.Window(); window.Delete("Gone"); window.Save();
        w.Open();
        w.Session.Undo();
        Assert.Equal(["Gone", "Stays"], w.Notes());
        Assert.Empty(w.Document.DeletedElsewhere);
        w.Session.Redo();
        w.Session.BringBackDeletedElsewhere();
        w.Session.Undo();
        Assert.Equal(["Stays"], w.Notes());
        Assert.Single(w.Document.DeletedElsewhere);
    }

    [Theory]
    [InlineData(false)]   // the page's only note
    [InlineData(true)]    // beside one written before it
    public void DeletedWithNothingToShowIt_IsKeptAndAskedAbout(bool besideEarlier)
    {
        var w = New();
        if (besideEarlier) { w.Add(0, "Earlier"); w.Write(); }
        w.Add(0, "Gone"); w.Write();
        var window = w.Window(); window.Delete("Gone"); window.Save();
        w.Open();
        Assert.Equal((0, 1, 0), w.News());
        Assert.Contains("Gone", w.Notes());
        w.Write();
        Assert.Contains("Gone", w.InFile());
    }

    [Fact]
    public void LostToAnOlderCopy_IsKept_WhateverStandsOnAnotherPage()
    {
        var w = New();
        w.Add(0, "Earlier"); w.Write();
        var window = w.Window();
        w.Add(0, "Lost"); w.Write();
        w.Add(1, "Later, on a page the window holds nothing on"); w.Write();
        window.Add(0, "Theirs"); window.Save();
        w.Open();
        Assert.Equal((0, 1, 0), w.News());

        // Put back, and lost to the same window again: the note taken from it proves nothing.
        w.Add(1, "Another"); w.Write();
        window.Add(0, "Theirs too"); window.Save();
        w.Open();
        Assert.Equal((0, 1, 0), w.News());
        Assert.Contains("Lost", w.Notes());
    }

    [Fact]
    public void AnImportedNoteTheOtherProgramKnew_IsNoEvidence()
    {
        var w = New();
        w.Add(0, "Earlier"); w.Write();
        var window = w.Window();
        window.Add(0, "Shared");   // not saved; exported from there, and imported here
        w.Add(0, "Lost"); w.Write();
        w.Session.Import(window.Exported());
        w.Write();
        window.Save();
        w.Open();
        Assert.Equal((0, 1, 0), w.News());
    }

    [Fact]
    public void AddedToTheEndOfTheFileLastWritten_ThePagesOnlyNoteIsCertainlyDeleted()
    {
        var w = New();
        w.Add(0, "Gone"); w.Write();
        w.AppendWithoutAnnotations();
        w.Open();
        Assert.Equal((1, 0, 0), w.News());
        Assert.Empty(w.Notes());
    }

    [Fact]
    public void AddedToTheEndOfAnOlderFile_NothingIsCertain()
    {
        var w = New();
        w.Add(0, "Earlier"); w.Write();
        byte[] older = File.ReadAllBytes(w.Pdf);
        w.Add(0, "Lost"); w.Write();
        File.WriteAllBytes(w.Pdf, older);
        w.AppendWithoutAnnotations();
        w.Open();
        Assert.Equal((0, 2, 0), w.News());
    }

    [Fact]
    public void ChangedHereSinceItWasWritten_IsKeptUnasked()
    {
        var w = New();
        w.Add(0, "Gone"); w.Add(0, "Stays"); w.Write();
        var window = w.Window(); window.Delete("Gone"); window.Save();
        w.Session.SetNote(w.Find("Gone"), "Gone, but thought about again");
        w.Save();
        w.Open();
        Assert.Equal((0, 0, 0), w.News());
        w.Write();
        Assert.Equal(["Gone, but thought about again", "Stays"], w.InFile());
    }

    [Fact]
    public void ANoteWithAReplyStanding_IsAskedAbout()
    {
        var w = New();
        w.Add(0, "Gone"); w.Add(0, "Stays"); w.Write();
        w.Session.Reply(w.Find("Gone"), "An answer");
        w.Write();
        var window = w.Window(); window.Delete("Gone"); window.Save();
        w.Open();
        Assert.Equal((0, 1, 0), w.News());
    }

    [Fact]
    public void ASentenceMarkedAcrossAPageBreak_GoesWhole_OrIsAskedAbout()
    {
        var target = new ReviewTarget("s0", "u0",
            [new ReviewTargetPage(0, [new HighlightRect(71, 700, 200, 12)], []), new ReviewTargetPage(1, [new HighlightRect(71, 86, 200, 12)], [])],
            "The estimator is consistent", 1);
        foreach (bool both in new[] { false, true })
        {
            var w = New();
            w.Session.Highlight(target, "Across");
            w.Add(0, "Stays"); w.Add(1, "Stays too"); w.Write();
            var window = w.Window();
            window.DeleteWhere((page, a) => a is HighlightAnnotation && (both || page == 1));
            window.Save();
            w.Open();
            Assert.Equal(both ? (2, 0, 0) : (0, 1, 0), w.News());
            Assert.Equal(both ? 0 : 2, w.Document.File.Pages.Values.SelectMany(p => p).Count(a => a is HighlightAnnotation));
            Assert.Equal(both ? 0 : 2, w.Document.Links.Count);
            if (!both) continue;
            w.Session.BringBackDeletedElsewhere();
            Assert.Equal(2, w.Document.Links.Count);
        }
    }

    [Fact]
    public void DeletedElsewhereWhileOpenHere_TheNextWriteDoesNotPutItBack()
    {
        var w = New();
        w.Add(0, "Gone"); w.Add(0, "Stays"); w.Add(1, "Alone"); w.Write();
        var window = w.Window(); window.Delete("Gone"); window.Delete("Alone"); window.Save();
        w.Add(1, "New here");
        var result = w.Write();
        Assert.Equal("Gone", Assert.Single(result.DeletedThere).EffectiveContents);
        Assert.Equal(w.Find("Alone").NativeId, Assert.Single(result.PutBack));
        Assert.Equal(["Alone", "New here", "Stays"], w.InFile());

        Assert.Equal(1, w.Session.TakeOutDeletedElsewhere(result.DeletedThere));
        Assert.True(AnnotationsInPdf.HoldsNotes(w.Document));
        Assert.False(w.Write().Changed);
        w.Save(); w.Open();
        Assert.Equal((0, 0, 0), w.News());
    }

    [Fact]
    public void JudgedDeleted_ButChangedOrInHandSince_Stays()
    {
        var w = New();
        w.Add(0, "One"); w.Add(0, "Two"); w.Add(0, "Stays"); w.Write();
        var window = w.Window(); window.Delete("One"); window.Delete("Two"); window.Save();
        w.Add(1, "New here");
        var deleted = w.Write().DeletedThere;
        Assert.Equal(2, deleted.Count);
        w.Session.SetNote(w.Find("One"), "One, changed");
        Assert.Equal(0, w.Session.TakeOutDeletedElsewhere(deleted, a => a.EffectiveContents == "Two"));
        w.Write();
        Assert.Equal(["New here", "One, changed", "Stays", "Two"], w.InFile());
    }

    [Fact]
    public void DeletedHereAndBroughtBackByAnOlderCopy_IsAskedAboutOnce()
    {
        var w = New();
        w.Add(0, "Unwanted"); w.Add(0, "Stays"); w.Write();
        var window = w.Window();
        w.Session.Delete(w.Find("Unwanted")); w.Write();
        Assert.Equal(["Stays"], w.InFile());
        window.Add(0, "Theirs"); window.Save();
        w.Open(author: "Someone who changed their name");
        Assert.Equal((0, 0, 1), w.News());
        Assert.Equal(["Stays", "Unwanted"], w.Notes());
        w.Save(); w.Open(author: "Someone who changed their name");
        Assert.Equal((0, 0, 0), w.News());
        w.Session.Delete(w.Find("Unwanted")); w.Write();
        Assert.DoesNotContain("Unwanted", w.InFile());
    }

    [Fact]
    public void WrittenBeforeThisWasRecorded_NothingIsCertain()
    {
        var w = New();
        w.Add(0, "Gone"); w.Add(0, "Stays"); w.Write();
        w.ForgetMarks();
        var window = w.Window(); window.Delete("Gone"); window.Save();
        w.Open();
        Assert.Equal((0, 1, 0), w.News());
        w.Write();   // put back, and still nothing the survivor can show: it may have been known all along
        window = w.Window(); window.Delete("Gone"); window.Save();
        w.Open();
        Assert.Equal((0, 1, 0), w.News());
    }

    /// <summary>
    /// The reader in Rail Narrator and two RailReader2 windows, left open on the same file, in any
    /// order. No note the reader did not delete may ever be judged deleted.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void InAnyOrderOfSaves_NoNoteNobodyDeletedIsTakenOut(int from)
    {
        var (recognised, lost) = Histories(from, 20);
        Assert.True(recognised > 0 && lost > 100, $"{recognised} deletions recognised, {lost} notes lost to an older copy: the histories no longer test this");
    }

    internal (int Recognised, int Lost) Histories(int from, int count)
    {
        int recognised = 0, lost = 0;
        for (int seed = from; seed < from + count; seed++)
        {
            var random = new Random(seed);
            var w = New();
            int n = 0;
            var windows = new OtherWindow?[2];
            var deletedThere = new HashSet<string>();
            w.Add(random.Next(3), $"n{n++}"); w.Write();
            for (int step = 0; step < 25; step++)
            {
                int turn = random.Next(10);
                if (turn < 4)
                {
                    var before = w.Notes();
                    var inFile = w.InFile();
                    if (random.Next(2) == 0)
                    {
                        w.Open();
                        Judge(w.LastNews.DeletedThere);
                    }
                    lost += before.Count(t => !inFile.Contains(t) && !deletedThere.Contains(t));
                    for (int i = random.Next(1, 3); i > 0; i--) w.Add(random.Next(3), $"n{n++}");
                    if (random.Next(4) == 0 && w.Notes().Where(t => t[0] == 'n').ToList() is { Count: > 0 } mine)
                        w.Session.Delete(w.Find(mine[random.Next(mine.Count)]));
                    var result = w.Write();
                    Judge(result.DeletedThere);
                    w.Session.TakeOutDeletedElsewhere(result.DeletedThere);
                }
                else if (turn < 6) windows[random.Next(2)] = w.Window();
                else if (windows[random.Next(2)] is { } window)
                {
                    if (random.Next(2) == 0 && window.Notes().Where(t => t[0] == 'n').ToList() is { Count: > 0 } theirs)
                    {
                        string victim = theirs[random.Next(theirs.Count)];
                        window.Delete(victim);
                        deletedThere.Add(victim);
                    }
                    else window.Add(random.Next(3), $"r{n++}");
                    window.Save();
                }

                void Judge(IReadOnlyList<Annotation> deleted)
                {
                    foreach (var note in deleted)
                    {
                        Assert.True(deletedThere.Contains(note.EffectiveContents!), $"seed {seed}, step {step}: {note.EffectiveContents} was lost, not deleted");
                        recognised++;
                    }
                }
            }
        }
        return (recognised, lost);
    }

    /// <summary>One PDF, with the reader's notes kept and written as the application does.</summary>
    private sealed class World
    {
        private readonly ReviewAnnotationStore _store;
        private readonly DocumentIdentities _ids;
        private int _placed;

        public World(string directory)
        {
            Directory.CreateDirectory(directory);
            Pdf = SyntheticPdf.WriteSingleColumn(Path.Combine(directory, "paper.pdf"),
                ["The estimator is consistent under weak conditions.", "Its variance is bounded."], pageCount: 3);
            _store = new ReviewAnnotationStore(Path.Combine(directory, "data"));
            _ids = new DocumentIdentities(_store);
            Load("Me");
            Document!.Pdf = Document.Pdf with { Place = AnnotationPlace.InPdf };
        }

        public string Pdf { get; }

        public ReviewDocument Document { get; private set; } = null!;

        public ReviewSession Session { get; private set; } = null!;

        public PdfNews LastNews { get; private set; } = PdfNews.None;

        public (int Deleted, int Missing, int Returned) News()
            => (LastNews.DeletedThere.Count, LastNews.Missing.Select(id => Document.Links.GetValueOrDefault(id)?.GroupId ?? id).Distinct().Count(), LastNews.Returned.Count);

        private void Load(string author)
        {
            Document = _store.Load(_ids.Resolve(Pdf), Pdf).Document;
            Session = new ReviewSession(Document) { Author = author };
        }

        public void Open(string author = "Me")
        {
            Save();
            Load(author);
            LastNews = AnnotationsInPdf.TakeFrom(Document, AnnotationsInPdf.Read(Pdf, Document.Pdf), author);
            Session.TakeOutDeletedElsewhere(LastNews.DeletedThere);
            Save();
        }

        public void Save()
        {
            Task.Run(() => _store.SaveAsync(Document)).Wait();
            _store.SavePdfState(Document.DocumentContentHash, Document.Pdf);
        }

        public PdfWriteResult Write()
        {
            Save();   // the application keeps every change before it writes the PDF
            var result = AnnotationsInPdf.Write(AnnotationsInPdf.Prepare(Document, Pdf), _store, _ids);
            Document.Pdf = result.State;
            return result;
        }

        public void ForgetMarks() => Document.Pdf = Document.Pdf with { Marks = PdfState.NoMarks, Writes = 0, FileLength = 0 };

        public void Add(int page, string text) { Session.AddNote(page, 60 + 17 * _placed % 400, 100 + 23 * _placed % 500, text); _placed++; }

        public Annotation Find(string text) => Document.File.Pages.Values.SelectMany(p => p).Single(a => a.EffectiveContents == text);

        public List<string> Notes() => Texts(Document.File);

        public List<string> InFile() => Texts(AnnotatedPdfExport.ReadExisting(Pdf));

        public string FileHash() => Domain.CacheKey.Sha256HexOfFile(Pdf);

        private static List<string> Texts(AnnotationFile file)
            => [.. file.Pages.Values.SelectMany(p => p).Select(a => a.EffectiveContents ?? "").Order(StringComparer.Ordinal)];

        public OtherWindow Window() => new(Pdf);

        /// <summary>An incremental update that leaves every page without annotations, as Poppler saves.</summary>
        public void AppendWithoutAnnotations()
        {
            byte[] bytes = File.ReadAllBytes(Pdf);
            string text = Encoding.Latin1.GetString(bytes);
            var update = new StringBuilder();
            var offsets = new List<(int Number, int Offset)>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text,
                @"(?<n>\d+) 0 obj\s*(?<body><<(?:(?!endobj).)*?/Type\s*/Page\b(?!s)(?:(?!endobj).)*?>>)\s*endobj", System.Text.RegularExpressions.RegexOptions.Singleline))
            {
                string body = System.Text.RegularExpressions.Regex.Replace(m.Groups["body"].Value, @"/Annots\s*(\[[^\]]*\]|\d+ 0 R)", "");
                offsets.Add((int.Parse(m.Groups["n"].Value), bytes.Length + update.Length));
                update.Append($"{m.Groups["n"].Value} 0 obj\n{body}\nendobj\n");
            }
            Assert.NotEmpty(offsets);
            string previous = System.Text.RegularExpressions.Regex.Matches(text, @"startxref\s+(\d+)")[^1].Groups[1].Value;
            string root = System.Text.RegularExpressions.Regex.Matches(text, @"/Root\s+(\d+ 0 R)")[^1].Groups[1].Value;
            string size = System.Text.RegularExpressions.Regex.Matches(text, @"/Size\s+(\d+)")[^1].Groups[1].Value;
            int xref = bytes.Length + update.Length;
            update.Append("xref\n");
            foreach (var (number, offset) in offsets) update.Append($"{number} 1\n{offset:D10} 00000 n \n");
            update.Append($"trailer\n<< /Size {size} /Root {root} /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n");
            File.WriteAllBytes(Pdf, [.. bytes, .. Encoding.Latin1.GetBytes(update.ToString())]);
            Assert.Empty(InFile());
        }
    }

    /// <summary>What RailReader2 does: the annotations read once, when it opens the file, and saved from that copy with Core's own store.</summary>
    private sealed class OtherWindow(string pdf)
    {
        private readonly PdfAnnotationStore _store = new();
        private readonly AnnotationFile _file = new PdfAnnotationStore().Load(pdf)!;

        public IEnumerable<string> Notes() => _file.Pages.Values.SelectMany(p => p).Select(a => a.EffectiveContents ?? "");

        public void Delete(string text) => DeleteWhere((_, a) => a.EffectiveContents == text);

        public void DeleteWhere(Func<int, Annotation, bool> which)
        {
            foreach (var (page, list) in _file.Pages) list.RemoveAll(a => which(page, a));
        }

        public void Add(int page, string text)
        {
            if (!_file.Pages.TryGetValue(page, out var list)) _file.Pages[page] = list = [];
            list.Add(new TextNoteAnnotation
            {
                NativeId = Guid.NewGuid().ToString(), X = 300, Y = 300, Contents = text, Author = "Me", Color = "#00FF00",
                CreatedUtc = DateTimeOffset.UtcNow, ModifiedUtc = DateTimeOffset.UtcNow,
            });
        }

        public AnnotationFile Exported() => ReviewAnnotationJson.Deserialize(ReviewAnnotationJson.Serialize(_file))!;

        public void Save() => Assert.True(_store.Save(pdf, _file));
    }
}
