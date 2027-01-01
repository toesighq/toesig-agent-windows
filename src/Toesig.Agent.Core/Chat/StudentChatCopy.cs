using System.Text.RegularExpressions;

namespace Toesig.Agent.Core.Chat;

/// <summary>
/// Every word a student reads in the chat panel (W35-S9, as the macOS agent's StudentChatCopy, W6), in one file so the honesty test
/// walks it. The teacher is named, not the product; and a message is never said to have arrived when the agent does not know it has:
/// the student's own line says "sending" until the server has it.
/// </summary>
public static class StudentChatCopy
{
    public const string Title = "Messages with your teacher";

    /// <summary>Under the title, so a child knows who can read it, a parent's copy included (D477, the owner's words, as the Mac).</summary>
    public const string Scope = "The staff at your school who supervise this room can read what you write here, and your parent or guardian can ask the school for a copy. Other students cannot.";

    public const string ReplyLabel = "Write a message to your teacher";

    public const string SendButton = "Send";

    public const string NoMessages = "No messages yet";

    public const string Conversation = "Conversation";

    public const string You = "You";

    public const string Sending = "sending";

    /// <summary>A line written with no connection: kept, and sent when the connection and the room come back.</summary>
    public const string Offline = "You are not connected right now. Your message will be sent when the connection comes back.";

    /// <summary>A break or a "finished" that could not be sent: not kept, so the student is told to try again.</summary>
    public const string NotSent = "You are not connected right now, so your teacher was not told. Try again when the connection comes back.";

    /// <summary>Said aloud from the notification-area icon when a message waits because the panel is closed; it names no message.</summary>
    public const string UnreadAnnouncement = "You have a new message from your teacher. Open the Toesig icon in the notification area to read it.";

    public const string CloseButton = "Close messages";

    public const string AwayButton = "I'm stepping away";

    public const string BackButton = "I'm back";

    /// <summary>A request to a person, and the wording says so.</summary>
    public const string FinishButton = "Tell my teacher I've finished";

    /// <summary>After "I've finished": a request, never a release.</summary>
    public const string FinishSent = "Your teacher has been told you have finished. They will release you.";

    /// <summary>A message that went to everyone in the room.</summary>
    public static string RoomPrefix(string teacher) => $"{teacher}, to everyone in the room:";

    /// <summary>What a screen reader offers for a link: the site, so a child knows where it goes before choosing to open it.</summary>
    public static string OpenLink(string site) => $"Open {site}";

    /// <summary>
    /// The sentence the stepping-away button turns on (D48, ADR-0035): capture does not stop, and a control a child could read as a
    /// privacy pause would be worse than none.
    /// </summary>
    public static string AwayNotice(string school) => $"Away - {school} is still recording this screen";

    /// <summary>
    /// A teacher's message as the panel may draw it: bidirectional and invisible formatting characters and other control characters
    /// removed, so a line cannot read differently from what it is or a link from where it goes; line breaks kept, at most two in a row,
    /// so a message cannot draw lines that pass for the panel's own.
    /// </summary>
    public static string CleanBody(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var kept = new System.Text.StringBuilder(body.Length);
        foreach (System.Text.Rune rune in body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').EnumerateRunes())
        {
            System.Globalization.UnicodeCategory category = System.Text.Rune.GetUnicodeCategory(rune);
            if (rune.Value is '\n' or 0x2028 or 0x2029)
            {
                kept.Append('\n');
            }
            else if (rune.Value == '\t')
            {
                kept.Append(' ');
            }
            else if (category is not (System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                     or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.PrivateUse))
            {
                kept.Append(rune.ToString());
            }
        }

        // Each line without its trailing spaces, so lines of only spaces collapse like empty ones.
        string text = string.Join('\n', kept.ToString().Split('\n').Select(line => line.TrimEnd()));
        while (text.Contains("\n\n\n", StringComparison.Ordinal))
        {
            text = text.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        }

        return text.Trim();
    }

    /// <summary>The icon's menu row that opens the conversation, with how many messages wait.</summary>
    public static string OpenChatRow(int unread) => unread > 0 ? $"{Title} ({unread} new)" : Title;
}

/// <summary>
/// The links a student may open from a teacher's message (as W30-S2-AC2): only http and https, since a <c>file:</c> link would open a
/// file on the family's computer and another scheme would start whatever has claimed it. Anything else stays plain text, and nothing
/// opens unless the student clicks it.
/// </summary>
public static partial class ChatLinks
{
    /// <summary>Each openable link in <paramref name="body"/>: where it starts, how long it is, and the address.</summary>
    public static IReadOnlyList<(int Start, int Length, Uri Address)> Openable(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var links = new List<(int, int, Uri)>();
        foreach (Match match in Candidate().Matches(body))
        {
            string text = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '\'', '"');
            if (Uri.TryCreate(text, UriKind.Absolute, out Uri? address)
                && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
                && !string.IsNullOrEmpty(address.Host)
                && string.IsNullOrEmpty(address.UserInfo))
            {
                links.Add((match.Index, text.Length, address));
            }
        }

        return links;
    }

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Candidate();
}
