using RailReader.Core;
using RailReader.Core.Models;
using RailReader.Core.Services;

namespace RailNarrator.Pdf.Annotations;

/// <summary>
/// Editing one document's annotations: what is made, changed and removed, undone and redone.
/// Used on the UI thread; every change ends with <see cref="ReviewDocument.MarkChanged"/>, which
/// saves and repaints.
/// </summary>
/// <remarks>
/// Each change is one undoable step, built from Core's own undo actions
/// (<see cref="AddAnnotationAction"/>, <see cref="RemoveAnnotationAction"/>,
/// <see cref="EditContentsAction"/>) with the links to the narration kept in step beside them. A
/// sentence across a page break is one annotation per page made, changed and removed together:
/// its note is on the first.
/// </remarks>
public sealed class ReviewSession
{
    /// <summary>The colour of a highlight made while listening: Core's first, yellow.</summary>
    public const string DefaultColour = "#FFFF00";

    /// <summary>Core's default opacity for a highlight.</summary>
    public const float HighlightOpacity = 0.35f;

    private readonly Stack<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private readonly Func<DateTimeOffset> _now;
    private Annotation? _selected;

    public ReviewSession(ReviewDocument document, Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public ReviewDocument Document { get; }

    /// <summary>The name annotations are signed with (PDF /T); none by default.</summary>
    public string? Author { get; set; }

    /// <summary>The annotation picked on the page or in the list; drawn with its handles and note.</summary>
    public Annotation? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;
            _selected = value;
            SelectionChanged?.Invoke();
        }
    }

    public event Action? SelectionChanged;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>
    /// Highlights a target, with a note on it when <paramref name="note"/> has text. Returns the
    /// annotation that carries the note (the first page's).
    /// </summary>
    public HighlightAnnotation Highlight(ReviewTarget target, string? note = null,
        string colour = DefaultColour, float opacity = HighlightOpacity)
        => (HighlightAnnotation)Markup(target, AnnotationTool.Highlight, note, colour, opacity);

    /// <summary>
    /// Marks a target with a text markup (highlight, underline, strikeout or squiggly), with a note
    /// when <paramref name="note"/> has text. Returns the annotation that carries the note.
    /// </summary>
    /// <param name="merge">
    /// Join the marks of the same kind and colour that the new one overlaps (<see cref="MergeOverlapping"/>),
    /// as part of the same undoable step; the mark returned is then the joined one.
    /// </param>
    /// <param name="pageText">The text of the target's page, for the joined mark's boxes and quote.</param>
    public TextMarkupAnnotation Markup(ReviewTarget target, AnnotationTool tool, string? note, string colour, float opacity,
        bool merge = false, PageTextIndex? pageText = null, IReadOnlyDictionary<char, string>? ligatures = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!AnnotationInteractionHandler.IsTextMarkupTool(tool))
            throw new ArgumentException($"{tool} is not a text markup.", nameof(tool));
        var made = new List<(int Page, TextMarkupAnnotation Annotation)>();
        string? groupId = null;
        var time = _now();
        foreach (var page in target.Pages)
        {
            var annotation = AnnotationInteractionHandler.CreateTextMarkup(tool, [.. page.Rects], colour, opacity);
            annotation.NativeId = Guid.NewGuid().ToString();
            annotation.Source = AnnotationSource.RailReader;
            annotation.Author = Author;
            annotation.CreatedUtc = time;
            if (made.Count == 0 && !string.IsNullOrWhiteSpace(note)) annotation.Contents = note.Trim();
            groupId ??= target.Pages.Count > 1 ? annotation.NativeId : null;
            made.Add((page.PageIndex, annotation));
        }

        var links = made.Select(m => new ReviewLink(
            m.Annotation.NativeId!, target.SegmentId, target.UnitId, target.ExtractionRevision,
            target.Pages.Single(p => p.PageIndex == m.Page).Ranges, target.QuotedText, time)
            { GroupId = groupId, ByHand = target.ByHand }).ToList();

        var adding = made.Select(m => (IUndoAction)new AddAnnotationAction(m.Page, m.Annotation)).ToList();
        if (merge && made.Count == 1
            && BuildMerge(made[0].Page, made[0].Annotation, links[0], pageText, ligatures, out _) is { } joined)
        {
            // The new mark is added and joined in one step: undone, the marks it joined are as they were.
            Apply(new Step([.. adding, new MergeAnnotationsAction(made[0].Page, joined.Cluster, joined.Merged)],
                Added: [joined.Link], Removed: joined.Removed));
            Selected = joined.Merged;
            return joined.Merged;
        }
        Apply(new Step(adding, Added: links, Removed: []));
        Selected = made[0].Annotation;
        return made[0].Annotation;
    }

    /// <summary>Why marks were not joined.</summary>
    public enum MergeRefusal
    {
        None,
        /// <summary>No other mark of the same kind and colour overlaps it.</summary>
        NothingToMerge,
        /// <summary>Two of them carry notes that differ: neither is dropped.</summary>
        DifferentNotes,
        /// <summary>One of them is a reply to another annotation.</summary>
        Reply,
    }

    /// <summary>
    /// Joins a text markup with the marks of the same kind, colour and opacity that it overlaps
    /// (and those they overlap in turn), as RailReader2 does: one mark over all their text, with
    /// the one note they carry. One undoable step. Marks made here are compared by the text they
    /// are on, so two that only touch at a line's edge are not joined; a mark with no link (one
    /// imported) by its boxes, as Core does. A mark that runs over a page break is left out.
    /// </summary>
    /// <param name="page">The page's text, for the joined mark's boxes and quote; without it the boxes are united as Core unites them.</param>
    /// <returns>The joined mark; null, with the reason, when nothing was joined.</returns>
    public TextMarkupAnnotation? MergeOverlapping(Annotation seed, out MergeRefusal refusal, PageTextIndex? page = null,
        IReadOnlyDictionary<char, string>? ligatures = null)
    {
        ArgumentNullException.ThrowIfNull(seed);
        refusal = MergeRefusal.NothingToMerge;
        if (seed is not TextMarkupAnnotation markup || PageOf(seed) is not { } pageIndex) return null;
        if (BuildMerge(pageIndex, markup, LinkOf(markup), page, ligatures, out refusal) is not { } joined) return null;
        Apply(new Step([new MergeAnnotationsAction(pageIndex, joined.Cluster, joined.Merged)], [joined.Link], joined.Removed));
        Selected = joined.Merged;
        return joined.Merged;
    }

    /// <summary>Joins every set of overlapping marks on a page, a step each. Returns how many marks were joined into others.</summary>
    public int MergeOverlappingOnPage(int pageIndex, PageTextIndex? page = null, IReadOnlyDictionary<char, string>? ligatures = null)
    {
        int joinedAway = 0;
        var refused = new HashSet<Annotation>(ReferenceEqualityComparer.Instance);
        while (Document.File.Pages.TryGetValue(pageIndex, out var list))
        {
            var selected = Selected;
            TextMarkupAnnotation? done = null;
            foreach (var markup in list.OfType<TextMarkupAnnotation>().Where(m => !refused.Contains(m)).ToList())
            {
                int before = list.Count;
                done = MergeOverlapping(markup, out _, page, ligatures);
                if (done is null) { refused.Add(markup); continue; }
                joinedAway += before - list.Count;
                break;
            }
            if (done is null)
            {
                Selected = selected is not null && Contains(selected) ? selected : Selected;
                break;
            }
        }
        return joinedAway;
    }

    private sealed record Joined(List<Annotation> Cluster, TextMarkupAnnotation Merged, ReviewLink Link, List<ReviewLink> Removed);

    private Joined? BuildMerge(int pageIndex, TextMarkupAnnotation seed, ReviewLink? seedLink, PageTextIndex? page,
        IReadOnlyDictionary<char, string>? ligatures, out MergeRefusal refusal)
    {
        refusal = MergeRefusal.NothingToMerge;
        if (seedLink?.GroupId is not null) return null;
        var onPage = Document.File.Pages.TryGetValue(pageIndex, out var list) ? list : [];
        ReviewLink? Link(TextMarkupAnnotation a) => ReferenceEquals(a, seed) ? seedLink : LinkOf(a);
        bool Overlap(TextMarkupAnnotation a, TextMarkupAnnotation b)
        {
            if (Link(a) is { Ranges.Count: > 0 } la && Link(b) is { Ranges.Count: > 0 } lb)
                return la.Ranges.Any(x => lb.Ranges.Any(y => x.PageIndex == y.PageIndex && x.Start < y.Start + y.Length && y.Start < x.Start + x.Length));
            return TextMarkupMerge.Overlaps(a, b);
        }

        // The marks the seed overlaps, and those they overlap in turn.
        var candidates = onPage.OfType<TextMarkupAnnotation>()
            .Where(a => !ReferenceEquals(a, seed) && TextMarkupMerge.SameStyle(a, seed) && LinkOf(a)?.GroupId is null).ToList();
        var cluster = new List<TextMarkupAnnotation> { seed };
        for (int i = 0; i < cluster.Count; i++)
            foreach (var other in candidates.Where(c => !cluster.Contains(c) && Overlap(cluster[i], c)).ToList())
                cluster.Add(other);
        if (cluster.Count < 2) return null;
        if (cluster.Any(a => a.InReplyTo is not null)) { refusal = MergeRefusal.Reply; return null; }
        // In the page's order (the seed last when it is not on the page yet), as Core's action expects.
        cluster = cluster.OrderBy(a => onPage.IndexOf(a) is var at && at >= 0 ? at : int.MaxValue).ToList();
        var built = TextMarkupMerge.TryBuildMerged(cluster, out var merged);
        if (built != TextMarkupMerge.Refusal.None || merged is null)
        {
            refusal = built == TextMarkupMerge.Refusal.ConflictingComments ? MergeRefusal.DifferentNotes : MergeRefusal.NothingToMerge;
            return null;
        }
        merged.NativeId = Guid.NewGuid().ToString();
        merged.ModifiedUtc = _now();

        var links = cluster.Select(Link).ToList();
        var known = links.OfType<ReviewLink>().ToList();
        var ranges = Coalesce(known.SelectMany(l => l.Ranges).Where(r => r.PageIndex == pageIndex));
        bool allLinked = known.Count == cluster.Count && ranges.Count > 0;
        string quote;
        if (allLinked && page is not null && page.PageIndex == pageIndex)
        {
            var rects = ranges.SelectMany(r => page.Rects(new RailNarrator.Domain.TextRange(r.Start, r.Length))).ToList();
            if (rects.Count > 0) merged.Rects = rects;
            quote = string.Join(" ", ranges.Select(r => PageQuote.Of(page.Text.Text, Math.Clamp(r.Start, 0, page.Text.Text.Length),
                Math.Clamp(r.Start + r.Length, 0, page.Text.Text.Length), ligatures ?? new Dictionary<char, string>())));
        }
        else quote = string.Join(" … ", known.OrderBy(l => l.Ranges.Count > 0 ? l.Ranges.Min(r => r.Start) : int.MaxValue)
            .Select(l => l.QuotedText).Where(q => q.Length > 0).Distinct());
        var first = known.OrderBy(l => l.Ranges.Count > 0 ? l.Ranges.Min(r => r.Start) : int.MaxValue).FirstOrDefault();
        var link = new ReviewLink(merged.NativeId, first?.SegmentId,
            known.Count > 0 && known.All(l => l.UnitId == first!.UnitId) ? first!.UnitId : null,
            first?.ExtractionRevision ?? 0, allLinked ? ranges : [], quote,
            known.Count > 0 ? known.Min(l => l.CreatedUtc) : _now()) { ByHand = true };
        var removed = cluster.Where(a => !ReferenceEquals(a, seed) || PageOf(seed) is not null)
            .Select(a => a.NativeId is { } id && Document.Links.TryGetValue(id, out var l) ? l : null).OfType<ReviewLink>().ToList();
        refusal = MergeRefusal.None;
        return new Joined([.. cluster], merged, link, removed);
    }

    /// <summary>Ranges of one page in order, those that overlap or meet made one.</summary>
    private static List<LinkedRange> Coalesce(IEnumerable<LinkedRange> ranges)
    {
        var result = new List<LinkedRange>();
        foreach (var r in ranges.OrderBy(r => r.Start))
        {
            if (result.Count > 0 && result[^1] is var last && r.Start <= last.Start + last.Length)
                result[^1] = last with { Length = Math.Max(last.Start + last.Length, r.Start + r.Length) - last.Start };
            else result.Add(r);
        }
        return result;
    }

    /// <summary>
    /// Moves a text markup (and the others made with it) onto another target, as one undoable step:
    /// the reader marked the sentence after the one they meant, or wants the next one too. The mark
    /// keeps its kind, colour, note, author and id (so replies stay with it), and takes the target's
    /// boxes, pages, quote and link.
    /// </summary>
    /// <returns>The mark now carrying the note (the first page's).</returns>
    public TextMarkupAnnotation Retarget(Annotation annotation, ReviewTarget target)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ArgumentNullException.ThrowIfNull(target);
        var group = GroupOf(annotation);
        if (group[0].Annotation is not TextMarkupAnnotation head || head.NativeId is null)
            throw new ArgumentException("Only a text markup made here can be moved onto other text.", nameof(annotation));
        var removed = group.Select(g => g.Annotation.NativeId is { } id && Document.Links.TryGetValue(id, out var l) ? l : null)
            .OfType<ReviewLink>().ToList();
        var created = removed.FirstOrDefault(l => l.NativeId == head.NativeId)?.CreatedUtc ?? head.CreatedUtc ?? _now();
        var time = _now();

        var made = new List<(int Page, TextMarkupAnnotation Annotation)>();
        foreach (var page in target.Pages)
        {
            var copy = (TextMarkupAnnotation)ReviewAnnotationJson.Clone(head);
            copy.NativeId = made.Count == 0 ? head.NativeId : Guid.NewGuid().ToString();
            if (made.Count > 0) copy.Contents = null;   // the note is on the first
            copy.Rects = [.. page.Rects];
            copy.ModifiedUtc = time;
            made.Add((page.PageIndex, copy));
        }
        string? groupId = made.Count > 1 ? head.NativeId : null;
        var added = made.Select(m => new ReviewLink(
            m.Annotation.NativeId!, target.SegmentId, target.UnitId, target.ExtractionRevision,
            target.Pages.Single(p => p.PageIndex == m.Page).Ranges, target.QuotedText, created)
            { GroupId = groupId, ByHand = target.ByHand }).ToList();

        var actions = group.Select(g => (IUndoAction)new RemoveAnnotationAction(g.Page, g.Annotation))
            .Concat(made.Select(m => (IUndoAction)new AddAnnotationAction(m.Page, m.Annotation))).ToList();
        Apply(new Step(actions, added, removed));
        Selected = made[0].Annotation;
        return made[0].Annotation;
    }

    /// <summary>Core's opacity for a sticky note.</summary>
    public const float NoteOpacity = 0.9f;

    /// <summary>A text box's default size, in points, when it is placed with a click rather than dragged out.</summary>
    public const float DefaultTextWidth = 180, DefaultTextHeight = 48;

    /// <summary>A sticky note at a point of a page, not tied to any text (the icon's centre).</summary>
    public TextNoteAnnotation AddNote(int pageIndex, float x, float y, string text, string colour = DefaultColour)
    {
        var note = Stamp(new TextNoteAnnotation { X = x, Y = y, Text = text.Trim(), Color = colour, Opacity = NoteOpacity });
        Apply(new Step([new AddAnnotationAction(pageIndex, note)], [], []));
        Selected = note;
        return note;
    }

    /// <summary>Text written on the page in a box (a PDF FreeText annotation).</summary>
    public FreeTextAnnotation AddText(int pageIndex, float x, float y, float width, float height, string text, string colour)
    {
        var box = Stamp(new FreeTextAnnotation { X = x, Y = y, W = width, H = height, Contents = text.Trim(), Color = colour, Opacity = 1f });
        Apply(new Step([new AddAnnotationAction(pageIndex, box)], [], []));
        Selected = box;
        return box;
    }

    /// <summary>
    /// Records a move already made on the page (<see cref="AnnotationMove"/>) as one undoable step.
    /// Nothing is recorded when it did not move.
    /// </summary>
    public void Moved(AnnotationMove move)
    {
        ArgumentNullException.ThrowIfNull(move);
        if (!move.Moved) return;
        var after = PositionSnapshot.Capture(move.Annotation);
        Apply(new Step([new MoveAnnotationAction(move.Annotation, move.Before, after), new TouchAction(move.Annotation, _now())], [], []));
    }

    /// <summary>Core's opacities for a pen stroke and a rectangle.</summary>
    public const float PenOpacity = 0.8f, RectangleOpacity = 0.5f;

    /// <summary>A pen stroke through the given points.</summary>
    public FreehandAnnotation AddStroke(int pageIndex, IEnumerable<PointF> points, string colour, float width, float opacity = PenOpacity)
    {
        var stroke = Stamp(new FreehandAnnotation { Points = [.. points], Color = colour, StrokeWidth = width, Opacity = opacity });
        if (stroke.Points.Count < 2) throw new ArgumentException("A stroke needs two points or more.", nameof(points));
        Apply(new Step([new AddAnnotationAction(pageIndex, stroke)], [], []));
        Selected = stroke;
        return stroke;
    }

    /// <summary>A rectangle drawn round something (unfilled).</summary>
    public RectAnnotation AddRectangle(int pageIndex, float x, float y, float width, float height, string colour, float strokeWidth,
        float opacity = RectangleOpacity)
    {
        var box = Stamp(new RectAnnotation { X = x, Y = y, W = width, H = height, Color = colour, StrokeWidth = strokeWidth, Opacity = opacity });
        Apply(new Step([new AddAnnotationAction(pageIndex, box)], [], []));
        Selected = box;
        return box;
    }

    /// <summary>Records a resize already made on the page (<see cref="AnnotationResize"/>) as one undoable step.</summary>
    public void Resized(AnnotationResize resize)
    {
        ArgumentNullException.ThrowIfNull(resize);
        if (!resize.Resized) return;
        Apply(new Step([resize.Action(), new TouchAction(resize.Annotation, _now())], [], []));
    }

    /// <summary>
    /// Adds annotations exported from RailReader2 (or from here), skipping any this document
    /// already has (Core's <c>MergeInto</c> with <c>skipEquivalent</c>: the same /NM on the same page,
    /// or the same annotation by content), as one undoable step.
    /// </summary>
    /// <returns>How many were added and how many were already here.</returns>
    public (int Added, int Skipped) Import(AnnotationFile imported)
    {
        ArgumentNullException.ThrowIfNull(imported);
        int offered = imported.Pages.Values.Sum(p => p.Count);
        // Merged into copies of what is here, so the ones that are new can be told apart and added
        // with Core's undo actions rather than by the merge itself.
        var scratch = new AnnotationFile();
        var copies = new HashSet<Annotation>(ReferenceEqualityComparer.Instance);
        foreach (var (page, list) in Document.File.Pages)
        {
            var copy = list.Select(ReviewAnnotationJson.Clone).ToList();
            foreach (var c in copy) copies.Add(c);
            scratch.Pages[page] = copy;
        }
        AnnotationService.MergeInto(scratch, imported, skipEquivalent: true);

        var added = new List<IUndoAction>();
        var known = Document.Pdf.Marks.ToDictionary(StringComparer.Ordinal);
        foreach (var (page, list) in scratch.Pages.OrderBy(p => p.Key))
            foreach (var annotation in list.Where(a => !copies.Contains(a)))
            {
                // An id it came with may be known to the program it came from, which then need not have
                // read it in the PDF: it is no evidence there (PdfMark.First).
                if (annotation.NativeId is { } id) known.TryAdd(id, new PdfMark(0, 0, null));
                annotation.NativeId ??= Guid.NewGuid().ToString();
                // Ours now: written into an exported copy like any annotation made here.
                annotation.Source = AnnotationSource.RailReader;
                added.Add(new AddAnnotationAction(page, annotation));
            }
        if (added.Count > 0)
        {
            Document.Pdf = Document.Pdf with { Marks = known };
            Apply(new Step(added, [], []));
        }
        return (added.Count, offered - added.Count);
    }

    /// <summary>
    /// Brings an earlier version's notes over (<see cref="ReviewCarryOver.Match"/>) as one undoable
    /// step: the placed ones onto this document, the rest into <see cref="ReviewDocument.Unplaced"/>,
    /// and the earlier version recorded as brought over. Undone, the offer stands again.
    /// </summary>
    public void CarryOver(CarriedNotes carried, string earlierHash)
    {
        ArgumentNullException.ThrowIfNull(carried);
        ArgumentException.ThrowIfNullOrEmpty(earlierHash);
        var actions = carried.Placed.Select(p => (IUndoAction)new AddAnnotationAction(p.Page, p.Annotation)).ToList();
        foreach (var (page, list) in carried.Unplaced.Pages.OrderBy(p => p.Key))
            foreach (var annotation in list)
                actions.Add(new OnFile(Document.Unplaced, new AddAnnotationAction(page, annotation)));
        // Only the earlier version at this path is recorded as brought over: notes from a PDF the
        // reader chose leave that offer standing.
        var before = Document.Earlier;
        var after = before?.DocumentContentHash == earlierHash ? before with { CarriedUtc = _now() } : before;
        bool newSource = !Document.BroughtFrom.Contains(earlierHash);
        var links = carried.UnplacedLinks.ToList();
        var pages = carried.UnplacedEarlierPages.ToList();
        actions.Add(new HostAction(
            () =>
            {
                Document.Earlier = after;
                if (newSource) Document.BroughtFrom.Add(earlierHash);
                foreach (var l in links) Document.UnplacedLinks[l.NativeId] = l;
                foreach (var (id, page) in pages) Document.UnplacedEarlierPages[id] = page;
            },
            () =>
            {
                Document.Earlier = before;
                if (newSource) Document.BroughtFrom.Remove(earlierHash);
                foreach (var l in links) Document.UnplacedLinks.Remove(l.NativeId);
                foreach (var (id, _) in pages) Document.UnplacedEarlierPages.Remove(id);
            }));
        Apply(new Step(actions, carried.PlacedLinks, []));
    }

    /// <summary>
    /// The pages of this document a note not placed (with the others made with it, and its replies)
    /// would be put on by <see cref="PlaceAsBefore"/>.
    /// </summary>
    public IReadOnlyList<int> PlacesAsBefore(Annotation unplaced)
        => [.. UnplacedGroup(unplaced).Select(g => g.Page).Distinct().Order()];

    /// <summary>
    /// Puts a note brought from an earlier version, the others made with it, and its replies, on
    /// this document where it was there: the same place, on the page it is kept under (the page its
    /// page became when other notes on it were found by their text, else the same page number). The
    /// reader's choice, for a note whose words could not be found. It is no longer linked to a passage.
    /// </summary>
    /// <returns>False, with nothing done, when one of its pages is not in this document.</returns>
    public bool PlaceAsBefore(Annotation unplaced, int pageCount)
    {
        ArgumentNullException.ThrowIfNull(unplaced);
        var group = UnplacedGroup(unplaced);
        if (group.Count == 0 || group.Any(g => g.Page < 0 || g.Page >= pageCount)) return false;
        var oldLinks = LinksOf(group);
        // Kept as a mark on the words it quoted, but its ranges and passage belong to the other version.
        var newLinks = oldLinks.Select(l => l with { SegmentId = null, UnitId = null, Ranges = [], ByHand = true }).ToList();
        var actions = new List<IUndoAction>();
        foreach (var (page, annotation) in group)
        {
            // Not Core's RemoveAnnotationAction: it takes the replies too, which move here with it.
            actions.Add(new TakeOut(Document.Unplaced, page, annotation));
            actions.Add(new AddAnnotationAction(page, annotation));
        }
        actions.Add(UnplacedRemoved(group, oldLinks));
        Apply(new Step(actions, newLinks, []));
        Selected = group[0].Annotation;
        return true;
    }

    /// <summary>
    /// Discards a note brought from an earlier version that could not be placed, with the others
    /// made with it and its replies (undoable; the earlier version keeps it).
    /// </summary>
    public void Discard(Annotation unplaced)
    {
        ArgumentNullException.ThrowIfNull(unplaced);
        var group = UnplacedGroup(unplaced);
        if (group.Count == 0) return;
        var actions = group.Select(g => (IUndoAction)new TakeOut(Document.Unplaced, g.Page, g.Annotation)).ToList();
        actions.Add(UnplacedRemoved(group, LinksOf(group)));
        Apply(new Step(actions, [], []));
    }

    /// <summary>The page a note not placed was on in the version it came from.</summary>
    public int? EarlierPageOf(Annotation unplaced)
        => unplaced.NativeId is { } id && Document.UnplacedEarlierPages.TryGetValue(id, out int page) ? page : null;

    /// <summary>The link of a note not placed, as it was in the earlier version.</summary>
    public ReviewLink? UnplacedLinkOf(Annotation annotation)
        => annotation.NativeId is { } id && Document.UnplacedLinks.TryGetValue(id, out var link) ? link : null;

    private List<ReviewLink> LinksOf(List<(int Page, Annotation Annotation)> group)
        => group.Select(g => g.Annotation.NativeId is { } id && Document.UnplacedLinks.TryGetValue(id, out var l) ? l : null)
            .OfType<ReviewLink>().ToList();

    private IUndoAction UnplacedRemoved(List<(int Page, Annotation Annotation)> group, IReadOnlyList<ReviewLink> links)
    {
        var pages = group.Select(g => g.Annotation.NativeId).OfType<string>()
            .Where(Document.UnplacedEarlierPages.ContainsKey).Select(id => (Id: id, Page: Document.UnplacedEarlierPages[id])).ToList();
        return new HostAction(
            () =>
            {
                foreach (var l in links) Document.UnplacedLinks.Remove(l.NativeId);
                foreach (var p in pages) Document.UnplacedEarlierPages.Remove(p.Id);
            },
            () =>
            {
                foreach (var l in links) Document.UnplacedLinks[l.NativeId] = l;
                foreach (var p in pages) Document.UnplacedEarlierPages[p.Id] = p.Page;
            });
    }

    /// <summary>A note not placed, the others made with it, then the replies under any of them; the note itself first.</summary>
    private List<(int Page, Annotation Annotation)> UnplacedGroup(Annotation annotation)
    {
        var all = Document.Unplaced.Pages.OrderBy(p => p.Key).SelectMany(p => p.Value.Select(a => (Page: p.Key, Annotation: a))).ToList();
        var group = all.Where(x => ReferenceEquals(x.Annotation, annotation)).ToList();
        if (group.Count == 0) return group;
        if (UnplacedLinkOf(annotation)?.GroupId is { } groupId)
        {
            var members = Document.UnplacedLinks.Values.Where(l => l.GroupId == groupId).Select(l => l.NativeId).ToHashSet(StringComparer.Ordinal);
            group = all.Where(x => x.Annotation.NativeId is { } id && members.Contains(id))
                .OrderBy(x => ReferenceEquals(x.Annotation, annotation) ? 0 : 1).ToList();
        }
        var ids = group.Select(g => g.Annotation.NativeId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        for (bool more = true; more;)
        {
            more = false;
            foreach (var x in all)
                if (x.Annotation.InReplyTo is { } parent && ids.Contains(parent) && !group.Contains(x))
                {
                    group.Add(x);
                    if (x.Annotation.NativeId is { } id) ids.Add(id);
                    more = true;
                }
        }
        return group;
    }

    private T Stamp<T>(T annotation) where T : Annotation
    {
        annotation.NativeId = Guid.NewGuid().ToString();
        annotation.Source = AnnotationSource.RailReader;
        annotation.Author = Author;
        annotation.CreatedUtc = _now();
        return annotation;
    }

    /// <summary>
    /// The annotation a reply to <paramref name="annotation"/> answers: the note at the top of its
    /// thread (replies are kept flat under it, as Acrobat and RailReader2 keep them), the reader's
    /// own or one the PDF carries, with the page it is on. Null when it is in neither.
    /// </summary>
    public (Annotation Root, int Page)? ThreadRoot(Annotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var all = Document.File.Pages.SelectMany(p => p.Value.Select(a => (Annotation: a, Page: p.Key)))
            .Concat(Document.AllPdfAnnotations.SelectMany(p => p.Annotations.Select(a => (Annotation: a, Page: p.Page)))).ToList();
        var at = all.FirstOrDefault(x => ReferenceEquals(x.Annotation, annotation));
        if (at.Annotation is null) return null;
        if (!Document.IsFromPdf(annotation)) at = all.First(x => ReferenceEquals(x.Annotation, Head(annotation)));
        // Up the thread; a chain that loops or names a note that is gone stops where it is.
        for (int guard = 0; guard < 64 && at.Annotation.InReplyTo is { Length: > 0 } parent
             && at.Annotation.ReplyType == AnnotationReplyType.Reply; guard++)
        {
            var up = all.FirstOrDefault(x => x.Annotation.NativeId == parent);
            if (up.Annotation is null) break;
            at = up;
        }
        return (at.Annotation, at.Page);
    }

    /// <summary>
    /// A reply to another note. It is read in the notes list under the note it answers and is not
    /// drawn on the page, where it would sit on that note (a PDF viewer shows it in the thread too).
    /// </summary>
    public static bool IsReply(Annotation annotation)
        => annotation is { InReplyTo.Length: > 0, ReplyType: AnnotationReplyType.Reply };

    /// <summary>The replies under a note, oldest first: the reader's own and those the PDF carries.</summary>
    public IReadOnlyList<Annotation> RepliesTo(Annotation root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root.NativeId is not { Length: > 0 } id) return [];
        var all = Document.AllPdfAnnotations.SelectMany(p => p.Annotations).Concat(Document.File.Pages.OrderBy(p => p.Key).SelectMany(p => p.Value))
            .Where(a => a.InReplyTo is not null && a.ReplyType == AnnotationReplyType.Reply).ToList();
        var ids = new HashSet<string>(StringComparer.Ordinal) { id };
        var replies = new List<Annotation>();
        for (bool more = true; more;)
        {
            more = false;
            foreach (var a in all)
                if (ids.Contains(a.InReplyTo!) && !replies.Contains(a))
                {
                    replies.Add(a);
                    if (a.NativeId is { Length: > 0 } own) ids.Add(own);
                    more = true;
                }
        }
        return replies.OrderBy(a => a.CreatedUtc ?? DateTimeOffset.MaxValue).ToList();
    }

    /// <summary>
    /// Writes a reply under a note (the reader's own, or a reviewer's that the PDF carries), as
    /// RailReader2 does: a note of its own that names the thread's first note, kept with the
    /// reader's annotations and written into an annotated copy as a reply. One undoable step.
    /// </summary>
    /// <returns>Null when nothing was written: no words, or a note of the PDF's with no name to answer.</returns>
    public TextNoteAnnotation? Reply(Annotation to, string text)
    {
        ArgumentNullException.ThrowIfNull(to);
        if (string.IsNullOrWhiteSpace(text) || ThreadRoot(to) is not { } thread) return null;
        var root = thread.Root;
        bool fromPdf = Document.IsFromPdf(root);
        // A note in the PDF with no /NM cannot be named by a reply; nothing here may give it one.
        if (string.IsNullOrEmpty(root.NativeId) && fromPdf) return null;
        string? minted = string.IsNullOrEmpty(root.NativeId) ? Guid.NewGuid().ToString() : null;
        var bounds = AnnotationGeometry.GetAnnotationBounds(root);
        var reply = Stamp(new TextNoteAnnotation
        {
            X = bounds?.Left ?? 0, Y = bounds?.Top ?? 0, Color = DefaultColour, Opacity = NoteOpacity,
            Text = text.Trim(), Contents = text.Trim(), InReplyTo = minted ?? root.NativeId,
        });
        Apply(new Step([new AddReplyAction(thread.Page, root, reply, minted)], [], []));
        return reply;
    }

    /// <summary>Sets a note's review state (accepted, rejected, cancelled, completed, or none), as one undoable step.</summary>
    public void SetState(Annotation annotation, ReviewState state)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation.State == state) return;
        Apply(new Step([new StateAction(annotation, state), new TouchAction(annotation, _now())], [], []));
    }

    /// <summary>
    /// A copy of a sticky note, text box, rectangle, pen stroke or picture put on a page as a new annotation
    /// of the reader's (<see cref="AnnotationClipboard"/>): at a point when one is given (its
    /// top-left corner), otherwise where the original is, a step aside when that is this page.
    /// Kept inside the page. One undoable step.
    /// </summary>
    public Annotation? Paste(AnnotationClipboard clipboard, int pageIndex, float pageWidth, float pageHeight, float? x = null, float? y = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        if (clipboard.Take(Document, pageIndex, x is not null) is not { } taken) return null;
        var (clone, aside) = taken;
        if (AnnotationGeometry.GetAnnotationBounds(clone) is not { } b) return null;
        float dx = aside, dy = aside;
        if (x is { } px && y is { } py) { dx = px - b.Left; dy = py - b.Top; }
        if (pageWidth > 0 && pageHeight > 0)
        {
            // Right and bottom first, so one larger than the page is pinned to its top-left corner.
            if (b.Right + dx > pageWidth) dx = pageWidth - b.Right;
            if (b.Left + dx < 0) dx = -b.Left;
            if (b.Bottom + dy > pageHeight) dy = pageHeight - b.Bottom;
            if (b.Top + dy < 0) dy = -b.Top;
        }
        var from = PositionSnapshot.Capture(clone);
        new PositionSnapshot
        {
            X = from.X + dx, Y = from.Y + dy,
            Points = from.Points?.Select(q => new PointF(q.X + dx, q.Y + dy)).ToList(),
            Rects = from.Rects?.Select(r => r with { X = r.X + dx, Y = r.Y + dy }).ToList(),
        }.ApplyTo(clone);
        Stamp(clone);   // a paste is a new annotation, by the reader as they are named now
        Apply(new Step([new AddAnnotationAction(pageIndex, clone)], [], []));
        Selected = clone;
        return clone;
    }

    /// <summary>Sets an annotation's note; an empty text removes it.</summary>
    public void SetNote(Annotation annotation, string? text)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        string? old = annotation is TextNoteAnnotation n ? n.EffectiveContents : annotation.Contents;
        string? value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (old == value || (string.IsNullOrEmpty(old) && value is null)) return;
        Apply(new Step([new EditContentsAction(annotation, old, value), new TouchAction(annotation, _now())], [], []));
    }

    /// <summary>Gives an annotation (and the others made with it) another colour, as one undoable step. A picture has none.</summary>
    public void Recolour(Annotation annotation, string colour)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation is ImageAnnotation) return;
        var group = GroupOf(annotation).Select(g => g.Annotation).ToList();
        if (group.All(a => a.Color == colour && a.ColorComponents is null)) return;
        Apply(new Step([.. group.Select(a => (IUndoAction)new RecolourAction(a, colour)), new TouchAction(group[0], _now())], [], []));
    }

    /// <summary>Removes an annotation, and the others made with it.</summary>
    public void Delete(Annotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var group = GroupOf(annotation);
        var removed = group.Select(g => g.Annotation.NativeId is { } id && Document.Links.TryGetValue(id, out var l) ? l : null)
            .OfType<ReviewLink>().ToList();
        Apply(new Step(group.Select(g => (IUndoAction)new RemoveAnnotationAction(g.Page, g.Annotation)).ToList(), [], removed));
        if (group.Any(g => ReferenceEquals(g.Annotation, Selected))) Selected = null;
    }

    /// <summary>
    /// Takes out notes that another program deleted from the PDF (<see cref="PdfNews.DeletedThere"/>), as
    /// one undoable step, and keeps them in <see cref="ReviewDocument.DeletedElsewhere"/>. One changed
    /// here since it was judged, or that <paramref name="keep"/> holds, stays with those made with it.
    /// </summary>
    /// <returns>How many were taken out; those made together count as one.</returns>
    public int TakeOutDeletedElsewhere(IReadOnlyCollection<Annotation> deleted, Func<Annotation, bool>? keep = null)
    {
        ArgumentNullException.ThrowIfNull(deleted);
        var asJudged = deleted.ToDictionary(a => a.NativeId!, NotesElsewhere.Digest, StringComparer.Ordinal);
        bool Goes(Annotation a) => a.NativeId is { } id && asJudged.TryGetValue(id, out var digest)
            && digest == NotesElsewhere.Digest(a) && keep?.Invoke(a) != true;
        var going = Document.File.Pages.OrderBy(p => p.Key).SelectMany(p => p.Value.Select(a => (Page: p.Key, Annotation: a)))
            .Where(x => GroupOf(x.Annotation).All(g => Goes(g.Annotation))).ToList();
        if (going.Count == 0) return 0;

        var links = going.Select(g => LinkOf(g.Annotation)).OfType<ReviewLink>().ToList();
        var kept = new DeletedElsewhere(_now(), new AnnotationFile
        {
            Pages = going.GroupBy(g => g.Page).ToDictionary(g => g.Key, g => g.Select(x => ReviewAnnotationJson.Clone(x.Annotation)).ToList()),
        }, links);
        // Not Core's RemoveAnnotationAction: it takes replies too, and one standing was not deleted.
        var actions = going.Select(g => (IUndoAction)new TakeOut(Document.File, g.Page, g.Annotation)).ToList();
        actions.Add(new HostAction(() => Document.DeletedElsewhere.Add(kept), () => Document.DeletedElsewhere.Remove(kept)));
        Apply(new Step(actions, [], links));
        if (Selected is not null && !Contains(Selected)) Selected = null;
        return going.Select(g => links.Find(l => l.NativeId == g.Annotation.NativeId)?.GroupId ?? g.Annotation.NativeId).Distinct().Count();
    }

    /// <summary>
    /// Puts back the notes last taken out by <see cref="TakeOutDeletedElsewhere"/>, as one undoable step;
    /// the next write puts them into the PDF again.
    /// </summary>
    /// <returns>False when none are kept.</returns>
    public bool BringBackDeletedElsewhere()
    {
        if (Document.DeletedElsewhere.LastOrDefault() is not { } kept) return false;
        var here = AnnotationsInPdf.Ids(Document.File);
        var actions = kept.Notes.Pages.OrderBy(p => p.Key)
            .SelectMany(p => p.Value.Where(a => a.NativeId is not { } id || !here.Contains(id))
                .Select(a => (IUndoAction)new AddAnnotationAction(p.Key, ReviewAnnotationJson.Clone(a)))).ToList();
        actions.Add(new HostAction(() => Document.DeletedElsewhere.Remove(kept), () => Document.DeletedElsewhere.Add(kept)));
        Apply(new Step(actions, [.. kept.Links.Where(l => !Document.Links.ContainsKey(l.NativeId))], []));
        return true;
    }

    public void Undo()
    {
        if (!_undo.TryPop(out var step)) return;
        foreach (var action in Enumerable.Reverse(step.Actions)) action.Undo(Document.File);
        foreach (var link in step.Added) Document.Links.Remove(link.NativeId);
        foreach (var link in step.Removed) Document.Links[link.NativeId] = link;
        _redo.Push(step);
        if (Selected is not null && !Contains(Selected)) Selected = null;
        Document.MarkChanged();
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var step)) return;
        Do(step);
        _undo.Push(step);
        if (Selected is not null && !Contains(Selected)) Selected = null;
        Document.MarkChanged();
    }

    /// <summary>
    /// The annotation already made on exactly this target (the same sentence, or the same whole
    /// passage), if any: its group's first. A second note or highlight on the same words is the
    /// first one again, not another layer of yellow.
    /// </summary>
    public Annotation? MadeOn(ReviewTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.ByHand || target.SegmentId is null) return null;
        var link = Document.Links.Values.FirstOrDefault(l => !l.ByHand &&
            l.SegmentId == target.SegmentId && l.UnitId == target.UnitId
            && (l.GroupId is null || l.GroupId == l.NativeId)
            && Document.File.Pages.Values.Any(p => p.Any(a => a.NativeId == l.NativeId)));
        if (link is null) return null;
        return Document.File.Pages.Values.SelectMany(p => p).First(a => a.NativeId == link.NativeId);
    }

    /// <summary>
    /// A mark already over these words, made while listening or by hand: every range of the target's
    /// text lies inside the text of one mark (on whichever of its pages). Its group's first; null when
    /// none, or when the target has no text behind it (an equation drawn as paths) to compare.
    /// </summary>
    public Annotation? CoveredBy(ReviewTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var wanted = target.Pages.SelectMany(p => p.Ranges).ToList();
        if (wanted.Count == 0) return null;
        foreach (var head in Document.Links.Values.Where(l => l.GroupId is null || l.GroupId == l.NativeId))
        {
            if (Document.File.Pages.Values.SelectMany(p => p).FirstOrDefault(a => a.NativeId == head.NativeId) is not { } annotation)
                continue;
            var held = GroupLinks(annotation).SelectMany(l => l.Ranges).ToList();
            if (wanted.All(r => held.Any(h => h.PageIndex == r.PageIndex && h.Start <= r.Start && r.Start + r.Length <= h.Start + h.Length)))
                return annotation;
        }
        return null;
    }

    /// <summary>The page an annotation is on; null when it is not in the document.</summary>
    public int? PageOf(Annotation annotation)
    {
        foreach (var (page, list) in Document.File.Pages)
            if (list.Any(a => ReferenceEquals(a, annotation))) return page;
        return null;
    }

    /// <summary>The annotation made with <paramref name="annotation"/> that carries the group's note: the first.</summary>
    public Annotation Head(Annotation annotation) => GroupOf(annotation)[0].Annotation;

    /// <summary>The links of an annotation and of the others made with it, in page order.</summary>
    public IReadOnlyList<ReviewLink> GroupLinks(Annotation annotation)
        => GroupOf(annotation).Select(g => LinkOf(g.Annotation)).OfType<ReviewLink>().ToList();

    /// <summary>The link of an annotation, or of its group's head.</summary>
    public ReviewLink? LinkOf(Annotation annotation)
        => annotation.NativeId is { } id && Document.Links.TryGetValue(id, out var link) ? link : null;

    private List<(int Page, Annotation Annotation)> GroupOf(Annotation annotation)
    {
        var self = (Page: PageOf(annotation) ?? -1, Annotation: annotation);
        if (LinkOf(annotation)?.GroupId is not { } group) return [self];
        var members = Document.Links.Values.Where(l => l.GroupId == group).Select(l => l.NativeId).ToHashSet(StringComparer.Ordinal);
        var found = Document.File.Pages.OrderBy(p => p.Key)
            .SelectMany(p => p.Value.Where(a => a.NativeId is { } id && members.Contains(id)).Select(a => (Page: p.Key, Annotation: a)))
            .ToList();
        return found.Count > 0 ? found : [self];
    }

    private bool Contains(Annotation annotation) => PageOf(annotation) is not null;

    private void Apply(Step step)
    {
        Do(step);
        _undo.Push(step);
        _redo.Clear();
        Document.MarkChanged();
    }

    private void Do(Step step)
    {
        foreach (var action in step.Actions) action.Redo(Document.File);
        foreach (var link in step.Removed) Document.Links.Remove(link.NativeId);
        foreach (var link in step.Added) Document.Links[link.NativeId] = link;
    }

    /// <param name="Actions">Core's actions, done in order and undone in reverse.</param>
    /// <param name="Added">Links the step makes.</param>
    /// <param name="Removed">Links the step takes away.</param>
    private sealed record Step(IReadOnlyList<IUndoAction> Actions, IReadOnlyList<ReviewLink> Added, IReadOnlyList<ReviewLink> Removed);

    /// <summary>
    /// A new colour. The faithful components read from a PDF are dropped with it, or they would
    /// win over the new colour when written (Core: "authoritative over Color for round-trip").
    /// </summary>
    private sealed class RecolourAction(Annotation annotation, string colour) : IUndoAction
    {
        private readonly string _before = annotation.Color;
        private readonly float[]? _componentsBefore = annotation.ColorComponents;

        public void Undo(AnnotationFile file)
        {
            annotation.Color = _before;
            annotation.ColorComponents = _componentsBefore;
        }

        public void Redo(AnnotationFile file)
        {
            annotation.Color = colour;
            annotation.ColorComponents = null;
        }
    }

    private sealed class StateAction(Annotation annotation, ReviewState state) : IUndoAction
    {
        private readonly ReviewState _before = annotation.State;

        public void Undo(AnnotationFile file) => annotation.State = _before;

        public void Redo(AnnotationFile file) => annotation.State = state;
    }

    /// <summary>One of Core's actions done on another file than the document's (the notes not placed).</summary>
    private sealed class OnFile(AnnotationFile target, IUndoAction inner) : IUndoAction
    {
        public void Undo(AnnotationFile file) => inner.Undo(target);

        public void Redo(AnnotationFile file) => inner.Redo(target);
    }

    /// <summary>Takes one annotation out of a page's list, and puts it back where it was on undo (its replies stay).</summary>
    private sealed class TakeOut(AnnotationFile target, int page, Annotation annotation) : IUndoAction
    {
        private int _index = -1;

        public void Redo(AnnotationFile file)
        {
            _index = target.Pages.TryGetValue(page, out var list) ? list.IndexOf(annotation) : -1;
            if (_index >= 0) list!.RemoveAt(_index);
        }

        public void Undo(AnnotationFile file)
        {
            if (_index < 0) return;
            if (!target.Pages.TryGetValue(page, out var list)) target.Pages[page] = list = [];
            list.Insert(Math.Min(_index, list.Count), annotation);
        }
    }

    /// <summary>A change to what the document keeps beside its annotations.</summary>
    private sealed class HostAction(Action redo, Action undo) : IUndoAction
    {
        public void Undo(AnnotationFile file) => undo();

        public void Redo(AnnotationFile file) => redo();
    }

    /// <summary>Stamps the modification time, and puts the old one back on undo.</summary>
    private sealed class TouchAction(Annotation annotation, DateTimeOffset time) : IUndoAction
    {
        private readonly DateTimeOffset? _before = annotation.ModifiedUtc;

        public void Undo(AnnotationFile file) => annotation.ModifiedUtc = _before;

        public void Redo(AnnotationFile file) => annotation.ModifiedUtc = time;
    }
}

/// <summary>
/// An annotation copied, to paste: a sticky note, a text box, a rectangle, a pen stroke or a picture (Core's
/// <see cref="Annotation.IsCopyable"/>; a text markup belongs to the text it is on, and Ctrl+C on
/// one copies its words). Held by the application, not the document, so a copy can be pasted into
/// another document opened after.
/// </summary>
public sealed class AnnotationClipboard
{
    /// <summary>How far a paste onto the page it was copied from is put aside, in points, for each paste (Core's).</summary>
    public const float Offset = 10f;

    private Annotation? _copy;
    private string? _documentHash;
    private int _page;
    private int _pastes;

    public bool HasAnnotation => _copy is not null;

    /// <summary>Copies an annotation as it is now. False, and the clipboard as it was, for one that is not copied.</summary>
    public bool Copy(ReviewDocument document, int pageIndex, Annotation annotation)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Annotation.IsCopyable(annotation)) return false;
        _copy = Annotation.CloneForPaste(annotation);
        _documentHash = document.DocumentContentHash;
        _page = pageIndex;
        _pastes = 0;
        return true;
    }

    /// <summary>A fresh copy to put on a page, and how far aside of the original it goes.</summary>
    internal (Annotation Clone, float Aside)? Take(ReviewDocument document, int pageIndex, bool placed)
    {
        if (_copy is null) return null;
        var clone = Annotation.CloneForPaste(_copy);
        if (placed) return (clone, 0);
        bool samePage = document.DocumentContentHash == _documentHash && pageIndex == _page;
        return (clone, samePage ? Offset * ++_pastes : 0);
    }
}
