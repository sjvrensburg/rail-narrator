namespace RailNarrator.Pdf;

/// <summary>
/// How far a page may be moved vertically in the reading area.
/// </summary>
/// <remarks>
/// A page that is taller than the area normally stops at its edges: its top cannot come down from
/// the area's top, its bottom cannot rise from the area's bottom. That is right for the reader's
/// own scrolling, but it keeps the first lines of a page near the top and the last near the
/// bottom, wherever the reader has put the reading line. The following camera may go further, by
/// just what seats the line at its height: the page's top may be as far down as that height, its
/// bottom as far up as the rest of the area below it. A page no taller than the area has nowhere
/// to be moved to, and stays where it is.
/// </remarks>
public static class PageOffsets
{
    /// <summary>
    /// The lowest and highest vertical offset of the page's top edge from the area's top edge, in
    /// screen units.
    /// </summary>
    /// <param name="viewHeight">Height of the reading area.</param>
    /// <param name="pageHeight">Height of the page at the current zoom.</param>
    /// <param name="readingLine">
    /// The reading line's height as a fraction of the area from the top, when the camera may carry
    /// the page past its edges to seat it there; <c>null</c> for the strict range of a reader's own scrolling.
    /// </param>
    public static (double Min, double Max) Vertical(double viewHeight, double pageHeight, double? readingLine)
    {
        double lo = Math.Min(0, viewHeight - pageHeight), hi = Math.Max(0, viewHeight - pageHeight);
        if (readingLine is not { } f || pageHeight <= viewHeight || !double.IsFinite(f)) return (lo, hi);
        f = Math.Clamp(f, 0, 1);
        // A line at the page's very top is seated with the page's top at f of the area; at the very
        // bottom, with the page's bottom there.
        return (Math.Min(lo, viewHeight * f - pageHeight), Math.Max(hi, viewHeight * f));
    }

    /// <summary><paramref name="offset"/> held to <see cref="Vertical"/>.</summary>
    public static double ClampVertical(double offset, double viewHeight, double pageHeight, double? readingLine)
    {
        var (min, max) = Vertical(viewHeight, pageHeight, readingLine);
        return Math.Clamp(offset, min, max);
    }
}
