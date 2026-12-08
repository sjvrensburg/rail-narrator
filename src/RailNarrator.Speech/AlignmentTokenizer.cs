using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RailNarrator.Speech;

/// <summary>
/// The labels the alignment head scores, for one word of a script: the model's own byte-pair vocabulary
/// (<c>alignment_tokenizer/tokenizer.json</c>), read without the tokenizers library.
/// </summary>
/// <remarks>
/// There is no dictionary to fall outside of: a character the vocabulary lacks is written as its UTF-8
/// bytes, each of which is a label, so "ggplot2", "25th" and "demšar" all have labels.
/// <para>
/// Only what a word of a script needs is implemented. The file's normaliser also collapses white space,
/// keeps a full stop between digits and runs a compiled character map; a word from
/// <see cref="RailNarrator.Domain.SpokenWord.Tokenize"/> has no white space and no full stop, and the
/// character map changes nothing in text that is already NFKC (checked over every letter, mark and digit
/// below U+30000: the 32 it touched were ones case folding had taken apart, which is why the text is
/// composed again after folding). The byte-pair merges are applied lowest rank first, as the library does.
/// </para>
/// </remarks>
public sealed class AlignmentTokenizer
{
    private const string WordStart = "▁";

    private readonly Dictionary<string, int> _vocabulary;
    private readonly Dictionary<(string, string), int> _mergeRanks;
    private readonly ConcurrentDictionary<string, int[]> _cache = new(StringComparer.Ordinal);

    /// <summary>The label of a word boundary alone, which the head uses as its blank.</summary>
    public int Blank { get; }

    private AlignmentTokenizer(Dictionary<string, int> vocabulary, Dictionary<(string, string), int> mergeRanks)
    {
        _vocabulary = vocabulary;
        _mergeRanks = mergeRanks;
        Blank = vocabulary.TryGetValue(WordStart, out int blank)
            ? blank
            : throw new InvalidDataException("The alignment vocabulary has no word-boundary label.");
    }

    public static AlignmentTokenizer Load(string tokenizerJsonPath)
    {
        using var stream = File.OpenRead(tokenizerJsonPath);
        return Load(stream);
    }

    public static AlignmentTokenizer Load(Stream tokenizerJson)
    {
        using var document = JsonDocument.Parse(tokenizerJson);
        var model = document.RootElement.GetProperty("model");
        if (model.GetProperty("type").GetString() != "BPE")
            throw new InvalidDataException("The alignment vocabulary is not a byte-pair vocabulary.");
        if (!(model.TryGetProperty("byte_fallback", out var fallback) && fallback.ValueKind == JsonValueKind.True))
            throw new InvalidDataException("The alignment vocabulary does not write unknown characters as bytes.");

        var vocabulary = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in model.GetProperty("vocab").EnumerateObject()) vocabulary[entry.Name] = entry.Value.GetInt32();
        for (int b = 0; b < 256; b++)
            if (!vocabulary.ContainsKey(ByteToken((byte)b)))
                throw new InvalidDataException("The alignment vocabulary lacks a byte label.");

        var ranks = new Dictionary<(string, string), int>();
        int rank = 0;
        foreach (var merge in model.GetProperty("merges").EnumerateArray())
        {
            // Written as ["a", "b"], or as "a b" by older versions of the library.
            (string left, string right) = merge.ValueKind == JsonValueKind.Array
                ? (merge[0].GetString()!, merge[1].GetString()!)
                : SplitPair(merge.GetString()!);
            ranks.TryAdd((left, right), rank++);
        }
        return new AlignmentTokenizer(vocabulary, ranks);
    }

    private static (string, string) SplitPair(string pair)
    {
        int space = pair.IndexOf(' ', StringComparison.Ordinal);
        return space <= 0 ? throw new InvalidDataException("A merge is not a pair.") : (pair[..space], pair[(space + 1)..]);
    }

    /// <summary>
    /// The labels of one word, without the blank. Empty when nothing of the word is spoken text
    /// (punctuation and symbols alone).
    /// </summary>
    public IReadOnlyList<int> Labels(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return _cache.GetOrAdd(word, Encode);
    }

    private int[] Encode(string word)
    {
        string text = Normalise(word);
        if (text.Length == 0) return [];

        // One symbol per character, or per byte of a character the vocabulary lacks.
        var symbols = new List<string>();
        Span<byte> bytes = stackalloc byte[4];
        foreach (var rune in (WordStart + text).EnumerateRunes())
        {
            string character = rune.ToString();
            if (_vocabulary.ContainsKey(character)) { symbols.Add(character); continue; }
            int count = rune.EncodeToUtf8(bytes);
            for (int i = 0; i < count; i++) symbols.Add(ByteToken(bytes[i]));
        }

        // Join the pair that was learned earliest, everywhere it occurs, until no learned pair is left.
        while (symbols.Count > 1)
        {
            int best = int.MaxValue;
            (string, string) pair = default;
            for (int i = 0; i + 1 < symbols.Count; i++)
                if (_mergeRanks.TryGetValue((symbols[i], symbols[i + 1]), out int rank) && rank < best)
                    (best, pair) = (rank, (symbols[i], symbols[i + 1]));
            if (best == int.MaxValue) break;
            string joined = pair.Item1 + pair.Item2;
            if (!_vocabulary.ContainsKey(joined)) throw new InvalidDataException("A merge makes a label the vocabulary lacks.");
            for (int i = 0; i + 1 < symbols.Count; i++)
            {
                if (symbols[i] != pair.Item1 || symbols[i + 1] != pair.Item2) continue;
                symbols[i] = joined;
                symbols.RemoveAt(i + 1);
            }
        }

        var labels = new List<int>(symbols.Count);
        foreach (string symbol in symbols)
        {
            int id = _vocabulary[symbol];
            if (id != Blank) labels.Add(id);
        }
        return [.. labels];
    }

    /// <summary>
    /// A word as the model's labels were written: composed (NFKC), case folded, composed again, and
    /// without control characters, punctuation and symbols.
    /// </summary>
    public static string Normalise(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        string folded = Fold(Compose(word));
        var kept = new StringBuilder(folded.Length);
        foreach (var rune in Compose(folded).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) continue;
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                    or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned:
                case UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
                    or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
                    or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
                    or UnicodeCategory.OtherPunctuation:
                case UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
                    or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol:
                    continue;
                default:
                    kept.Append(rune.ToString());
                    break;
            }
        }
        return kept.ToString();
    }

    // A lone surrogate cannot be composed; it is dropped, as it would be when the text is read as UTF-8.
    private static string Compose(string text)
    {
        if (!text.IsNormalized(NormalizationForm.FormKC))
        {
            try { return text.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException)
            {
                var clean = new StringBuilder(text.Length);
                foreach (var rune in text.EnumerateRunes()) if (rune != Rune.ReplacementChar) clean.Append(rune.ToString());
                return clean.ToString().Normalize(NormalizationForm.FormKC);
            }
        }
        return text;
    }

    /// <summary>
    /// Case folding: lower case, and the few letters whose folded form is not their lower case.
    /// </summary>
    private static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case 'ß' or 'ẞ': folded.Append("ss"); break;
                case 'ς': folded.Append('σ'); break;
                case 'ſ': folded.Append('s'); break;
                case 'İ': folded.Append("i̇"); break;
                case 'ŉ': folded.Append("ʼn"); break;
                default: folded.Append(char.ToLowerInvariant(c)); break;
            }
        }
        return folded.ToString();
    }

    private static string ByteToken(byte value) => $"<0x{value:X2}>";
}
