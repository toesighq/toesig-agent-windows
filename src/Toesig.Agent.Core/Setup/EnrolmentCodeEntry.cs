using System.Buffers;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// The eight cells of the enrolment code and every rule about what may go in them (as the macOS agent's EnrolmentCodeEntry): a value with
/// no window, so each rule is asserted where nothing else can go wrong. Setup's window draws it and owns the keyboard; this decides what a
/// keystroke or a paste means.
/// <para>
/// The alphabet is the server's (<see cref="EnrolmentClient.Alphabet"/>): no O, 0, I, 1 or L, the characters a person misreads off a phone.
/// So a letter or digit outside it is always a mistake, never another spelling of a right answer, and it is refused with a reason rather
/// than dropped, which would hide the mistake, or kept, which would send the server something it can only turn away. Anything that is not
/// a letter or a digit (a dash, a space, a full stop at the end of a pasted sentence, an emoji, half of a character Windows sent in two
/// halves) carries nothing and is ignored, as the server ignores it.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EnrolmentCodeEntry
{
    /// <summary>How many characters a code has.</summary>
    public const int Length = 8;

    /// <summary>How many characters each of the two groups shows.</summary>
    public const int GroupLength = 4;

    /// <summary>The letters and digits the alphabet leaves out.</summary>
    public static readonly IReadOnlyList<char> Excluded = ['O', '0', 'I', '1', 'L'];

    /// <summary>
    /// The longest text a keystroke or a paste is read from. A code is eight characters, so anything longer than this is refused as too long
    /// without being read through: a paste of millions of characters must not hold the window.
    /// </summary>
    public const int LongestInput = 1024;

    /// <summary>The longest character a refusal names whole; a longer one (a letter carrying a heap of marks) is named by its first letter.</summary>
    public const int LongestNamed = 16;

    private readonly char?[] _cells = new char?[Length];

    /// <summary>Why a character, or a whole paste, was not taken.</summary>
    public enum RefusalKind
    {
        /// <summary>One of O, 0, I, 1 or L.</summary>
        Excluded,

        /// <summary>Another letter or digit the alphabet does not hold: an accent, another script.</summary>
        Unused,

        /// <summary>More than eight characters, which is not a code.</summary>
        TooLong,
    }

    /// <summary>The cell the next character lands in; it stays on the last cell after the eighth character.</summary>
    public int Active { get; private set; }

    /// <summary>
    /// The cursor is after the last character of a complete code, not on a cell a person chose: without it, a ninth keystroke would
    /// silently replace the eighth character and the code would still read as complete. Cleared by anything that moves the cursor.
    /// </summary>
    public bool AtEnd { get; private set; }

    /// <summary>What the cells hold, in order: exactly what is sent. The dash is the display's and is not here.</summary>
    public string Value => string.Concat(_cells.Where(c => c is not null).Select(c => c!.Value));

    /// <summary>
    /// The school's short name, when the whole of a code from a school's own server was pasted, the name in front (W61-S10, as the Mac's). It
    /// is in no cell, and it goes when the code it came with does.
    /// </summary>
    public string? School { get; private set; }

    /// <summary>What is sent to the server: the cells, with the school's name in front when the paste had one.</summary>
    public string Sent => School is { } school ? new NamedCode(school, Value).Text : Value;

    /// <summary>The name a paste brought put aside, once the parent has put another in the school's own field.</summary>
    public void ForgetSchool() => School = null;

    /// <summary>How many cells hold a character.</summary>
    public int Filled => _cells.Count(c => c is not null);

    /// <summary>Every cell holds a character; Continue opens on this and nothing else.</summary>
    public bool Complete => Filled == Length;

    /// <summary>The character in cell <paramref name="index"/>, or null while it is empty.</summary>
    public char? Cell(int index) => _cells[index];

    /// <summary>
    /// Characters typed: each lands in the active cell, replacing what was there, and the cursor moves on, except after the eighth, where a
    /// further one is refused rather than replacing it. A refused character is dropped and the ones either side are still entered. Returns
    /// the first refusal, with the character it was about, or null.
    /// </summary>
    public (RefusalKind Kind, string Character)? Type(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > LongestInput)
        {
            return (RefusalKind.TooLong, "");
        }

        (RefusalKind, string)? first = null;
        foreach (string raw in Characters(text))
        {
            switch (Classify(raw, out char cell, out (RefusalKind, string)? refusal))
            {
                case Kind.Ignorable:
                    continue;
                case Kind.Refused:
                    first ??= refusal;
                    continue;
                default:
                    if (AtEnd)
                    {
                        first ??= (RefusalKind.TooLong, raw);
                        continue;
                    }

                    if (Filled == 0)
                    {
                        // Emptied and typed afresh: another code, which came with no name.
                        School = null;
                    }

                    _cells[Active] = cell;
                    if (Active < Length - 1)
                    {
                        Active++;
                    }
                    else
                    {
                        AtEnd = true;
                    }

                    break;
            }
        }

        return first;
    }

    /// <summary>
    /// A paste replaces the whole code and is taken or refused as a unit: the usual case is the whole code pasted, and a paste with one bad
    /// character in it is probably not a code at all, so filling the cells with part of it would look like progress. Nothing to paste is not
    /// a refusal and changes nothing.
    /// </summary>
    public (RefusalKind Kind, string Character)? Paste(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > LongestInput)
        {
            return (RefusalKind.TooLong, "");
        }

        // A name is given out in small letters, and a phone may put a capital in front of it. Three groups that are all capitals are a paste
        // that is too long, as they always were, and not a school (as the Mac's).
        NamedCode? named = text.TakeWhile(c => c != '-').Any(char.IsLower) && NamedCode.TryRead(text, out NamedCode? read) ? read : null;
        var collected = new List<char>();
        foreach (string raw in Characters(named?.Code ?? text))
        {
            switch (Classify(raw, out char cell, out (RefusalKind, string)? refusal))
            {
                case Kind.Ignorable:
                    continue;
                case Kind.Refused:
                    return refusal;
                default:
                    collected.Add(cell);
                    break;
            }
        }

        if (collected.Count == 0)
        {
            return null;
        }

        if (collected.Count > Length)
        {
            return (RefusalKind.TooLong, "");
        }

        School = named?.School;
        Array.Clear(_cells);
        for (int i = 0; i < collected.Count; i++)
        {
            _cells[i] = collected[i];
        }

        Active = Math.Min(collected.Count, Length - 1);
        AtEnd = collected.Count == Length;
        return null;
    }

    /// <summary>
    /// Removes the character a person expects to go: on a filled cell it clears that cell and stays, so retyping fills the gap; on an empty
    /// one it steps back and clears the one before. Never "always step back", which after the eighth character would leave the seventh to be
    /// overwritten by the eighth retyped.
    /// </summary>
    public void Backspace()
    {
        AtEnd = false;
        if (_cells[Active] is not null)
        {
            _cells[Active] = null;
        }
        else if (Active > 0)
        {
            Active--;
            _cells[Active] = null;
        }
    }

    /// <summary>Clears the current cell and stays.</summary>
    public void DeleteForward()
    {
        AtEnd = false;
        _cells[Active] = null;
    }

    /// <summary>Moves the cursor one cell left.</summary>
    public void MoveLeft()
    {
        AtEnd = false;
        Active = Math.Max(0, Active - 1);
    }

    /// <summary>Moves the cursor one cell right.</summary>
    public void MoveRight()
    {
        AtEnd = false;
        Active = Math.Min(Length - 1, Active + 1);
    }

    /// <summary>A click on a cell, clamped: a hit-test is arithmetic, and a crash in a parent's setup window is not allowed.</summary>
    public void Select(int index)
    {
        AtEnd = false;
        Active = Math.Clamp(index, 0, Length - 1);
    }

    private enum Kind
    {
        Cell,
        Ignorable,
        Refused,
    }

    // A character as a person sees one: a letter with an accent typed as two code points is one refusal, never two.
    private static IEnumerable<string> Characters(string text)
    {
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            yield return elements.GetTextElement();
        }
    }

    private static Kind Classify(string raw, out char cell, out (RefusalKind, string)? refusal)
    {
        cell = '\0';
        refusal = null;

        // Half of a character, which Windows sends in two halves when it is typed and a paste or Narrator can hand over alone, is no letter
        // and carries nothing; reading it as one would throw.
        if (Rune.DecodeFromUtf16(raw, out Rune first, out _) != OperationStatus.Done || (!Rune.IsLetter(first) && !Rune.IsNumber(first)))
        {
            return Kind.Ignorable;
        }

        // A letter whose capital is more than one character cannot fill one cell, and is not in the alphabet either way: a letter typed with
        // a separate accent stays two characters in capitals, and one outside the first plane is two halves. (The German sharp s keeps its
        // own capital here, one character, and the alphabet refuses it below.)
        string upper = raw.ToUpperInvariant();
        if (upper.Length != 1)
        {
            refusal = (RefusalKind.Unused, Named(raw, first));
            return Kind.Refused;
        }

        char character = upper[0];
        if (EnrolmentClient.Alphabet.Contains(character, StringComparison.Ordinal))
        {
            cell = character;
            return Kind.Cell;
        }

        refusal = (Excluded.Contains(character) ? RefusalKind.Excluded : RefusalKind.Unused, upper);
        return Kind.Refused;
    }

    // What a refusal calls the character: the whole of it, unless it carries more marks than a person types, when its first letter alone,
    // so a pasted letter under thousands of marks is not drawn as a sentence taller than the window.
    private static string Named(string raw, Rune first) => raw.Length <= LongestNamed ? raw : first.ToString();
}
