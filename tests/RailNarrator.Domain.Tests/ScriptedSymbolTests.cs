using RailNarrator.Domain;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// A sentence whose only maths is a symbol with a subscript or superscript ("observations y1, . . . ,
/// yn", "the component gt", "yˆt+1") is maths. It has no operator or Greek letter, so the detector's
/// strong-symbol rule used to read it as prose: the sentence was read as printed even with a
/// language model, "yˆt+one" included. The geometry here follows what pdfTeX's Latin Modern gives
/// at 11 pt (measured on the website's sample note): a subscript about 72 % of its class's height,
/// its bottom 1.5 pt below the baseline; a superscript's bottom about 4 pt above it.
/// </summary>
public sealed class ScriptedSymbolTests
{
    private const float Baseline = 316.15f;

    /// <summary>
    /// One line of glyph cues. <paramref name="marks"/> has a character per character of
    /// <paramref name="text"/>: '.' set normally, 's' subscript, 'u' superscript, 'a' a spacing
    /// accent over the letter before it, 'c' a small capital (smaller, on the baseline), 'f' an
    /// italic f reaching below the baseline, 'l' the second half of a ligature (same box as the one
    /// before).
    /// </summary>
    private static List<GlyphCue> Line(string text, string marks)
    {
        Assert.Equal(text.Length, marks.Length);
        var rects = new List<PageRect>();
        float x = 70f;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) && marks[i] != 'n') { rects.Add(new PageRect(x, Baseline, x, Baseline)); x += 4f; continue; }
            bool tall = char.IsUpper(c) || char.IsDigit(c) || "bdfhklti()λ".Contains(c);
            bool descends = "gjpqy".Contains(c);
            float height = tall ? 7.0f : descends ? 7.05f : 5.0f;
            float bottom = descends ? Baseline + 2.1f : Baseline;
            float width = 5f;
            switch (marks[i])
            {
                case 's': height *= 0.72f; bottom = Baseline + 1.5f; width = 3f; break;
                case 'u': height *= 0.72f; bottom = Baseline - 4.0f; width = 3f; break;   // LaTeX raises a superscript about 0.36 em
                case 'c': height *= 0.75f; break;
                case 'f': bottom = Baseline + 2.0f; height = 9.7f; break;
                case 'a':
                    var letter = rects[^1];
                    rects.Add(new PageRect(letter.Left + 1.5f, letter.Top - 2.7f, letter.Right - 0.2f, letter.Top - 0.8f));
                    continue;
                case 'l': rects.Add(rects[^1]); continue;
                case 'n': rects.Add(new PageRect(x, Baseline, x, Baseline)); x += 0.8f; continue;   // a word space whose ink gap is narrow
            }
            rects.Add(new PageRect(x, bottom - height, x + width, bottom));
            x += width + 0.6f;
        }
        var heights = rects.Where(r => r.Height > 0).Select(r => r.Height).OrderBy(h => h).ToList();
        float median = heights[heights.Count / 2];
        float lineBottom = rects.Max(r => r.Bottom);
        return text.Select((c, i) => new GlyphCue(c, rects[i], median, lineBottom)).ToList();
    }

    private static bool HasMaths(string text, string marks)
        => MathsRegionDetector.DetectInline(text, Line(text, marks)).Count > 0;

    [Fact]
    public void ASymbolWithASubscript_IsMaths()
    {
        const string text = "Suppose we have observations y1, . . . , yn and want more of it.";
        var marks = new string('.', text.Length).ToCharArray();
        marks[text.IndexOf("y1", StringComparison.Ordinal) + 1] = 's';
        marks[text.IndexOf("yn", StringComparison.Ordinal) + 1] = 's';
        Assert.True(HasMaths(text, new string(marks)));
    }

    [Fact]
    public void AHattedSymbolWithASubscript_IsMaths()
    {
        const string text = "and want a forecast yˆt+1 of the next value.";
        var marks = new string('.', text.Length).ToCharArray();
        int y = text.IndexOf("yˆ", StringComparison.Ordinal);
        marks[y + 1] = 'a'; marks[y + 2] = 's'; marks[y + 3] = 's'; marks[y + 4] = 's';
        Assert.True(HasMaths(text, new string(marks)));
    }

    [Fact]
    public void ASymbolWithASuperscript_IsMaths()
    {
        const string text = "the variance is then written as s2 for the sample.";
        var marks = new string('.', text.Length).ToCharArray();
        marks[text.IndexOf("s2", StringComparison.Ordinal) + 1] = 'u';
        Assert.True(HasMaths(text, new string(marks)));
    }

    [Fact]
    public void TheSameLettersOnTheBaseline_AreProse()
    {
        // "A4 paper", "y1" set as ordinary text: nothing is lowered or raised.
        Assert.False(HasMaths("Print it on A4 paper and file it under y1 in the box.",
            new string('.', "Print it on A4 paper and file it under y1 in the box.".Length)));
    }

    [Fact]
    public void AFootnoteMarkOnAWord_IsProse()
    {
        const string text = "as the earlier study found3 in the same sample.";
        var marks = new string('.', text.Length).ToCharArray();
        marks[text.IndexOf('3')] = 'u';
        Assert.False(HasMaths(text, new string(marks)));
    }

    [Fact]
    public void InitialsAreProse()
        => Assert.False(HasMaths("Brown, R. G. (1959). Statistical Forecasting.", new string('.', "Brown, R. G. (1959). Statistical Forecasting.".Length)));

    [Fact]
    public void SmallCapitals_AreProse()
    {
        // Small capitals are smaller than the line's median, but they stand on the baseline.
        const string text = "by Kurt Hornik and Paul Murrell of the university.";
        var marks = new string('.', text.Length).ToCharArray();
        foreach (var word in new[] { "Kurt", "Hornik", "Paul", "Murrell" })
            for (int k = text.IndexOf(word, StringComparison.Ordinal) + 1; k < text.IndexOf(word, StringComparison.Ordinal) + word.Length; k++)
                marks[k] = 'c';
        Assert.False(HasMaths(text, new string(marks)));
    }

    [Fact]
    public void AnItalicFReachingBelowTheBaseline_IsProse()
    {
        // "of" in an italic reference: the f descends, as a subscript's bottom does.
        const string text = "Journal of Statistical Software is open.";
        var marks = new string('.', text.Length).ToCharArray();
        marks[text.IndexOf("of", StringComparison.Ordinal) + 1] = 'f';
        Assert.False(HasMaths(text, new string(marks)));
    }

    [Fact]
    public void RaisedPlusesAndAHyphen_AreProse()
    {
        // "C++" raises its pluses and a hyphen sits above the baseline: signs are not scripts.
        const string text = "Effective C++ and R-exts for the manual.";
        var marks = new string('.', text.Length).ToCharArray();
        int c = text.IndexOf("C++", StringComparison.Ordinal);
        marks[c + 1] = 'u'; marks[c + 2] = 'u';
        marks[text.IndexOf('-')] = 'u';
        Assert.False(HasMaths(text, new string(marks)));
    }

    [Fact]
    public void TheHalvesOfALigature_AreProse()
    {
        // "fi" from a ligature: both characters carry the ligature's one box.
        const string text = "the same field names apply here.";
        var marks = new string('.', text.Length).ToCharArray();
        marks[text.IndexOf("fi", StringComparison.Ordinal) + 1] = 'l';
        Assert.False(HasMaths(text, new string(marks)));
    }

    private static IReadOnlyList<ScriptSpan> Scripts(string text, string marks) => MathsRegionDetector.FindScripts(text, Line(text, marks));

    private static string Marks(string text, params (string At, string Marks)[] set)
    {
        var marks = new string('.', text.Length).ToCharArray();
        foreach (var (at, m) in set)
        {
            int start = text.IndexOf(at, StringComparison.Ordinal);
            for (int k = 0; k < m.Length; k++) if (m[k] != '.') marks[start + k] = m[k];
        }
        return new string(marks);
    }

    [Fact]
    public void AScriptRunsOnWhileItsGlyphsStaySetOff()
    {
        const string text = "and want a forecast yˆt+1 of the next value.";
        var scripts = Scripts(text, Marks(text, ("yˆt+1", ".asss")));
        var only = Assert.Single(scripts);
        Assert.Equal("t+1", text.Substring(only.Range.Start, only.Range.Length));
        Assert.False(only.Raised);
    }

    [Fact]
    public void MoreScriptGlyphsThanLineGlyphs_StillFindTheBaseline()
    {
        // In "With et+1 = yt+1 − yˆt+1," the subscripts outnumber the glyphs on the line.
        const string text = "With et+1 = yt+1 − yˆt+1, we minimise the sum of the errors";
        var marks = Marks(text, ("et+1", ".sss"), ("yt+1", ".sss"), ("yˆt+1", ".asss"));
        var scripts = Scripts(text, marks);
        Assert.Equal(["t+1", "t+1", "t+1"], scripts.Select(x => text.Substring(x.Range.Start, x.Range.Length)).ToArray());
    }

    [Fact]
    public void APowerOnABracket_EvenAWordSpaceAway()
    {
        const string text = "old is λ(1 − λ) k, so it shrinks with age.";
        var scripts = Scripts(text, Marks(text, (") k", ".nu")));
        var only = Assert.Single(scripts);
        Assert.Equal("k", text.Substring(only.Range.Start, only.Range.Length));
        Assert.True(only.Raised);
    }

    [Theory]
    [InlineData("as Runkle (1993) 3 show for the data.")]
    [InlineData("as was found (see Smith) 3 in the data.")]
    public void AFootnoteMarkAfterABracket_IsNotAPower(string text)
        => Assert.Empty(Scripts(text, Marks(text, (") 3", ".nu"))));
}
