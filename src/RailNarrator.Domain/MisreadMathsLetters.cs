namespace RailNarrator.Domain;

/// <summary>
/// Puts back maths letters that a text layer gives as some other character, whatever the page:
/// the variant rho "ϱ" arrives as U+033A COMBINING INVERTED BRIDGE BELOW.
/// </summary>
/// <remarks>
/// <para>
/// Found in three of 149 arXiv papers (issue #97), set in Computer Modern and in txfonts alike,
/// 463 times, and standing for "ϱ" every time ("̺ P (X) := inf", "Let ̺ ∈ N", "− 6̺ = 0"); the
/// formula model reads the same glyphs as <c>\varrho</c>. As extracted, the mark is unreadable to
/// a listener, combines with the letter before it ("d̺" is one character to a tokeniser), and
/// made the formula text-layer check report a rho the page "does not have".
/// </para>
/// <para>
/// The mark is a phonetic diacritic (apical articulation), which an academic text layer has no
/// other use for, so the page needs no evidence first, unlike <see cref="LegacyMathsEncoding"/>.
/// One character for one, so every offset and character box of the page stays valid.
/// </para>
/// </remarks>
public static class MisreadMathsLetters
{
    /// <summary>The character a text layer gives in place of "ϱ".</summary>
    public const char VarrhoAsMark = '̺';

    /// <summary>"ϱ", GREEK RHO SYMBOL.</summary>
    public const char Varrho = 'ϱ';

    /// <summary>
    /// <paramref name="text"/> with the letters restored, or the same instance when it has none.
    /// The length never changes.
    /// </summary>
    public static string Restore(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains(VarrhoAsMark, StringComparison.Ordinal) ? text.Replace(VarrhoAsMark, Varrho) : text;
    }
}
