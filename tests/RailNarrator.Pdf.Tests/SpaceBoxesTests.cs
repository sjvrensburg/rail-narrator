using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailNarrator.Pdf.Tests;

public class SpaceBoxesTests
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

    [Fact]
    public void ASubscriptsCommaStaysOnItsLine()
    {
        var text = Line();
        Assert.Equal(2, Lines(text.CharBoxes).Count);   // what Core makes of spaces with no height
        Assert.Single(Lines(SpaceBoxes.ForLineDetection(text)));
    }

    [Fact]
    public void OnlyASpaceWithAPlaceAndNoHeightIsChanged()
    {
        var text = new PageText("a  \n", [new(0, 1, 1, 2, 2), new(1, 2, 2, 2, 2), new(2, 0, 0, 0, 0), new(3, 2, 2, 2, 2)]);
        var given = SpaceBoxes.ForLineDetection(text);
        Assert.Equal(text.CharBoxes[0], given[0]);
        Assert.True(given[1].Bottom > given[1].Top);
        Assert.Equal(text.CharBoxes[2], given[2]);
        Assert.Equal(text.CharBoxes[3], given[3]);
        Assert.Equal(2, text.CharBoxes[1].Top);   // the page's own are left as they were
    }
}
