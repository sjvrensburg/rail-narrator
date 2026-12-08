namespace RailNarrator.Domain;

/// <summary>
/// Links a passage spoken in other words than the page's (an interpretation, a reading by rule)
/// back to the page: word by word where it says the page's own words in their order, and between
/// two such words to what lies between them on the page.
/// </summary>
/// <remarks>
/// <para>
/// An interpretation of a sentence with maths in it keeps most of the sentence as printed ("In
/// particular, Linton and Mammen proposed an iterative algorithm for a nonparametric GARCH model")
/// and says the maths in words. The words it keeps are found in the passage's printed reading by
/// the longest common subsequence of their spellings, so they stay in order. Each is linked to the
/// word it matched; what is said between two of them is linked, as a region (<see cref="SourceLink.About"/>),
/// to whatever the printed reading has between those two words: the symbols the paraphrase
/// explains, or the equation after a lead-in. Words said where the page has nothing between its two
/// neighbours ("for a nonparametric", where the page has "for nonparametric") hold the word before,
/// as a pause between two words does.
/// </para>
/// <para>
/// A match is trusted only in a run of words holding at least <see cref="MinimumRunLetters"/>
/// letters and digits: two or three words in a row, or one long word. A single short word matches
/// somewhere in any passage ("the", "of", the "i" and "j" of subscripts), and trusted, it moved the
/// highlight back to a word read long before. On 47 interpreted passages of two papers, 13 % of the
/// spoken words were kept by this rule; most of the rest explain an equation.
/// </para>
/// <para>
/// The links are a fact about the two texts, not about the audio: when a word is spoken comes from
/// the aligner, as for any passage (ADR-0004). Display equations are never matched word for word:
/// their anchors are regions (<paramref name="regionAnchors"/> of <see cref="Map"/>).
/// </para>
/// </remarks>
public static class ParaphraseLinks
{
    /// <summary>The fewest letters and digits a run of matched words must hold to be trusted.</summary>
    public const int MinimumRunLetters = 6;

    /// <summary>Above this many word pairs the passage is linked whole rather than compared.</summary>
    private const long MaximumComparisons = 4_000_000;

    /// <summary>
    /// The links for <paramref name="spoken"/>, said in place of <paramref name="printed"/>.
    /// </summary>
    /// <param name="printed">
    /// The passage as it was linked before: its printed reading (the fallback of a pending passage)
    /// or an earlier paraphrase. Only its links that read words (<see cref="SourceLink.About"/>
    /// false, no region anchor) can be matched.
    /// </param>
    /// <param name="spoken">The words now said for it.</param>
    /// <param name="regionAnchors">Anchors that are not words: a display equation's.</param>
    /// <returns>
    /// The links, in spoken order; one link of the whole passage, as a region, when no word of the
    /// page is said in order, and none when the passage has no anchors.
    /// </returns>
    public static IReadOnlyList<SourceLink> Map(NarrationSegment printed, string spoken, IReadOnlySet<string> regionAnchors)
    {
        ArgumentNullException.ThrowIfNull(printed);
        ArgumentNullException.ThrowIfNull(spoken);
        ArgumentNullException.ThrowIfNull(regionAnchors);
        var all = printed.AnchorIds;
        if (all.Count == 0) return [];
        IReadOnlyList<SourceLink> whole = [new SourceLink(new TextRange(0, spoken.Length), all) { About = true }];

        var said = SpokenWord.Tokenize(spoken);
        var page = SpokenWord.Tokenize(printed.SpokenText);
        if (said.Count == 0 || page.Count == 0 || (long)said.Count * page.Count > MaximumComparisons) return whole;

        // Each printed word's links, and whether it is a word of the page that can be matched.
        var pageLinks = page.Select(w => printed.SourceLinks.Where(l => l.SpokenRange.Overlaps(w.Range)).ToList()).ToList();
        var pageKeys = page.Select((w, i) => pageLinks[i].Count > 0
            && pageLinks[i].All(l => !l.About && l.AnchorIds.All(a => !regionAnchors.Contains(a)))
                ? Key(w.Text) : null).ToList();
        var saidKeys = said.Select(w => Key(w.Text)).ToList();

        var pairs = Trusted(CommonSubsequence(saidKeys, pageKeys), saidKeys);
        if (pairs.Count == 0) return whole;

        var links = new List<SourceLink>();
        for (int k = 0; k <= pairs.Count; k++)
        {
            // The words said before this pair, after the one before it.
            int from = k == 0 ? 0 : pairs[k - 1].Said + 1;
            int to = k == pairs.Count ? said.Count : pairs[k].Said;
            if (to > from)
            {
                int gapStart = k == 0 ? 0 : page[pairs[k - 1].Page].Range.End;
                int gapEnd = k == pairs.Count ? printed.SpokenText.Length : page[pairs[k].Page].Range.Start;
                var gap = TextRange.FromBounds(gapStart, Math.Max(gapStart, gapEnd));
                var gapAnchors = gap.Length == 0 ? [] : printed.SourceLinks.Where(l => l.SpokenRange.Overlaps(gap))
                    .SelectMany(l => l.AnchorIds).Distinct().ToList();
                // Not the kept words' own anchors when there is more: "alone:" is one word of the
                // page, and its colon is in the gap after "alone". When there is nothing else, the
                // gap is part of a kept word's anchor ("xi" of "ξt", where "t" was kept).
                var bounds = new HashSet<string>();
                if (k > 0) bounds.UnionWith(Anchors(pageLinks[pairs[k - 1].Page]));
                if (k < pairs.Count) bounds.UnionWith(Anchors(pageLinks[pairs[k].Page]));
                if (gapAnchors.Any(a => !bounds.Contains(a))) gapAnchors.RemoveAll(bounds.Contains);
                var range = TextRange.FromBounds(said[from].Range.Start, said[to - 1].Range.End);
                if (gapAnchors.Count > 0)
                    links.Add(new SourceLink(range, gapAnchors) { About = true });
                else
                {
                    // Nothing on the page between its two neighbours: the word before is held (the
                    // word after, before the first).
                    var held = Anchors(pageLinks[pairs[k == 0 ? 0 : k - 1].Page]);
                    links.Add(new SourceLink(range, held));
                }
            }
            if (k < pairs.Count)
                links.Add(new SourceLink(said[pairs[k].Said].Range, Anchors(pageLinks[pairs[k].Page])));
        }
        return links;
    }

    private static List<string> Anchors(List<SourceLink> links) => links.SelectMany(l => l.AnchorIds).Distinct().ToList();

    /// <summary>The spelling a word is matched by: its letters and digits, in lower case.</summary>
    private static string Key(string word)
        => new(SpokenWord.MatchKey(word).Where(char.IsLetterOrDigit).ToArray());

    /// <summary>The longest common subsequence of two word lists, as (said, page) index pairs in order. Null keys never match.</summary>
    private static List<(int Said, int Page)> CommonSubsequence(IReadOnlyList<string> said, IReadOnlyList<string?> page)
    {
        int n = said.Count, m = page.Count;
        var length = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                length[i, j] = page[j] is { } p && p.Length > 0 && p == said[i]
                    ? length[i + 1, j + 1] + 1
                    : Math.Max(length[i + 1, j], length[i, j + 1]);
        var pairs = new List<(int, int)>();
        for (int i = 0, j = 0; i < n && j < m;)
        {
            if (page[j] is { } p && p.Length > 0 && p == said[i]) { pairs.Add((i, j)); i++; j++; }
            else if (length[i + 1, j] >= length[i, j + 1]) i++;
            else j++;
        }
        return pairs;
    }

    /// <summary>The pairs in runs (consecutive in both lists) holding at least <see cref="MinimumRunLetters"/> letters.</summary>
    private static List<(int Said, int Page)> Trusted(List<(int Said, int Page)> pairs, IReadOnlyList<string> saidKeys)
    {
        var trusted = new List<(int, int)>();
        int start = 0;
        for (int k = 1; k <= pairs.Count; k++)
        {
            bool continues = k < pairs.Count && pairs[k].Said == pairs[k - 1].Said + 1 && pairs[k].Page == pairs[k - 1].Page + 1;
            if (continues) continue;
            var run = pairs.GetRange(start, k - start);
            if (run.Sum(p => saidKeys[p.Said].Length) >= MinimumRunLetters) trusted.AddRange(run);
            start = k;
        }
        return trusted;
    }
}
