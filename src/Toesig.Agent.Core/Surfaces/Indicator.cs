using System.Globalization;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Core.Surfaces;

/// <summary>
/// What the indicator says (CLAUDE.md section 8, W35-S6-AC2), as the macOS agent's does: the room, that the school is supervising this
/// computer, whether enhanced screen view is on, who is watching when the server names them, and a notice when the school's branding
/// is not available. The agent never invents a room, a watcher or a school's name; without the school's theme it says Toesig and says
/// the branding is unavailable.
/// </summary>
public sealed record IndicatorContent(
    string DisplayName,
    string AccentColour,
    string ForegroundColour,
    bool HasLogo,
    string? Notice,
    string? RoomName = null,
    string? Watchers = null,
    bool LiveVideo = false,
    byte[]? Logo = null)
{
    public const string DefaultDisplayName = "Toesig";
    public const string DefaultAccent = "#ef8667";
    public const string DefaultForeground = "#13110b";
    public const string BrandingUnavailable = "School branding unavailable";
    public const string LiveVideoLine = "Enhanced screen view is on";

    /// <summary>The lines shown, in order, and read by Narrator in the same order.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            var lines = new List<string>();
            if (Clean(RoomName) is { } room)
            {
                lines.Add(room);
            }

            lines.Add($"{Clean(DisplayName) ?? DefaultDisplayName} is supervising this computer");
            if (LiveVideo)
            {
                lines.Add(LiveVideoLine);
            }

            if (Clean(Watchers) is { } watchers)
            {
                lines.Add(watchers);
            }

            if (Clean(Notice) is { } notice)
            {
                lines.Add(notice);
            }

            return lines;
        }
    }

    /// <summary>
    /// A line as it may be shown: control and invisible formatting characters (a line break, a zero-width space, a direction mark)
    /// removed, so a name from the server is one plain line; null when nothing visible is left.
    /// </summary>
    public static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }

        string kept = new([.. text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))]);
        return string.IsNullOrWhiteSpace(kept) ? null : kept.Trim();
    }

    /// <summary>
    /// The content for <paramref name="school"/>'s branding as kept, or Toesig's own saying the school's is unavailable when none is kept:
    /// one rule for the running agent's indicator and setup's preview of it, so neither names a school the other would not.
    /// </summary>
    public static IndicatorContent ForSchool(ThemeTokens? school, string? roomName, string? watchers = null) => school is not null
        ? new IndicatorContent(school.DisplayName, school.AccentColour, school.ForegroundColour, school.HasLogo, null, roomName, watchers, Logo: school.Logo)
        : Unbranded(roomName, watchers);

    /// <summary>The content when the school's theme is not to hand: Toesig's own name and colours, saying the branding is unavailable.</summary>
    public static IndicatorContent Unbranded(string? roomName = null, string? watchers = null, bool liveVideo = false) =>
        new(DefaultDisplayName, DefaultAccent, DefaultForeground, false, BrandingUnavailable, roomName, watchers, liveVideo);

    /// <summary>A colour written <c>#rrggbb</c> as its red, green and blue, or null when it is written any other way.</summary>
    public static (byte Red, byte Green, byte Blue)? Colour(string? text)
    {
        if (text is not { Length: 7 } || text[0] != '#'
            || !int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value))
        {
            return null;
        }

        return ((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }
}

/// <summary>
/// The indicator on the student's screen. Show and clear report what is true afterwards: a show that did not put it on the screen
/// throws, and so does a clear that left it there. Whether it is showing is asked of Windows, never remembered.
/// </summary>
public interface IIndicatorSurface
{
    /// <summary>Whether the indicator is on the screen now, as Windows says.</summary>
    bool IsShowing { get; }

    /// <summary>
    /// Whether it is meant to be on the screen and Windows has it there: visible, not minimised and on this desktop. Asked for every picture
    /// that is recorded, so unlike <see cref="IsShowing"/> it never waits for the interface thread and does not look for a window over it
    /// (the owner accepted a banner covered once capture has begun, ADR-0106); what covers or alters it the banner's own watch puts right.
    /// By default what <see cref="IsShowing"/> says.
    /// </summary>
    bool ShowsNow => IsShowing;

    /// <summary>Puts the indicator on the screen with this content, or changes what it says; throws if it is not showing afterwards.</summary>
    void Show(IndicatorContent content);

    /// <summary>Takes the indicator off the screen; throws if it is still showing afterwards.</summary>
    void Clear();

    /// <summary>
    /// Raised when Windows says the displays changed while the indicator is on the screen, which it is whenever anything is captured, so
    /// capture follows them (W35-S23-AC5). By default never, for a surface that hears no such message.
    /// </summary>
    event Action? DisplaysChanged
    {
        add { }
        remove { }
    }
}

/// <summary>An indicator that could not be put on the screen or taken off it, saying which.</summary>
public sealed class IndicatorException : Exception
{
    public IndicatorException()
    {
    }

    public IndicatorException(string message)
        : base(message)
    {
    }

    public IndicatorException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
