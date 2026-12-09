using RailNarrator.Pdf;
using Xunit;

namespace RailNarrator.Pdf.Tests;

/// <summary>
/// The first and last lines of a page can be seated at the reader's reading height because the
/// following camera may carry a tall page past its edge; the reader's own scrolling may not.
/// </summary>
public sealed class PageOffsetsTests
{
    private const double View = 1000, Page = 3000;

    [Fact]
    public void TheReadersScrolling_StopsAtThePageEdges()
    {
        Assert.Equal((View - Page, 0.0), PageOffsets.Vertical(View, Page, readingLine: null));
        Assert.Equal(0, PageOffsets.ClampVertical(300, View, Page, null));
        Assert.Equal(View - Page, PageOffsets.ClampVertical(-9000, View, Page, null));
    }

    [Theory]
    [InlineData(0.42)]
    [InlineData(0.2)]
    [InlineData(0.8)]
    public void TheCamera_MayCarryATallPage_SoThatItsFirstAndLastLinesReachTheReadingHeight(double line)
    {
        var (min, max) = PageOffsets.Vertical(View, Page, line);

        // The page's top edge may be as far down as the reading line, its bottom edge as far up.
        Assert.Equal(View * line, max, 9);
        Assert.Equal(View * line - Page, min, 9);

        // A line a little below the top of the page is seated exactly there: offset = line height - line's place.
        double firstLine = 60;
        Assert.Equal(View * line - firstLine, PageOffsets.ClampVertical(View * line - firstLine, View, Page, line), 9);
        // So is the last: its place on the page, Page - 60, goes to the reading height.
        double lastLine = Page - 60;
        Assert.Equal(View * line - lastLine, PageOffsets.ClampVertical(View * line - lastLine, View, Page, line), 9);
    }

    [Fact]
    public void TheCamera_IsNeverHeldCloserToTheEdgesThanTheReader()
    {
        var strict = PageOffsets.Vertical(View, Page, null);
        var following = PageOffsets.Vertical(View, Page, 0.42);
        Assert.True(following.Min <= strict.Min);
        Assert.True(following.Max >= strict.Max);
    }

    [Theory]
    [InlineData(800)]    // shorter than the view: it sits where it is, the whole page is visible
    [InlineData(1000)]   // exactly the view
    public void APageThatFitsTheView_IsNotMovedByTheCamera(double page)
    {
        Assert.Equal(PageOffsets.Vertical(View, page, null), PageOffsets.Vertical(View, page, 0.42));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ANonsenseReadingHeight_FallsBackToTheStrictRange(double line)
    {
        Assert.Equal(PageOffsets.Vertical(View, Page, null), PageOffsets.Vertical(View, Page, line));
    }
}
