using RailNarrator.Domain;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// Years and identifiers are read the way a person reads them aloud, and only where the context
/// says that is what they are.
/// </summary>
public sealed class NumberReadingTests
{
    private static string Spoken(string text) => TextNormaliser.ExpandForSpeech(text).Text;

    [Theory]
    [InlineData("(Hamilton, 1989; Ang & Timmermann, 2012).", "(Hamilton, nineteen eighty nine; Ang & Timmermann, two thousand twelve).")]
    [InlineData("as shown by Engle (1982).", "as shown by Engle (nineteen eighty two).")]
    [InlineData("In 1987 the market fell.", "In nineteen eighty seven the market fell.")]
    [InlineData("since 1905.", "since nineteen oh five.")]
    [InlineData("from 1900.", "from nineteen hundred.")]
    [InlineData("October 1929", "October nineteen twenty nine")]
    [InlineData("from May 1, 1997 until", "from May one, nineteen ninety seven until")]
    [InlineData("the period 1990-1995 was calm", "the period nineteen ninety-nineteen ninety five was calm")]
    public void YearsInYearContexts_AreReadAsYears(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Theory]
    [InlineData("from 1996 to 1998.", "from nineteen ninety six to nineteen ninety eight.")]
    [InlineData("in 1987 and 1998 the market fell", "in nineteen eighty seven and nineteen ninety eight the market fell")]
    [InlineData("in 1987, 1991 or 1998", "in nineteen eighty seven, nineteen ninety one or nineteen ninety eight")]
    [InlineData("between 1996 and 1998.", "between nineteen ninety six and nineteen ninety eight.")]
    [InlineData("from 1996 through 1998, when", "from nineteen ninety six through nineteen ninety eight, when")]
    public void AYearPairedWithAYear_IsReadAsAYear(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    // A line break or a no-break space between the words is a space: the range is often broken
    // across two lines, and the second year then had nothing before it but the break.
    [Theory]
    [InlineData("from 1963 to\n1998, the", "from nineteen sixty three to\nnineteen ninety eight, the")]
    [InlineData("from 1963\nto 1998, the", "from nineteen sixty three\nto nineteen ninety eight, the")]
    [InlineData("from 1963 to\u00A01998, the", "from nineteen sixty three to\u00A0nineteen ninety eight, the")]
    [InlineData("from\n1963 to 1998, the", "from\nnineteen sixty three to nineteen ninety eight, the")]
    [InlineData("between 1963\nand 1998, the", "between nineteen sixty three\nand nineteen ninety eight, the")]
    [InlineData("in 1987,\n1991 or\n1998", "in nineteen eighty seven,\nnineteen ninety one or\nnineteen ninety eight")]
    [InlineData("from 1996 to\n1500 firms", "from nineteen ninety six to\none thousand five hundred firms")]
    public void AYearPairBrokenAcrossLines_IsReadAsBefore(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Theory]
    [InlineData("the period 1963 to 1998, when", "the period nineteen sixty three to nineteen ninety eight, when")]
    [InlineData("the years 1963 to 1998, stocks", "the years nineteen sixty three to nineteen ninety eight, stocks")]
    [InlineData("a period 1500 days long", "a period one thousand five hundred days long")]
    public void AYearAfterPeriodOrYears_IsReadAsAYear(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Theory]
    [InlineData("from 1996 to 1500 firms", "from nineteen ninety six to one thousand five hundred firms")]
    [InlineData("between 1200 and 1500 firms", "between one thousand two hundred and one thousand five hundred firms")]
    [InlineData("rose to 1998 and fell", "rose to one thousand nine hundred ninety eight and fell")]
    [InlineData("In 1996, 1500 were sampled", "In nineteen ninety six, one thousand five hundred were sampled")]
    [InlineData("we add 1200 and 1500", "we add one thousand two hundred and one thousand five hundred")]
    public void ANumberWithNoYearBesideIt_StaysANumber(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Theory]
    [InlineData("3.2.1 Support Vector Machines", "three point two point one Support Vector Machines")]
    [InlineData("3.5.2.1 Wilcoxon signed-rank test", "three point five point two point one Wilcoxon signed-rank test")]
    [InlineData("see Section 4.1.3.", "see Section four point one point three.")]
    [InlineData("3.2 Baseline model", "three point two Baseline model")]
    [InlineData("a value of 0.75 was used", "a value of zero point seven five was used")]
    public void SectionNumbers_AreReadPartByPart(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Theory]
    [InlineData("the mean \uD835\uDF07 of 12 days")]         // a styled mu
    [InlineData("an emoji \uD83D\uDE00 in a caption")]       // a pair that is no letter
    [InlineData("half a pair \uDF07 left by a text layer")]
    [InlineData("\uD835 the other half")]
    public void TextWithSurrogates_IsPutIntoWordsWithoutFailing(string text)
        => Assert.False(string.IsNullOrWhiteSpace(Spoken(text)));

    [Fact]
    public void AHeadingsNumberIsItsSectionNumber()
    {
        Assert.Equal("three point ten Summary", TextNormaliser.ExpandForSpeech("3.10 Summary", heading: true).Text);
        Assert.Equal("two point five. Summary of literature", TextNormaliser.ExpandForSpeech("2.5. Summary of literature", heading: true).Text);
        Assert.Equal("a gain of three point one zero points", TextNormaliser.ExpandForSpeech("a gain of 3.10 points").Text);
    }

    [Fact]
    public void AYearAfterEtAl_IsReadAsAYear()
        => Assert.Contains("nineteen ninety four extended it.", Spoken("Bollerslev et al. 1994 extended it."));

    [Theory]
    [InlineData("a sample of 1500 firms", "a sample of one thousand five hundred firms")]
    [InlineData("in 1500 patients", "in one thousand five hundred patients")]
    [InlineData("we draw 1989 values", "we draw one thousand nine hundred eighty nine values")]
    [InlineData("Journal of Finance 48:1749-1779.", "Journal of Finance forty eight:one thousand seven hundred forty nine-one thousand seven hundred seventy nine.")]
    [InlineData("pp. 1187-1211", "pages  one thousand one hundred eighty seven-one thousand two hundred eleven")]
    [InlineData("on 3, 1997 occasions", "on three, one thousand nine hundred ninety seven occasions")]
    [InlineData("between 1500 and 1600 rows", "between one thousand five hundred and one thousand six hundred rows")]
    public void CountsStayCardinals(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    /// <summary>
    /// Four characters after a year cue are not always four digits: a decimal or a signed number
    /// must be read as a number, not handed to the year reading (which used to throw and fail the
    /// whole plan).
    /// </summary>
    [Theory]
    [InlineData("rose from 0.20 to 0.22", "rose from zero point two zero to zero point two two")]
    [InlineData("reduced by 0.75 overall", "reduced by zero point seven five overall")]
    [InlineData("in 1.25 hours", "in one point two five hours")]
    [InlineData("(Smith, 1.5)", "(Smith, one point five)")]
    [InlineData("from -100 to +150", "from minus one hundred to plus one hundred fifty")]
    [InlineData("since +1.5 degrees", "since plus one point five degrees")]
    public void DecimalsAndSignedNumbersInYearContexts_AreReadAsNumbers(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Theory]
    [InlineData("ISSN 1532-4168", "ISSN one five three two four one six eight")]
    [InlineData("ISSN: 0378-426X.", "ISSN: zero three seven eight four two six ex.")]
    [InlineData("ISBN 978-0-19-850", "ISBN nine seven eight zero one nine eight five zero")]
    [InlineData("ISSN: 0747-4938 (Print) 1532-4168 (Online)", "ISSN: zero seven four seven four nine three eight (Print) one five three two four one six eight (Online)")]
    public void IdentifiersAreReadDigitByDigit(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Fact]
    public void AYearMapsBackToItsFourDigits()
    {
        const string text = "(Hamilton, 1989)";
        var spoken = TextNormaliser.ExpandForSpeech(text);
        int start = spoken.Text.IndexOf("nineteen", StringComparison.Ordinal);
        var source = spoken.ToSourceRanges(new TextRange(start, "nineteen eighty nine".Length));
        Assert.Equal("1989", text.Substring(source.Min(r => r.Start), source.Max(r => r.End) - source.Min(r => r.Start)));
    }

    // ---- DOIs: "DOI link" (the reader's choice, 2026-11-19) ----

    [Theory]
    [InlineData("nbag025 https://doi.org/10.1093/jjfinec/nbag025 Article", "nbag025 DOI link Article")]
    [InlineData("See doi: 10.1016/j.jeconom.2020.01.003.", "See DOI link.")]
    [InlineData("DOI 10.1080/07350015.2014.983601, published", "DOI link, published")]
    [InlineData("(available at dx.doi.org/10.1002/jae.2389)", "(available at DOI link)")]
    [InlineData("(10.1016/S0304-4076(02)00043-8)", "(DOI link)")]
    [InlineData("Econometrica 10.2307/1912773 shows", "Econometrica DOI link shows")]   // JSTOR: an all-digit suffix
    public void Dois_AreReadAsADoiLink(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Theory]
    [InlineData("version 10.5 of the software", "version ten point five of the software")]
    [InlineData("a ratio of 10.25/2", "a ratio of ten point two five/two")]   // a DOI's registrant code has 4-9 digits
    public void NumbersThatAreNotDois_AreStillRead(string text, string expected)
        => Assert.Equal(expected, Spoken(text));

    [Fact]
    public void ADoiLink_MapsBackToTheWholePrintedDoi()
    {
        const string text = "See https://doi.org/10.1093/jjfinec/nbag025 here.";
        var spoken = TextNormaliser.ExpandForSpeech(text);
        int at = spoken.Text.IndexOf("DOI link", StringComparison.Ordinal);
        var mapping = Assert.Single(spoken.Mappings, m => m.Output.Start == at);
        Assert.Equal("https://doi.org/10.1093/jjfinec/nbag025", text.Substring(mapping.Input.Start, mapping.Input.Length));
    }
}
