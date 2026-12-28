using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailNarrator.Pdf.Tests;

public class CoreLineDetectionTests
{
    /// <summary>
    /// A line of a real paper as PDFium 162 gives it ("However, θ₁,ₙ is not…"): the letters on a
    /// baseline at 665.64, a subscript with its comma below them, and spaces with no height.
    /// </summary>
    private static PageText Line()
    {
        var text = new System.Text.StringBuilder();
        var boxes = new List<CharBox>();
        float x = 40;
        void Put(char c, float top, float bottom, float width)
        {
            boxes.Add(new CharBox(text.Length, x, top, x + width, bottom));
            text.Append(c);
            x += width + 0.4f;
        }
        void Space()
        {
            boxes.Add(new CharBox(text.Length, x, 665.64f, x, 665.64f));
            text.Append(' ');
            x += 2.5f;
        }
        for (int word = 0; word < 12; word++)
        {
            foreach (char c in "none") Put(c, 661.70f, 665.70f, 3.5f);
            if (word == 5) { Put('1', 663.46f, 667.74f, 1.8f); Put(',', 667.10f, 668.63f, 0.9f); }
            Space();
        }
        return new PageText(text.ToString(), boxes);
    }

    private static List<LineInfo> Lines(IReadOnlyList<CharBox> boxes)
        => LineDetector.DetectLines(new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(30, 655, 400, 20) }, boxes, [], 0, 0, 1, 1);

    /// <summary>
    /// Split off, the comma was read in the middle of the sentence ("not asymptotically , ,
    /// efficient"): Core 0.103.0 and 0.104.0 (RailReaderCore#259).
    /// </summary>
    [Fact]
    public void ASubscriptsCommaStaysOnItsLine_ThoughSpacesHaveNoHeight()
        => Assert.Single(LineDetector.DetectLines(
            new LayoutBlock { Role = BlockRole.Text, BBox = new BBox(30, 655, 400, 20) }, Line().CharBoxes, [], 0, 0, 1, 1));
}
