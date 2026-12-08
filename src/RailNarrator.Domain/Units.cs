namespace RailNarrator.Domain;

/// <summary>
/// A user's override of the automatic maths classification for one region.
/// </summary>
/// <param name="PageIndex">Zero-based page.</param>
/// <param name="Region">The region in displayed page points.</param>
/// <param name="TreatAsMaths">True for "treat as maths", false for "restore prose".</param>
/// <remarks>
/// Inline maths detection is heuristic and a model-free extraction has no semantic classes at all,
/// so the reader must be able to correct it. Overrides are keyed by geometry rather than by block
/// index because indices are not stable across a re-extraction.
/// </remarks>
public sealed record MathsRegionOverride(int PageIndex, PageRect Region, bool TreatAsMaths)
{
    public bool Contains(int pageIndex, PageRect rect)
        => pageIndex == PageIndex && rect.MidX >= Region.Left && rect.MidX <= Region.Right
           && rect.MidY >= Region.Top && rect.MidY <= Region.Bottom;
}

/// <summary>Tuning for <see cref="ReadingUnitBuilder"/>.</summary>
/// <param name="Filters">Which block kinds are narrated at all.</param>
/// <param name="Maths">Inline maths detection tuning.</param>
/// <param name="MaxUnitChars">
/// Longest unit before it is split at a clause boundary. A unit longer than one synthesis request
/// is also longer than one highlight can usefully cover at high magnification.
/// </param>
/// <param name="ContextChars">Characters of surrounding text kept for a verbaliser. Bounded: context is a hint, not the document.</param>
/// <param name="PronunciationDictionary">User word → spoken form overrides.</param>
/// <param name="Overrides">Manual maths/prose region overrides.</param>
/// <param name="DetectRunningElements">Suppress repeated headers, footers and page numbers.</param>
/// <param name="RunningElementMinPages">A block must repeat on at least this many pages to count as running.</param>
/// <param name="SkipMarginStamps">Leave out an aside set sideways in a margin (<see cref="MarginStamps"/>).</param>
public sealed record ReadingUnitBuilderOptions(
    NarrationFilterSettings Filters,
    MathsDetectionOptions? Maths = null,
    int MaxUnitChars = 420,
    int ContextChars = 240,
    IReadOnlyDictionary<string, string>? PronunciationDictionary = null,
    IReadOnlyList<MathsRegionOverride>? Overrides = null,
    bool DetectRunningElements = true,
    int RunningElementMinPages = 3,
    bool SkipPublisherCoverPages = true,
    bool SkipContents = true,
    bool SkipArticleMetadata = true,
    bool SkipAffiliations = true,
    bool SkipMarginStamps = true)
{
    public static ReadingUnitBuilderOptions Default { get; } = new(NarrationFilterSettings.Default);

    public MathsDetectionOptions MathsOptions => Maths ?? new MathsDetectionOptions();
}

/// <summary>
/// Text set sideways in a page's margin: the identifier, subject and date arXiv prints up the left
/// edge of a paper's first page, a journal's notice down the side of each one. It is stamped on the
/// page, not written in it, and a reader's eye passes over it.
/// </summary>
/// <remarks>
/// Only what a layout model called an aside and found turned on its side. PP-DocLayoutV4 has the
/// class and gives the stamp to it (ADR-0020: 12 of 44 papers began "arXiv:2601…" without this);
/// Docling Heron, which has no such class, calls the stamp a page header. An aside set upright, a
/// margin note, is the author's and is still read; so is anything sideways that is not an aside,
/// such as the caption of a figure printed in landscape.
/// </remarks>
public static class MarginStamps
{
    public static bool IsStamp(ExtractedBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return block.Kind == BlockKind.Aside && block.IsRotatedText;
    }

    /// <summary>The stamps of a document, as (page, block id).</summary>
    public static IReadOnlyList<(int PageIndex, string BlockId)> Find(ExtractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Pages.SelectMany(p => p.Blocks.Where(IsStamp).Select(b => (p.PageIndex, b.BlockId))).ToList();
    }
}

/// <summary>
/// The cover sheet a publisher or archive prepends to a downloaded article: "To cite this article",
/// "To link to this article", "Submit your article to this journal", "Article views", a JSTOR
/// "Stable URL". A reader turns past it; read aloud it is a DOI spelled digit by digit and a list of
/// view counts.
/// </summary>
/// <summary>
/// Finds a document's reference list by its heading when the layout model has no reference class.
/// </summary>
/// <remarks>
/// <para>
/// PP-DocLayoutV3 labels bibliography entries itself; Docling Heron has no such class and calls them
/// text and list items. Narration skips references by default, so with Heron a reference list
/// would otherwise be read out entry by entry. From a heading or title that reads "References",
/// "Bibliography", "Works Cited" and the like, every prose block up to the next heading or title
/// is relabelled as a reference, across pages, in reading order.
/// </para>
/// <para>
/// It applies only when the snapshot has model roles (there are headings to go by) and no block is
/// already a reference (a model that labels references is trusted, as with every other role).
/// The model-free analyzer has no headings, so it is left alone. Only prose blocks change: a
/// figure, table, footnote or caption inside the section keeps its role.
/// </para>
/// </remarks>
public static class ReferenceSections
{
    private static readonly System.Text.RegularExpressions.Regex Heading = new(
        @"^\s*(?:(?:[0-9]+|[IVXLC]+|[A-Z])[.)]?\s+)?(references|bibliography|works\s+cited|literature\s+cited|cited\s+literature|reference\s+list|references\s+and\s+notes|list\s+of\s+references)\s*:?\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>True when a heading's text names a reference section.</summary>
    public static bool IsReferencesHeading(string text) => Heading.IsMatch(text ?? "");

    /// <summary>The snapshot with the reference section's prose blocks labelled as references.</summary>
    /// <param name="relabelled">How many blocks were relabelled.</param>
    public static ExtractionSnapshot Apply(ExtractionSnapshot snapshot, out int relabelled)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        relabelled = 0;
        if (!snapshot.HasSemanticRoles) return snapshot;
        if (snapshot.Pages.Any(p => p.Blocks.Any(b => b.Kind == BlockKind.Reference))) return snapshot;

        bool inside = false;
        var pages = new List<PageExtraction>(snapshot.Pages.Count);
        foreach (var page in snapshot.Pages)
        {
            var blocks = page.Blocks.ToArray();
            foreach (int i in Enumerable.Range(0, blocks.Length).OrderBy(i => blocks[i].Order))
            {
                var block = blocks[i];
                if (block.Kind is BlockKind.Heading or BlockKind.Title)
                {
                    inside = IsReferencesHeading(TextOf(page, block));
                    continue;
                }
                if (inside && block.Kind is BlockKind.Text or BlockKind.Unknown)
                {
                    blocks[i] = block with { Kind = BlockKind.Reference };
                    relabelled++;
                }
            }
            pages.Add(page with { Blocks = blocks });
        }
        return relabelled == 0 ? snapshot : snapshot with { Pages = pages };
    }

    /// <summary>
    /// The headings of reference lists that are not read: a heading or title whose next block is a
    /// reference the reader's filters leave out. Such a heading used to be spoken on its own,
    /// "References", with nothing of its section after it. It is skipped with its list.
    /// </summary>
    /// <remarks>
    /// <para>
    /// "Next" is by position first: the nearest block below the heading that shares its column.
    /// A layout model's reading order cannot be relied on here: PP-DocLayoutV3 placed "References"
    /// directly after its own list in 2 of 18 papers surveyed, where by order the heading has
    /// nothing under it. Only when nothing lies below the heading (it ends a column or a page) is
    /// the next block in reading order used.
    /// </para>
    /// <para>
    /// Judged by the block that follows, not by the heading's words, so a model that labels
    /// references itself covers "Literatur" or "Bibliographie" too. Page furniture and figures are
    /// passed over when looking for the block that follows.
    /// </para>
    /// </remarks>
    /// <param name="isRead">Whether a block is narrated under the reader's filters.</param>
    public static IReadOnlyList<(int PageIndex, string BlockId)> HeadingsOfUnreadLists(
        ExtractionSnapshot snapshot, Func<PageExtraction, ExtractedBlock, bool> isRead)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(isRead);
        if (!snapshot.Pages.Any(p => p.Blocks.Any(b => b.Kind == BlockKind.Reference))) return [];

        var sequence = snapshot.Pages.OrderBy(p => p.PageIndex)
            .SelectMany(p => p.OrderedBlocks.Where(IsContent).Select(b => (Page: p, Block: b)))
            .ToList();
        var skipped = new List<(int, string)>();
        for (int i = 0; i < sequence.Count; i++)
        {
            var (page, heading) = sequence[i];
            if (heading.Kind is not (BlockKind.Heading or BlockKind.Title)) continue;
            var below = page.Blocks
                .Where(b => !ReferenceEquals(b, heading) && IsContent(b)
                            && b.BBox.Top >= heading.BBox.MidY
                            && b.BBox.Left < heading.BBox.Right && b.BBox.Right > heading.BBox.Left)
                .OrderBy(b => b.BBox.Top)
                .FirstOrDefault();
            var next = below is not null ? (Page: page, Block: below)
                : i + 1 < sequence.Count ? sequence[i + 1]
                : default;
            if (next.Block is { Kind: BlockKind.Reference } list && !isRead(next.Page, list))
                skipped.Add((page.PageIndex, heading.BlockId));
        }
        return skipped;
    }

    /// <summary>Not page furniture or a picture: a block that can be what a heading introduces.</summary>
    private static bool IsContent(ExtractedBlock block)
        => block.Kind is not (BlockKind.Header or BlockKind.Footer or BlockKind.PageNumber
            or BlockKind.Figure or BlockKind.Chart or BlockKind.Decoration);

    internal static string TextOf(PageExtraction page, ExtractedBlock block)
        => string.Join(" ", block.LineIndices
            .Where(i => i >= 0 && i < page.Lines.Count)
            .Select(i => page.TextOf(page.Lines[i].Text) ?? ""));
}

public static class PublisherCoverPages
{
    private static readonly string[] Markers =
    [
        "To cite this article", "To link to this article", "Submit your article to this journal",
        "Article views", "View related articles", "View Crossmark data", "Citing articles",
        "Full Terms & Conditions of access", "Stable URL", "Your use of the JSTOR archive",
        "JSTOR is a not-for-profit", "This article was downloaded by", "Published online:",
    ];

    /// <summary>
    /// Pages among the first two that carry at least three markers. A single phrase can occur in an
    /// article's own text; three on one page cannot plausibly be the article.
    /// </summary>
    public static IReadOnlyList<int> Find(ExtractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var pages = new List<int>();
        if (snapshot.PageCount < 2) return pages;   // a one-page document is never only a cover sheet
        foreach (var page in snapshot.Pages.Take(2))
        {
            string flat = string.Join(' ', page.Text.Split((char[])['\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries));
            int hits = Markers.Count(m => flat.Contains(m, StringComparison.OrdinalIgnoreCase));
            if (hits >= 3) pages.Add(page.PageIndex);
        }
        return pages;
    }
}

/// <summary>
/// A table of contents, or a list of figures or tables: titles led by dots to a page number. Read
/// aloud it is a section title, a row of dots and a number, eighty times over, and it says nothing a
/// listener can use; a thesis has several pages of it.
/// </summary>
/// <remarks>
/// Recognised by the leaders, not by the heading: the heading varies ("Contents", "Table of
/// contents", "List of figures", none at all on a second page) and the leaders do not.
/// </remarks>
public static class ContentsPages
{
    // Four or more dots, set tight or spaced, then the page number that ends the line.
    private static readonly System.Text.RegularExpressions.Regex Leader = new(
        @"(?:\.[ \u00A0]?){4,}\s*(?:[0-9]{1,4}|[ivxlc]{1,7})\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // An entry with no leaders in the text layer (they were drawn, or are a tab): a title, then the
    // page number that ends the line.
    private static readonly System.Text.RegularExpressions.Regex Entry = new(
        @"^\W*(?:[0-9.]+\s+)?[A-Za-z].*[^0-9.,]\s+([0-9]{1,3})\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>True for a line that ends in dot leaders and a page number.</summary>
    public static bool IsLeaderLine(string text) => Leader.IsMatch(text ?? "");

    /// <summary>
    /// Pages that are contents: at least four leader lines, and they at least a third of the page's
    /// lines (an entry's title may run over a line of its own, which has no leader).
    /// </summary>
    public static IReadOnlyList<int> Find(ExtractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var pages = new List<int>();
        foreach (var page in snapshot.Pages)
        {
            int leaders = LeaderLines(page).Count;
            if (leaders >= 4 && leaders * 3 >= page.Lines.Count || IsListOfEntries(snapshot, page)) pages.Add(page.PageIndex);
        }
        return pages;
    }

    /// <summary>
    /// Contents without leaders: in the front of the document, at least four lines, and a third of
    /// the page's, that end in a page number, the numbers never going back. Prose does not do that.
    /// </summary>
    private static bool IsListOfEntries(ExtractionSnapshot snapshot, PageExtraction page)
    {
        if (page.PageIndex >= Math.Max(10, snapshot.PageCount / 4)) return false;
        var numbers = new List<int>();
        foreach (var line in page.Lines)
        {
            var match = Entry.Match(LineText(page, line));
            if (match.Success) numbers.Add(int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
        if (numbers.Count < 4 || numbers.Count * 3 < page.Lines.Count) return false;
        for (int i = 1; i < numbers.Count; i++)
            if (numbers[i] < numbers[i - 1]) return false;
        return true;
    }

    private static string LineText(PageExtraction page, ExtractedLine line)
    {
        int start = Math.Clamp(line.Text.Start, 0, page.Text.Length);
        return page.Text.Substring(start, Math.Clamp(line.Text.Length, 0, page.Text.Length - start));
    }

    private static readonly System.Text.RegularExpressions.Regex ListHeading = new(
        @"^\W*(?:table\s+of\s+contents|contents|list\s+of\s+(?:figures|tables|illustrations|plates|listings))\W*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // "Figure 7d:", "Table 3.": two of them in one block are entries of a list, not a caption.
    private static readonly System.Text.RegularExpressions.Regex CaptionEntry = new(
        @"\b(?:Figure|Fig\.|Table|Listing)\s+[0-9]+[A-Za-z]?(?:\.[0-9]+)?\s*[:.]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex EndsInPageNumber = new(
        @"[^0-9.,]\s+(?:[0-9]{1,3}|[ivxlc]{1,7})\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The blocks of a list that its heading names ("List of figures", "Contents"), heading included,
    /// up to the next heading: for a list whose entries are captions run over several lines, which
    /// neither count of lines recognises. Only in the front of the document, and never for more than
    /// six pages, so a heading the layout missed cannot take a chapter with it.
    /// </summary>
    public static IReadOnlyList<(int PageIndex, string BlockId)> ListsByHeading(ExtractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var found = new List<(int, string)>();
        int front = Math.Max(10, snapshot.PageCount / 4), startedOn = -1;
        bool inside = false;
        foreach (var page in snapshot.Pages)
        {
            if (inside && page.PageIndex - startedOn >= 6) inside = false;
            foreach (var block in page.Blocks.OrderBy(b => b.Order))
            {
                if (block.Kind is BlockKind.Heading or BlockKind.Title)
                {
                    inside = page.PageIndex < front && ListHeading.IsMatch(ReferenceSections.TextOf(page, block));
                    if (inside) { startedOn = page.PageIndex; found.Add((page.PageIndex, block.BlockId)); }
                    continue;
                }
                // Over the page, only what still ends in a page number is the list: the text that
                // follows a list with no heading of its own is the document.
                if (inside && page.PageIndex > startedOn)
                {
                    string text = ReferenceSections.TextOf(page, block);
                    if (!EndsInPageNumber.IsMatch(text) && CaptionEntry.Matches(text).Count < 2) inside = false;
                }
                if (inside) found.Add((page.PageIndex, block.BlockId));
            }
        }
        return found;
    }

    /// <summary>The page's lines that end in leaders and a page number.</summary>
    public static IReadOnlyList<ExtractedLine> LeaderLines(PageExtraction page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var lines = new List<ExtractedLine>();
        foreach (var line in page.Lines)
        {
            if (IsLeaderLine(LineText(page, line))) lines.Add(line);
        }
        return lines;
    }
}

/// <summary>
/// Front-matter lines a reader passes over on a first reading: keywords, JEL/MSC classification
/// codes, article history, the corresponding author's contact. Recognised by their standard
/// label, only near the start of the article and only when short, so a sentence in the body that
/// happens to begin "Received wisdom…" is still read.
/// </summary>
public static class ArticleMetadata
{
    // Labels that cannot open a body sentence.
    private static readonly string[] Unambiguous =
    [
        "JEL classification", "JEL codes", "JEL:", "Keywords", "Key words", "Key-words", "Index terms",
        "Article history", "Mathematics Subject Classification", "AMS subject classification",
        "AMS classification", "MSC", "Corresponding author",
    ];

    // Ordinary words too ("Received wisdom holds…"): metadata only in capitals, before a colon or
    // a date, or — for contact lines — beside an e-mail address.
    private static readonly string[] Ambiguous =
        ["Received", "Accepted", "Revised", "Published online", "Available online", "Contact", "E-mail", "Email"];

    private static readonly string[] Months =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    public static bool IsMetadata(ReadingUnit unit, int firstArticlePage)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (unit.PageIndex > firstArticlePage + 1 || unit.OriginalText.Length > 300) return false;
        if (unit.Kind is not (ReadingUnitKind.Prose or ReadingUnitKind.Heading)) return false;
        string text = unit.OriginalText.TrimStart();
        foreach (string label in Unambiguous)
            if (StartsWithWord(text, label)) return true;
        foreach (string label in Ambiguous)
        {
            if (!StartsWithWord(text, label)) continue;
            string written = text[..label.Length];
            string rest = text[label.Length..].TrimStart();
            if (written.Any(char.IsLetter) && written.Where(char.IsLetter).All(char.IsUpper)) return true;
            if (rest.StartsWith(':') || (rest.Length > 0 && char.IsDigit(rest[0]))) return true;
            if (Months.Any(m => rest.StartsWith(m, StringComparison.OrdinalIgnoreCase))) return true;
            if (text.Contains('@')) return true;
        }
        return false;
    }

    /// <summary>The label is the whole first word(s): "Received 3 May" yes, "Receivers" no.</summary>
    private static bool StartsWithWord(string text, string label)
        => text.StartsWith(label, StringComparison.OrdinalIgnoreCase)
           && (text.Length == label.Length || !char.IsLetter(text[label.Length]));
}

/// <summary>
/// The authors' affiliations and the correspondence address on an article's first page: "1 Vrije
/// Universiteit Amsterdam", "Department of Statistics, …", "Address correspondence to …, or
/// e-mail: …". The reader's choice (2026-11-19) is to skip them, like the rest of the front matter.
/// </summary>
/// <remarks>
/// <para>
/// Found line by line, because a block often holds the title or the author names as well, and
/// those are read. A line is an affiliation when it names an institution (university, institute,
/// department, school, laboratory, centre, hospital, bank, company) or opens with a contact label
/// or holds an e-mail address; a line in the same block that continues one (the line before it
/// does not end a sentence) goes with it, as does a line that is only a footnote marker.
/// </para>
/// <para>
/// Only on the first page of the article, and only where front matter is: above the abstract (or
/// the first heading, or the top 45 % of the page when there is neither), or in the page's
/// footnotes, where many journals put affiliations. A footnote line found by position rather than
/// by the layout model's footnote class must start with a marker ("1", "*", "†"), so a body
/// sentence that happens to mention a university at the foot of the page is still read.
/// </para>
/// </remarks>
public static class Affiliations
{
    private static readonly System.Text.RegularExpressions.Regex Institution = new(
        @"\b(?:Universit(?:y|ies|é|e|ät|at|eit|à|ad|ade|ario)|Institut(?:e|o|ion)?|Department|Dept\.|Departamento|Fakultät|Faculty|School|College|Laborator(?:y|ies)|Lab\.|Cent(?:re|er)\s+(?:for|of)|Research\s+Cent(?:re|er)|Academy|Hospital|Federal\s+Reserve|Bank\s+of|Central\s+Bank|National\s+Bureau|Inc\.|Ltd\.?|GmbH|Corporation|CNRS|INRIA|Max\s+Planck)\b",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex Contact = new(
        @"^\W{0,3}(?:Address\s+correspondence|Correspondence|Corresponding\s+author|Contact|E-?mail|Emails?)\b|@[\w-]+\.[\w.-]+",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex MarkerOnly = new(
        @"^[\s\d*†‡§¶,a-e]{1,6}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex LeadingMarker = new(
        @"^\s*(?:\d{1,2}|[*†‡§¶]+|[a-e])(?=\s*\p{Lu})", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex AbstractLine = new(
        @"^\s*(?:Abstract|ABSTRACT|Summary|SUMMARY)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A line longer than this is prose, not an affiliation.</summary>
    public const int MaxLineLength = 220;

    /// <summary>The affiliation lines of <paramref name="pageIndex"/>, as (page, line id).</summary>
    public static IReadOnlyList<(int PageIndex, string LineId)> Find(ExtractionSnapshot snapshot, int pageIndex)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var found = new List<(int, string)>();
        var page = snapshot.Page(pageIndex);
        if (page is null || page.Lines.Count == 0) return found;

        string LineText(int i) => Slice(page.Text, page.Lines[i].Text);

        // Where the front matter ends: the abstract, else the first heading, else most of the way
        // down the top half.
        float frontEnd = (float)(page.PageHeight * 0.45);
        var abstractLine = Enumerable.Range(0, page.Lines.Count).Where(i => AbstractLine.IsMatch(LineText(i)))
            .Select(i => (int?)i).FirstOrDefault();
        if (abstractLine is int a) frontEnd = page.Lines[a].Rect.Top;
        else if (page.OrderedBlocks.FirstOrDefault(b => b.Kind == BlockKind.Heading) is { } heading) frontEnd = heading.BBox.Top;
        float footStart = (float)(page.PageHeight * 0.70);

        foreach (var block in page.OrderedBlocks)
        {
            if (block.Kind is not (BlockKind.Text or BlockKind.Unknown or BlockKind.Footnote or BlockKind.Aside)) continue;
            bool continuing = false;
            int? pendingMarker = null;
            foreach (int i in block.LineIndices)
            {
                var line = page.Lines[i];
                string text = LineText(i).Trim();
                bool front = line.Rect.Bottom <= frontEnd + 1;
                bool foot = block.Kind == BlockKind.Footnote || line.Rect.Top >= footStart;
                if (!front && !foot) { continuing = false; pendingMarker = null; continue; }
                if (text.Length == 0) continue;
                if (front && AbstractLine.IsMatch(text)) break;

                bool named = text.Length <= MaxLineLength && (Institution.IsMatch(text) || Contact.IsMatch(text));
                // Away from the top, a footnote the layout model did not label must look like one.
                if (named && !front && block.Kind != BlockKind.Footnote && !LeadingMarker.IsMatch(text)) named = false;
                bool marker = MarkerOnly.IsMatch(text);

                if (named || (continuing && text.Length <= MaxLineLength && !marker))
                {
                    if (pendingMarker is int m) found.Add((page.PageIndex, page.Lines[m].LineId));
                    found.Add((page.PageIndex, line.LineId));
                    pendingMarker = null;
                    // A sentence's end closes the affiliation; a comma or nothing carries it on.
                    continuing = !text.EndsWith('.');
                }
                else if (marker) pendingMarker = i;
                else { continuing = false; pendingMarker = null; }
            }
        }
        return found;
    }

    private static string Slice(string text, TextRange range)
        => range.Start >= 0 && range.End <= text.Length ? text.Substring(range.Start, range.Length) : "";
}

/// <summary>One line or block identified as a running header, footer or page number.</summary>
/// <param name="LineId">The suppressed line, or null when a whole block was suppressed.</param>
public sealed record RunningElement(int PageIndex, string BlockId, string? LineId, string NormalisedText, RunningElementKind Kind)
{
    /// <summary>True when this element suppresses a single line rather than a whole block.</summary>
    public bool IsLineLevel => LineId is not null;
}

/// <summary>Why a block was classified as running content.</summary>
public enum RunningElementKind { RepeatedHeader, RepeatedFooter, PageNumber }

/// <summary>
/// Finds the repetitive margin content that should not be narrated.
/// </summary>
/// <remarks>
/// <para>
/// Detection works on <b>lines</b>, not blocks, and that is a measured decision. On a sparse page a
/// model-free analyzer groups the running header, the body and the footer into a single block, so a
/// block whose bounding box straddles the whole page never falls inside a margin band and is never
/// seen. Lines keep their own geometry whatever the block grouping did, so the same rule works for a
/// one-line page and a dense one.
/// </para>
/// <para>
/// Two inspectable rules, not a learned classifier, so a reader can see why something was dropped and
/// turn it back on. A line counts as running when either its normalised text repeats across enough
/// pages inside a margin band, or its text is nothing but a page number.
/// </para>
/// <para>
/// When a layout model did supply roles, a block tagged header/footer/page-number is suppressed whole,
/// which catches running elements that sit outside the geometric bands.
/// </para>
/// </remarks>
public static class RunningElementDetector
{
    /// <summary>Fraction of page height from the top edge that can hold a running header.</summary>
    public const double HeaderBand = 0.11;

    /// <summary>Fraction of page height from the bottom edge that can hold a running footer.</summary>
    public const double FooterBand = 0.11;

    public static IReadOnlyList<RunningElement> Detect(ExtractionSnapshot snapshot, int minPages = 3)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Pages.Count == 0) return [];

        var found = new List<RunningElement>();
        var textCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var candidates = new List<(PageExtraction Page, ExtractedBlock Block, ExtractedLine? Line, string Normalised, string Key, bool InHeaderBand, bool InFooterBand)>();
        var printedNumbers = new List<(PageExtraction Page, ExtractedBlock Block, ExtractedLine Line, string Normalised, int Number)>();

        foreach (var page in snapshot.Pages)
        {
            if (page.PageHeight <= 0) continue;
            double headerLimit = page.PageHeight * HeaderBand;
            double footerLimit = page.PageHeight * (1 - FooterBand);

            foreach (var block in page.Blocks)
            {
                bool roleSaysRunning = block.Kind is BlockKind.Header or BlockKind.Footer or BlockKind.PageNumber;

                // A block the layout model explicitly tagged is suppressed whole, whatever its geometry.
                if (roleSaysRunning)
                {
                    string blockText = NormaliseForComparison(page.TextOf(RunningElementDetector.BlockTextRange(page, block)) ?? "");
                    if (blockText.Length > 0)
                        found.Add(new RunningElement(page.PageIndex, block.BlockId, null, blockText,
                            block.Kind == BlockKind.PageNumber ? RunningElementKind.PageNumber
                            : block.Kind == BlockKind.Footer ? RunningElementKind.RepeatedFooter
                            : RunningElementKind.RepeatedHeader));
                    continue;
                }

                foreach (int li in block.LineIndices)
                {
                    if (li < 0 || li >= page.Lines.Count) continue;
                    var line = page.Lines[li];
                    bool inHeaderBand = line.Rect.Top >= 0 && line.Rect.Bottom <= headerLimit;
                    bool inFooterBand = line.Rect.Top >= footerLimit && line.Rect.Bottom <= page.PageHeight;
                    if (!inHeaderBand && !inFooterBand) continue;

                    string normalised = NormaliseForComparison(page.TextOf(line.Text) ?? "");
                    if (normalised.Length == 0) continue;

                    // A page number is a number, possibly with decoration. Never narrated by default.
                    if (IsPageNumberLike(normalised, page.PageIndex, snapshot.PageCount))
                    {
                        found.Add(new RunningElement(page.PageIndex, block.BlockId, line.LineId, normalised, RunningElementKind.PageNumber));
                        continue;
                    }

                    // A bare number that is not this page's index may still be a printed page number:
                    // a journal article starts at 421, a chapter at 37. Decided below, across pages.
                    if (TryParseBareNumber(normalised, out int printed))
                    {
                        printedNumbers.Add((page, block, line, normalised, printed));
                        continue;
                    }

                    string key = RepetitionKey(normalised);
                    if (key.Length == 0) continue;
                    candidates.Add((page, block, line, normalised, key, inHeaderBand, inFooterBand));
                    textCounts[key] = textCounts.GetValueOrDefault(key) + 1;
                }
            }
        }

        int pages = snapshot.Pages.Count;
        // Books and journals alternate their running heads — author on the left-hand page, title on
        // the right — and a cover page or two carries neither, so each head appears on rather fewer
        // than half the pages. Measured on a 27-page article: 13 and 13. A half-the-pages rule
        // missed both, and they were read aloud in the middle of sentences that cross a page.
        int threshold = Math.Max(minPages, Math.Min(pages, (int)Math.Ceiling(pages * RunningShareOfPages)));

        foreach (var c in candidates)
        {
            if (textCounts[c.Key] < threshold) continue;
            var kind = c.InHeaderBand ? RunningElementKind.RepeatedHeader : RunningElementKind.RepeatedFooter;
            found.Add(new RunningElement(c.Page.PageIndex, c.Block.BlockId, c.Line!.LineId, c.Normalised, kind));
        }

        // Printed page numbers: the same offset from the page index, page after page.
        foreach (var run in printedNumbers.GroupBy(n => n.Number - n.Page.PageIndex))
        {
            if (run.Select(n => n.Page.PageIndex).Distinct().Count() < threshold) continue;
            foreach (var n in run)
                found.Add(new RunningElement(n.Page.PageIndex, n.Block.BlockId, n.Line.LineId, n.Normalised, RunningElementKind.PageNumber));
        }
        return found;
    }

    /// <summary>The character range of a block's text, derived from its lines.</summary>
    public static TextRange BlockTextRange(PageExtraction page, ExtractedBlock block)
    {
        if (block.LineIndices.Count == 0) return TextRange.Empty;
        int start = int.MaxValue, end = int.MinValue;
        foreach (var li in block.LineIndices)
        {
            if (li < 0 || li >= page.Lines.Count) continue;
            var r = page.Lines[li].Text;
            start = Math.Min(start, r.Start);
            end = Math.Max(end, r.End);
        }
        return end > start ? TextRange.FromBounds(start, end) : TextRange.Empty;
    }

    private static string NormaliseForComparison(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (char.IsWhiteSpace(c) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    /// <summary>Share of a document's pages a margin line must recur on to count as a running head or foot.</summary>
    public const double RunningShareOfPages = 0.3;

    /// <summary>
    /// What two margin lines must share to be the same running element: their letters. Digits are
    /// left out because a running head often carries the page number or the year with it.
    /// </summary>
    private static string RepetitionKey(string normalised)
    {
        var sb = new System.Text.StringBuilder(normalised.Length);
        foreach (char c in normalised)
        {
            if (char.IsLetter(c)) sb.Append(c);
            else if (c == ' ' && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        string key = sb.ToString().Trim();
        return key.Count(char.IsLetter) >= 3 ? key : "";
    }

    private static bool TryParseBareNumber(string normalised, out int number)
    {
        number = 0;
        string compact = normalised.Replace(" ", "");
        return compact.Length is > 0 and <= 5 && compact.All(char.IsAsciiDigit) && int.TryParse(compact, out number);
    }

    private static bool IsPageNumberLike(string normalised, int pageIndex, int pageCount)
    {
        if (normalised.Length > 12) return false;
        var digits = new string(normalised.Where(char.IsDigit).ToArray());
        if (digits.Length == 0) return false;
        if (!int.TryParse(digits, out int n)) return false;
        // Accept the page's own number in either 0- or 1-based form, or "x of y".
        if (n == pageIndex || n == pageIndex + 1) return true;
        if (n >= 1 && n <= pageCount) return normalised.Replace(" ", "").Contains("of") || digits.Length <= 4;
        return false;
    }
}

/// <summary>
/// Turns an extraction snapshot into ordered narration units with source anchors.
/// </summary>
/// <remarks>
/// <para>
/// The whole document's eligible text is walked once, in reading order, as a single run. Sentences
/// are then cut from that run, which is what lets a sentence crossing a line, a column or a page
/// boundary keep every one of its disjoint source regions instead of being truncated at the break.
/// </para>
/// <para>
/// Prose anchors describe word fragments within a line; equation anchors retain disjoint line
/// rectangles. A sentence spanning columns never highlights a union covering the gutter.
/// </para>
/// </remarks>
public sealed class ReadingUnitBuilder
{
    /// <summary>
    /// Multiple of the line's median ink gap that marks a word space. Measured on real 9–11 pt body
    /// text: the widest intra-word gap was 1.48× the median and the narrowest word space was 2.08×,
    /// so 1.6 sits inside that separation with margin on both sides. See
    /// <see cref="SpaceGapThreshold"/>.
    /// </summary>
    public const float SpaceGapMultiple = 1.6f;

    /// <summary>Fallback space gap as a fraction of glyph height, for lines too short to measure.</summary>
    public const float SpaceGapFallbackFraction = 0.55f;

    /// <summary>
    /// Floor on the space gap as a fraction of glyph height, so a face whose glyphs touch cannot have
    /// a near-zero median that splits ordinary kerning into words.
    /// </summary>
    public const float SpaceGapMinFractionOfHeight = 0.30f;

    private readonly ReadingUnitBuilderOptions _options;

    public ReadingUnitBuilder(ReadingUnitBuilderOptions? options = null)
        => _options = options ?? ReadingUnitBuilderOptions.Default;

    /// <summary>The options this builder builds with, for <see cref="CacheKey.ForReadingUnits"/>.</summary>
    public ReadingUnitBuilderOptions Options => _options;

    /// <summary>Builds units for every page in <paramref name="snapshot"/>, in reading order.</summary>
    public IReadOnlyList<ReadingUnit> Build(ExtractionSnapshot snapshot)
        => Build(snapshot, out _);

    /// <summary>Builds units, also reporting what was excluded and why.</summary>
    public IReadOnlyList<ReadingUnit> Build(ExtractionSnapshot snapshot, out IReadOnlyList<string> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var diag = new List<string>();

        // A layout model without a reference class (Docling Heron) labels a bibliography as prose and
        // list items; without this the reference list would be read aloud. ADR-0008.
        snapshot = ReferenceSections.Apply(snapshot, out int referenceBlocks);
        if (referenceBlocks > 0)
            diag.Add($"Treated {referenceBlocks} block(s) under a References heading as the reference list.");

        var running = _options.DetectRunningElements
            ? RunningElementDetector.Detect(snapshot, _options.RunningElementMinPages)
            : [];

        // Detection decides what IS running content; the filters decide whether the reader wants it
        // suppressed. Conflating the two would make the toggles in settings inert, and a reader who
        // wants the running headers read back would have no way to ask for them.
        running = running.Where(r => r.Kind switch
        {
            RunningElementKind.RepeatedHeader => _options.Filters.ExcludeRunningHeaders,
            RunningElementKind.RepeatedFooter => _options.Filters.ExcludeFooters,
            RunningElementKind.PageNumber => _options.Filters.ExcludePageNumbers,
            _ => true,
        }).ToList();

        var runningBlockSet = running.Where(r => !r.IsLineLevel).Select(r => (r.PageIndex, r.BlockId)).ToHashSet();
        if (_options.SkipPublisherCoverPages)
        {
            foreach (int cover in PublisherCoverPages.Find(snapshot))
            {
                foreach (var block in snapshot.Page(cover)?.Blocks ?? []) runningBlockSet.Add((cover, block.BlockId));
                diag.Add($"Skipped page {cover + 1}: a publisher's download cover sheet (citation, links and view counts), not part of the article.");
            }
        }
        var contentsLines = new List<(int PageIndex, string LineId)>();
        if (_options.SkipContents)
        {
            var contents = ContentsPages.Find(snapshot);
            foreach (int index in contents)
                foreach (var block in snapshot.Page(index)?.Blocks ?? []) runningBlockSet.Add((index, block.BlockId));
            if (contents.Count > 0)
                diag.Add($"Skipped {contents.Count} page(s) of contents (titles led by dots to a page number): {string.Join(", ", contents.Select(i => i + 1))}.");
            var lists = ContentsPages.ListsByHeading(snapshot).Where(b => !contents.Contains(b.PageIndex)).ToList();
            foreach (var block in lists) runningBlockSet.Add(block);
            if (lists.Count > 0)
                diag.Add($"Skipped {lists.Count} block(s) of a list of figures, tables or contents under its heading.");
            // The entries that run on to a page of something else, too few there to be the page.
            foreach (var page in snapshot.Pages.Where(p => !contents.Contains(p.PageIndex)))
                foreach (var line in ContentsPages.LeaderLines(page)) contentsLines.Add((page.PageIndex, line.LineId));
            if (contentsLines.Count > 0)
                diag.Add($"Skipped {contentsLines.Count} line(s) of contents on other pages.");
        }
        // A reference list that is not read takes its heading with it: "References" spoken on its
        // own announced a section of which nothing followed.
        var referenceHeadings = ReferenceSections.HeadingsOfUnreadLists(snapshot,
            (page, block) => _options.Filters.Allows(block.Kind) && !runningBlockSet.Contains((page.PageIndex, block.BlockId)));
        foreach (var heading in referenceHeadings) runningBlockSet.Add(heading);
        if (referenceHeadings.Count > 0)
            diag.Add($"Skipped {referenceHeadings.Count} heading(s) of a reference list that is not read.");
        var runningLineSet = running.Where(r => r.IsLineLevel).Select(r => (r.PageIndex, r.LineId!)).ToHashSet();
        foreach (var line in contentsLines) runningLineSet.Add(line);
        if (_options.SkipAffiliations)
        {
            // The article's first page: the first with text that is not a publisher's cover sheet.
            var article = snapshot.Pages.FirstOrDefault(p => p.Lines.Count > 0
                && !p.Blocks.All(b => runningBlockSet.Contains((p.PageIndex, b.BlockId))));
            if (article is not null)
            {
                var affiliations = Affiliations.Find(snapshot, article.PageIndex);
                foreach (var line in affiliations) runningLineSet.Add(line);
                if (affiliations.Count > 0)
                    diag.Add($"Skipped {affiliations.Count} line(s) of author affiliations and correspondence address on page {article.PageIndex + 1}.");
            }
        }
        if (running.Count > 0)
            diag.Add($"Suppressed {running.Count} running header/footer/page-number line(s) across {running.Select(r => r.PageIndex).Distinct().Count()} page(s).");

        var run = BuildRun(snapshot, runningBlockSet, runningLineSet, diag);
        if (run.Glyphs.Count == 0)
        {
            diag.Add("No narratable text found. Check the extraction and the content filters before concluding the document is empty.");
            diagnostics = diag;
            return [];
        }

        var units = CutUnits(run, snapshot);
        if (_options.SkipArticleMetadata)
        {
            int before = units.Count;
            int firstPage = units.Count > 0 ? units[0].PageIndex : 0;
            units = units.Where(u => !ArticleMetadata.IsMetadata(u, firstPage)).ToList();
            if (units.Count < before)
                diag.Add($"Skipped {before - units.Count} article metadata line(s) (keywords, classification codes, article history, contact).");
        }
        diag.Add($"Built {units.Count} reading unit(s) from {run.Glyphs.Count} source character(s) " +
                 $"({units.Count(u => u.IsMaths)} mathematical).");
        diagnostics = diag;
        return units;
    }

    // ---- run construction -------------------------------------------------------------

    /// <summary>One source character pulled into the reading run, with everything needed to anchor it.</summary>
    internal readonly struct RunGlyph
    {
        public RunGlyph(char character, PageRect rect, int sourceIndex, int pageIndex, string blockId, string lineId,
                        int lineOrdinal, BlockKind kind, bool fromOcr, float lineMedianHeight, float lineBaselineY)
        {
            Character = character; Rect = rect; SourceIndex = sourceIndex; PageIndex = pageIndex;
            BlockId = blockId; LineId = lineId; LineOrdinal = lineOrdinal; Kind = kind; FromOcr = fromOcr;
            LineMedianHeight = lineMedianHeight; LineBaselineY = lineBaselineY;
            IsReal = true;
        }
        public char Character { get; }
        public PageRect Rect { get; }
        /// <summary>This character's offset in its own page's extracted text. Carried per glyph because a text layer is not contiguous: see <c>BuildRun</c>.</summary>
        public int SourceIndex { get; }
        public int PageIndex { get; }
        public string? BlockId { get; }
        public string? LineId { get; }
        public int LineOrdinal { get; }
        public BlockKind Kind { get; }
        public bool FromOcr { get; }
        public float LineMedianHeight { get; }
        public float LineBaselineY { get; }
        /// <summary>False for the newline placeholder that keeps run text and glyph lists index-aligned.</summary>
        public bool IsReal { get; }
    }

    internal sealed class ReadingRun
    {
        public System.Text.StringBuilder Text { get; } = new();
        public List<RunGlyph> Glyphs { get; } = [];
        public HashSet<int> LineBreakOffsets { get; } = [];
        /// <summary>Offset in <see cref="Text"/> where each source line's glyphs start.</summary>
        public List<(int Start, int PageIndex, string BlockId, string LineId, BlockKind Kind)> LineSpans { get; } = [];
        public string AsString() => Text.ToString();
    }

    /// <summary>A glyph that leaves ink on the page, and whether the text layer put whitespace before it.</summary>
    private readonly record struct LineGlyph(int Index, char Char, PageRect Rect, bool WhitespaceBefore);

    /// <summary>One source line with its word boundaries decided, ready to be written into the run.</summary>
    private sealed record PreparedLine(
        PageExtraction Page, ExtractedBlock Block, ExtractedLine Line, int LineIndex,
        float MedianHeight, float Baseline, List<LineGlyph> Glyphs, bool[] SpaceBefore);

    private ReadingRun BuildRun(
        ExtractionSnapshot snapshot,
        HashSet<(int PageIndex, string BlockId)> runningBlockSet,
        HashSet<(int PageIndex, string LineId)> runningLineSet,
        List<string> diag)
    {
        if (_options.SkipMarginStamps)
        {
            var stamps = MarginStamps.Find(snapshot);
            foreach (var stamp in stamps) runningBlockSet.Add(stamp);
            if (stamps.Count > 0)
                diag.Add($"Skipped {stamps.Count} block(s) set sideways in a margin (an archive's or a journal's stamp), not part of the text.");
        }
        int droppedFiltered = 0, droppedDuplicateOcr = 0, droppedRunning = 0;
        var prepared = new List<PreparedLine>();

        // Pass one: for every narratable line, collect the glyphs and decide where the words end.
        foreach (var page in snapshot.Pages.OrderBy(p => p.PageIndex))
        {
            var charRects = BuildCharRectLookup(page);
            var held = GlyphsInALine(page, charRects);
            var nativeLines = page.Lines.Where(l => !l.FromOcr).ToList();
            bool trustTextLayer = TextLayerSpacesAgreeWithGeometry(page, charRects, held);

            foreach (var block in page.OrderedBlocks)
            {
                if (!_options.Filters.Allows(block.Kind)) { droppedFiltered++; continue; }
                if (runningBlockSet.Contains((page.PageIndex, block.BlockId))) { droppedRunning++; continue; }
                if (block.Kind is BlockKind.Figure or BlockKind.Chart or BlockKind.Decoration)
                {
                    // A figure has no text of its own. Its caption is a separate block and is
                    // filtered on its own merits; inventing a description here would not be faithful.
                    continue;
                }

                foreach (int lineIndex in block.LineIndices.OrderBy(i => i))
                {
                    if (lineIndex < 0 || lineIndex >= page.Lines.Count) continue;
                    var line = page.Lines[lineIndex];

                    // Running headers and footers are suppressed per line, because on a sparse page a
                    // model-free analyzer merges them into the body block and block-level suppression
                    // would either miss them or throw the body away with them.
                    if (runningLineSet.Contains((page.PageIndex, line.LineId))) { droppedRunning++; continue; }

                    // Mixed-content guard: an OCR line that sits on top of native text would be
                    // narrated twice. The native layer wins because it is exact.
                    if (line.FromOcr && nativeLines.Any(n => Overlaps(n.Rect, line.Rect, 0.5)))
                    {
                        droppedDuplicateOcr++;
                        continue;
                    }

                    var glyphs = MarkingGlyphs(page, charRects, held, lineIndex);
                    if (glyphs.Count == 0) continue;
                    float median = MedianGlyphHeight(page, charRects, held, lineIndex);
                    prepared.Add(new PreparedLine(page, block, line, lineIndex, median, line.Rect.Bottom, glyphs,
                        DecideSpaces(glyphs, median, line.FromOcr, trustTextLayer)));
                }
            }
        }

        // Between the passes: glyphs the text layer returned without a Unicode value are identified
        // from the whole document at once, because one occurrence proves nothing and fifty do.
        var ligatures = UnmappedGlyphResolver.Infer(prepared.SelectMany(TokensWithUnmappedGlyphs));
        if (ligatures.Count > 0)
            diag.Add($"Identified {ligatures.Count} ligature glyph(s) the PDF text layer left unmapped: " +
                     string.Join(", ", ligatures.Values.OrderBy(v => v, StringComparer.Ordinal)) + ".");

        // Pass two: write the run.
        var run = new ReadingRun();
        foreach (var p in prepared)
        {
            int lineStart = run.Text.Length;
            bool emittedAny = false, pendingSpace = false;
            int lastIndex = p.Glyphs[0].Index;

            for (int gi = 0; gi < p.Glyphs.Count; gi++)
            {
                var g = p.Glyphs[gi];
                if (gi > 0 && p.SpaceBefore[gi]) pendingSpace = true;

                string? expansion = null;
                if (IsLineEndHyphen(p, gi))
                {
                    // Restored as a real hyphen so dehyphenation can rejoin the word across the break.
                    expansion = "-";
                }
                else if (UnmappedGlyphResolver.IsUnmapped(g.Char))
                {
                    if (!(ligatures.TryGetValue(g.Char, out expansion) && SitsInsideAWord(p, gi)))
                    {
                        // Unidentified: usually a symbol from a mathematical font. It is not spoken,
                        // and it separates what stands on either side of it, as it does on the page.
                        pendingSpace = true;
                        continue;
                    }
                }

                if (pendingSpace && emittedAny)
                {
                    // A synthesised space: no box of its own, so it inherits the preceding glyph's
                    // source offset and contributes no highlight geometry.
                    run.Text.Append(' ');
                    run.Glyphs.Add(new RunGlyph(' ', default, lastIndex, p.Page.PageIndex,
                        p.Block.BlockId, p.Line.LineId, p.LineIndex, p.Block.Kind, p.Line.FromOcr, p.MedianHeight, p.Baseline));
                }
                pendingSpace = false;

                // A ligature becomes its letters. They share the glyph's box and source offset, so the
                // word still highlights as one piece and still maps back to one place in the PDF.
                foreach (char ch in expansion ?? g.Char.ToString())
                {
                    run.Text.Append(ch);
                    run.Glyphs.Add(new RunGlyph(ch, g.Rect, g.Index, p.Page.PageIndex, p.Block.BlockId, p.Line.LineId,
                        p.LineIndex, p.Block.Kind, p.Line.FromOcr, p.MedianHeight, p.Baseline));
                }
                emittedAny = true;
                lastIndex = g.Index;
            }
            if (!emittedAny) continue;

            run.LineSpans.Add((lineStart, p.Page.PageIndex, p.Block.BlockId, p.Line.LineId, p.Block.Kind));
            // Mark the break so dehyphenation only joins words across a real line boundary.
            run.LineBreakOffsets.Add(run.Text.Length);
            run.Text.Append('\n');
            run.Glyphs.Add(default); // placeholder keeps Text and Glyphs index-aligned
        }

        if (droppedFiltered > 0) diag.Add($"Skipped {droppedFiltered} block(s) excluded by the content filters.");
        if (droppedRunning > 0) diag.Add($"Skipped {droppedRunning} running header/footer/page-number element(s).");
        if (droppedDuplicateOcr > 0) diag.Add($"Dropped {droppedDuplicateOcr} OCR line(s) that overlapped native text, so nothing is narrated twice.");
        return run;
    }

    private static Dictionary<int, PageRect> BuildCharRectLookup(PageExtraction page)
    {
        var map = new Dictionary<int, PageRect>(page.Chars.Count);
        foreach (var c in page.Chars)
            if (!map.ContainsKey(c.Index)) map[c.Index] = c.Rect;
        return map;
    }

    // ---- word boundaries ---------------------------------------------------------------

    /// <summary>
    /// Share of a line's glyph pairs that may carry text-layer whitespace before that whitespace
    /// stops being believable. A layer with a space between most letters is the phantom-character
    /// case, not a line of one-letter words.
    /// </summary>
    public const float MaxWhitespacePairShare = 0.45f;

    /// <summary>
    /// Share of a page's text-layer spaces that must coincide with a visible gap for the layer's
    /// spacing to be trusted on that page.
    /// </summary>
    public const float MinWhitespaceAgreement = 0.75f;

    /// <summary>
    /// Without text-layer whitespace, how many times the geometric threshold a gap must reach to be
    /// taken as a word space on a page whose text layer is otherwise trusted.
    /// </summary>
    public const float UnmarkedGapMultiple = 2.5f;

    /// <summary>
    /// A gap of this many glyph heights is a space whatever the line's other gaps are. The threshold
    /// is a multiple of the line's median gap, and on a table's header row ("ITEMS 1 2 3 4 5 6") most
    /// gaps are between cells, so none reached it and the row read "ITEMS123456".
    /// </summary>
    public const float CertainSpaceHeights = 1.5f;

    /// <summary>A backwards jump of this many glyph heights is a wrapped line, not kerning.</summary>
    public const float WrapJumpHeights = 2.0f;

    /// <summary>The line's glyphs that leave ink, in text order, noting text-layer whitespace between them.</summary>
    /// <summary>
    /// The glyphs some line stands around: the glyph is in the line's range and its middle is in the
    /// line's rectangle.
    /// </summary>
    /// <remarks>
    /// A line's range runs from the first to the last character standing in its rectangle, so where
    /// the text layer's order is not the page's it takes in characters of other lines. In a display
    /// with scripts the lines' ranges nest ("X∞ k=1 …" holding the "k=1" line below it), and every
    /// line inside was read again; one PDF keeps an equation's text after the page's prose, and the
    /// line holding its equation number ran over all the prose between, 4,110 characters in one
    /// passage. A line therefore leaves out a glyph outside its rectangle that another line stands
    /// around. It keeps every glyph inside its own rectangle (taking those too lost the end of a
    /// caption beside a second table), and a glyph no line stands around (a script set above its
    /// line's box) stays with the line whose range has it, as before.
    /// </remarks>
    private static HashSet<int> GlyphsInALine(PageExtraction page, Dictionary<int, PageRect> charRects)
    {
        var held = new HashSet<int>();
        foreach (var line in page.Lines)
            for (int ci = Math.Max(0, line.Text.Start); ci < line.Text.End && ci < page.Text.Length; ci++)
                if (charRects.TryGetValue(ci, out var r) && !r.IsEmpty && StandsIn(line.Rect, r)) held.Add(ci);
        return held;
    }

    private static bool StandsIn(PageRect line, PageRect glyph)
    {
        float mx = (glyph.Left + glyph.Right) / 2f, my = (glyph.Top + glyph.Bottom) / 2f;
        return mx >= line.Left - LineSlack && mx <= line.Right + LineSlack && my >= line.Top - LineSlack && my <= line.Bottom + LineSlack;
    }

    /// <summary>Points a glyph's middle may stand outside its line's rectangle: rounding, not layout.</summary>
    private const float LineSlack = 0.5f;

    private static bool BelongsElsewhere(HashSet<int> held, ExtractedLine line, int ci, PageRect glyph)
        => held.Contains(ci) && !StandsIn(line.Rect, glyph);

    private static List<LineGlyph> MarkingGlyphs(PageExtraction page, Dictionary<int, PageRect> charRects, HashSet<int> held, int lineIndex)
    {
        var glyphs = new List<LineGlyph>();
        bool whitespaceSeen = false;
        var lineRange = page.Lines[lineIndex].Text;
        for (int ci = Math.Max(0, lineRange.Start); ci < lineRange.End && ci < page.Text.Length; ci++)
        {
            char ch = page.Text[ci];
            if (char.IsWhiteSpace(ch)) { whitespaceSeen = true; continue; }
            if (!charRects.TryGetValue(ci, out var rect) || rect.IsEmpty) continue;   // non-marking
            if (BelongsElsewhere(held, page.Lines[lineIndex], ci, rect)) continue;
            glyphs.Add(new LineGlyph(ci, ch, rect, glyphs.Count > 0 && whitespaceSeen));
            whitespaceSeen = false;
        }
        return glyphs;
    }

    /// <summary>The direction a line's glyphs advance in. Text is not always set left to right.</summary>
    private enum RunAxis { Right, Left, Down, Up }

    private static RunAxis DominantAxis(IReadOnlyList<LineGlyph> glyphs)
    {
        if (glyphs.Count < 3) return RunAxis.Right;
        var dx = new List<float>(glyphs.Count - 1);
        var dy = new List<float>(glyphs.Count - 1);
        for (int i = 1; i < glyphs.Count; i++)
        {
            dx.Add(glyphs[i].Rect.MidX - glyphs[i - 1].Rect.MidX);
            dy.Add(glyphs[i].Rect.MidY - glyphs[i - 1].Rect.MidY);
        }
        dx.Sort(); dy.Sort();
        // The median step, so the one large jump at a wrap does not outvote the whole line.
        float mx = dx[dx.Count / 2], my = dy[dy.Count / 2];
        if (Math.Abs(my) > Math.Abs(mx)) return my > 0 ? RunAxis.Down : RunAxis.Up;
        return mx < 0 ? RunAxis.Left : RunAxis.Right;
    }

    /// <summary>Where a glyph starts along the reading direction.</summary>
    private static float Leading(PageRect r, RunAxis axis) => axis switch
    {
        RunAxis.Left => -r.Right, RunAxis.Down => r.Top, RunAxis.Up => -r.Bottom, _ => r.Left,
    };

    /// <summary>Where a glyph ends along the reading direction.</summary>
    private static float Trailing(PageRect r, RunAxis axis) => axis switch
    {
        RunAxis.Left => -r.Left, RunAxis.Down => r.Bottom, RunAxis.Up => -r.Top, _ => r.Right,
    };

    /// <summary>Ink-to-ink gap before each glyph along the reading direction. Index 0 is unused.</summary>
    private static float[] GapsAlong(IReadOnlyList<LineGlyph> glyphs, RunAxis axis)
    {
        var gaps = new float[glyphs.Count];
        for (int i = 1; i < glyphs.Count; i++)
            gaps[i] = Leading(glyphs[i].Rect, axis) - Trailing(glyphs[i - 1].Rect, axis);
        return gaps;
    }

    /// <summary>Glyph size across the reading direction: height for horizontal text, width for rotated text.</summary>
    private static float CrossSize(IReadOnlyList<LineGlyph> glyphs, RunAxis axis, float medianHeight)
    {
        if (axis is RunAxis.Right or RunAxis.Left) return medianHeight;
        var widths = glyphs.Select(g => g.Rect.Width).Where(w => w > 0).OrderBy(w => w).ToList();
        return widths.Count == 0 ? medianHeight : widths[widths.Count / 2];
    }

    /// <summary>
    /// Decides, for each glyph, whether a word space precedes it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two sources of evidence, neither sufficient alone. The text layer's own whitespace is usually
    /// right, because the PDF library places it from font metrics this code cannot see — but not
    /// always: one real producer embedded " \n" inside words, so a line read back as "Alp \nh \na
    /// o \nn..." (ADR-0005). Ink gaps cannot be faked, but a glyph box excludes side bearings, so
    /// gaps mislead in both directions: a tabular "1" has enough white around it to look like a
    /// space, and an "f" overhangs far enough to hide one.
    /// </para>
    /// <para>
    /// So geometry is used to check the text layer rather than to replace it. Where a page's
    /// text-layer spaces coincide with visible gaps, they are taken as the word boundaries and the
    /// gaps only confirm them. Where they do not, the page falls back to gaps alone. Measured on a
    /// 27-page typeset paper against an independent extractor's tokens: gaps alone scored F1 0.80
    /// (0.46 on tokens containing digits), this rule 0.85 (0.66); "2017" stopped being read as
    /// "201 7" and "of the" stopped being read as "ofthe".
    /// </para>
    /// <para>
    /// OCR text carries the recogniser's own spaces and character boxes that are estimates, not ink,
    /// so there the text is believed outright.
    /// </para>
    /// </remarks>
    private static bool[] DecideSpaces(List<LineGlyph> glyphs, float medianHeight, bool fromOcr, bool trustTextLayer)
    {
        var space = new bool[glyphs.Count];
        if (glyphs.Count < 2) return space;

        int marked = 0;
        for (int i = 1; i < glyphs.Count; i++) if (glyphs[i].WhitespaceBefore) marked++;

        if (fromOcr && marked > 0)
        {
            for (int i = 1; i < glyphs.Count; i++) space[i] = glyphs[i].WhitespaceBefore;
            return space;
        }

        var axis = DominantAxis(glyphs);
        float size = CrossSize(glyphs, axis, medianHeight);
        var gaps = GapsAlong(glyphs, axis);
        float threshold = SpaceGapThreshold(gaps, size);
        bool believeLayer = trustTextLayer && !fromOcr && marked < MaxWhitespacePairShare * (glyphs.Count - 1);

        for (int i = 1; i < glyphs.Count; i++)
        {
            // The two halves of a character beyond U+FFFF (maths italics, "𝑀") are two glyphs with
            // the one box, so the second starts a whole glyph back from where the first ends: a
            // wide letter on a line of small ones looked like a wrap and was split in two.
            if (IsSecondHalf(glyphs, i)) continue;
            float gap = gaps[i];
            // A merged line that wraps: the next glyph starts a whole line back from the last.
            bool wrapped = gap < -WrapJumpHeights * size;
            space[i] = wrapped || (believeLayer
                ? (glyphs[i].WhitespaceBefore && gap > 0) || gap > UnmarkedGapMultiple * threshold
                : gap > Math.Min(threshold, CertainSpaceHeights * size));
        }
        return space;
    }

    private static bool IsSecondHalf(List<LineGlyph> glyphs, int i)
        => char.IsLowSurrogate(glyphs[i].Char) && char.IsHighSurrogate(glyphs[i - 1].Char) && glyphs[i].Index == glyphs[i - 1].Index + 1;

    /// <summary>
    /// Whether this page's text-layer whitespace falls where the glyphs actually part.
    /// </summary>
    private static bool TextLayerSpacesAgreeWithGeometry(PageExtraction page, Dictionary<int, PageRect> charRects, HashSet<int> held)
    {
        int marked = 0, markedWithGap = 0, unmarked = 0;
        for (int li = 0; li < page.Lines.Count; li++)
        {
            if (page.Lines[li].FromOcr) continue;
            var glyphs = MarkingGlyphs(page, charRects, held, li);
            if (glyphs.Count < 2) continue;
            var axis = DominantAxis(glyphs);
            float size = CrossSize(glyphs, axis, MedianGlyphHeight(page, charRects, held, li));
            var gaps = GapsAlong(glyphs, axis);
            float threshold = SpaceGapThreshold(gaps, size);
            for (int i = 1; i < glyphs.Count; i++)
            {
                if (!glyphs[i].WhitespaceBefore) { unmarked++; continue; }
                marked++;
                if (gaps[i] > 0.5f * threshold || gaps[i] < -WrapJumpHeights * size) markedWithGap++;
            }
        }
        return marked >= 5
            && markedWithGap >= MinWhitespaceAgreement * marked
            && marked < MaxWhitespacePairShare * (marked + unmarked);
    }

    /// <summary>The document's tokens that still contain an unmapped glyph, for <see cref="UnmappedGlyphResolver"/>.</summary>
    private static IEnumerable<string> TokensWithUnmappedGlyphs(PreparedLine line)
    {
        var token = new System.Text.StringBuilder();
        bool unmapped = false;
        for (int i = 0; i < line.Glyphs.Count; i++)
        {
            if (i > 0 && line.SpaceBefore[i])
            {
                if (unmapped) yield return token.ToString();
                token.Clear();
                unmapped = false;
            }
            if (IsLineEndHyphen(line, i)) { token.Append('-'); continue; }
            token.Append(line.Glyphs[i].Char);
            unmapped |= UnmappedGlyphResolver.IsUnmapped(line.Glyphs[i].Char);
        }
        if (unmapped) yield return token.ToString();
    }

    /// <summary>
    /// PDFium reports a hyphen that ends a line as U+0002 rather than as a hyphen.
    /// </summary>
    /// <remarks>
    /// The same value is, in some fonts, the character code of a ligature (the paper this was
    /// measured on encodes "fi" at 2), so position decides: last on its line and attached to a
    /// letter, it is the hyphen marker. Reading it as the ligature turned "time-" at a line end into
    /// "timefi"; dropping it, as before, left "vari ance" where the page has "variance".
    /// </remarks>
    private const char PdfiumLineEndHyphen = '\u0002';

    private static bool IsLineEndHyphen(PreparedLine line, int index)
        => line.Glyphs[index].Char == PdfiumLineEndHyphen
           && index == line.Glyphs.Count - 1
           && index > 0 && !line.SpaceBefore[index] && char.IsLetter(line.Glyphs[index - 1].Char);

    /// <summary>True when the glyph touches a letter of the same word on either side.</summary>
    private static bool SitsInsideAWord(PreparedLine line, int index)
    {
        bool before = index > 0 && !line.SpaceBefore[index] && char.IsLetter(line.Glyphs[index - 1].Char);
        bool after = index + 1 < line.Glyphs.Count && !line.SpaceBefore[index + 1] && char.IsLetter(line.Glyphs[index + 1].Char);
        return before || after;
    }

    /// <summary>
    /// The ink-to-ink gap above which two consecutive glyphs are taken to be separated by a word
    /// space when geometry is the only evidence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Measured, not assumed. On a real 11 pt body line the gaps between letters inside a word topped
    /// out at 2.07 pt while every one of the five word boundaries was at least 3.88 pt — a clean
    /// 1.85× separation with nothing in between. A multiple of the line's own median gap sits inside
    /// that separation and adapts to face, size and tracking.
    /// </para>
    /// <para>
    /// Two things this must not be. Not the <i>advance</i> (left edge to left edge): that is
    /// confounded by glyph width, and on the same line a genuine space measured 7.4 pt while the
    /// non-space pair "mn" measured 10.0 pt, so no threshold separates them. Not a fraction of the
    /// type size either: a glyph box is tight around the ink and excludes side bearings, so the
    /// letter-to-letter gap inside a word routinely exceeds a fifth of an em.
    /// </para>
    /// <para>
    /// Missing a space joins two words, which costs a stumble in the audio. Inventing one splits a
    /// word, which puts a word in the narration that is not in the document. The multiplier is set
    /// towards the joining error for that reason.
    /// </para>
    /// </remarks>
    /// <param name="gaps">Gap before each glyph; index 0 is unused.</param>
    private static float SpaceGapThreshold(float[] gaps, float glyphSize)
    {
        if (gaps.Length < 4 || glyphSize <= 0f)
            return Math.Max(1.0f, glyphSize * SpaceGapFallbackFraction);

        var sorted = new float[gaps.Length - 1];
        Array.Copy(gaps, 1, sorted, 0, sorted.Length);
        Array.Sort(sorted);
        float median = sorted[sorted.Length / 2];

        // A floor keeps a face whose glyphs touch (median gap near zero) from splitting on kerning.
        return Math.Max(median * SpaceGapMultiple, glyphSize * SpaceGapMinFractionOfHeight);
    }

    private static float MedianGlyphHeight(PageExtraction page, Dictionary<int, PageRect> charRects, HashSet<int> held, int lineIndex)
    {
        var heights = new List<float>();
        var line = page.Lines[lineIndex];
        for (int i = line.Text.Start; i < line.Text.End; i++)
            if (charRects.TryGetValue(i, out var r) && r.Height > 0 && !BelongsElsewhere(held, line, i, r)) heights.Add(r.Height);
        // A line with no glyph geometry at all still needs a scale for script-size cues; fall back to
        // the line's own height so the ratio test is meaningful rather than dividing by zero.
        if (heights.Count == 0) return line.Rect.Height > 0 ? line.Rect.Height : 10f;
        heights.Sort();
        return heights[heights.Count / 2];
    }

    private static bool Overlaps(PageRect a, PageRect b, double minFraction)
    {
        if (a.IsEmpty || b.IsEmpty) return false;
        float ix = Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left));
        float iy = Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));
        double inter = ix * iy;
        double smaller = Math.Min(a.Area, b.Area);
        return smaller > 0 && inter / smaller >= minFraction;
    }

    // ---- unit cutting ------------------------------------------------------------------

    // Inline maths detected in the run being cut, in run offsets. Filled while regions are
    // classified, read when the prose units around it are made.
    private readonly List<TextRange> _detectedInlineMaths = [];
    private readonly List<ScriptSpan> _detectedScripts = [];

    private IReadOnlyList<ReadingUnit> CutUnits(ReadingRun run, ExtractionSnapshot snapshot)
    {
        _detectedInlineMaths.Clear();
        _detectedScripts.Clear();
        string text = run.AsString();
        var units = new List<ReadingUnit>();
        int unitSeq = 0;

        // Classify the run into contiguous regions: display maths, inline maths, or prose.
        foreach (var region in ClassifyRegions(run, text, snapshot))
        {
            if (region.Kind is ReadingUnitKind.DisplayMath or ReadingUnitKind.InlineMath)
            {
                units.Add(MakeUnit(run, text, region.Range, region.Kind, ref unitSeq, snapshot));
                continue;
            }

            // A heading, caption or footnote never shares a unit with the paragraph beside it, even
            // when no full stop separates them: "2. The model In this article…" read as one sentence
            // and gave the paragraph the heading's kind. A change of block kind is a hard boundary;
            // a paragraph that merely continues into another block (next column, next page) is not.
            foreach (var part in SplitAtKindChanges(run, text, region.Range))
            {
                // A table or algorithm is shown, not read: one unit over the whole block, which the
                // planner turns into an announcement. Sentence-splitting a table made its cells
                // into dozens of "sentences" of numbers.
                var partKind = ClassifyProse(run, part);
                if (partKind is ReadingUnitKind.Table or ReadingUnitKind.Algorithm)
                {
                    units.Add(MakeUnit(run, text, part, partKind, ref unitSeq, snapshot));
                    continue;
                }
                string prose = text.Substring(part.Start, part.Length);
                foreach (var sentence in SplitProse(prose, part.Start, text))
                {
                    var kind = ClassifyProse(run, sentence);
                    foreach (var piece in EnforceMaxLength(sentence, text))
                    {
                        var unit = MakeUnit(run, text, piece, kind, ref unitSeq, snapshot);
                        units.Add(HasInlineMaths(run, text, piece) ? unit with { ContainsMaths = true } : unit);
                    }
                }
            }
        }
        return units;
    }

    private bool HasInlineMaths(ReadingRun run, string text, TextRange piece)
        => _detectedInlineMaths.Any(m => m.Overlaps(piece))
           || run.LineSpans.Any(s => s.Kind == BlockKind.InlineMath && s.Start >= piece.Start && s.Start < piece.End)
           || LooksMathematical(text.AsSpan(piece.Start, Math.Min(piece.Length, text.Length - piece.Start)));

    /// <summary>
    /// A text cue for maths the glyph detector misses: a relation or operator sign, or a Greek
    /// letter, inside a sentence. Prose uses neither ("E(yt|Ft−1) = 0", "variance σ²").
    /// </summary>
    internal static bool LooksMathematical(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            // Maths italics (U+1D400–U+1D7FF arrive as surrogate pairs) and letterlike symbols such as ℎ.
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
                && MathsLetters.IsStyled(char.ConvertToUtf32(c, text[i + 1])))
                return true;
            if (MathsLetters.IsStyled(c)) return true;
            if (c is '=' or '<' or '>' or '≤' or '≥' or '≠' or '∼' or '≈' or '≡' or '∈' or '∉' or '⊂' or '⊆'
                or '∑' or '∏' or '∫' or '√' or '∞' or '±' or '×' or '∂' or '∇' or '→' or '↦')
                return true;
            if (c is >= 'α' and <= 'ω' or >= 'Α' and <= 'Ω') return true;
            // A letter standing alone under a maths accent, as a text layer gives \hat{y}: "yˆ",
            // "ϕˆ". Only the spacing accents: a combining one over a lone letter is a word ("à").
            if (c is 'ˆ' or '˜' or '¯' or '˙' or 'ˇ' && i > 0 && char.IsLetter(text[i - 1])
                && (i == 1 || !char.IsLetter(text[i - 2])))
                return true;
        }
        // An index set solid with its symbol, "Yt+h": no sign above, but not a word either.
        return CompactMaths.In(text);
    }

    private static IEnumerable<TextRange> SplitAtKindChanges(ReadingRun run, string text, TextRange range)
    {
        int start = range.Start;
        BlockKind? previous = null;
        string? previousBlock = null;
        var linesPerBlock = run.LineSpans.GroupBy(s => s.BlockId).ToDictionary(g => g.Key, g => g.Count());
        foreach (var span in run.LineSpans)
        {
            if (span.Start >= range.End) break;
            bool kindChanged = previous is { } kind && kind != span.Kind;
            // Two blocks of the same kind: a paragraph flowing into the next column ends mid-sentence
            // (a lowercase word, a comma). A keywords line, a classification code or a finished
            // sentence does not, and the next block starting with a capital is a new start.
            // A one-line block (a keywords line, a label) is an item of its own as well.
            bool blockEnded = previousBlock is not null && previousBlock != span.BlockId
                && (EndsFinished(text, span.Start) || linesPerBlock.GetValueOrDefault(previousBlock) == 1)
                && StartsWithCapital(text, span.Start);
            if (span.Start > range.Start && span.Start > start && (kindChanged || blockEnded))
            {
                yield return TextRange.FromBounds(start, span.Start);
                start = span.Start;
            }
            previous = span.Kind;
            previousBlock = span.BlockId;
        }
        if (range.End > start) yield return TextRange.FromBounds(start, range.End);
    }

    private static bool EndsFinished(string text, int before)
    {
        int i = before - 1;
        while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
        if (i < 0) return false;
        char c = text[i];
        return !(char.IsLower(c) || c is ',' or ';' or ':' or '-' or '–' or '(' or '“' or '"');
    }

    private static bool StartsWithCapital(string text, int at)
    {
        int i = at;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        return i < text.Length && char.IsUpper(text[i]);
    }

    private IReadOnlyList<TextRange> SplitProse(string prose, int offsetInRun, string runText)
    {
        var local = SentenceSplitter.Split(prose);
        return local.Select(r => new TextRange(r.Start + offsetInRun, r.Length)).ToList();
    }

    private IEnumerable<TextRange> EnforceMaxLength(TextRange range, string text)
    {
        if (range.Length <= _options.MaxUnitChars) { yield return range; yield break; }

        // Split at clause boundaries so a long sentence still narrates naturally, and so a highlight
        // at high magnification covers something the reader can take in.
        int cursor = range.Start;
        while (cursor < range.End)
        {
            int take = Math.Min(_options.MaxUnitChars, range.End - cursor);
            int cut = cursor + take;
            if (cut < range.End)
            {
                int clause = LastClauseBoundary(text, cursor, cut);
                if (clause > cursor) cut = clause + 1;
            }
            yield return TextRange.FromBounds(cursor, Math.Min(cut, range.End));
            cursor = Math.Min(cut, range.End);
        }
    }

    private static int LastClauseBoundary(string text, int from, int to)
    {
        for (int i = to - 1; i > from + (to - from) / 2; i--)
        {
            char c = text[i];
            if ((c is ',' or ';' or ':' or '—' || c == '-') && i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]))
                return i;
        }
        for (int i = to - 1; i > from; i--) if (char.IsWhiteSpace(text[i])) return i;
        return -1;
    }

    private static ReadingUnitKind ClassifyProse(ReadingRun run, TextRange range)
    {
        // The block role of the unit's first real glyph decides its kind. A unit never spans block
        // kinds, so one lookup is enough and a loop would only suggest otherwise.
        for (int i = range.Start; i < Math.Min(range.End, run.Glyphs.Count); i++)
        {
            var g = run.Glyphs[i];
            if (!g.IsReal) continue;
            return g.Kind switch
            {
                BlockKind.Title => ReadingUnitKind.Title,
                BlockKind.Heading => ReadingUnitKind.Heading,
                BlockKind.Caption => ReadingUnitKind.Caption,
                BlockKind.Footnote => ReadingUnitKind.Footnote,
                BlockKind.Reference => ReadingUnitKind.Reference,
                BlockKind.Algorithm => ReadingUnitKind.Algorithm,
                BlockKind.Table => ReadingUnitKind.Table,
                _ => ReadingUnitKind.Prose,
            };
        }
        return ReadingUnitKind.Prose;
    }

    private IEnumerable<(TextRange Range, ReadingUnitKind Kind)> ClassifyRegions(ReadingRun run, string text, ExtractionSnapshot snapshot)
    {
        var overrides = _options.Overrides ?? [];
        int cursor = 0;

        // Display maths blocks are whole regions: never sentence-split an equation.
        var displayRanges = new List<TextRange>();
        var displayBlocks = new List<string>();
        bool modelRoles = snapshot.HasSemanticRoles;   // scans every block: once, not per line
        foreach (var span in run.LineSpans)
        {
            int end = NextSpanStart(run, span.Start);
            bool isDisplay = span.Kind == BlockKind.DisplayMath;
            // With a layout model the model's formula class decides. The geometric fallback exists
            // for the model-free analyzer, which labels everything Text; run on a model's Text
            // blocks it turned prose lines carrying a symbol or two into "equations".
            if (!isDisplay && !modelRoles && span.Kind is BlockKind.Unknown or BlockKind.Text)
            {
                // A model-free extraction gives every block the same role, so geometry decides: a
                // short block carrying operators and sub/superscripts is a display equation.
                var real = RealGlyphs(run, span.Start, end);
                var rects = real.Where(g => !g.Rect.IsEmpty).Select(g => g.Rect).ToList();
                var bbox = PageRect.UnionAll(rects);
                double pageHeight = snapshot.Page(span.PageIndex)?.PageHeight ?? 792;
                isDisplay = bbox is { } b && MathsRegionDetector.IsDisplayMathsBlock(
                    span.Kind, b, pageHeight, ToCues(real), _options.MathsOptions);
            }
            if (!isDisplay) continue;
            // The lines of one display block are one equation: a summation's limits sit on lines of
            // their own and were read as fragments ("r", "l = 1") either side of it.
            var range = TextRange.FromBounds(span.Start, end);
            if (displayRanges.Count > 0 && displayBlocks[^1] == span.BlockId && displayRanges[^1].End == range.Start)
                displayRanges[^1] = TextRange.FromBounds(displayRanges[^1].Start, range.End);
            else
            {
                displayRanges.Add(range);
                displayBlocks.Add(span.BlockId);
            }
        }

        // Manual overrides win over both detection paths, and "restore prose" removes a detection.
        foreach (var o in overrides)
        {
            foreach (var span in run.LineSpans)
            {
                int end = NextSpanStart(run, span.Start);
                var r = TextRange.FromBounds(span.Start, end);
                var rects = RealGlyphs(run, span.Start, end)
                    .Where(g => g.PageIndex == o.PageIndex && !g.Rect.IsEmpty).Select(g => g.Rect).ToList();
                if (rects.Count == 0) continue;
                if (PageRect.UnionAll(rects) is not { } bbox) continue;
                if (!o.Contains(o.PageIndex, bbox)) continue;
                if (o.TreatAsMaths) displayRanges.Add(r);
                else
                {
                    // The lines of a display block were merged into one range above, so a line
                    // rarely equals a range: take the line out of every range it falls in.
                    for (int k = displayRanges.Count - 1; k >= 0; k--)
                    {
                        var d = displayRanges[k];
                        if (d.End <= r.Start || d.Start >= r.End) continue;
                        displayRanges.RemoveAt(k);
                        if (r.End < d.End) displayRanges.Insert(k, TextRange.FromBounds(r.End, d.End));
                        if (d.Start < r.Start) displayRanges.Insert(k, TextRange.FromBounds(d.Start, r.Start));
                    }
                }
            }
        }

        displayRanges = displayRanges.Distinct().OrderBy(r => r.Start).ToList();
        // Remove overlaps, keeping the earlier classification.
        var cleaned = new List<TextRange>();
        foreach (var r in displayRanges)
        {
            if (cleaned.Count > 0 && r.Start < cleaned[^1].End) continue;
            cleaned.Add(r);
        }

        foreach (var d in cleaned)
        {
            if (d.Start > cursor) foreach (var p in ProseAndInline(cursor, d.Start, run, text)) yield return p;
            yield return (d, ReadingUnitKind.DisplayMath);
            cursor = Math.Max(cursor, d.End);
        }
        if (cursor < text.Length)
            foreach (var p in ProseAndInline(cursor, text.Length, run, text)) yield return p;
    }

    /// <summary>The real glyphs (placeholders excluded) of a run range.</summary>
    private static List<RunGlyph> RealGlyphs(ReadingRun run, int from, int to)
    {
        var list = new List<RunGlyph>();
        for (int i = from; i < to && i < run.Glyphs.Count; i++)
            if (run.Glyphs[i].IsReal) list.Add(run.Glyphs[i]);
        return list;
    }

    private static List<GlyphCue> ToCues(List<RunGlyph> glyphs)
        => glyphs.Select(g => new GlyphCue(g.Character, g.Rect, g.LineMedianHeight, g.LineBaselineY)).ToList();

    private IEnumerable<(TextRange, ReadingUnitKind)> ProseAndInline(int from, int to, ReadingRun run, string text)
    {
        if (to <= from) yield break;
        var slice = text.Substring(from, to - from);
        var glyphs = GlyphsFor(text, run, from, to);
        IReadOnlyList<TextRange> inline = glyphs.Count == slice.Length
            ? MathsRegionDetector.DetectInline(slice, glyphs, _options.MathsOptions)
            : MathsRegionDetector.DetectInline(slice, null, _options.MathsOptions);
        if (glyphs.Count == slice.Length && _options.MathsOptions.UseScriptSizeCues)
            foreach (var script in MathsRegionDetector.FindScripts(slice, glyphs))
                _detectedScripts.Add(script with { Range = new TextRange(from + script.Range.Start, script.Range.Length) });

        // Apply manual overrides to inline detection too.
        var forcedMaths = new List<TextRange>();
        var forcedProse = new List<TextRange>();
        foreach (var o in _options.Overrides ?? [])
        {
            for (int i = from; i < to; i++)
            {
                if (i >= run.Glyphs.Count) break;
                var g = run.Glyphs[i];
                if (g.PageIndex != o.PageIndex || g.Rect.IsEmpty) continue;
                if (!o.Contains(o.PageIndex, g.Rect)) continue;
                (o.TreatAsMaths ? forcedMaths : forcedProse).Add(new TextRange(i - from, 1));
            }
        }

        // One sorted pass over the union of detected and forced ranges. Forced ranges arrive one
        // per glyph and may sit left of (or inside) a detected range; emitting them in a second
        // pass after the detected ones duplicated their text as out-of-order 1-char units.
        // Merging overlapping/adjacent ranges coalesces the per-glyph forced ranges, and the
        // cursor clip guarantees every character is emitted exactly once, in reading order.
        // Detected inline maths no longer becomes a unit of its own: it marks the sentence around it
        // (see ReadingUnit.ContainsMaths). Only a reader's explicit "treat as maths" cuts a region out.
        foreach (var m in inline)
        {
            if (forcedProse.Any(p => p.Overlaps(m))) continue;
            _detectedInlineMaths.Add(new TextRange(from + m.Start, m.Length));
        }
        var mathsRanges = new List<TextRange>(forcedMaths);
        mathsRanges.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        var merged = new List<TextRange>();
        foreach (var r in mathsRanges)
        {
            if (r.IsEmpty) continue;
            if (merged.Count > 0 && r.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = TextRange.FromBounds(last.Start, Math.Max(last.End, r.End));
            }
            else merged.Add(r);
        }

        int cursor = 0;
        foreach (var m in merged)
        {
            int start = Math.Max(m.Start, cursor);
            if (m.End <= start) continue;
            if (start > cursor) yield return (new TextRange(from + cursor, start - cursor), ReadingUnitKind.Prose);
            yield return (new TextRange(from + start, m.End - start), ReadingUnitKind.InlineMath);
            cursor = m.End;
        }
        if (cursor < to - from) yield return (new TextRange(from + cursor, to - from - cursor), ReadingUnitKind.Prose);
    }

    private static int NextSpanStart(ReadingRun run, int spanStart)
    {
        for (int i = 0; i < run.LineSpans.Count; i++)
            if (run.LineSpans[i].Start == spanStart && i + 1 < run.LineSpans.Count) return run.LineSpans[i + 1].Start;
        return run.Text.Length;
    }

    private static List<GlyphCue> GlyphsFor(string text, ReadingRun run, int from, int to)
    {
        var list = new List<GlyphCue>(Math.Max(0, to - from));
        for (int i = from; i < to && i < run.Glyphs.Count; i++)
        {
            var g = run.Glyphs[i];
            char c = i < text.Length ? text[i] : ' ';
            list.Add(new GlyphCue(c, g.Rect, g.LineMedianHeight, g.LineBaselineY));
        }
        return list;
    }

    private ReadingUnit MakeUnit(ReadingRun run, string text, TextRange range, ReadingUnitKind kind, ref int seq, ExtractionSnapshot snapshot)
    {
        // Gather the source glyphs, skipping the newline placeholders that keep the lists aligned.
        var glyphs = new List<(RunGlyph Glyph, int RunIndex)>();
        for (int i = range.Start; i < range.End && i < run.Glyphs.Count; i++)
        {
            var g = run.Glyphs[i];
            if (!g.IsReal) continue;
            glyphs.Add((g, i));
        }
        // The equation's number is not part of the equation: a layout model with no class for it
        // leaves it in the block, where a formula model would transcribe it.
        if (kind == ReadingUnitKind.DisplayMath && glyphs.Count > 0)
        {
            var label = EquationLabel.Find(glyphs.Select(x => new EquationLabel.Glyph(x.Glyph.Character, x.Glyph.Rect, x.Glyph.PageIndex)).ToList());
            if (label.Count > 0) glyphs = glyphs.Where((_, i) => !label.Contains(i)).ToList();
        }

        var anchors = BuildAnchors(glyphs, snapshot, seq, kind);
        var (original, fragments, lineBreakOffsets, offsets) = ExtractOriginal(glyphs, anchors);

        // The scripts inside this unit, from the run's offsets to the unit's text.
        var scripts = new List<ScriptSpan>();
        foreach (var script in _detectedScripts)
        {
            if (script.Range.Start < range.Start || script.Range.End > range.End) continue;
            if (!offsets.TryGetValue(script.Range.Start, out int start) || !offsets.TryGetValue(script.Range.End - 1, out int last)) continue;
            if (last >= start) scripts.Add(script with { Range = TextRange.FromBounds(start, last + 1) });
        }

        var warnings = new List<string>();
        if (glyphs.Count > 0 && glyphs.All(x => x.Glyph.FromOcr))
            warnings.Add("Text came from OCR and is unverified.");
        else if (glyphs.Any(x => x.Glyph.FromOcr))
            warnings.Add("Part of this unit came from OCR and is unverified.");
        if (glyphs.Count > 0)
        {
            int firstPage = glyphs[0].Glyph.PageIndex;
            foreach (var w in snapshot.Page(firstPage)?.Coverage.Warnings ?? [])
                if (!warnings.Contains(w)) warnings.Add(w);
        }

        // Whole characters only: half of a maths italic letter cannot be normalised or sent.
        int ctxStart = TextOffsets.AlignForward(text, range.Start - _options.ContextChars);
        int ctxEnd = TextOffsets.AlignForward(text, range.End + _options.ContextChars);

        seq++;
        return new ReadingUnit(
            Id: $"u{seq:D5}",
            Kind: kind,
            Anchors: anchors,
            OriginalText: original,
            Latex: null,
            ContextBefore: CleanContext(text[ctxStart..range.Start]),
            ContextAfter: CleanContext(text[range.End..ctxEnd]),
            ExtractionWarnings: warnings,
            PageIndex: glyphs.Count > 0 ? glyphs[0].Glyph.PageIndex : 0)
        {
            SourceFragments = fragments,
            LineBreakOffsets = lineBreakOffsets,
            Scripts = scripts,
        };
    }

    private static string CleanContext(string s) => s.Replace('\n', ' ').Trim();

    /// <summary>
    /// Rebuilds the unit's text from its source glyphs and records, exactly, which anchor each
    /// character came from and where a space stands in for a line break. A line-break space belongs
    /// to the fragment that follows it, so no fragment is left pointing only at whitespace.
    /// </summary>
    /// <returns>The text, its fragments and line breaks, and where each run index landed in the text.</returns>
    private static (string Text, IReadOnlyList<UnitSourceFragment> Fragments, IReadOnlyList<int> LineBreakOffsets, Dictionary<int, int> Offsets) ExtractOriginal(
        List<(RunGlyph Glyph, int RunIndex)> glyphs, IReadOnlyList<SourceAnchor> anchors)
    {
        var offsets = new Dictionary<int, int>();
        if (glyphs.Count == 0) return ("", [], [], offsets);

        var sb = new System.Text.StringBuilder(glyphs.Count);
        var fragments = new List<UnitSourceFragment>();
        var breaks = new List<int>();
        (int PageIndex, int LineOrdinal, string? LineId)? lastLine = null;
        foreach (var (g, runIndex) in glyphs)
        {
            var line = (g.PageIndex, g.LineOrdinal, g.LineId);
            if (lastLine is { } previous && previous != line)
            {
                breaks.Add(sb.Length);
                sb.Append(' ');
            }
            int offset = sb.Length;
            offsets[runIndex] = offset;
            sb.Append(g.Character);
            // SourceIndex comes from extraction, not a guessed character count. Spaces and
            // line breaks remain in the text but need no highlight geometry of their own.
            var anchor = anchors.FirstOrDefault(a => a.PageIndex == g.PageIndex
                && a.SourceCharRange is { } r && r.Contains(g.SourceIndex));
            if (anchor is not null)
                fragments.Add(new UnitSourceFragment(new TextRange(offset, 1), anchor.AnchorId, g.PageIndex));
            lastLine = line;
        }
        string raw = sb.ToString();
        int trim = raw.Length - raw.TrimStart().Length;
        string text = raw.Trim();
        return (text,
            fragments.Where(f => f.OriginalRange.Start >= trim && f.OriginalRange.End <= trim + text.Length)
                .Select(f => f with { OriginalRange = new TextRange(f.OriginalRange.Start - trim, f.OriginalRange.Length) }).ToArray(),
            breaks.Where(i => i >= trim && i < trim + text.Length).Select(i => i - trim).ToArray(),
            offsets.Where(o => o.Value >= trim && o.Value < trim + text.Length).ToDictionary(o => o.Key, o => o.Value - trim));
    }

    private static IReadOnlyList<SourceAnchor> BuildAnchors(
        List<(RunGlyph Glyph, int RunIndex)> glyphs, ExtractionSnapshot snapshot, int seq, ReadingUnitKind kind)
    {
        var groups = new List<List<RunGlyph>>();
        bool maths = kind is ReadingUnitKind.InlineMath or ReadingUnitKind.DisplayMath;
        if (maths)
        {
            groups.AddRange(glyphs.GroupBy(x => x.Glyph.PageIndex)
                .Select(page => page.Select(x => x.Glyph).ToList()));
        }
        else
        {
            List<RunGlyph>? word = null;
            foreach (var (g, _) in glyphs)
            {
                if (char.IsWhiteSpace(g.Character)) { word = null; continue; }
                if (word is null || word[^1].PageIndex != g.PageIndex || word[^1].LineOrdinal != g.LineOrdinal
                    || word[^1].LineId != g.LineId)
                {
                    word = [];
                    groups.Add(word);
                }
                word.Add(g);
            }
        }
        var anchors = new List<SourceAnchor>();
        foreach (var group in groups)
        {
            if (group.Count == 0) continue;
            var rects = group.GroupBy(g => (g.LineOrdinal, g.LineId))
                .Select(line => PageRect.UnionAll(line.Select(g => g.Rect).Where(r => !r.IsEmpty).ToArray()))
                .Where(r => r.HasValue).Select(r => r!.Value).ToArray();
            anchors.Add(new SourceAnchor(
                AnchorId: $"a{seq:D5}-{anchors.Count}",
                Extraction: snapshot.Identity,
                PageIndex: group[0].PageIndex,
                BlockId: group[0].BlockId ?? "",
                LineIds: group.Select(g => g.LineId).OfType<string>().Distinct().ToArray(),
                SourceCharRange: TextRange.FromBounds(group.Min(g => g.SourceIndex), group.Max(g => g.SourceIndex) + 1),
                Rects: rects,
                Frame: snapshot.Frame,
                Provenance: group.Any(g => g.FromOcr) ? ExtractionProvenance.Ocr : ExtractionProvenance.NativeText));
        }
        return anchors;
    }

}
