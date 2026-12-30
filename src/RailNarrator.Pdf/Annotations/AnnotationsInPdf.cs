using RailNarrator.Domain;
using RailReader.Core.Models;
using RailReader.Core.Services;

namespace RailNarrator.Pdf.Annotations;

/// <summary>Where the reader wants a document's annotations: asked once for each document.</summary>
public enum AnnotationPlace { NotAsked, InPdf, Beside }

/// <summary>What <c>pdf.json</c> holds: the reader's choice, and what was last written into the PDF (ADR-0024).</summary>
/// <param name="Place">The reader's choice.</param>
/// <param name="Written">
/// The ids of this document's annotations that are, or may be, in the PDF. One that is no longer
/// among the reader's notes was deleted here, and is taken out of the PDF by the next write.
/// </param>
public sealed record PdfState(AnnotationPlace Place, IReadOnlyList<string> Written)
{
    // Before None, which is made with them.
    internal static readonly IReadOnlyDictionary<string, PdfMark> NoMarks = new Dictionary<string, PdfMark>();
    internal static readonly IReadOnlyList<string> NoneDeleted = [];

    public static PdfState None { get; } = new(AnnotationPlace.NotAsked, []);

    /// <summary>SHA-256 of the file last written.</summary>
    public string? FileHash { get; init; }

    /// <summary>Where it was written.</summary>
    public string? Path { get; init; }

    /// <summary><see cref="AnnotationsInPdf.NotesHash"/> of the notes last written.</summary>
    public string? NotesHash { get; init; }

    /// <summary><see cref="DocumentIdentities.Fingerprint"/> of the document's pages.</summary>
    public string? Fingerprint { get; init; }

    /// <summary>The length of the file last written: another program may have added to its end.</summary>
    public long FileLength { get; init; }

    /// <summary>How many writes there have been, which <see cref="Marks"/> count in.</summary>
    public int Writes { get; init; }

    /// <summary>What is known of each note that is or was in the PDF, by id. One without a mark was written before they were kept.</summary>
    public IReadOnlyDictionary<string, PdfMark> Marks { get; init; } = NoMarks;

    /// <summary>
    /// Ids of notes that were in the PDF and are deleted: one that is there again was brought back by a
    /// program that saved an older copy.
    /// </summary>
    public IReadOnlyList<string> Deleted { get; init; } = NoneDeleted;
}

/// <summary>The PDF cannot take annotations, or was left as it was because writing them was not safe.</summary>
public sealed class PdfNotWrittenException(string message) : IOException(message);

/// <summary>One write of the notes as they were when it was asked for, for the thread pool.</summary>
public sealed record PdfWriteJob(string PdfPath, string DocumentId, AnnotationFile Notes, string NotesHash, PdfState State)
{
    /// <summary>The group of each note made with others, by id.</summary>
    public IReadOnlyDictionary<string, string> Groups { get; init; } = new Dictionary<string, string>();
}

/// <param name="State">What is in the PDF now.</param>
/// <param name="Changed">False when the PDF already held these notes and was not touched.</param>
/// <param name="Count">The reader's annotations now in it.</param>
/// <param name="Left">Those that could not be drawn into a PDF; they are kept beside it.</param>
public sealed record PdfWriteResult(PdfState State, bool Changed, int Count, int Left)
{
    /// <summary>Notes deleted in the PDF by another program since the last write, and so not written: <see cref="PdfNews.DeletedThere"/>.</summary>
    public IReadOnlyList<Annotation> DeletedThere { get; init; } = [];

    /// <summary>Ids of notes that were missing, for a reason that cannot be told, and were put back.</summary>
    public IReadOnlyList<string> PutBack { get; init; } = [];
}

/// <summary>
/// The reader's annotations in their own PDF, as native annotations (ADR-0024), once they chose that
/// for the document.
/// </summary>
/// <remarks>
/// <see cref="ReviewAnnotationStore"/> keeps every change at once, as before; the PDF is written from
/// it a little later. The PDF is replaced only by a complete file that was read back and found to
/// have the same pages and everyone else's annotations as they were. Narration highlights are never
/// among what is written.
/// </remarks>
public static class AnnotationsInPdf
{
    /// <summary>Why this PDF cannot be written into, for the reader; null when it can.</summary>
    public static (bool Signed, string Reason)? WhyNot(string pdfPath)
        => new CompositeAnnotationStore(NullAnnotationStore.Instance).GetSidecarFallbackReason(RealPath(pdfPath)) switch
        {
            null => null,
            SidecarFallbackReason.Signed => (true, "it is digitally signed, and writing into it would break the signature"),
            _ => (false, "it cannot be changed (it is read-only)"),
        };

    /// <summary>A digest of the notes a PDF would hold.</summary>
    public static string NotesHash(AnnotationFile file)
        => CacheKey.Sha256Hex(ReviewAnnotationJson.Serialize(new AnnotationFile
        {
            Pages = file.Pages.Where(p => p.Value.Count > 0).OrderBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value),
        }));

    /// <summary>True when the PDF at this path was written before the last changes were (the application stopped in between).</summary>
    public static bool IsBehind(ReviewDocument document, string pdfPath)
        => document.Pdf is { Place: AnnotationPlace.InPdf } state
            && state.Path == Path.GetFullPath(pdfPath) && state.NotesHash != NotesHash(document.File);

    /// <summary>True when the notes are those the PDF was last known to hold.</summary>
    public static bool HoldsNotes(ReviewDocument document) => document.Pdf.NotesHash == NotesHash(document.File);

    // ---- from the PDF ---------------------------------------------------------------------------

    /// <summary>Reads a PDF's annotations. Blocking; off the UI thread.</summary>
    public static PdfAsRead Read(string pdfPath, PdfState state)
    {
        ArgumentException.ThrowIfNullOrEmpty(pdfPath);
        ArgumentNullException.ThrowIfNull(state);
        byte[] bytes = File.ReadAllBytes(pdfPath);
        return new PdfAsRead(new PdfAnnotationReader().Read(bytes), CacheKey.Sha256Hex(bytes), IsAddedToLast(bytes, state));
    }

    private static bool IsAddedToLast(byte[] bytes, PdfState state)
        => state.FileHash is { } last && state.FileLength > 0 && bytes.Length > state.FileLength
            && CacheKey.Sha256Hex(bytes.AsSpan(0, (int)state.FileLength)) == last;

    /// <summary>
    /// Annotations in the PDF that are the reader's though not kept here: made in RailReader2 or in
    /// Rail Narrator on another computer, and signed with the reader's name (or, like the reader, with none);
    /// or deleted here and brought back by another program.
    /// </summary>
    public static IReadOnlyList<(int Page, Annotation Annotation)> ReadersOwn(ReviewDocument document, AnnotationFile inPdf, string? author)
    {
        var known = Ids(document.File);
        known.UnionWith(document.Pdf.Written);
        var deleted = document.Pdf.Deleted.ToHashSet(StringComparer.Ordinal);
        return [.. inPdf.Pages.SelectMany(p => p.Value.Select(a => (p.Key, a)))
            .Where(x => x.a.NativeId is { Length: > 0 } id && !known.Contains(id)
                && (deleted.Contains(id) || x.a.WrittenByRailReader && string.Equals(x.a.Author ?? "", author ?? "", StringComparison.Ordinal)))];
    }

    /// <summary>
    /// Takes into the notes what the PDF knows better: a note changed there since, and the reader's
    /// own notes made elsewhere. Nothing is done unless the reader chose the PDF. A note missing from
    /// the PDF stays among the notes; the answer says which were deleted there and which may have been.
    /// The caller saves the notes and <see cref="ReviewDocument.Pdf"/> when <see cref="PdfNews.Changed"/>.
    /// </summary>
    public static PdfNews TakeFrom(ReviewDocument document, PdfAsRead pdf, string? author)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pdf);
        if (document.Pdf.Place != AnnotationPlace.InPdf) return PdfNews.None;
        bool upToDate = HoldsNotes(document);
        // The file last written here has nothing newer and lacks nothing, and its dates are those of the write.
        bool elsewhere = pdf.FileHash != document.Pdf.FileHash;
        var (deleted, missing) = elsewhere
            ? NotesElsewhere.Classify(document.File, GroupsOf(document), document.Pdf, pdf.Annotations, pdf.Appended) : ([], []);
        List<Annotation> newer = elsewhere ? TakeNewer(document.File, pdf.Annotations) : [];

        var own = ReadersOwn(document, pdf.Annotations, author);
        foreach (var (page, annotation) in own)
        {
            var copy = ReviewAnnotationJson.Clone(annotation);
            copy.Source = AnnotationSource.RailReader;
            if (!document.File.Pages.TryGetValue(page, out var list)) document.File.Pages[page] = list = [];
            list.Add(copy);
        }
        if (deleted.Count + newer.Count + own.Count == 0) return PdfNews.None with { Missing = missing };

        var gone = deleted.Select(a => a.NativeId!).ToHashSet(StringComparer.Ordinal);
        var taken = own.Select(o => o.Annotation.NativeId!).ToHashSet(StringComparer.Ordinal);
        var returned = document.Pdf.Deleted.Where(taken.Contains).ToList();
        var marks = document.Pdf.Marks.ToDictionary(StringComparer.Ordinal);
        foreach (string id in gone) marks[id] = new PdfMark(marks[id].First, 0, null);
        foreach (var note in newer)
            if (marks.TryGetValue(note.NativeId!, out var mark)) marks[note.NativeId!] = mark with { Digest = NotesElsewhere.Digest(note) };
        document.Pdf = document.Pdf with
        {
            Written = [.. document.Pdf.Written.Where(id => !gone.Contains(id)), .. taken],
            Deleted = [.. document.Pdf.Deleted.Where(id => !taken.Contains(id)), .. gone],
            Marks = marks,
            // What was taken is in the PDF already, and what is to go is not: neither is a reason to write it.
            NotesHash = upToDate ? NotesHash(Without(document.File, gone)) : document.Pdf.NotesHash,
        };
        return new PdfNews(true, deleted, missing, returned);
    }

    private static AnnotationFile Without(AnnotationFile file, HashSet<string> ids)
        => new() { Pages = file.Pages.ToDictionary(p => p.Key, p => p.Value.Where(a => a.NativeId is not { } id || !ids.Contains(id)).ToList()) };

    private static Dictionary<string, string> GroupsOf(ReviewDocument document)
        => document.Links.Values.Where(l => l.GroupId is not null).ToDictionary(l => l.NativeId, l => l.GroupId!, StringComparer.Ordinal);

    /// <summary>A PDF's dates are in whole seconds.</summary>
    private static readonly TimeSpan DateSlack = TimeSpan.FromSeconds(2);

    /// <returns>The notes taken, as they now are.</returns>
    private static List<Annotation> TakeNewer(AnnotationFile notes, AnnotationFile inPdf)
    {
        var taken = new List<Annotation>();
        var there = new Dictionary<string, Annotation>(StringComparer.Ordinal);
        foreach (var a in inPdf.Pages.Values.SelectMany(p => p))
            if (a.NativeId is { Length: > 0 } id) there.TryAdd(id, a);
        foreach (var list in notes.Pages.Values)
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].NativeId is not { } id || !there.TryGetValue(id, out var other) || other.GetType() != list[i].GetType()) continue;
                if (other.ModifiedUtc is not { } theirs || theirs <= (list[i].ModifiedUtc ?? list[i].CreatedUtc ?? default) + DateSlack) continue;
                var copy = ReviewAnnotationJson.Clone(other);
                copy.Source = AnnotationSource.RailReader;
                list[i] = copy;
                taken.Add(copy);
            }
        return taken;
    }

    // ---- into the PDF ---------------------------------------------------------------------------

    /// <summary>The notes as they are now, copied for <see cref="Write"/>. On the thread that owns the document.</summary>
    public static PdfWriteJob Prepare(ReviewDocument document, string pdfPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        // Imported from a file that had none: an annotation without an id cannot be found again.
        foreach (var annotation in document.File.Pages.Values.SelectMany(p => p))
            if (string.IsNullOrEmpty(annotation.NativeId)) annotation.NativeId = Guid.NewGuid().ToString();
        return new PdfWriteJob(pdfPath, document.DocumentContentHash, Copy(document.File), NotesHash(document.File), document.Pdf) { Groups = GroupsOf(document) };
    }

    /// <summary>
    /// Makes the PDF hold the job's notes, in place of what was written before. Blocking; off the UI
    /// thread. Throws, with the PDF as it was, when that is not possible or not safe.
    /// </summary>
    public static PdfWriteResult Write(PdfWriteJob job, ReviewAnnotationStore store, DocumentIdentities identities)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(identities);
        string path = RealPath(job.PdfPath);
        if (WhyNot(path) is { } why) throw new PdfNotWrittenException(why.Reason);

        byte[] original = File.ReadAllBytes(path);
        string originalHash = CacheKey.Sha256Hex(original);
        if (originalHash == job.State.FileHash && job.NotesHash == job.State.NotesHash)
            return new PdfWriteResult(job.State, false, job.State.Written.Count, 0);
        if (identities.Resolve(job.PdfPath, originalHash, original) != job.DocumentId)
            throw new PdfNotWrittenException("another version of the document is there now. Open it again to go on");

        var reader = new PdfAnnotationReader();
        var before = reader.Read(original);
        var notes = job.Notes;
        string notesHash = job.NotesHash;
        // Saved by another program since: what was deleted or changed there is not undone. The caller
        // is told of the deletions; the notes kept here learn of the changes when the document is next opened.
        bool elsewhere = originalHash != job.State.FileHash;
        var (deleted, missing) = elsewhere
            ? NotesElsewhere.Classify(notes, job.Groups, job.State, before, IsAddedToLast(original, job.State)) : ([], []);
        if (deleted.Count > 0)
        {
            notes = Without(notes, deleted.Select(a => a.NativeId!).ToHashSet(StringComparer.Ordinal));
            notesHash = NotesHash(notes);
        }
        bool newerThere = elsewhere && TakeNewer(notes, before).Count > 0;
        var digests = notes.Pages.Values.SelectMany(p => p).DistinctBy(a => a.NativeId)
            .ToDictionary(a => a.NativeId!, NotesElsewhere.Digest, StringComparer.Ordinal);

        byte[] annotated = DocumentIdentities.Stamp(Compose(original, before, notes, job.State.Written), job.DocumentId);

        var ids = Ids(notes);
        var after = reader.Read(annotated);
        var mine = ids.ToHashSet(StringComparer.Ordinal);
        mine.UnionWith(job.State.Written);
        if (!Others(before, mine).SequenceEqual(Others(after, mine)))
            throw new PdfNotWrittenException("the annotations other people made in it would not have stayed as they are");
        string pages = DocumentIdentities.Fingerprint(original);
        if (DocumentIdentities.Fingerprint(annotated) != pages)
            throw new PdfNotWrittenException("its pages would not have stayed as they are");

        var inside = Ids(after);
        inside.IntersectWith(ids);
        string hash = CacheKey.Sha256Hex(annotated);
        var written = job.State with
        {
            Written = [.. inside.Order(StringComparer.Ordinal)],
            // Not recorded as this file when it holds something the notes kept here do not know yet.
            FileHash = newerThere ? null : hash, NotesHash = notesHash, Path = Path.GetFullPath(job.PdfPath), Fingerprint = pages,
            FileLength = annotated.Length,
            Writes = job.State.Writes + 1,
            Marks = MarksAfter(job.State, Ids(before), inside, digests),
            Deleted = [.. job.State.Deleted.Union(job.State.Written.Where(id => !ids.Contains(id)), StringComparer.Ordinal).Where(id => !inside.Contains(id))],
        };
        // Known before it exists: stopped between here and the end, the new file is still this
        // document, and whatever of ours it holds is still known to be ours.
        identities.Remember(hash, job.DocumentId);
        store.SavePdfState(job.DocumentId, job.State with
        {
            Written = [.. job.State.Written.Union(inside, StringComparer.Ordinal)], Fingerprint = pages,
        });
        Replace(path, annotated, originalHash);
        store.SavePdfState(job.DocumentId, written);
        return new PdfWriteResult(written, true, inside.Count, ids.Count - inside.Count)
        {
            DeletedThere = deleted, PutBack = [.. missing.Where(inside.Contains)],
        };
    }

    private static Dictionary<string, PdfMark> MarksAfter(PdfState state, HashSet<string> before, HashSet<string> inside, Dictionary<string, string> digests)
    {
        int now = state.Writes + 1;
        var known = state.Written.Concat(state.Deleted).Concat(before).ToHashSet(StringComparer.Ordinal);
        // One that left the PDF keeps the write that first put it there: a program may still hold it from then.
        var marks = state.Marks.Where(m => m.Value.First > 0 && !inside.Contains(m.Key))
            .ToDictionary(m => m.Key, m => new PdfMark(m.Value.First, 0, null), StringComparer.Ordinal);
        foreach (string id in inside)
        {
            var mark = state.Marks.GetValueOrDefault(id);
            int first = mark?.First ?? (known.Contains(id) ? 0 : now);
            marks[id] = new PdfMark(first, before.Contains(id) ? mark?.Since ?? 0 : now, digests[id]);
        }
        return marks;
    }

    /// <summary>
    /// The PDF's bytes with <paramref name="notes"/> in place of those of <paramref name="written"/>.
    /// Core's reconciling save makes a page's named annotations those it is given and deletes the
    /// others, so each page touched is given everyone else's too, as Core reads them; it finds them
    /// unchanged and leaves them alone, and one with no name it never touches. Other pages are not visited.
    /// </summary>
    internal static byte[] Compose(byte[] original, AnnotationFile existing, AnnotationFile notes, IEnumerable<string> written)
    {
        var mine = Ids(notes);
        mine.UnionWith(written);
        var file = new AnnotationFile();
        foreach (var (page, list) in notes.Pages)
            if (list.Count > 0) file.Pages[page] = [.. list];
        foreach (var (page, list) in existing.Pages)
        {
            var others = list.Where(a => a.NativeId is { Length: > 0 } id && !mine.Contains(id)).ToList();
            if (file.Pages.TryGetValue(page, out var here)) here.InsertRange(0, others);
            else if (list.Any(a => a.NativeId is { } id && mine.Contains(id))) file.Pages[page] = others;
        }
        foreach (var annotation in notes.Pages.Values.SelectMany(p => p)) annotation.Source = AnnotationSource.RailReader;
        return new PdfAnnotationWriter().WriteReconciled(original, file);
    }

    /// <summary>Everyone else's annotations, as text to compare; without the note a reply answers, which may have been the reader's to delete.</summary>
    private static IEnumerable<string> Others(AnnotationFile file, HashSet<string> mine)
        => file.Pages.OrderBy(p => p.Key).SelectMany(p => p.Value
            .Where(a => a.NativeId is not { Length: > 0 } id || !mine.Contains(id))
            .Select(a =>
            {
                var copy = ReviewAnnotationJson.Clone(a);
                copy.InReplyTo = null;
                copy.ReplyType = default;
                return $"{p.Key} {ReviewAnnotationJson.Serialize(new AnnotationFile { Pages = { [0] = [copy] } })}";
            }).Order(StringComparer.Ordinal));

    private static void Replace(string path, byte[] contents, string expectedHash)
    {
        // Beside it, so the last step is a rename on one disk.
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
                file.Write(contents);
                file.Flush(flushToDisk: true);
            }
            if (CacheKey.Sha256HexOfFile(path) != expectedHash)
                throw new PdfNotWrittenException("another program changed it at the same moment");
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The file itself, so that a link to it is not replaced by a file.</summary>
    private static string RealPath(string path) => File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;

    internal static HashSet<string> Ids(AnnotationFile file)
        => file.Pages.Values.SelectMany(p => p).Select(a => a.NativeId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal)!;

    private static AnnotationFile Copy(AnnotationFile file)
        => new() { Pages = file.Pages.ToDictionary(p => p.Key, p => p.Value.Select(ReviewAnnotationJson.Clone).ToList()) };
}
