using System.Drawing;

namespace Toesig.Agent.Core.Surfaces;

/// <summary>The banner's two sizes (W35-S10-AC1, as W24-S8 on macOS).</summary>
public enum IndicatorSize
{
    /// <summary>The banner as it always is: the room, who is supervising and who can see the screen.</summary>
    Full,

    /// <summary>One line, which still names the school and says the screen can be seen: the floor, never less.</summary>
    Compact,
}

/// <summary>
/// The rules of the banner's size and place (W35-S10-AC1, as the macOS agent's IndicatorLayout, ADR-0035 as amended): a student on a
/// small screen may make it smaller and move it, and may never close or hide it; nothing here lets it say less than that the school can
/// see this screen, nor go anywhere but wholly inside a display's work area. Values, so the tests can assert every case without a window.
/// </summary>
public static class IndicatorLayout
{
    /// <summary>The control's side in logical pixels: at least 24, WCAG 2.2's smallest target (2.5.8).</summary>
    public const int ControlSide = 26;

    /// <summary>
    /// The compact banner's one line: the school, and that it can see this screen, with enhanced screen view while it is on (W35-S12) and the
    /// branding notice when there is one. Making the banner smaller never hides that live video is running.
    /// </summary>
    public static string CompactLine(IndicatorContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string line = $"{IndicatorContent.Clean(content.DisplayName) ?? IndicatorContent.DefaultDisplayName} can see this screen";
        if (content.LiveVideo)
        {
            line = $"{line}. {IndicatorContent.LiveVideoLine}";
        }

        return IndicatorContent.Clean(content.Notice) is { } notice ? $"{line}. {notice}" : line;
    }

    /// <summary>The lines drawn at a size.</summary>
    public static IReadOnlyList<string> Lines(IndicatorContent content, IndicatorSize size)
    {
        ArgumentNullException.ThrowIfNull(content);
        return size == IndicatorSize.Full ? content.Lines : [CompactLine(content)];
    }

    /// <summary>The control's name, which says which way it goes; Narrator reads it.</summary>
    public static string ControlLabel(IndicatorSize size) => size == IndicatorSize.Full ? "Make the banner smaller" : "Make the banner larger";

    /// <summary>The other size.</summary>
    public static IndicatorSize Toggled(IndicatorSize size) => size == IndicatorSize.Full ? IndicatorSize.Compact : IndicatorSize.Full;

    /// <summary>
    /// The place nearest to <paramref name="wanted"/> at which the whole banner lies inside <paramref name="area"/>: applied on every move,
    /// so a student cannot put it off the screen. A banner larger than the area is pinned to its top left, which keeps the part that says
    /// who is supervising.
    /// </summary>
    public static Point Clamp(Point wanted, Size size, Rectangle area)
    {
        int highestX = Math.Max(area.Left, area.Right - size.Width);
        int highestY = Math.Max(area.Top, area.Bottom - size.Height);
        return new Point(Math.Min(Math.Max(wanted.X, area.Left), highestX), Math.Min(Math.Max(wanted.Y, area.Top), highestY));
    }
}
