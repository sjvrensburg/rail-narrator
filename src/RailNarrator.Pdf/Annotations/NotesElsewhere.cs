using RailNarrator.Domain;
using RailReader.Core.Models;

namespace RailNarrator.Pdf.Annotations;

/// <summary>What is known of one of the reader's notes in the PDF, to judge it by when it is missing (ADR-0024).</summary>
/// <param name="First">
/// The write that first put it into the PDF. A program that holds it read the file after that write.
/// 0 when that is not known: made or imported elsewhere, or written before this was recorded.
/// </param>
/// <param name="Since">The write since which it has been there without a break; 0 when not known, or when it is not there.</param>
/// <param name="Digest"><see cref="NotesElsewhere.Digest"/> of the note as last written; null when it was not in the last write.</param>
public sealed record PdfMark(int First, int Since, string? Digest);

/// <summary>Notes taken out here because they were deleted in another program, kept to bring back.</summary>
public sealed record DeletedElsewhere(DateTimeOffset RemovedUtc, AnnotationFile Notes, IReadOnlyList<ReviewLink> Links);

/// <summary>A PDF read once: its annotations, and the bytes they were read from.</summary>
/// <param name="Annotations">Every annotation in it.</param>
/// <param name="FileHash">SHA-256 of its bytes.</param>
/// <param name="Appended">Another program added to the end of the very file last written here, so it had read that file.</param>
public sealed record PdfAsRead(AnnotationFile Annotations, string FileHash, bool Appended);

/// <summary>What another program did to the reader's notes, learnt from the PDF.</summary>
/// <param name="Changed">The notes, or what is recorded of the PDF, changed: save both.</param>
/// <param name="DeletedThere">
/// Certainly deleted there. Still among the notes: <see cref="ReviewSession.TakeOutDeletedElsewhere"/>
/// takes them out. One left in is a new note to the next write, so nothing is lost if that never happens.
/// </param>
/// <param name="Missing">Ids of notes deleted there or lost by a save of an older copy: kept, for the reader to say.</param>
/// <param name="Returned">Ids of notes deleted here that the PDF has again: the reader's own again, for them to say.</param>
public sealed record PdfNews(bool Changed, IReadOnlyList<Annotation> DeletedThere, IReadOnlyList<string> Missing, IReadOnlyList<string> Returned)
{
    public static PdfNews None { get; } = new(false, [], [], []);
}

/// <summary>
/// Tells a note deleted in another program from one lost when that program saved a copy it had read
/// before the note was written (ADR-0024, <i>A note missing from the PDF</i>).
/// </summary>
/// <remarks>
/// RailReader2 reads the annotations once and saves from that copy, making each page it holds
/// annotations on what the copy says. So a note is certainly deleted only when the program must have
/// read it: another note of ours, first written with it or later, is still on its page (the program
/// had it, so it read the file after that write, and the missing note was there by then), or the
/// program only added to the end of the file last written here. A note on another page proves nothing,
/// because a page the program holds nothing on is not touched.
/// </remarks>
internal static class NotesElsewhere
{
    public static string Digest(Annotation annotation)
    {
        var copy = ReviewAnnotationJson.Clone(annotation);
        copy.Source = AnnotationSource.RailReader;   // the writer sets it
        return CacheKey.Sha256Hex(ReviewAnnotationJson.Serialize(new AnnotationFile { Pages = { [0] = [copy] } }))[..16];
    }

    /// <param name="notes">The reader's notes.</param>
    /// <param name="groups">The group of each note made with others (<see cref="ReviewLink.GroupId"/>), by id.</param>
    /// <param name="state">What was last written.</param>
    /// <param name="inPdf">What is there now.</param>
    /// <param name="appended"><see cref="PdfAsRead.Appended"/>.</param>
    public static (List<Annotation> Deleted, List<string> Unsure) Classify(AnnotationFile notes, IReadOnlyDictionary<string, string> groups,
        PdfState state, AnnotationFile inPdf, bool appended)
    {
        var written = state.Written.ToHashSet(StringComparer.Ordinal);
        var there = AnnotationsInPdf.Ids(inPdf);
        // A reply still standing: in the PDF, or here and not written yet.
        var answered = notes.Pages.Values.SelectMany(p => p).Where(a => a.NativeId is { } id && (there.Contains(id) || !written.Contains(id)))
            .Concat(inPdf.Pages.Values.SelectMany(p => p)).Select(a => a.InReplyTo).OfType<string>().ToHashSet(StringComparer.Ordinal);

        var missing = new List<(Annotation Note, bool Edited, bool Sure)>();
        var present = new HashSet<string>(StringComparer.Ordinal);   // groups with a note that is not missing
        foreach (var (page, list) in notes.Pages)
        {
            int newest = inPdf.Pages.TryGetValue(page, out var left)
                ? left.Max(a => a.NativeId is { } id && state.Marks.TryGetValue(id, out var m) ? m.First : 0, 0) : 0;
            foreach (var note in list)
            {
                if (note.NativeId is not { Length: > 0 } id) continue;
                if (!written.Contains(id) || there.Contains(id))
                {
                    if (groups.TryGetValue(id, out var group)) present.Add(group);
                    continue;
                }
                var mark = state.Marks.GetValueOrDefault(id);
                missing.Add((note, mark?.Digest is { } digest && digest != Digest(note),
                    mark?.Digest is not null && (appended || mark.Since > 0 && newest >= mark.Since) && !answered.Contains(id)));
            }
        }

        // Notes made together are kept and removed together.
        var deleted = new List<Annotation>();
        var unsure = new List<string>();
        foreach (var made in missing.GroupBy(m => groups.GetValueOrDefault(m.Note.NativeId!) ?? m.Note.NativeId!, StringComparer.Ordinal))
        {
            // Changed here since it was written: the reader wants it, and it goes back in.
            if (made.Any(m => m.Edited)) continue;
            if (made.All(m => m.Sure) && !present.Contains(made.Key)) deleted.AddRange(made.Select(m => m.Note));
            else unsure.AddRange(made.Select(m => m.Note.NativeId!));
        }
        return (deleted, unsure);
    }

    private static int Max(this IEnumerable<Annotation> annotations, Func<Annotation, int> of, int least)
        => annotations.Select(of).Append(least).Max();
}
