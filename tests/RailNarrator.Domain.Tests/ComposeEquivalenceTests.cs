using RailNarrator.Domain;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// <see cref="TextNormaliser.Compose"/> looks up each range through an index instead of scanning
/// every mapping. Its output must be the linear scan's, mapping for mapping: the plan id and the audio
/// key do not move with this change, so a difference would be a silent change of narration.
/// </summary>
public sealed class ComposeEquivalenceTests
{
    // The implementation before the index, kept as the reference. One line is newer than the index:
    // output that came from nothing gives no source (WordLinkTests has the passage that showed why).
    private static IReadOnlyList<TextRange> LinearSourceRanges(TransformedText t, TextRange outputRange)
    {
        var result = new List<TextRange>();
        foreach (var m in t.Mappings)
        {
            if (!m.Output.Overlaps(outputRange)) continue;
            if (m.Input.IsEmpty) continue;
            if (result.Count > 0 && result[^1].End == m.Input.Start) result[^1] = TextRange.FromBounds(result[^1].Start, m.Input.End);
            else result.Add(m.Input);
        }
        return result;
    }

    private static TransformedText LinearCompose(TransformedText first, TransformedText second)
    {
        var composed = new List<TextMapping>(second.Mappings.Count);
        foreach (var m2 in second.Mappings)
        {
            var sourceRanges = LinearSourceRanges(first, m2.Input);
            if (sourceRanges.Count == 0)
            {
                composed.Add(new TextMapping(m2.Output, TextRange.Empty));
                continue;
            }
            int start = sourceRanges.Min(r => r.Start);
            int end = Math.Max(sourceRanges.Max(r => r.End), start);
            composed.Add(new TextMapping(m2.Output, TextRange.FromBounds(start, end)));
        }
        return new TransformedText(second.Text, composed, first.SourceText);
    }

    private static void AssertSame(TransformedText expected, TransformedText actual)
    {
        Assert.Equal(expected.Text, actual.Text);
        Assert.Equal(expected.SourceText, actual.SourceText);
        Assert.Equal(expected.Mappings, actual.Mappings);
    }

    private static readonly string[] Pieces =
    [
        "The ", "eﬃcient ", "esti-", "\nmator ", "(Hamilton, 1989; Ang & Timmermann, 2012) ", "  ", "\t",
        "§ 3.10 ", "x−y ", "“quoted” ", "1,234.5 ", "e.g. ", "\U0001D465 ", "α ", "Fig. 2 ",
        "(see Engle, 1982) ", "non-\nlinear ", "— ", "et al. ", "% ", "\n", "coﬀee ", "...",
    ];

    private static (string Text, HashSet<int> Breaks) RandomText(Random random, int pieces)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < pieces; i++) sb.Append(Pieces[random.Next(Pieces.Length)]);
        string text = sb.ToString();
        var breaks = new HashSet<int>();
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n' || random.Next(20) == 0) breaks.Add(i);
        return (text, breaks);
    }

    [Fact]
    public void ThePlannersChain_GivesTheLinearScansMappings()
    {
        var random = new Random(20261202);
        for (int trial = 0; trial < 150; trial++)
        {
            var (text, breaks) = RandomText(random, random.Next(1, 120));
            var steps = new Func<string, TransformedText>[]
            {
                t => TextNormaliser.Dehyphenate(t, breaks),
                TextNormaliser.ExpandLigatures,
                TextNormaliser.DropCitations,
                TextNormaliser.CollapseWhitespace,
                t => TextNormaliser.ExpandForSpeech(t),
            };

            var indexed = TransformedText.Identity(text);
            var linear = TransformedText.Identity(text);
            foreach (var step in steps)
            {
                var second = step(indexed.Text);
                var nextLinear = LinearCompose(linear, second);
                var nextIndexed = TextNormaliser.Compose(indexed, second);
                AssertSame(nextLinear, nextIndexed);
                indexed = nextIndexed;
                linear = nextLinear;
            }

            AssertSame(TextNormaliser.ForSpeech(text, breaks), ReferenceForSpeech(text, breaks));
        }
    }

    private static TransformedText ReferenceForSpeech(string input, HashSet<int> breaks)
    {
        var step1 = TextNormaliser.ExpandLigatures(input);
        var step2 = LinearCompose(step1, TextNormaliser.Dehyphenate(step1.Text, breaks));
        var step3 = LinearCompose(step2, TextNormaliser.CollapseWhitespace(step2.Text));
        var step4 = LinearCompose(step3, TextNormaliser.ExpandForSpeech(step3.Text));
        return step4 with { SourceText = input };
    }

    /// <summary>
    /// Mappings drawn at random: empty output ranges (which overlap only a range strictly around
    /// them), long ranges ahead of short ones, overlapping outputs, and lists out of output order,
    /// which the index must scan in full.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RandomMappings_GiveTheLinearScansMappings(bool inOutputOrder)
    {
        var random = new Random(inOutputOrder ? 7 : 11);
        for (int trial = 0; trial < 500; trial++)
        {
            int length = random.Next(0, 60);
            var firstMappings = new List<TextMapping>();
            int start = 0;
            for (int i = random.Next(0, 40); i > 0; i--)
            {
                start += random.Next(0, 3);
                int outputLength = random.Next(4) == 0 ? 0 : random.Next(1, random.Next(2) == 0 ? 3 : 15);
                var input = random.Next(6) == 0 ? TextRange.Empty : new TextRange(random.Next(0, 80), random.Next(0, 4));
                firstMappings.Add(new TextMapping(new TextRange(start, outputLength), input));
            }
            if (!inOutputOrder) firstMappings = [.. firstMappings.OrderBy(_ => random.Next())];
            var first = new TransformedText(new string('x', length), firstMappings, new string('y', 80));

            var secondMappings = new List<TextMapping>();
            for (int i = random.Next(0, 40); i > 0; i--)
            {
                int s = random.Next(-2, length + 3);
                secondMappings.Add(new TextMapping(new TextRange(i, 1), new TextRange(s, random.Next(3) == 0 ? 0 : random.Next(1, 8))));
            }
            var second = new TransformedText(new string('z', 40), secondMappings, first.Text);

            AssertSame(LinearCompose(first, second), TextNormaliser.Compose(first, second));
            foreach (var m in secondMappings)
                Assert.Equal(LinearSourceRanges(first, m.Input), first.ToSourceRanges(m.Input));
        }
    }
}
