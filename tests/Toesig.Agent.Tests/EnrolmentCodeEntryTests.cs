using System.Runtime.Versioning;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Setup;
using static Toesig.Agent.Core.Setup.EnrolmentCodeEntry;

namespace Toesig.Agent.Tests;

/// <summary>
/// The enrolment code's eight cells and every rule about what goes in them (as the macOS agent's EnrolmentCodeEntry, W18-S4-AC6 on the Mac):
/// the server's alphabet and its five missing characters, typing that fills and moves on and refuses a ninth rather than replacing the
/// eighth, a paste that replaces the whole code or is refused whole and the backspace, delete and arrows a person expects.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class EnrolmentCodeEntryTests
{
    public static void Run(Harness h)
    {
        h.Section("the enrolment code's cells: the server's alphabet, typing, pasting and editing (as W18-S4-AC6 on the Mac)");

        string lettersAndDigits = string.Concat(Enumerable.Range('A', 26).Select(c => (char)c)) + "0123456789";
        h.Expect(lettersAndDigits.Where(c => !EnrolmentClient.Alphabet.Contains(c, StringComparison.Ordinal)).SequenceEqual(Excluded.OrderBy(c => lettersAndDigits.IndexOf(c, StringComparison.Ordinal))), "the five left out (O, 0, I, 1 and L) are exactly the letters and digits the server's alphabet lacks");

        var entry = new EnrolmentCodeEntry();
        h.Expect(entry.Type("abcd") is null && entry.Value == "ABCD" && entry.Active == 4 && !entry.Complete, "typing fills a cell each and moves on, in capitals");
        h.Expect(entry.Type("-e f.") is null && entry.Value == "ABCDEF", "a dash, a space or a full stop carries nothing and is ignored, as the server ignores it");
        h.Expect(entry.Type("o") is { Kind: RefusalKind.Excluded } excluded && excluded.Character == "O" && entry.Value == "ABCDEF", "one of O, 0, I, 1 or L is refused, and named");
        h.Expect(entry.Type("\u00e9") is { Kind: RefusalKind.Unused } accented && accented.Character == "\u00c9" && entry.Value == "ABCDEF", "another letter the alphabet lacks is refused too, never dropped in silence");
        h.Expect(entry.Type("gh") is null && entry.Complete && entry.AtEnd && entry.Value == "ABCDEFGH", "the eighth completes the code, and the cursor rests after it");
        h.Expect(entry.Type("j") is { Kind: RefusalKind.TooLong } && entry.Value == "ABCDEFGH", "a ninth is refused rather than quietly replacing the eighth");
        h.Expect(new EnrolmentCodeEntry().Type("ab1cd") is { Kind: RefusalKind.Excluded } && TypedAround("ab1cd") == "ABCD", "a refused character is dropped and the ones either side of it are still entered");

        entry.Backspace();
        h.Expect(entry.Value == "ABCDEFG" && entry.Active == 7 && !entry.AtEnd, "after the eighth, backspace clears the eighth and stays, so the right character retyped fills it again");
        entry.Backspace();
        h.Expect(entry.Value == "ABCDEF" && entry.Active == 6, "on an empty cell, backspace steps back and clears the one before");
        entry.MoveLeft();
        entry.MoveLeft();
        entry.DeleteForward();
        h.Expect(entry.Value == "ABCDF" && entry.Cell(4) is null && entry.Active == 4, "delete clears the cell the cursor is on and stays");
        entry.Select(99);
        h.Expect(entry.Active == Length - 1 && !entry.AtEnd, "a click past the last cell is clamped to it, never a crash");
        entry.Select(-3);
        h.Expect(entry.Active == 0, "and one before the first to the first");

        var pasted = new EnrolmentCodeEntry();
        pasted.Type("XY");
        h.Expect(pasted.Paste("abcd-efgh") is null && pasted.Value == "ABCDEFGH" && pasted.AtEnd, "a paste replaces the whole code, the dash ignored");
        h.Expect(pasted.Paste("abcd-efg1") is { Kind: RefusalKind.Excluded } && pasted.Value == "ABCDEFGH", "a paste holding a character a code never has is refused whole, and what was there stays");
        h.Expect(pasted.Paste("abcd-efgh-j") is { Kind: RefusalKind.TooLong } && pasted.Value == "ABCDEFGH", "and one of more than eight is refused whole, never cut to length");
        h.Expect(pasted.Paste("  \n ") is null && pasted.Value == "ABCDEFGH", "an empty paste changes nothing");
        h.Expect(pasted.Paste("abc") is null && pasted.Value == "ABC" && pasted.Active == 3 && !pasted.Complete, "a short paste fills from the first cell, the cursor after it");
        h.Expect(pasted.Paste("\u00df") is { Kind: RefusalKind.Unused, Character: "\u00df" }, "the German sharp s, which keeps its own capital, is a letter the alphabet lacks, and refused by name");
        h.Expect(pasted.Paste("e\u0301") is { Kind: RefusalKind.Unused, Character: "e\u0301" }, "a letter typed with a separate accent, two characters even in capitals, cannot fill one cell, and is refused as the one character it looks like");

        h.Section("half a character, a letter beyond the first plane, a heap of marks and a paste of millions: none throws, none holds the window");
        var halves = new EnrolmentCodeEntry();
        h.Expect(halves.Type("ab\uD835") is null && halves.Value == "AB", "half of a character alone, as Windows sends a character beyond the first plane in two halves, carries nothing and is ignored, the letters before it still entered");
        h.Expect(halves.Type("\uDC00c") is null && halves.Value == "ABC" && halves.Paste("\uD835") is null && halves.Value == "ABC", "and so is a second half alone, typed or pasted");
        h.Expect(halves.Type("\ud83d\ude00") is null && halves.Value == "ABC", "an emoji, whole, is no letter and is ignored, as a dash is");
        h.Expect(halves.Type("\U0001D400") is { Kind: RefusalKind.Unused, Character: "\U0001D400" } && halves.Value == "ABC", "a mathematical capital A, a letter beyond the first plane, is refused by name, never taken for the A it resembles");
        string heaped = "a" + new string('\u0301', 100);
        h.Expect(halves.Type(heaped) is { Kind: RefusalKind.Unused, Character: "a" }, "a letter under a hundred marks is refused, and named by its letter alone, so the sentence is never taller than the window");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        string vast = new('a', 20_000_000);
        h.Expect(halves.Paste(vast) is { Kind: RefusalKind.TooLong } && halves.Type(vast) is { Kind: RefusalKind.TooLong } && halves.Value == "ABC" && timer.ElapsedMilliseconds < 1000, $"a paste of twenty million characters is refused as too long without being read through ({timer.ElapsedMilliseconds} ms), and nothing changes");
        h.Expect(halves.Paste(new string(' ', LongestInput) + "abcd") is { Kind: RefusalKind.TooLong } && halves.Paste(new string(' ', LongestInput - 8) + "abcdefgh") is null && halves.Value == "ABCDEFGH", $"the limit is {LongestInput} characters, spaces counted: a code inside it is taken");
    }

    private static string TypedAround(string text)
    {
        var entry = new EnrolmentCodeEntry();
        _ = entry.Type(text);
        return entry.Value;
    }
}
