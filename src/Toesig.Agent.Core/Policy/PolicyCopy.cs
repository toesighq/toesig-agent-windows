using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Core.Policy;

/// <summary>
/// What the student is told about an application the room's block list names, in the macOS agent's words (its PolicyController's
/// closedNotice and notAllowedNotice): a title and a text, as the Mac's notice has. A room with no name reads as this room, as the Windows
/// agent has said since W35, and an application with none as an application. Unlike the Mac's, whose card wraps, the names are cleaned and
/// cut here, because the notice holds to the 63 and 255 characters of the notification it replaced (D209).
/// </summary>
public static class PolicyCopy
{
    /// <summary>The notice for <paramref name="app"/>, which closed in <paramref name="room"/> (W5-S2-AC3 on the Mac).</summary>
    public static (string Title, string Text) Closed(string app, string room)
    {
        (string subject, string named, string where) = Words(app, room);
        return ($"{subject} was closed", $"Your school does not allow {named} during {where}.");
    }

    /// <summary>The notice for <paramref name="app"/>, asked to close in <paramref name="room"/> and still open (D155, W46-S2-AC2 on the Mac).</summary>
    public static (string Title, string Text) NotAllowed(string app, string room)
    {
        (string subject, string named, string where) = Words(app, room);
        return ($"{subject} is not allowed in {where}", $"Your school does not allow {named} during {where}. Save your work, then close it.");
    }

    /// <summary>The most characters of an application's own name the words carry, so what was done to it is never cut off after it.</summary>
    public const int MostOfAName = 40;

    /// <summary>
    /// The most characters of a room's name the words carry: the protocol allows two hundred, and the instruction after it ("Save your work,
    /// then close it.") must still fit the notice's 255 with a name of <see cref="MostOfAName"/> before it.
    /// </summary>
    public const int MostOfARoom = 120;

    // The application's name as the title begins with it and as the text names it, and the room's: each one plain line, cleaned as the
    // school's name is. The application chooses its own name, so it is cut to forty characters before the words are made: the notice holds
    // its title to 63 and its text to 255, and a longer name would push "was closed" off the end (the reviews of W53, second round).
    private static (string Subject, string Named, string Where) Words(string app, string room)
    {
        string? name = ThemeBranding.CleanedText(app) is { } cleaned ? Cut(cleaned, MostOfAName) : null;
        string? where = ThemeBranding.CleanedText(room) is { } named ? Cut(named, MostOfARoom) : null;
        return (name ?? "An application", name ?? "this application", where ?? "this room");
    }

    // Cut to <most> characters with an ellipsis, never between the two halves of a character outside the Basic Multilingual Plane, and with
    // no space left before the ellipsis (the reviews of W53, third round).
    private static string Cut(string text, int most)
    {
        if (text.Length <= most)
        {
            return text;
        }

        int keep = most - 1;
        if (char.IsHighSurrogate(text[keep - 1]))
        {
            keep--;
        }

        return text[..keep].TrimEnd() + (char)0x2026;
    }
}
