using RailReader.Core.Models;

namespace RailNarrator.Pdf;

/// <summary>
/// The character boxes Core's line detection is given: the page's own, with a hairline of height on
/// a space that has none.
/// </summary>
/// <remarks>
/// Core groups characters into lines by the average of their middles and passes over a box with no
/// height. PDFium up to 147 gave a typed space a box a hundredth of a point high on the baseline, so
/// a line's spaces counted, and they held its average down where its subscripts are. From PDFium 162
/// (Core 0.104.0) a space's box has no height: the average rose to the middle of the letters, the
/// comma of "θ₁,ₙ" fell just past the distance that starts a new line, and that comma's line was
/// then read in the middle of a sentence ("not asymptotically , , efficient").
/// A stopgap until Core counts such a space itself (RailReaderCore#259). Only line detection sees
/// these boxes; the extraction keeps the page's own.
/// </remarks>
internal static class SpaceBoxes
{
    /// <summary>What PDFium 147 gave a space, in points.</summary>
    internal const float Hairline = 0.01f;

    public static IReadOnlyList<CharBox> ForLineDetection(PageText text)
    {
        var boxes = new List<CharBox>(text.CharBoxes.Count);
        foreach (var box in text.CharBoxes)
        {
            bool flatSpace = box.Index >= 0 && box.Index < text.Text.Length && text.Text[box.Index] is (' ' or '\u00A0')
                && box.Bottom == box.Top
                && (box.Left != 0 || box.Top != 0);   // a character PDFium has no box for is given zeros
            boxes.Add(flatSpace ? box with { Top = box.Top - Hairline } : box);
        }
        return boxes;
    }
}
