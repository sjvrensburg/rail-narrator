using RailNarrator.Domain;

namespace RailNarrator.Pdf.Annotations;

/// <summary>What a drag over text in annotate mode marks (setting <c>MarkupSnap</c>).</summary>
public enum MarkupSnap
{
    /// <summary>Exactly the characters dragged over.</summary>
    Character,

    /// <summary>Every word the drag touches, whole: never part of a word.</summary>
    Word,

    /// <summary>Every sentence the drag touches, whole, as the narration reads it.</summary>
    Sentence,
}

/// <summary>
/// Widening a range of one page's text to whole words or to the whole sentences that the narration
/// reads there, for marks made by hand while listening: a quick drag rarely starts and ends where
/// it was meant to.
/// </summary>
public static class TextSnap
{
    /// <summary>
    /// The range grown to whole words: out to the white space on either side. A word broken at a
    /// line end by PDFium's hyphen marker is one word, taken whole across the break.
    /// </summary>
    public static TextRange ToWords(string text, TextRange range)
    {
        ArgumentNullException.ThrowIfNull(text);
        int start = Math.Clamp(range.Start, 0, text.Length);
        int end = Math.Clamp(range.End, start, text.Length);
        // A range that is only white space has no word to grow to.
        if (Enumerable.Range(start, end - start).All(i => char.IsWhiteSpace(text[i]))) return new TextRange(start, end - start);
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        while (start > 0)
        {
            if (!char.IsWhiteSpace(text[start - 1])) { start--; continue; }
            // "vari\u0002\nance": the break after a line-end hyphen is inside the word.
            int k = start - 1;
            while (k >= 0 && char.IsWhiteSpace(text[k])) k--;
            if (k >= 0 && PageQuote.IsLineEndHyphen(text, k)) { start = k; continue; }
            break;
        }
        while (end < text.Length)
        {
            if (!char.IsWhiteSpace(text[end])) { end++; continue; }
            if (end > 0 && PageQuote.IsLineEndHyphen(text, end - 1))
            {
                while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
                continue;
            }
            break;
        }
        return new TextRange(start, end - start);
    }

    /// <summary>
    /// The sentences (reading units, in reading order) that read any of a range of a page's text,
    /// from the first to the last of them, so a drag from one sentence into the third takes the
    /// second too. Empty when the narration reads none of it (a running head, a skipped caption).
    /// </summary>
    public static IReadOnlyList<string> Sentences(NarrationPlan? plan, int pageIndex, TextRange range)
    {
        if (plan is null) return [];
        var order = SentenceSteps.Order(plan);
        var hit = new List<int>();
        for (int i = 0; i < order.Count; i++)
            if (plan.Unit(order[i]) is { } unit && unit.Anchors.Any(a => a.PageIndex == pageIndex
                    && a.SourceCharRange is { Length: > 0 } r && r.Start < range.End && range.Start < r.End))
                hit.Add(i);
        if (hit.Count == 0) return [];
        return Enumerable.Range(hit.Min(), hit.Max() - hit.Min() + 1).Select(i => order[i]).ToList();
    }

    /// <summary>
    /// The range grown to cover, on this page, every sentence it touches (<see cref="Sentences"/>);
    /// to whole words where the narration reads none of it. For drawing the drag: the mark itself
    /// is made from the sentences, on every page they reach.
    /// </summary>
    public static TextRange ToSentences(NarrationPlan? plan, int pageIndex, string text, TextRange range)
    {
        var units = Sentences(plan, pageIndex, range);
        if (units.Count == 0) return ToWords(text, range);
        var ranges = units.Select(id => plan!.Unit(id)!).SelectMany(u => u.Anchors)
            .Where(a => a.PageIndex == pageIndex && a.SourceCharRange is { Length: > 0 })
            .Select(a => a.SourceCharRange!.Value).ToList();
        int start = ranges.Min(r => r.Start), end = ranges.Max(r => r.End);
        return new TextRange(start, end - start);
    }
}
