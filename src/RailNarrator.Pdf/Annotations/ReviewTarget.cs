using RailNarrator.Domain;
using RailReader.Core.Models;

namespace RailNarrator.Pdf.Annotations;

/// <summary>Where on one page a <see cref="ReviewTarget"/> is.</summary>
/// <param name="Rects">The boxes to highlight, one per line fragment, in page points.</param>
/// <param name="Ranges">The page's text the boxes cover; empty for content with no text behind it.</param>
public sealed record ReviewTargetPage(int PageIndex, IReadOnlyList<HighlightRect> Rects, IReadOnlyList<LinkedRange> Ranges);

/// <summary>
/// What was just read, located on the page: the thing a note or highlight made while listening is
/// put on (ADR-0014).
/// </summary>
/// <param name="SegmentId">The passage; null for text marked by hand that no passage reads (a running head, say).</param>
/// <param name="UnitId">The sentence, or null when the target is the whole passage.</param>
/// <param name="Pages">Per page it touches, in reading order.</param>
/// <param name="QuotedText">The document's own text for it.</param>
/// <param name="ExtractionRevision">The extraction the ranges index into.</param>
public sealed record ReviewTarget(
    string? SegmentId,
    string? UnitId,
    IReadOnlyList<ReviewTargetPage> Pages,
    string QuotedText,
    int ExtractionRevision)
{
    /// <summary>
    /// A unit's text as a reader would quote it: a word hyphenated at the end of a line joined again,
    /// by the planner's own rule (<see cref="TextNormaliser.Dehyphenate"/>, at the unit's recorded
    /// line breaks only, so "state-of-the-art" keeps its hyphens).
    /// </summary>
    public static string QuoteOf(ReadingUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return TextNormaliser.Dehyphenate(unit.OriginalText, unit.LineBreakOffsets.ToHashSet()).Text.Trim();
    }

    /// <summary>
    /// A range of one page's text marked by hand (a drag in annotate mode): its boxes, its quote,
    /// and the passage that reads it, if one does, so the note can be read from.
    /// </summary>
    /// <returns>Null when the range has no glyphs.</returns>
    public static ReviewTarget? ForRange(NarrationPlan? plan, ExtractionSnapshot snapshot, PageTextIndex page, TextRange range,
        IReadOnlyDictionary<char, string>? ligatures = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(page);
        var rects = page.Rects(range);
        if (rects.Count == 0) return null;
        string text = page.Text.Text;
        int start = Math.Clamp(range.Start, 0, text.Length);
        int end = Math.Clamp(range.End, start, text.Length);
        string quote = PageQuote.Of(text, start, end, ligatures ?? new Dictionary<char, string>());

        var (segmentId, unitId) = Locate(plan, page.PageIndex, start, end);
        return new ReviewTarget(segmentId, unitId,
            [new ReviewTargetPage(page.PageIndex, rects, [new LinkedRange(page.PageIndex, start, end - start)])],
            quote, snapshot.Identity.ExtractionRevision) { ByHand = true };
    }

    /// <summary>The passage and sentence that read a range of a page's text, if any does: the first unit with an anchor over it.</summary>
    internal static (string? SegmentId, string? UnitId) Locate(NarrationPlan? plan, int pageIndex, int start, int end)
    {
        if (plan is null) return (null, null);
        var unit = plan.Units.FirstOrDefault(u => u.Anchors.Any(a => a.PageIndex == pageIndex
            && a.SourceCharRange is { } r && r.Start < end && start < r.End));
        if (unit is null) return (null, null);
        return (plan.Segments.FirstOrDefault(s => s.ReadingUnitIds.Contains(unit.Id))?.Id, unit.Id);
    }

    /// <summary>Marked by hand over a range of text, not on what was just read: never the same mark as one made by N or H.</summary>
    public bool ByHand { get; init; }

    /// <summary>The page the target starts on.</summary>
    public int FirstPage => Pages[0].PageIndex;

    /// <summary>
    /// Finds the sentence (or, with <paramref name="wholePassage"/>, the passage) that a cue was
    /// reading.
    /// </summary>
    /// <remarks>
    /// The sentence is the passage's reading unit that holds most of the cue's anchors; a passage of
    /// one sentence is that sentence. With no cue to go by (nothing has been heard yet), a passage
    /// of several sentences is taken whole rather than guessing which one was meant.
    /// Boxes come from the extraction's own character boxes for the unit's source ranges
    /// (<see cref="PageTextIndex"/>). An anchor with no characters behind it (an equation recovered
    /// from pixels), or one from another extraction than <paramref name="snapshot"/>, is boxed by
    /// its own disjoint rectangles; never by their union, which covers text between them.
    /// </remarks>
    /// <returns>Null when the passage is not in the plan or has nothing on any page.</returns>
    public static ReviewTarget? Find(
        NarrationPlan plan,
        ExtractionSnapshot snapshot,
        PageTextCache pageText,
        string segmentId,
        IReadOnlyList<string>? cueAnchorIds,
        bool wholePassage)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(pageText);
        if (plan.Segment(segmentId) is not { } segment) return null;
        var units = segment.ReadingUnitIds.Select(plan.Unit).OfType<ReadingUnit>().ToList();
        if (units.Count == 0) return null;

        ReadingUnit? sentence = null;
        if (!wholePassage && HeardUnit(plan, segmentId, cueAnchorIds) is { } heard) sentence = plan.Unit(heard);
        var chosen = sentence is null ? units : [sentence];
        return Build(plan, snapshot, pageText, segment, chosen, sentence?.Id, byHand: false);
    }

    /// <summary>
    /// The sentence a cue was reading: the passage's only sentence, else the one holding most of the
    /// cue's anchors. Null when the cue does not say (no cue yet, or the whole-passage cue of a passage
    /// with no timing inside it, which names every sentence's anchors and so none of them).
    /// </summary>
    public static string? HeardUnit(NarrationPlan plan, string segmentId, IReadOnlyList<string>? cueAnchorIds)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Segment(segmentId) is not { } segment) return null;
        var units = segment.ReadingUnitIds.Select(plan.Unit).OfType<ReadingUnit>().ToList();
        if (units.Count == 1) return units[0].Id;
        if (cueAnchorIds is not { Count: > 0 }) return null;
        var cue = cueAnchorIds.ToHashSet(StringComparer.Ordinal);
        var hits = units.Select(u => (Unit: u, Hits: u.AnchorIds.Count(cue.Contains))).Where(x => x.Hits > 0).ToList();
        if (hits.Count == 0) return null;
        // Every sentence's anchors at once: the cue is the passage's, not a sentence's.
        if (hits.Count > 1 && units.All(u => u.AnchorIds.All(cue.Contains))) return null;
        return hits.OrderByDescending(x => x.Hits).First().Unit.Id;
    }

    /// <summary>
    /// Sentences (reading units) the reader chose, in reading order: one sentence, a run of them,
    /// or a whole passage, which may run on into the next passage and onto the next page.
    /// </summary>
    /// <param name="byHand">Marked by hand (annotate mode) rather than with N or H on what was just read.</param>
    /// <returns>
    /// Null when no unit is in the plan or none has anything on a page. One sentence is a sentence
    /// target, every sentence of one passage a passage target; any other run is kept as marked by
    /// hand, so it is never taken for the passage's or a sentence's own mark (<see cref="ReviewSession.MadeOn"/>).
    /// </returns>
    public static ReviewTarget? ForUnits(NarrationPlan plan, ExtractionSnapshot snapshot, PageTextCache pageText,
        IReadOnlyList<string> unitIds, bool byHand = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(pageText);
        ArgumentNullException.ThrowIfNull(unitIds);
        var chosen = unitIds.Distinct(StringComparer.Ordinal).Select(plan.Unit).OfType<ReadingUnit>().ToList();
        if (chosen.Count == 0) return null;
        var segments = chosen.Select(u => plan.Segments.FirstOrDefault(s => s.ReadingUnitIds.Contains(u.Id)))
            .OfType<NarrationSegment>().Distinct().ToList();
        if (segments.Count == 0) return null;
        var first = segments[0];
        string? unitId = chosen.Count == 1 ? chosen[0].Id : null;
        bool wholePassage = segments.Count == 1 && chosen.Count > 1
            && first.ReadingUnitIds.ToHashSet(StringComparer.Ordinal).SetEquals(chosen.Select(u => u.Id));
        bool ownMark = chosen.Count == 1 || wholePassage;
        var context = segments.SelectMany(s => s.ReadingUnitIds).Select(plan.Unit).OfType<ReadingUnit>().ToList();
        return Build(plan, snapshot, pageText, first, chosen, unitId, byHand || !ownMark, context);
    }

    private static ReviewTarget? Build(NarrationPlan plan, ExtractionSnapshot snapshot, PageTextCache pageText,
        NarrationSegment segment, IReadOnlyList<ReadingUnit> chosen, string? unitId, bool byHand,
        IReadOnlyList<ReadingUnit>? context = null)
    {
        context ??= segment.ReadingUnitIds.Select(plan.Unit).OfType<ReadingUnit>().ToList();
        var byPage = new SortedDictionary<int, (List<HighlightRect> Rects, List<LinkedRange> Ranges)>();
        foreach (var anchor in chosen.SelectMany(u => u.Anchors))
        {
            if (!byPage.TryGetValue(anchor.PageIndex, out var page))
                byPage[anchor.PageIndex] = page = ([], []);

            List<HighlightRect>? boxes = null;
            if (anchor.SourceCharRange is { Length: > 0 } range && anchor.BelongsTo(snapshot.Identity)
                && pageText.For(anchor.PageIndex) is { } index)
            {
                boxes = index.Rects(range);
                if (boxes.Count > 0) page.Ranges.Add(new LinkedRange(anchor.PageIndex, range.Start, range.Length));
            }
            if (boxes is not { Count: > 0 })
                boxes = anchor.Rects.Where(r => !r.IsEmpty)
                    .Select(r => new HighlightRect(r.Left, r.Top, r.Width, r.Height)).ToList();
            page.Rects.AddRange(boxes);
        }

        // Anchors may be as small as a word. Joined into one band per line, as the narration's own
        // highlight draws the passage (HighlightLines.Passage): a gutter, or a word of the passage
        // that is not in the target, is never bridged.
        var segmentBoxes = context.SelectMany(u => u.Anchors).ToList();
        var pages = byPage.Where(p => p.Value.Rects.Count > 0)
            .Select(p =>
            {
                var own = p.Value.Rects.Select(r => new PageRect(r.X, r.Y, r.X + r.W, r.Y + r.H)).ToList();
                var around = segmentBoxes.Where(a => a.PageIndex == p.Key).SelectMany(a => a.Rects).Concat(own).ToList();
                var joined = HighlightLines.Passage(own, around)
                    .Select(r => new HighlightRect(r.Left, r.Top, r.Width, r.Height)).ToList();
                return new ReviewTargetPage(p.Key, joined, p.Value.Ranges);
            }).ToList();
        if (pages.Count == 0) return null;
        string quoted = string.Join(" ", chosen.Select(QuoteOf).Where(t => t.Length > 0));
        return new ReviewTarget(segment.Id, unitId, pages, quoted, snapshot.Identity.ExtractionRevision) { ByHand = byHand };
    }

    /// <summary>The reading units of a target, in reading order: its sentence, its passage's, or those its ranges lie in.</summary>
    /// <param name="identity">The extraction the plan's anchors must belong to for a range of page text to name a sentence.</param>
    public IReadOnlyList<string> UnitIds(NarrationPlan plan, ExtractionIdentity identity)
        => UnitIdsOf(plan, identity, SegmentId, UnitId, ByHand, Pages.SelectMany(p => p.Ranges).ToList());

    /// <summary>
    /// The reading units a mark is on, in reading order: its sentence, its whole passage, or (marked
    /// by hand, or over several sentences) the sentences its ranges of page text lie in.
    /// </summary>
    public static IReadOnlyList<string> UnitIdsOf(NarrationPlan plan, ExtractionIdentity identity, string? segmentId, string? unitId,
        bool byHand, IReadOnlyList<LinkedRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(ranges);
        if (unitId is not null && plan.Unit(unitId) is not null) return [unitId];
        if (!byHand && segmentId is not null && plan.Segment(segmentId) is { } s) return s.ReadingUnitIds;
        return SentenceSteps.Order(plan).Where(id => plan.Unit(id) is { } u && u.Anchors.Any(a => a.BelongsTo(identity) && a.SourceCharRange is { } r
            && ranges.Any(l => l.PageIndex == a.PageIndex && r.Start < l.Start + l.Length && l.Start < r.End))).ToList();
    }
}

/// <summary>Each page's <see cref="PageTextIndex"/>, built when first asked for. Used on one thread.</summary>
public sealed class PageTextCache
{
    private readonly ExtractionSnapshot _snapshot;
    private readonly Dictionary<int, PageTextIndex> _pages = [];

    public PageTextCache(ExtractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
    }

    /// <summary>The document's unmapped ligatures, worked out when first needed (<see cref="PageQuote.Ligatures"/>).</summary>
    public IReadOnlyDictionary<char, string> Ligatures => _ligatures ??= PageQuote.Ligatures(_snapshot);

    private IReadOnlyDictionary<char, string>? _ligatures;

    public PageTextIndex? For(int pageIndex)
    {
        if (_pages.TryGetValue(pageIndex, out var index)) return index;
        if (_snapshot.Page(pageIndex) is not { } page) return null;
        return _pages[pageIndex] = PageTextIndex.Build(page);
    }
}

/// <summary>
/// A page's raw text as a reader would quote it, by the rules reading units are built with
/// (<c>ReadingUnitBuilder</c>): PDFium's line-end hyphen marker restored and the word joined across
/// the break, a ligature glyph the document has identified written as its letters, and a glyph no
/// one could identify left out, never guessed.
/// </summary>
public static class PageQuote
{
    /// <summary>PDFium reports a hyphen that ends a line as U+0002 (the same value is a ligature in some fonts; position decides).</summary>
    private const char LineEndHyphen = '\u0002';

    public static string Of(string text, int start, int end, IReadOnlyDictionary<char, string> ligatures)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(ligatures);
        var sb = new System.Text.StringBuilder(end - start);
        var breaks = new HashSet<int>();
        for (int i = start; i < end; i++)
        {
            char c = text[i];
            if (c == '\n') { breaks.Add(sb.Length); sb.Append('\n'); continue; }
            if (!IsUnmapped(c)) { sb.Append(c); continue; }
            if (IsLineEndHyphen(text, i)) sb.Append('-');
            else if (ligatures.TryGetValue(c, out var letters) && InsideAWord(text, i)) sb.Append(letters);
            else sb.Append(' ');
        }
        string joined = TextNormaliser.Dehyphenate(sb.ToString(), breaks).Text;
        return string.Join(' ', joined.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The words under a text markup's boxes (an annotation the PDF carries, which has no link to
    /// say what it is on): each box's characters, those whose horizontal centre is within the box
    /// and whose own box (taken 2 points lower, for an underline drawn as a strip at the baseline)
    /// holds the box's vertical centre, quoted as
    /// <see cref="Of"/> quotes; boxes in order, joined by a space. Empty when no glyph is under them.
    /// </summary>
    /// <summary>How far below a glyph's box an underline or squiggle drawn at the baseline may sit, in points.</summary>
    private const float BaselineStrip = 2f;

    public static string UnderRects(PageTextIndex page, IEnumerable<RailReader.Core.Models.HighlightRect> rects,
        IReadOnlyDictionary<char, string> ligatures)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(rects);
        var boxes = page.Text.CharBoxes;
        var parts = new List<string>();
        foreach (var r in rects)
        {
            int first = -1, last = -1;
            for (int i = 0; i < boxes.Count; i++)
            {
                var b = boxes[i];
                if (b.Left == 0 && b.Right == 0 && b.Top == 0 && b.Bottom == 0) continue;
                float cx = (b.Left + b.Right) / 2, ry = r.Y + r.H / 2;
                if (cx < r.X || cx > r.X + r.W || ry < b.Top || ry > b.Bottom + BaselineStrip) continue;
                if (first < 0) first = i;
                last = i;
            }
            if (first >= 0) parts.Add(Of(page.Text.Text, first, last + 1, ligatures));
        }
        return string.Join(' ', parts.Where(p => p.Length > 0));
    }

    /// <summary>
    /// The ligatures a document's text layer left unmapped, worked out from all its pages at once
    /// (<see cref="UnmappedGlyphResolver.Infer"/>), as reading units are.
    /// </summary>
    public static IReadOnlyDictionary<char, string> Ligatures(ExtractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return UnmappedGlyphResolver.Infer(snapshot.Pages.SelectMany(p => Tokens(p.Text)));
    }

    private static IEnumerable<string> Tokens(string text)
    {
        var token = new System.Text.StringBuilder();
        bool unmapped = false;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || char.IsWhiteSpace(text[i]))
            {
                if (unmapped) yield return token.ToString();
                token.Clear();
                unmapped = false;
                continue;
            }
            if (IsLineEndHyphen(text, i)) { token.Append('-'); continue; }
            token.Append(text[i]);
            unmapped |= IsUnmapped(text[i]);
        }
    }

    internal static bool IsUnmapped(char c) => UnmappedGlyphResolver.IsUnmapped(c) && !char.IsWhiteSpace(c);

    internal static bool IsLineEndHyphen(string text, int i)
        => text[i] == LineEndHyphen && i > 0 && char.IsLetter(text[i - 1])
           && (i + 1 == text.Length || text[i + 1] is '\n' or '\r');

    internal static bool InsideAWord(string text, int i)
        => (i > 0 && char.IsLetter(text[i - 1])) || (i + 1 < text.Length && char.IsLetter(text[i + 1]));
}
