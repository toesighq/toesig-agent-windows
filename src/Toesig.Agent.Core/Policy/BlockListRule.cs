using System.Globalization;
using System.Text;

namespace Toesig.Agent.Core.Policy;

/// <summary>
/// Which block-list entries the agent acts on (ADR-0097, decided on its option 1 on 2026-12-15): an entry that holds at least three
/// letters or digits and no space at either end. The agent closes any program whose name contains an entry, ignoring case, so an entry of
/// one or two letters, or one with a space at an end, matches far more than it names: a single "e" would close nearly every program a
/// family has open. The server refuses such an entry where a school saves it and leaves it out of the list it sends; this is the same rule
/// where the list is used, so an older or a hostile server's list cannot do it either. The cases in this rule's tests are the ones the
/// server's and the Mac agent's copies are tested with, so the three copies count alike.
/// </summary>
public static class BlockListRule
{
    /// <summary>The fewest letters or digits an entry may hold.</summary>
    public const int MinLettersOrDigits = 3;

    /// <summary>
    /// Whether the agent acts on <paramref name="entry"/>. Counted by Unicode code point and general category (every letter and every
    /// number category), and a space is Unicode's white space or U+FEFF, as the server's and the Mac's copies count; a lone surrogate is
    /// neither.
    /// </summary>
    public static bool Allows(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Rune[] points = [.. entry.EnumerateRunes()];
        if (points.Length == 0 || IsSpace(points[0]) || IsSpace(points[^1]))
        {
            return false;
        }

        return points.Count(IsLetterOrDigit) >= MinLettersOrDigits;
    }

    // EnumerateRunes gives U+FFFD for a lone surrogate, which is neither a space nor a letter, as JavaScript's code point walk gives the
    // surrogate itself, which is neither either.
    private static bool IsSpace(Rune point) => Rune.IsWhiteSpace(point) || point.Value == 0xFEFF;

    private static bool IsLetterOrDigit(Rune point) => Rune.GetUnicodeCategory(point) is UnicodeCategory.UppercaseLetter
        or UnicodeCategory.LowercaseLetter
        or UnicodeCategory.TitlecaseLetter
        or UnicodeCategory.ModifierLetter
        or UnicodeCategory.OtherLetter
        or UnicodeCategory.DecimalDigitNumber
        or UnicodeCategory.LetterNumber
        or UnicodeCategory.OtherNumber;
}
