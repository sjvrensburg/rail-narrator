namespace RailNarrator.Domain;

/// <summary>
/// One correspondence between a range in a transformed string and the range it came from in the
/// input string. Both are UTF-16 offsets in their own string.
/// </summary>
/// <remarks>
/// A mapping is not necessarily one-to-one, and pretending otherwise is how highlights drift.
/// Dehyphenation removes a character (2 output chars from 3 input chars across a break); a spoken
/// expansion replaces one glyph with several words ("§" → "section"); a ligature expands one glyph
/// into two letters. Each is expressible as output-range → input-range, which is all the source map
/// needs.
/// </remarks>
public readonly record struct TextMapping(TextRange Output, TextRange Input);

/// <summary>
/// A transformed string together with the complete mapping back to its input.
/// </summary>
/// <remarks>
/// Composable: applying a second transform to a <see cref="TransformedText"/> composes the mappings,
/// so the final spoken text can still be traced all the way back to original character offsets and
/// therefore to source anchors. Losing that chain is what forces a reader to guess.
/// </remarks>
public sealed record TransformedText(string Text, IReadOnlyList<TextMapping> Mappings, string SourceText)
{
    /// <summary>
    /// The identity transform over <paramref name="text"/>.
    /// </summary>
    /// <remarks>
    /// One mapping <b>per character</b>, not one mapping covering the whole string. Composition
    /// resolves a downstream range by asking the upstream mapping what it came from, so a single
    /// whole-string mapping answers "the entire string" for every character and collapses every
    /// source link onto the whole unit. That is a silent correctness failure rather than a
    /// performance detail: the highlights would cover the page.
    /// </remarks>
    public static TransformedText Identity(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var mappings = new List<TextMapping>(text.Length);
        for (int i = 0; i < text.Length; i++)
            mappings.Add(new TextMapping(new TextRange(i, 1), new TextRange(i, 1)));
        return new TransformedText(text, mappings, text);
    }

    /// <summary>
    /// Every input range contributing to an output range, in order. Several when the output range
    /// spans a transformation boundary — a dehyphenated word, for instance, comes from two lines.
    /// </summary>
    public IReadOnlyList<TextRange> ToSourceRanges(TextRange outputRange)
    {
        var result = new List<TextRange>();
        foreach (var m in Mappings)
            OutputRangeIndex.Add(result, m, outputRange);
        return result;
    }

    /// <summary>The tightest single input range covering an output range, or null when nothing maps.</summary>
    public TextRange? ToSourceRange(TextRange outputRange)
    {
        var ranges = ToSourceRanges(outputRange);
        if (ranges.Count == 0) return null;
        int start = ranges.Min(r => r.Start);
        int end = ranges.Max(r => r.End);
        return TextRange.FromBounds(start, end);
    }

    /// <summary>The output range covering an input range, or null when the input was removed entirely.</summary>
    public TextRange? ToOutputRange(TextRange sourceRange)
    {
        int start = int.MaxValue, end = int.MinValue;
        foreach (var m in Mappings)
        {
            if (!m.Input.Overlaps(sourceRange)) continue;
            start = Math.Min(start, m.Output.Start);
            end = Math.Max(end, m.Output.End);
        }
        return end > start ? TextRange.FromBounds(start, end) : null;
    }

    /// <summary>
    /// Composes a further transform applied to this text, so the result maps straight back to
    /// <see cref="SourceText"/>.
    /// </summary>
    public TransformedText Then(Func<TransformedText, TransformedText> next) => next(this);
}

/// <summary>
/// <see cref="TransformedText.ToSourceRanges"/> for many ranges over the same mappings, without
/// scanning every mapping for each one.
/// </summary>
/// <remarks>
/// Every transform writes its mappings in output order, so the starts never decrease; the ends may
/// (a mapping can be longer than the one after it, and an output range can be empty), so the search
/// runs over the running maximum of the ends. A mapping before the first whose running maximum
/// passes the range's start ends at or before it, and one starting at or after the range's end
/// cannot overlap it, nor can any after it. Mappings not in output order are scanned in full, as
/// before. The result is exactly <see cref="TransformedText.ToSourceRanges"/>'s: the same mappings
/// are visited in the same order, only those that cannot overlap are skipped.
/// </remarks>
internal sealed class OutputRangeIndex
{
    private readonly IReadOnlyList<TextMapping> _mappings;
    private readonly int[]? _runningMaxEnd;

    public OutputRangeIndex(IReadOnlyList<TextMapping> mappings)
    {
        _mappings = mappings;
        var runningMaxEnd = new int[mappings.Count];
        int previousStart = int.MinValue, maxEnd = int.MinValue;
        for (int i = 0; i < mappings.Count; i++)
        {
            var output = mappings[i].Output;
            if (output.Start < previousStart) return;   // not in output order: scan everything
            previousStart = output.Start;
            maxEnd = Math.Max(maxEnd, output.End);
            runningMaxEnd[i] = maxEnd;
        }
        _runningMaxEnd = runningMaxEnd;
    }

    /// <summary>Appends the input ranges contributing to <paramref name="outputRange"/>, merged as <see cref="TransformedText.ToSourceRanges"/> merges them.</summary>
    public void SourceRanges(TextRange outputRange, List<TextRange> result)
    {
        if (_runningMaxEnd is null)
        {
            foreach (var m in _mappings) Add(result, m, outputRange);
            return;
        }

        // The first mapping whose running maximum end passes the range's start.
        int lo = 0, hi = _runningMaxEnd.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_runningMaxEnd[mid] > outputRange.Start) hi = mid;
            else lo = mid + 1;
        }
        for (int i = lo; i < _mappings.Count; i++)
        {
            var m = _mappings[i];
            if (m.Output.Start >= outputRange.End) break;
            Add(result, m, outputRange);
        }
    }

    internal static void Add(List<TextRange> result, TextMapping m, TextRange outputRange)
    {
        if (!m.Output.Overlaps(outputRange)) return;
        // Output that came from nothing (the one space written for a run of whitespace) contributes
        // no source. Its empty range sits at offset 0 once composed, and counting it gave "et al."
        // read as "and others" a source from the start of the passage to "al.": every word before
        // it was then linked as far as "others", and the highlight grew from the first word.
        if (m.Input.IsEmpty) return;
        if (result.Count > 0 && result[^1].End == m.Input.Start) result[^1] = TextRange.FromBounds(result[^1].Start, m.Input.End);
        else result.Add(m.Input);
    }
}

/// <summary>
/// Text transformations that keep their mappings. Every one of these is a place a naive
/// implementation loses the link to the source and then highlights the wrong words.
/// </summary>
public static class TextNormaliser
{
    /// <summary>
    /// Ligatures and other compatibility characters that a PDF text layer commonly carries as a
    /// single glyph but that must be spoken, searched and matched as the letters they represent.
    /// </summary>
    public static readonly IReadOnlyDictionary<char, string> Ligatures = new Dictionary<char, string>
    {
        ['\uFB00'] = "ff", ['\uFB01'] = "fi", ['\uFB02'] = "fl", ['\uFB03'] = "ffi", ['\uFB04'] = "ffl",
        ['\uFB05'] = "st", ['\uFB06'] = "st",
        ['\u2018'] = "'", ['\u2019'] = "'", ['\u201C'] = "\"", ['\u201D'] = "\"",
        ['\u2013'] = "-", ['\u2014'] = "-", ['\u2026'] = "...",
        ['\u00A0'] = " ", ['\u2007'] = " ", ['\u202F'] = " ",
        ['\u2044'] = "/", ['\u2212'] = "-",
    };

    /// <summary>
    /// Expands ligatures and normalises compatibility characters, one output range per input
    /// character so the mapping stays exact.
    /// </summary>
    public static TransformedText ExpandLigatures(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sb = new System.Text.StringBuilder(input.Length);
        var mappings = new List<TextMapping>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            string replacement = Ligatures.TryGetValue(c, out var r) ? r : c.ToString();
            var output = new TextRange(sb.Length, replacement.Length);
            sb.Append(replacement);
            mappings.Add(new TextMapping(output, new TextRange(i, 1)));
        }
        return new TransformedText(sb.ToString(), mappings, input);
    }

    // A capitalised word that dates rather than names: "(from January 1990 to March 2015)".
    private const string NotAName =
        @"(?!(?:January|February|March|April|May|June|July|August|September|October|November|December"
        + @"|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec|Spring|Summer|Autumn|Fall|Winter)\b)";

    // An author name: capitalised, possibly with an initial particle, a hyphen or diacritics.
    private const string Author = @"(?:(?:van|von|de|der|den|du|da|di|le|la)\s+)*" + NotAName + @"\p{Lu}[\p{L}'’\-]+";
    private const string Year = @"(?:1[5-9]|20)\d{2}[a-z]?";

    // "(Hamilton, 1989; Ang & Timmermann, 2012)", "(see Engle, 1982)", "(Glosten et al., 1993, p. 4)".
    private static readonly System.Text.RegularExpressions.Regex Parenthetical = new(
        @"\s*\((?=[^()]*" + Author + @"(?:\s*(?:,|and|&)\s*" + Author + @")*(?:\s+et\s+al\.?)?,?\s+" + Year + @")[^()]{1,300}\)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // "Engle (1982)", "Amado and Teräsvirta (2008, 2013)": the bracket holds only years. A name of
    // an event or a thing after "the" ("the Great Depression (1929)") is not an author.
    private static readonly System.Text.RegularExpressions.Regex Narrative = new(
        @"(?<=(?:(?<!\b[Tt]he\s+(?:\p{Lu}[\p{L}'’\-]*\s+)*)" + Author + @"|al\.)\s*)\s*\(\s*" + Year + @"(?:\s*[,;]\s*" + Year + @")*\s*\)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // " [12]", " [3, 7]", " [4–6]": after a space, so an index such as "v[2]" is not a citation. A
    // bracket holding a 0 is an interval or an index set, as is one after a word that introduces
    // an interval ("on [1, 2]", "x ∈ [1,2]", "a value in [1, 5]"), or after a lone letter and "in"
    // ("for k in [1, 5]"): references are numbered from one. A word before "in" is not enough on
    // its own: "as shown in [12]" and "the proof is in [12]" are citations.
    private static readonly System.Text.RegularExpressions.Regex Numeric = new(
        @"(?<!(?:\b(?:interval|intervals|range|ranges|on|over|within|onto|domain|support|between|values?\s+in|lies?\s+in|takes?\s+values\s+in)|(?<![\p{L}\p{N}])\p{L}\s+in|[∈=<>≤≥])\s*)"
        + @"\s+\[(?!0)(?!(?:\d{1,3}\s*[,–\-]\s*)*0\b)\d{1,3}(?:\s*[,–\-]\s*\d{1,3})*\]",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Leaves out in-line citation markers, as a reader does on a first reading: "Engle (1982)
    /// proposed" becomes "Engle proposed", "volatility (Hamilton, 1989)." becomes "volatility.",
    /// and "[12]" disappears. The dropped characters keep a mapping to an empty output range, so
    /// highlights around them are unaffected.
    /// </summary>
    /// <remarks>
    /// A bracket counts as a citation only with an author or a name before it: "(1990–1995)" in
    /// "the period (1990–1995)" is content and is read.
    /// </remarks>
    public static TransformedText DropCitations(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var drop = new bool[input.Length];
        foreach (var regex in new[] { Parenthetical, Narrative, Numeric })
            foreach (System.Text.RegularExpressions.Match m in regex.Matches(input))
                for (int i = m.Index; i < m.Index + m.Length; i++) drop[i] = true;

        var sb = new System.Text.StringBuilder(input.Length);
        var mappings = new List<TextMapping>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (drop[i])
            {
                mappings.Add(new TextMapping(new TextRange(sb.Length, 0), new TextRange(i, 1)));
                continue;
            }
            mappings.Add(new TextMapping(new TextRange(sb.Length, 1), new TextRange(i, 1)));
            sb.Append(input[i]);
        }
        return new TransformedText(sb.ToString(), mappings, input);
    }

    /// <summary>
    /// Collapses runs of whitespace to a single space and trims the ends, keeping a mapping for every
    /// surviving character. Whitespace that collapses away maps to an empty output range so its
    /// source characters remain reachable.
    /// </summary>
    public static TransformedText CollapseWhitespace(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sb = new System.Text.StringBuilder(input.Length);
        var mappings = new List<TextMapping>(input.Length);
        bool pendingSpace = false;
        for (int i = 0; i < input.Length; i++)
        {
            if (char.IsWhiteSpace(input[i]))
            {
                // Leading whitespace is dropped; interior whitespace becomes at most one space,
                // emitted when the next real character arrives so trailing whitespace needs no trim.
                if (sb.Length > 0) pendingSpace = true;
                mappings.Add(new TextMapping(new TextRange(sb.Length, 0), new TextRange(i, 1)));
                continue;
            }
            if (pendingSpace)
            {
                mappings.Add(new TextMapping(new TextRange(sb.Length, 1), new TextRange(i, 0)));
                sb.Append(' ');
                pendingSpace = false;
            }
            mappings.Add(new TextMapping(new TextRange(sb.Length, 1), new TextRange(i, 1)));
            sb.Append(input[i]);
        }
        return new TransformedText(sb.ToString(), mappings, input);
    }

    /// <summary>
    /// Mends a hyphen at the end of a line. A word the typesetter split ("infor-" + "mation",
    /// "im-" + "prove") is joined; a hyphen that belongs to the word ("state-of-the-art",
    /// "non-stationary", "Monte-Carlo") is kept and the line break after it removed; a suspended
    /// hyphen ("inter- and intra-annual") and a dash are left as printed.
    /// </summary>
    /// <param name="input">Text containing explicit line breaks.</param>
    /// <param name="lineBreakIndices">UTF-16 offsets of the break characters. Only these are candidates.</param>
    /// <remarks>
    /// <para>
    /// A hyphen at a line end is never followed by a space in the word as written, so the break is
    /// never left after it: a speech engine reads "im- prove" as "im", a dash, "prove". Keeping a
    /// list of prefixes whose hyphen stood (re-, pre-, in-, im-, de-, dis- and more) did exactly
    /// that: in the first 20 pages of 44 papers 399 words broke after such a prefix, nearly all of
    /// them words the typesetter split ("pre-dicted", "re-cent", "in-cluding", "de-fined"), and each
    /// was read with a dash in it.
    /// </para>
    /// <para>
    /// Joined: a letter on each side, a lower-case letter after the break, at least two letters
    /// before the hyphen, no other hyphen in either half, no vowel doubled across it
    /// ("re-evaluation"), and a first half that is not a prefix usually written with its hyphen
    /// (<see cref="HyphenatedPrefixes"/>). Kept, with the break
    /// removed: any other hyphen between two letters or digits. Without a dictionary a compound
    /// split at its own hyphen that does not match those signs is joined ("multimodal" where the
    /// page had "multi-modal"), which reads the same aloud.
    /// </para>
    /// </remarks>
    public static TransformedText Dehyphenate(string input, IReadOnlySet<int> lineBreakIndices)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sb = new System.Text.StringBuilder(input.Length);
        var mappings = new List<TextMapping>(input.Length);
        var breakSet = lineBreakIndices ?? new HashSet<int>();

        for (int i = 0; i < input.Length; i++)
        {
            int breakEnd = i + 1;
            var mend = input[i] == '-' ? LineEndHyphen(input, i, breakSet, out breakEnd) : HyphenMend.None;
            if (mend == HyphenMend.None)
            {
                mappings.Add(new TextMapping(new TextRange(sb.Length, 1), new TextRange(i, 1)));
                sb.Append(input[i]);
                continue;
            }
            if (mend == HyphenMend.Keep)
            {
                mappings.Add(new TextMapping(new TextRange(sb.Length, 1), new TextRange(i, 1)));
                sb.Append('-');
                // The break after it says nothing; its source offset stays reachable.
                mappings.Add(new TextMapping(new TextRange(sb.Length, 0), new TextRange(i + 1, breakEnd - i - 1)));
            }
            else
            {
                // Emit the hyphen as an empty output range so its source offset stays reachable,
                // then skip the break whitespace that follows it.
                mappings.Add(new TextMapping(new TextRange(sb.Length, 0), new TextRange(i, breakEnd - i)));
            }
            i = breakEnd - 1;
        }
        return new TransformedText(sb.ToString(), mappings, input);
    }

    private enum HyphenMend { None, Join, Keep }

    private static HyphenMend LineEndHyphen(string s, int hyphenIndex, IReadOnlySet<int> breakSet, out int breakEnd)
    {
        breakEnd = hyphenIndex + 1;
        // The break must be immediately after the hyphen, allowing for surrounding whitespace.
        int j = hyphenIndex + 1;
        bool sawBreak = false;
        while (j < s.Length && (char.IsWhiteSpace(s[j]) || breakSet.Contains(j)))
        {
            if (breakSet.Contains(j) || s[j] == '\n') sawBreak = true;
            j++;
        }
        if (!sawBreak || hyphenIndex == 0 || j >= s.Length) return HyphenMend.None;
        breakEnd = j;

        // A dash ends a line after a space, or before something that is not a word.
        if (!char.IsLetterOrDigit(s[hyphenIndex - 1]) || !char.IsLetterOrDigit(s[j])) return HyphenMend.None;
        // "inter- and intra-annual": the hyphen stands for the word it shares with the next.
        int nextEnd = j;
        while (nextEnd < s.Length && char.IsLetter(s[nextEnd])) nextEnd++;
        if (SuspendingWords.Contains(s[j..nextEnd])) return HyphenMend.None;

        if (!char.IsLetter(s[hyphenIndex - 1]) || !char.IsLetter(s[j])) return HyphenMend.Keep;
        // A capital after the break: a name or a capitalised compound ("Monte-Carlo", "Box-Jenkins").
        if (char.IsUpper(s[j])) return HyphenMend.Keep;
        int fragmentStart = hyphenIndex - 1;
        while (fragmentStart > 0 && char.IsLetter(s[fragmentStart - 1])) fragmentStart--;
        // One letter before the hyphen: "k-means", "e-mail". TeX never leaves fewer than two.
        if (hyphenIndex - fragmentStart < 2) return HyphenMend.Keep;
        if (HyphenatedPrefixes.Contains(s[fragmentStart..hyphenIndex].ToLowerInvariant())) return HyphenMend.Keep;
        // A vowel doubled across the hyphen is why it is there: "re-evaluation", "co-operate",
        // "pre-existing". Joined, an engine reads "reev…" as one syllable.
        if (char.ToLowerInvariant(s[hyphenIndex - 1]) == s[j] && "aeiou".Contains(s[j], StringComparison.Ordinal)) return HyphenMend.Keep;
        // A hyphenated compound keeps its hyphens. "state-" at a line end followed by "of-the-art" is
        // one compound word, not a soft hyphen, and joining it would invent "stateof". Without a
        // dictionary the reliable signal is that either side already carries a hyphen of its own.
        if (TokenContainsHyphen(s, breakEnd, forward: true)) return HyphenMend.Keep;
        if (TokenContainsHyphen(s, fragmentStart, forward: false)) return HyphenMend.Keep;
        return HyphenMend.Join;
    }

    /// <summary>True when the token starting at <paramref name="from"/> (in the given direction) contains a hyphen.</summary>
    private static bool TokenContainsHyphen(string s, int from, bool forward)
    {
        if (forward)
        {
            for (int i = from; i < s.Length && !char.IsWhiteSpace(s[i]); i++)
                if (s[i] == '-') return true;
        }
        else
        {
            for (int i = from - 1; i >= 0 && !char.IsWhiteSpace(s[i]); i--)
                if (s[i] == '-') return true;
        }
        return false;
    }

    /// <summary>
    /// Prefixes usually written with their hyphen, kept at a line break. In the 44 papers every
    /// "non-" broken at a line end was "non-stationary" or the like; "re-", "pre-", "in-", "de-" and
    /// "dis-" were nearly always a word split by the typesetter.
    /// </summary>
    private static readonly HashSet<string> HyphenatedPrefixes = new(StringComparer.Ordinal)
    {
        "non", "multi", "post", "semi", "anti", "self", "cross", "quasi", "pseudo",
    };

    /// <summary>Words after which a hyphen at a line end is suspended ("pre- and post-test").</summary>
    private static readonly HashSet<string> SuspendingWords = new(StringComparer.Ordinal) { "and", "or", "nor" };

    /// <summary>
    /// Replaces a symbol or abbreviation with the words a narrator would say, keeping the mapping so
    /// the spoken range still points at the source glyph.
    /// </summary>
    /// <remarks>
    /// Applied to prose only. Mathematical content goes through the verbalisation path instead:
    /// expanding a symbol inside an expression produces a string that is neither the expression nor
    /// a faithful reading of it.
    /// </remarks>
    /// <param name="heading">The text is a heading: a number that opens it is its section number,
    /// so "3.10 Summary" is section three point ten, where in a sentence 3.10 is a decimal.</param>
    /// <param name="scripts">Subscripts and superscripts in <paramref name="input"/>, found from the
    /// glyphs' geometry (<see cref="ReadingUnit.Scripts"/>, mapped to this text). Read as printed,
    /// "y1" would be a word; each is read "sub one", "squared", "to the k-th power".</param>
    public static TransformedText ExpandForSpeech(string input, IReadOnlyDictionary<string, string>? dictionary = null, bool heading = false,
        IReadOnlyList<ScriptSpan>? scripts = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scriptAt = (scripts ?? []).Where(x => x.Range.Length > 0 && x.Range.End <= input.Length)
            .GroupBy(x => x.Range.Start).ToDictionary(g => g.Key, g => g.First());
        var table = SpeechExpansions.BuildTable(dictionary);
        var sb = new System.Text.StringBuilder(input.Length);
        var mappings = new List<TextMapping>(input.Length);

        int i = 0;
        if (heading && EnglishNumbers.SectionNumberAt(input, 0, minimumParts: 2) is { } section)
        {
            mappings.Add(new TextMapping(new TextRange(0, section.Words.Length), new TextRange(0, section.Length)));
            sb.Append(section.Words);
            i = section.Length;
        }
        while (i < input.Length)
        {
            if (scriptAt.TryGetValue(i, out var script))
            {
                // "y1" as printed: the symbol was written already; its script is read as maths
                // reads it, each word kept on the characters it came from.
                var words = ScriptReading.Words(input, script);
                bool spaceAfter = script.Range.End < input.Length && char.IsLetterOrDigit(input[script.Range.End]);
                for (int w = 0; w < words.Count; w++)
                {
                    string word = (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]) && sb[^1] != '(' ? " " : "") + words[w].Words
                        + (spaceAfter && w == words.Count - 1 ? " " : "");
                    mappings.Add(new TextMapping(new TextRange(sb.Length, word.Length), words[w].Source));
                    sb.Append(word);
                }
                i = script.Range.End;
                continue;
            }
            if (ScriptReading.AccentAt(input, i) is { } accent)
            {
                // A lone letter under a maths accent, "yˆ": "y hat".
                string word = " " + accent + (i + 1 < input.Length && char.IsLetterOrDigit(input[i + 1]) && !scriptAt.ContainsKey(i + 1) ? " " : "");
                mappings.Add(new TextMapping(new TextRange(sb.Length, word.Length), new TextRange(i, 1)));
                sb.Append(word);
                i++;
                continue;
            }
            if (Dois.At(input, i) is int doiLength)
            {
                // The whole identifier, prefix and all, is one source range for "DOI link".
                mappings.Add(new TextMapping(new TextRange(sb.Length, Dois.Spoken.Length), new TextRange(i, doiLength)));
                sb.Append(Dois.Spoken);
                i += doiLength;
                continue;
            }
            var match = SpeechExpansions.LongestMatchAt(input, i, table);
            if (match is { } m)
            {
                mappings.Add(new TextMapping(new TextRange(sb.Length, m.Replacement.Length), new TextRange(i, m.Length)));
                sb.Append(m.Replacement);
                i += m.Length;
                continue;
            }
            if (CompactMaths.At(input, i) is { } pieces
                && !scriptAt.Keys.Any(k => k > i && k < pieces[^1].Source.End))
            {
                // "Yt+h" as printed is one word to an engine ("yeeth"); each piece keeps its own source.
                foreach (var (range, spoken) in pieces)
                {
                    string word = (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]) && sb[^1] != '(' ? " " : "") + spoken;
                    mappings.Add(new TextMapping(new TextRange(sb.Length, word.Length), range));
                    sb.Append(word);
                }
                i = pieces[^1].Source.End;
                continue;
            }
            if (EnglishNumbers.At(input, i) is { } number)
            {
                mappings.Add(new TextMapping(new TextRange(sb.Length, number.Words.Length), new TextRange(i, number.Length)));
                sb.Append(number.Words);
                i += number.Length;
                continue;
            }
            if (MathsLetters.At(input, i) is { } letter)
            {
                // A name next to another letter or digit needs a space to stay a word of its own
                // ("μh" is "mu h", not "muh").
                string spoken = (sb.Length > 0 && char.IsLetterOrDigit(sb[^1]) && letter.IsName ? " " : "")
                    + letter.Spoken
                    + (i + letter.Length < input.Length && char.IsLetterOrDigit(input[i + letter.Length])
                       && (letter.IsName || MathsLetters.At(input, i + letter.Length) is not null) ? " " : "");
                mappings.Add(new TextMapping(new TextRange(sb.Length, spoken.Length), new TextRange(i, letter.Length)));
                sb.Append(spoken);
                i += letter.Length;
                continue;
            }
            mappings.Add(new TextMapping(new TextRange(sb.Length, 1), new TextRange(i, 1)));
            sb.Append(input[i]);
            i++;
        }
        return new TransformedText(sb.ToString(), mappings, input);
    }

    /// <summary>
    /// The full prose pipeline: ligatures → dehyphenation → whitespace → spoken expansions, with the
    /// composed mapping back to the original characters.
    /// </summary>
    public static TransformedText ForSpeech(string input, IReadOnlySet<int> lineBreakIndices, IReadOnlyDictionary<string, string>? pronunciationDictionary = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var step1 = ExpandLigatures(input);
        var step2 = Compose(step1, Dehyphenate(step1.Text, lineBreakIndices));
        var step3 = Compose(step2, CollapseWhitespace(step2.Text));
        var step4 = Compose(step3, ExpandForSpeech(step3.Text, pronunciationDictionary));
        return step4 with { SourceText = input };
    }

    /// <summary>
    /// Composes <paramref name="second"/> (which maps within <paramref name="first"/>'s output) onto
    /// <paramref name="first"/>, producing a single mapping back to the original input.
    /// </summary>
    public static TransformedText Compose(TransformedText first, TransformedText second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        // One lookup per mapping of the second transform; scanning every mapping of the first for
        // each made composition quadratic in the unit's length, most of the planning time.
        var index = new OutputRangeIndex(first.Mappings);
        var sourceRanges = new List<TextRange>();
        var composed = new List<TextMapping>(second.Mappings.Count);
        foreach (var m2 in second.Mappings)
        {
            // Find what the second transform's input range corresponds to in the original.
            sourceRanges.Clear();
            index.SourceRanges(m2.Input, sourceRanges);
            if (sourceRanges.Count == 0)
            {
                composed.Add(new TextMapping(m2.Output, TextRange.Empty));
                continue;
            }
            int start = int.MaxValue, maxEnd = int.MinValue;
            foreach (var r in sourceRanges)
            {
                start = Math.Min(start, r.Start);
                maxEnd = Math.Max(maxEnd, r.End);
            }
            int end = Math.Max(maxEnd, start);
            composed.Add(new TextMapping(m2.Output, TextRange.FromBounds(start, end)));
        }
        return new TransformedText(second.Text, composed, first.SourceText);
    }
}

/// <summary>
/// Letters styled as maths, spoken as the letters they are: Mathematical Alphanumeric Symbols
/// (U+1D400–U+1D7FF, which pdfTeX uses for maths italics), letterlike symbols such as ℎ (U+210E),
/// and Greek letters, which are read by name.
/// </summary>
/// <remarks>
/// Kokoro's phonemiser throws on the U+1D400 block, so a sentence holding one could not be spoken at
/// all; it reads plain Greek letters by name, so writing the name changes nothing that is heard and
/// gives the aligner a word it can find. A styled letter keeps its source link to both UTF-16 units.
/// </remarks>
internal static class MathsLetters
{
    private static readonly string[] Greek =
    [
        "alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "iota", "kappa", "lambda", "mu",
        "nu", "xi", "omicron", "pi", "rho", "sigma", "sigma", "tau", "upsilon", "phi", "chi", "psi", "omega",
    ];

    /// <summary>True for a code point that is a letter or digit styled for maths.</summary>
    public static bool IsStyled(int codePoint)
        => codePoint is >= 0x1D400 and <= 0x1D7FF || codePoint is 0x210E or 0x2113 or 0x2102 or 0x2115 or 0x211A or 0x211D or 0x2124;

    public static (int Length, string Spoken, bool IsName)? At(string text, int offset)
    {
        int length = 1, codePoint = text[offset];
        if (char.IsHighSurrogate(text[offset]))
        {
            if (offset + 1 >= text.Length || !char.IsLowSurrogate(text[offset + 1])) return null;
            codePoint = char.ConvertToUtf32(text[offset], text[offset + 1]);
            length = 2;
        }
        // Half a pair: the second half of a character already passed over, or one a text layer left
        // on its own. It is no letter, and it is not a code point to convert either.
        else if (char.IsLowSurrogate(text[offset])) return null;
        string plain = IsStyled(codePoint)
            ? char.ConvertFromUtf32(codePoint).Normalize(System.Text.NormalizationForm.FormKC)
            : char.ConvertFromUtf32(codePoint);
        // Greek variant forms (ϵ, ϑ, ϕ, ϱ, ϖ) fold to their ordinary letters too.
        if (plain.Length == 1 && plain[0] is 'ϵ' or 'ϑ' or 'ϕ' or 'ϱ' or 'ϖ' or 'ϰ')
            plain = plain.Normalize(System.Text.NormalizationForm.FormKC);
        if (plain.Length == 1 && GreekName(plain[0]) is { } name) return (length, name, true);
        if (!IsStyled(codePoint) || plain.Length == 0 || plain == char.ConvertFromUtf32(codePoint)) return null;
        return (length, plain, false);
    }

    private static string? GreekName(char c) => c switch
    {
        >= 'α' and <= 'ω' => Greek[c - 'α'],
        >= 'Α' and <= 'Ω' when c != '\u03A2' => Capitalise(Greek[c - 'Α']),
        _ => null,
    };

    private static string Capitalise(string s) => char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>
/// How a subscript or superscript found on the page is read in a sentence read as printed, in the
/// words the rule reader uses for a transcribed formula (ClearSpeak): "y sub one", "y sub one one"
/// (digits in a subscript are indices), "y hat sub t plus one", "s squared", "x to the k-th power".
/// </summary>
internal static class ScriptReading
{
    private static readonly string[] Ordinals = ["", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth", "eleventh", "twelfth"];
    private static readonly string[] Ones = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>The word for a spacing maths accent after a lone letter ("yˆ" is "y hat"), or null.</summary>
    public static string? AccentAt(string text, int i)
    {
        if (i == 0 || !char.IsLetter(text[i - 1]) || (i > 1 && char.IsLetter(text[i - 2]))) return null;
        return text[i] switch { 'ˆ' => "hat", '˜' => "tilde", '¯' => "bar", '˙' => "dot", 'ˇ' => "check", _ => null };
    }

    /// <summary>The script's words, each with the source characters it reads.</summary>
    public static IReadOnlyList<(TextRange Source, string Words)> Words(string text, ScriptSpan script)
    {
        var pieces = Pieces(text, script.Range);
        string content = text.Substring(script.Range.Start, script.Range.Length);
        var first = new TextRange(script.Range.Start, 1);
        if (!script.Raised)
        {
            // Digits in a subscript are indices: s11 is "s sub one one".
            if (content.Length is 2 or 3 && content.All(char.IsAsciiDigit))
                return [(first, "sub"), .. content.Select((c, k) => (new TextRange(script.Range.Start + k, 1), Ones[c - '0']))];
            return [(first, "sub"), .. pieces];
        }
        if (content == "2") return [(script.Range, "squared")];
        if (content == "3") return [(script.Range, "cubed")];
        if (content.All(char.IsAsciiDigit) && int.TryParse(content, System.Globalization.CultureInfo.InvariantCulture, out int k) && k > 1 && k < Ordinals.Length)
            return [(script.Range, "to the " + Ordinals[k] + " power")];
        if (content.Length == 1 && char.IsAsciiLetterLower(content[0]))
            return [(script.Range, "to the " + content + "-th power")];
        return [(first, "to the power"), .. pieces];
    }

    private static List<(TextRange, string)> Pieces(string text, TextRange range)
    {
        var pieces = new List<(TextRange, string)>();
        for (int i = range.Start; i < range.End;)
        {
            char c = text[i];
            if (char.IsAsciiDigit(c))
            {
                int j = i;
                while (j < range.End && char.IsAsciiDigit(text[j])) j++;
                string digits = text[i..j];
                pieces.Add((TextRange.FromBounds(i, j), EnglishNumbers.At(digits, 0)?.Words ?? digits));
                i = j;
                continue;
            }
            string? word = c switch
            {
                '+' => "plus", '-' or '−' => "minus", '*' => "star", '/' => "over", '=' => "equals", '′' => "prime",
                _ => null,
            };
            if (word is null && MathsLetters.At(text, i) is { } letter)
            {
                pieces.Add((new TextRange(i, letter.Length), letter.Spoken));
                i += letter.Length;
                continue;
            }
            pieces.Add((new TextRange(i, 1), word ?? c.ToString()));
            i++;
        }
        return pieces;
    }
}

/// <summary>
/// Notation set solid in a line of prose, "Yt+h" or "Yt+h|Ft": a text layer has no subscripts, so a
/// symbol and its index arrive as one word with an operator in it, which an engine pronounces as a
/// word. Read as printed, its letters are said one by one and its operators as words ("Y t plus h
/// given F t"). That is not the meaning, which interpretation supplies when a model is configured,
/// but it is what is on the page.
/// </summary>
internal static class CompactMaths
{
    private static bool IsPart(char c) => char.IsAsciiLetterOrDigit(c) || c is '+' or '|';

    /// <summary>True when <paramref name="text"/> holds such a token: a cue that a sentence has maths in it.</summary>
    public static bool In(ReadOnlySpan<char> text)
    {
        string s = text.ToString();
        for (int i = 0; i < s.Length; i++)
            if (IsPart(s[i]) && (i == 0 || !IsPart(s[i - 1])) && At(s, i) is not null) return true;
        return false;
    }

    /// <summary>
    /// The token starting at <paramref name="offset"/> as its spoken pieces, each with the source
    /// range it came from; null when what starts there is not notation. It is notation when an
    /// operator stands between letters or digits and no run of letters is longer than two ("Yt",
    /// "Ft", "h"): a longer run is a word ("and/or", "C++", "Google+").
    /// </summary>
    public static IReadOnlyList<(TextRange Source, string Spoken)>? At(string text, int offset)
    {
        // A spacing maths accent before it ends the symbol it sits on ("yˆt+1"), though .NET counts it a letter.
        if (offset > 0 && (char.IsLetterOrDigit(text[offset - 1]) && ScriptReading.AccentAt(text, offset - 1) is null
                           || text[offset - 1] is '+' or '|')) return null;
        int end = offset;
        while (end < text.Length && IsPart(text[end])) end++;
        while (end > offset && text[end - 1] is '+' or '|') end--;
        if (end - offset < 3 || !char.IsAsciiLetterOrDigit(text[offset])) return null;
        if (end < text.Length && char.IsLetter(text[end])) return null;

        var pieces = new List<(TextRange, string)>();
        bool operatorInside = false, letter = false;
        for (int i = offset; i < end;)
        {
            char c = text[i];
            if (c is '+' or '|')
            {
                // Two operators together are not this notation ("C++", "||").
                if (text[i + 1] is '+' or '|') return null;
                operatorInside = true;
                pieces.Add((new TextRange(i, 1), c == '+' ? "plus" : "given"));
                i++;
            }
            else if (char.IsAsciiDigit(c))
            {
                int j = i;
                while (j < end && char.IsAsciiDigit(text[j])) j++;
                string digits = text[i..j];
                pieces.Add((new TextRange(i, j - i), EnglishNumbers.At(digits, 0)?.Words ?? digits));
                i = j;
            }
            else
            {
                int j = i;
                while (j < end && char.IsAsciiLetter(text[j])) j++;
                if (j - i > 2) return null;
                letter = true;
                for (; i < j; i++) pieces.Add((new TextRange(i, 1), text[i].ToString()));
            }
        }
        return operatorInside && letter ? pieces : null;
    }
}

/// <summary>English prose numbers are expanded before synthesis, so aligner and TTS see the same words.</summary>
internal static class EnglishNumbers
{
    private static readonly string[] Small = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
    public static (int Length, string Words)? At(string text, int offset)
    {
        if (!(char.IsAsciiDigit(text[offset]) || text[offset] is '-' or '+')
            || offset > 0 && (char.IsLetterOrDigit(text[offset - 1]) || text[offset - 1] is '.' or '_')) return null;
        var match = System.Text.RegularExpressions.Regex.Match(text[offset..], @"^[+-]?(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]+)(?:\.[0-9]+)?");
        if (!match.Success || offset + match.Length < text.Length && (char.IsLetterOrDigit(text[offset + match.Length]) || text[offset + match.Length] == '_')) return null;
        if (IdentifierAt(text, offset) is { } identifier) return identifier;
        // A section number, "3.2.1": each part a number of its own. Read as a decimal it came out
        // "three point two" with ".1" left for the engine to make what it could of.
        if (SectionNumberAt(text, offset, minimumParts: 3) is { } section) return section;
        // Four characters are not four digits: "0.75" and "-100" match the same length.
        if (match.Length == 4 && match.Value.All(char.IsAsciiDigit) && IsYearContext(text, offset, 4)
            && int.Parse(match.Value, System.Globalization.CultureInfo.InvariantCulture) is >= 1100 and <= 1999 and var year)
            return (4, Year(year));
        string value = match.Value.Replace(",", "", StringComparison.Ordinal);
        string prefix = value[0] == '-' ? "minus " : value[0] == '+' ? "plus " : "";
        value = value.TrimStart('-', '+');
        var parts = value.Split('.');
        string words = parts[0].Length > 1 && parts[0][0] == '0' || !long.TryParse(parts[0], out var n) || n >= 1_000_000_000_000
            ? string.Join(" ", parts[0].Select(c => Small[c - '0'])) : Integer(n);
        if (parts.Length == 2) words += " point " + string.Join(" ", parts[1].Select(c => Small[c - '0']));
        return (match.Length, prefix + words);
    }
    /// <summary>A dotted number read part by part: "3.2.1" as "three point two point one".</summary>
    public static (int Length, string Words)? SectionNumberAt(string text, int offset, int minimumParts)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text[offset..],
            @"^[0-9]{1,3}(?:\.[0-9]{1,3}){" + (minimumParts - 1) + @",}(?![0-9A-Za-z_])");
        return match.Success
            ? (match.Length, string.Join(" point ", match.Value.Split('.').Select(part => Integer(long.Parse(part, System.Globalization.CultureInfo.InvariantCulture)))))
            : null;
    }

    /// <summary>"nineteen eighty-nine", "nineteen oh five", "nineteen hundred". Only 1100–1999 are read
    /// this way: "two thousand twelve" is an ordinary reading of 2012 and needs no special case.</summary>
    private static string Year(int year)
    {
        int high = year / 100, low = year % 100;
        string tail = low == 0 ? "hundred" : low < 10 ? "oh " + Small[low] : Integer(low);
        return Integer(high) + " " + tail;
    }

    private static readonly HashSet<string> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
        "november", "december", "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec",
    };

    private static readonly HashSet<string> YearCues = new(StringComparer.OrdinalIgnoreCase)
    {
        "in", "since", "from", "until", "till", "by", "during", "before", "after", "circa", "c.", "year", "years", "period",
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
        "november", "december", "jan.", "feb.", "mar.", "apr.", "jun.", "jul.", "aug.", "sep.", "sept.",
        "oct.", "nov.", "dec.", "al.",
    };

    /// <summary>
    /// Whether a four-digit number reads as a year where it stands. A bare 1500 may be a count
    /// ("1500 observations"), so the context has to say so: a citation ("(Hamilton, 1989; …)",
    /// "et al. 1993"), a temporal word or month before it, or the other end of a year range.
    /// </summary>
    private static bool IsYearContext(string text, int offset, int length)
    {
        int end = offset + length;
        // A citation's year is followed by its closing bracket, a separator or a letter suffix
        // ("1989a" never reaches here: a following letter rejects the match).
        char after = end < text.Length ? text[end] : ' ';
        // A line break or a no-break space stands between words as a space does: "from 1963 to" at
        // a line's end left the 1998 on the next line a number.
        int p = offset - 1;
        while (p >= 0 && char.IsWhiteSpace(text[p])) p--;
        if (p < 0) return false;
        char before = text[p];
        if (before == '(' && after is ')' or ';' or ',' or ':') return true;
        // "May 1, 1997": a day of the month and a comma before the year.
        if (before == ',' && PreviousWord(text, p) is { } day && int.TryParse(day, out int d) && d is >= 1 and <= 31
            && PreviousWord(text, p - day.Length) is { } month && Months.Contains(month.TrimEnd('.')))
            return true;
        // "Hamilton, 1989" / "Ang & Timmermann, 2012" inside a citation list.
        if (before == ',' && after is ')' or ';' && PreviousWord(text, p) is { Length: > 0 } name && char.IsUpper(name[0]))
            return true;
        // Either end of a range, "1990–1995" ("1990-95" is not attempted) — unless it is a page
        // range: "48:1749-1779", "pp. 1187-1211".
        if (before is '-' or '–' && p >= 4 && p == offset - 1 && IsFourDigitYear(text, p - 4)) return !IsPageRange(text, p - 4);
        if (after is '-' or '–' && IsFourDigitYear(text, end + 1)) return !IsPageRange(text, offset);
        string? word = PreviousWord(text, p + 1);
        if (word is null || CountedNounFollows(text, end)) return false;
        if (YearCues.Contains(word)) return true;
        // "from 1996 to 1998", "in 1987 and 1998": the second year has no cue of its own, only the
        // year before it. "between 1996 and 1998": nor has the first, only the year after it.
        if (YearLinks.Contains(word) && p - word.Length is var linkStart && YearEndingBefore(text, linkStart) is { } earlier)
            return IsYearContext(text, earlier, 4);
        // "in 1987, 1991 and 1998": the middle of a list of years, with a year on both sides.
        if (before == ',' && YearEndingBefore(text, p) is { } listed && YearAfterLink(text, end)) return IsYearContext(text, listed, 4);
        return word.Equals("between", StringComparison.OrdinalIgnoreCase) && YearAfterLink(text, end, "and");
    }

    private static readonly HashSet<string> YearLinks = new(StringComparer.OrdinalIgnoreCase) { "to", "and", "or", "through" };

    /// <summary>Where the four-digit year standing just before <paramref name="end"/> (spaces and a comma between) starts.</summary>
    private static int? YearEndingBefore(string text, int end)
    {
        int e = end;
        while (e > 0 && (char.IsWhiteSpace(text[e - 1]) || text[e - 1] == ',')) e--;
        return e >= 4 && IsFourDigitYear(text, e - 4) && (e == 4 || !char.IsLetter(text[e - 5]) && text[e - 5] is not '.' and not '_')
            ? e - 4 : null;
    }

    /// <summary>"1996 and 1998", "1991, 1998" (the later number not a count): what follows the number ending at <paramref name="end"/>.</summary>
    private static bool YearAfterLink(string text, int end, params string[] links)
    {
        if (links.Length == 0) links = [",", "and", "or", ", and", ", or"];
        foreach (string link in links)
        {
            // "," then a space; a word with a space on each side; ", and" with both. Any white space is a space.
            int at = end;
            bool matched = true;
            foreach (string part in link.Split(' '))
            {
                if (part != ",")
                {
                    if (at >= text.Length || !char.IsWhiteSpace(text[at])) { matched = false; break; }
                    while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
                }
                if (string.CompareOrdinal(text, at, part, 0, part.Length) != 0) { matched = false; break; }
                at += part.Length;
            }
            if (!matched || at >= text.Length || !char.IsWhiteSpace(text[at])) continue;
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            if (IsFourDigitYear(text, at) && !CountedNounFollows(text, at + 4)) return true;
        }
        return false;
    }

    /// <summary>"in 1500 patients": a lowercase plural after the number makes it a count.</summary>
    private static bool CountedNounFollows(string text, int end)
    {
        int b = end;
        while (b < text.Length && char.IsWhiteSpace(text[b])) b++;
        int e = b;
        while (e < text.Length && char.IsLetter(text[e])) e++;
        return e - b >= 4 && char.IsLower(text[b]) && text[e - 1] == 's';
    }

    /// <summary>Whether the range starting at <paramref name="start"/> follows a volume colon or a page label.</summary>
    private static bool IsPageRange(string text, int start)
    {
        if (start > 0 && text[start - 1] == ':') return true;
        string? word = PreviousWord(text, start);
        return word is not null && word.TrimEnd(':') is "pp." or "p." or "pp" or "pages" or "page" or "Pages" or "Page";
    }

    private static bool IsFourDigitYear(string text, int start)
        => start >= 0 && start + 4 <= text.Length
           && text.AsSpan(start, 4).ToString() is var digits && digits.All(char.IsAsciiDigit)
           && (start + 4 == text.Length || !char.IsAsciiDigit(text[start + 4]))
           && (start == 0 || !char.IsAsciiDigit(text[start - 1]))
           && int.Parse(digits) is >= 1100 and <= 2099;

    /// <summary>The word ending just before <paramref name="end"/>, skipping spaces and a trailing comma.</summary>
    private static string? PreviousWord(string text, int end)
    {
        int e = end;
        while (e > 0 && (char.IsWhiteSpace(text[e - 1]) || text[e - 1] == ',')) e--;
        int b = e;
        while (b > 0 && !char.IsWhiteSpace(text[b - 1]) && text[b - 1] is not '(' and not ';') b--;
        return b < e ? text[b..e] : null;
    }

    /// <summary>
    /// ISSN and ISBN digits are spoken one at a time: "1532-4168" read as two cardinals joined by
    /// a hyphen is neither the identifier nor a number.
    /// </summary>
    private static (int Length, string Words)? IdentifierAt(string text, int offset)
    {
        string? label = PreviousWord(text, offset)?.TrimEnd(':');
        bool labelled = label is not null && IdentifierLabels.Contains(label);
        // A second ISSN later in the same line: "ISSN: 0747-4938 (Print) 1532-4168 (Online)". The
        // ISSN shape (four digits, hyphen, three digits and a check digit) is only trusted with the
        // label nearby, because "1990-1995" has the same shape.
        if (!labelled && !(IsIssnShaped(text, offset)
                && text.AsSpan(Math.Max(0, offset - 48), Math.Min(48, offset)).Contains("ISSN", StringComparison.OrdinalIgnoreCase)))
            return null;
        int end = offset;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '-' or 'X' or 'x')) end++;
        while (end > offset && text[end - 1] == '-') end--;
        var words = text[offset..end].Where(c => c != '-').Select(c => c is 'X' or 'x' ? "ex" : Small[c - '0']);
        return (end - offset, string.Join(" ", words));
    }

    private static readonly HashSet<string> IdentifierLabels = new(StringComparer.OrdinalIgnoreCase) { "ISSN", "ISBN", "e-ISSN", "eISSN" };

    private static bool IsIssnShaped(string text, int offset)
        => offset + 9 <= text.Length
           && text.AsSpan(offset, 4).IndexOfAnyExceptInRange('0', '9') < 0
           && text[offset + 4] == '-'
           && text.AsSpan(offset + 5, 3).IndexOfAnyExceptInRange('0', '9') < 0
           && (char.IsAsciiDigit(text[offset + 8]) || text[offset + 8] is 'X' or 'x')
           && (offset + 9 == text.Length || !char.IsLetterOrDigit(text[offset + 9]));

    private static string Integer(long n)
    {
        if (n < 20) return Small[n];
        if (n < 100) return Tens[n / 10] + (n % 10 == 0 ? "" : " " + Small[n % 10]);
        foreach (var (scale, label) in new[] { (1_000_000_000L, "billion"), (1_000_000L, "million"), (1000L, "thousand"), (100L, "hundred") })
            if (n >= scale) return Integer(n / scale) + " " + label + (n % scale == 0 ? "" : " " + Integer(n % scale));
        throw new InvalidOperationException();
    }
}

/// <summary>
/// Digital Object Identifiers, read as "DOI link" rather than spelled out ("ten point one zero
/// nine three slash…"), which no listener can use. The reader's choice, 2026-11-19.
/// </summary>
/// <remarks>
/// Recognised as a doi.org link (with or without the scheme, "dx." or "www."), as "doi:" or
/// "DOI" followed by the identifier, or as a bare identifier: "10.", a registrant code of four to
/// nine digits, a slash and a suffix. Sentence punctuation after it stays: "…/nbag025." keeps
/// its full stop.
/// </remarks>
public static class Dois
{
    public const string Spoken = "DOI link";

    private static readonly System.Text.RegularExpressions.Regex Pattern = new(
        @"\G(?:(?:https?://)?(?:dx\.|www\.)?doi\.org/|(?:doi|DOI)\s*:?\s*)?10\.\d{4,9}/\S+",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The length of a DOI starting at <paramref name="offset"/>, or null.</summary>
    public static int? At(string text, int offset)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (offset > 0 && (char.IsLetterOrDigit(text[offset - 1]) || text[offset - 1] is '/' or '.')) return null;
        char c = text[offset];
        if (c is not ('1' or 'h' or 'H' or 'd' or 'D' or 'w')) return null;
        var m = Pattern.Match(text, offset);
        if (!m.Success) return null;
        int length = m.Length;
        // Trailing punctuation belongs to the sentence, a closing bracket to the text around it
        // unless the DOI opened one itself (suffixes such as "(02)00043-8" exist).
        while (length > 0)
        {
            char last = text[offset + length - 1];
            if (last is '.' or ',' or ';' or ':' or '"' or '\'' or '\u201D' or '\u2019') { length--; continue; }
            if (last is ')' or ']')
            {
                var span = text.AsSpan(offset, length);
                char open = last == ')' ? '(' : '[';
                if (span.Count(open) < span.Count(last)) { length--; continue; }
            }
            break;
        }
        // The identifier must still have its suffix after the slash.
        string kept = text.Substring(offset, length);
        int slash = kept.IndexOf('/', kept.IndexOf("10.", StringComparison.Ordinal));
        return slash >= 0 && slash < length - 1 ? length : null;
    }
}

/// <summary>
/// The spoken-word table for symbols and abbreviations, plus a user pronunciation dictionary that
/// takes precedence.
/// </summary>
public static class SpeechExpansions
{
    /// <summary>Built-in expansions. Deliberately small and inspectable; a large rewrite of prose by rule is not the design.</summary>
    public static readonly IReadOnlyDictionary<string, string> BuiltIn = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["§"] = "section ", ["§§"] = "sections ",
        ["%"] = " percent", ["‰"] = " per mille",
        ["e.g."] = "for example, ", ["i.e."] = "that is, ", ["et al."] = "and others",
        ["cf."] = "compare ", ["vs."] = "versus ", ["viz."] = "namely, ",
        ["Fig."] = "Figure ", ["fig."] = "figure ", ["Figs."] = "Figures ",
        ["Eq."] = "Equation ", ["eq."] = "equation ", ["Eqs."] = "Equations ",
        ["Tab."] = "Table ", ["tbl."] = "table ",
        ["No."] = "number ", ["nos."] = "numbers ",
        ["pp."] = "pages ", ["p."] = "page ",
        ["Dr."] = "Doctor ", ["Prof."] = "Professor ", ["Mr."] = "Mister ", ["Mrs."] = "Misses ", ["Ms."] = "M S ",
        ["St."] = "Saint ",
        ["†"] = "", ["‡"] = "", ["¶"] = "",
        ["°C"] = " degrees Celsius", ["°F"] = " degrees Fahrenheit", ["°"] = " degrees",
        ["µ"] = "micro", ["Ω"] = "ohm", ["€"] = " euro", ["£"] = " pound", ["¥"] = " yen",
        ["→"] = " tends to ", ["←"] = " is assigned ", ["↔"] = " if and only if ",
        ["•"] = "", ["·"] = " ",
    };

    /// <summary>Merges the built-in table with user overrides. A user entry always wins.</summary>
    public static Dictionary<string, string> BuildTable(IReadOnlyDictionary<string, string>? userDictionary)
    {
        var table = new Dictionary<string, string>(BuiltIn, StringComparer.Ordinal);
        if (userDictionary is not null)
            foreach (var (k, v) in userDictionary) table[k] = v;
        return table;
    }

    /// <summary>Longest match at an offset, so "e.g." wins over "e" and "§§" over "§".</summary>
    /// <remarks>
    /// An entry that begins or ends with a letter or digit is a word, and matches only as a whole
    /// word: "p." is not the end of "Chap." or "overlap.", nor the start of "p.adjust", and "SVR" is
    /// not the start of "SVRs". Symbols ("%", "§", "°C") match anywhere.
    /// </remarks>
    public static (string Replacement, int Length)? LongestMatchAt(string s, int offset, IReadOnlyDictionary<string, string> table)
    {
        int maxLen = Math.Min(12, s.Length - offset);
        for (int len = maxLen; len >= 1; len--)
        {
            var candidate = s.AsSpan(offset, len).ToString();
            if (table.TryGetValue(candidate, out var replacement) && IsWholeWord(s, offset, candidate))
                return (replacement, len);
        }
        return null;
    }

    private static bool IsWholeWord(string s, int offset, string key)
    {
        int end = offset + key.Length;
        if (char.IsLetterOrDigit(key[0]) && offset > 0 && char.IsLetterOrDigit(s[offset - 1])) return false;
        if (end < s.Length)
        {
            char next = s[end];
            if (char.IsLetterOrDigit(key[^1]) && char.IsLetterOrDigit(next)) return false;
            // An abbreviation's full stop followed by a letter is part of a name ("p.adjust").
            if (key[^1] == '.' && char.IsLetter(key[0]) && char.IsLetter(next)) return false;
        }
        return true;
    }
}
