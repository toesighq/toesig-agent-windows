using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The student's notification-area icon (W35-S6-AC4, as W15-S11 and W33-S1 on macOS): present from the agent's start, not from its
/// first admission, so that between events the student can always see whether the computer is supervised and open it to read what can
/// be seen. Each state has its own shape, never only its own colour: an empty ring when connected and not in a room, a ring struck
/// through when not connected, a filled disc in a room. The count of the teacher's messages waiting is drawn on it, as the Mac draws it
/// beside its glyph, and said in its tooltip. Nothing is kept: the state is read from the agent every second, and the menu is built
/// from the agent and the school's branding at the moment it opens. It complements the indicator (CLAUDE.md section 8) and never
/// replaces it: the indicator is shown and cleared by the admission's effects alone.
/// </summary>
public sealed class WindowsStatusIcon : IDisposable
{
    private readonly InterfaceThread _ui;
    private readonly Func<PanelSituation> _situation;
    private readonly Func<ThemeTokens?> _theme;
    private readonly Func<int> _unread;
    private readonly Action? _openChat;
    private NotifyIcon? _icon;
    private ContextMenuStrip? _menu;
    private System.Windows.Forms.Timer? _timer;
    private Icon? _drawn;
    private Font? _bold;
    private NativeWindow? _owner;
    private string[]? _menuLines;
    private (PanelState State, int Unread)? _shown;

    /// <param name="ui">The interface thread the icon lives on.</param>
    /// <param name="situation">The agent's live state: connected, the admission whose indicator is on the screen, the capture gap.</param>
    /// <param name="theme">The school's branding kept, read when the menu opens.</param>
    /// <param name="unread">How many of the teacher's messages are waiting because the student closed the conversation.</param>
    /// <param name="openChat">Opens the conversation with the teacher, from a row of the menu shown while in a room; none when not given.</param>
    public WindowsStatusIcon(InterfaceThread ui, Func<PanelSituation> situation, Func<ThemeTokens?> theme, Func<int> unread, Action? openChat = null)
    {
        _openChat = openChat;
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _situation = situation ?? throw new ArgumentNullException(nameof(situation));
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _unread = unread ?? throw new ArgumentNullException(nameof(unread));
        _ui.Run(() =>
        {
            _owner = new NativeWindow();
            _owner.CreateHandle(new CreateParams());
            _menu = new ContextMenuStrip { AccessibleName = "Toesig", ShowImageMargin = false };
            _menu.Opening += (_, e) =>
            {
                Fill(_menu, onlyIfChanged: false);

                // Windows Forms calls off the opening of a menu that was empty when it was asked for, which this one is until it is first
                // filled, so the first click after the agent started opened nothing until W57 (W57-S4-AC2).
                e.Cancel = false;
            };
            _icon = new NotifyIcon { ContextMenuStrip = _menu };
            Refresh();
            _icon.Visible = true;
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ShowMenu();
                }
            };
            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += (_, _) => Refresh();
            _timer.Start();
        });
    }

    /// <summary>The most characters a notification's title holds; Windows Forms cuts a longer one without saying so.</summary>
    internal const int MostInTitle = 63;

    /// <summary>The most characters a notification's text holds.</summary>
    internal const int MostInText = 255;

    /// <summary>
    /// Says <paramref name="text"/> from the icon as a notification under Toesig's name, which Narrator reads: for a message that waits
    /// because the student closed the conversation, so a student who cannot see the notification area still hears of it.
    /// </summary>
    public bool Announce(string text) => Announce(IndicatorContent.DefaultDisplayName, text);

    /// <summary>
    /// Says <paramref name="text"/> from the icon as a notification headed <paramref name="title"/>, which Narrator reads, and says whether it
    /// was given to Windows to show: not when the interface is stuck or gone, or the icon is not in the notification area, so a caller with
    /// something the student must be told can try again. A title or text longer than a notification holds is cut to it and ends in an
    /// ellipsis. Windows may still keep a notification it was given from the screen, which nothing here can see: in front of a full-screen
    /// program or with Focus Assist on, and always where its notifications are switched off. So what the block list did is told in a notice of
    /// Toesig's own since W52-S15-AC2 (WindowsStudentNotice), and this is left to the teacher's waiting message, which the icon's count says too.
    /// </summary>
    public bool Announce(string title, string text)
    {
        string heading = Fitted(title, MostInTitle);
        string body = Fitted(text, MostInText);
        try
        {
            return _ui.Run(() =>
            {
                if (_icon is not { Visible: true } icon)
                {
                    return false;
                }

                LastAnnouncementTitle = heading;
                LastAnnouncement = body;
                if (!Quiet)
                {
                    icon.ShowBalloonTip(5000, heading, body, ToolTipIcon.Info);
                }

                return true;
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException or ArgumentException or ExternalException)
        {
            // The interface is stuck or gone, or Windows Forms refused the notification: not shown, which the caller is told.
            return false;
        }
    }

    /// <summary>Records what would be announced without showing Windows' notification, for tests that share the screen with others.</summary>
    internal bool Quiet { get; set; }

    /// <summary>The last thing announced from the icon, for the tests.</summary>
    internal string? LastAnnouncement { get; private set; }

    /// <summary>The title of the last thing announced from the icon, for the tests.</summary>
    internal string? LastAnnouncementTitle { get; private set; }

    /// <summary>The tooltip, which is also what Narrator reads from the icon.</summary>
    internal string Tooltip => _ui.Run(() => _icon?.Text ?? "");

    /// <summary>Whether the icon is asked to be in the notification area.</summary>
    internal bool Visible => _ui.Run(() => _icon?.Visible ?? false);

    /// <summary>Reads the agent again now, as the timer does every second.</summary>
    internal void RefreshNow() => _ui.Run(Refresh);

    /// <summary>The icon's picture as drawn now, for the tests that tell its states apart.</summary>
    internal Bitmap Picture() => _ui.Run(() => _drawn is { } drawn ? drawn.ToBitmap() : new Bitmap(1, 1));

    /// <summary>The menu as it would open now, its items' accessible names in order, for the tests.</summary>
    internal string[] MenuNames() => _ui.Run(() =>
    {
        Fill(_menu!, onlyIfChanged: false);
        return _menu!.Items.Cast<ToolStripItem>().Where(item => item is not ToolStripSeparator).Select(item => item.AccessibleName ?? item.Text ?? "").ToArray();
    });

    /// <summary>
    /// The menu as it is on the screen now, for the tests that open it as Windows does: whether it is open, where, and its items' accessible
    /// names. Nothing is filled here: MenuNames and MenuItems fill it themselves, which is why no test knew that the first click opened nothing.
    /// </summary>
    internal (bool Open, Rectangle Where, string[] Names) MenuOnScreen() => _ui.Run(() =>
        (_menu!.Visible, _menu.Bounds, _menu.Items.Cast<ToolStripItem>().Where(item => item is not ToolStripSeparator).Select(item => item.AccessibleName ?? "").ToArray()));

    /// <summary>Closes the menu, for the tests that opened it.</summary>
    internal void CloseMenu() => _ui.Run(() => _menu!.Close());

    /// <summary>The scale the menu is drawn at, in dots per inch, so the tests measure its items in logical pixels.</summary>
    internal int MenuDpi => _ui.Run(() => _menu?.DeviceDpi ?? 96);

    /// <summary>The menu's items as they would open now, for the tests that check their size and what they do.</summary>
    internal (string Name, string Text, Size Size, bool Separator)[] MenuItems() => _ui.Run(() =>
    {
        Fill(_menu!, onlyIfChanged: false);
        return _menu!.Items.Cast<ToolStripItem>().Select(item => (item.AccessibleName ?? "", item.Text ?? "", item.GetPreferredSize(Size.Empty), item is ToolStripSeparator)).ToArray();
    });

    public void Dispose()
    {
        try
        {
            _ui.Run(() =>
            {
                _timer?.Dispose();
                if (_icon is { } icon)
                {
                    icon.Visible = false;
                    icon.Dispose();
                }

                _menu?.Dispose();
                _owner?.DestroyHandle();
                _drawn?.Dispose();
                _bold?.Dispose();
                _icon = null;
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            // The interface is stuck or gone; the thread's end takes the icon with it.
        }
    }

    // What the agent says now, without the school's branding, which the icon does not need: the state, its label and the count.
    private void Refresh()
    {
        if (_icon is null)
        {
            return;
        }

        PanelContent now;
        try
        {
            now = StudentPanel.Build(null, _situation(), _unread());
        }
#pragma warning disable CA1031 // Whatever reading the agent's state met, the icon says it is Toesig and the bar stays the one to trust.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Unknown is drawn as in a room, the state that says the most, so a failure never shows less than may be happening.
            _icon.Text = IndicatorContent.DefaultDisplayName;
            Draw(PanelState.InRoom, 0);
            _shown = null;
            if (_menu is { Visible: true } stale)
            {
                Fill(stale, onlyIfChanged: true);
            }

            return;
        }

        _icon.Text = Fitted(StudentPanelCopy.Tooltip(now.StatusLabel, now.UnreadMessages), 127);
        if (_menu is { Visible: true } open)
        {
            Fill(open, onlyIfChanged: true);
        }

        if (_shown == (now.State, now.UnreadMessages))
        {
            return;
        }

        Draw(now.State, now.UnreadMessages);
        _shown = (now.State, now.UnreadMessages);
    }

    private void Draw(PanelState state, int unread)
    {
        Icon? previous = _drawn;
        try
        {
            _drawn = Glyph(state, unread, SystemInformation.SmallIconSize.Width);
        }
        catch (Exception error) when (error is ArgumentException or ExternalException or OutOfMemoryException)
        {
            return;
        }

        _icon!.Icon = _drawn;
        previous?.Dispose();
    }

    // The menu, built afresh each time it opens from what the agent and the cache say at that moment, and again while it is open
    // whenever that changes; what could not be read is said, never the menu from before.
    private void Fill(ContextMenuStrip menu, bool onlyIfChanged)
    {
        IReadOnlyList<string> lines;
        string? heading;
        string? chatRow = null;
        string? firstBrowserLine = null;
        try
        {
            PanelContent content = StudentPanel.Build(_theme(), _situation(), _unread());
            lines = content.Lines;
            heading = content.Heading;
            firstBrowserLine = content.BrowserLine ?? content.PrivateWindowsLine;

            // The conversation, reachable at any time in a room, not only after a teacher writes (as W15-S11-AC3); absent outside one.
            if (_openChat is not null && content.State == PanelState.InRoom)
            {
                chatRow = Toesig.Agent.Core.Chat.StudentChatCopy.OpenChatRow(content.UnreadMessages);
            }
        }
#pragma warning disable CA1031 // Whatever reading the agent's state met, the menu says so and points to the bar.
        catch (Exception)
#pragma warning restore CA1031
        {
            lines = [StudentPanelCopy.Unreadable, StudentPanelCopy.Attribution];
            heading = null;
        }

        string[] drawn = chatRow is null ? [.. lines] : [chatRow, .. lines];
        if (onlyIfChanged && _menuLines is { } before && before.SequenceEqual(drawn))
        {
            return;
        }

        _menuLines = drawn;
        ToolStripItem[] old = [.. menu.Items.Cast<ToolStripItem>()];
        menu.Items.Clear();
        foreach (ToolStripItem item in old)
        {
            item.Dispose();
        }

        if (chatRow is not null)
        {
            var open = new ToolStripMenuItem(chatRow.Replace("&", "&&", StringComparison.Ordinal)) { AccessibleName = chatRow, Padding = new Padding(0, 4, 0, 4) };
            open.Font = _bold ??= new Font(menu.Font, FontStyle.Bold);
            open.Click += (_, _) => _openChat?.Invoke();
            menu.Items.Add(open);
            menu.Items.Add(new ToolStripSeparator());
        }

        bool first = true;
        foreach (string line in lines)
        {
            // The browsers' lines under a line of their own, as the Mac sets them apart (W50-S4-AC1), and the footer under another.
            if (line == StudentPanelCopy.Attribution || line == firstBrowserLine)
            {
                menu.Items.Add(new ToolStripSeparator());
            }

            // Each line an item a student can reach with the arrow keys and Narrator reads whole; long ones wrapped to a readable width.
            var item = new ToolStripMenuItem(Wrapped(line, 56).Replace("&", "&&", StringComparison.Ordinal))
            {
                AccessibleName = line,
                AutoSize = true,

                // Windows' menu items are already 24 logical pixels high, WCAG 2.2's smallest target (2.5.8); a little more, though nothing
                // here does anything when pressed.
                Padding = new Padding(0, 4, 0, 4),
            };
            if (first || line == heading)
            {
                _bold ??= new Font(menu.Font, FontStyle.Bold);
                item.Font = _bold;
            }

            menu.Items.Add(item);
            first = false;
        }
    }

    // Windows Forms opens the menu on a right click itself; a left click opens it too, where the pointer is, as the Mac's item opens on
    // a click. Brought forward first through a window of the icon's own, as Windows asks of a notification-area menu, so a click
    // elsewhere dismisses it and the arrow keys and Narrator reach it. Show returns at once; nothing is waited on.
    private void ShowMenu()
    {
        if (_menu is null || _owner is null)
        {
            return;
        }

        NativeMethods.SetForegroundWindow(_owner.Handle);
        _menu.Show(Control.MousePosition);
    }

    // A tooltip is at most 127 characters in Windows, a notification's title 63 and its text 255; the labels are shorter, and a longer one is
    // cut rather than refused, ending in an ellipsis, never between the two halves of a character outside the Basic Multilingual Plane.
    // Cut to <most> characters with an ellipsis, never between the two halves of a character outside the Basic Multilingual Plane; the
    // student's notice holds itself to the same limits (WindowsStudentNotice, the security review of W53, finding 2).
    internal static string Fitted(string text, int most)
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

        return string.Concat(text.AsSpan(0, keep), "\u2026");
    }

    private static string Wrapped(string line, int width)
    {
        var lines = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (string whole in line.Split(' '))
        {
            string word = whole;
            while (word.Length > width)
            {
                if (current.Length > 0)
                {
                    lines.Add(current.ToString());
                    current.Clear();
                }

                lines.Add(word[..width]);
                word = word[width..];
            }

            if (current.Length > 0 && current.Length + 1 + word.Length > width)
            {
                lines.Add(current.ToString());
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append(' ');
            }

            current.Append(word);
        }

        lines.Add(current.ToString());
        return string.Join("\n", lines);
    }

    /// <summary>
    /// The icon for a state: a shape of its own, drawn dark on Toesig's accent with a dark edge so it reads on a light or a dark taskbar,
    /// and the count of waiting messages on it, up to nine and then "9+".
    /// </summary>
    internal static Icon Glyph(PanelState state, int unread, int size)
    {
        size = Math.Max(16, size);
        using var bitmap = new Bitmap(size, size);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            Color accent = Color.FromArgb(0xef, 0x86, 0x67), edge = Color.FromArgb(0x13, 0x11, 0x0b);
            float stroke = Math.Max(2f, size / 8f), inset = stroke;
            var ring = new RectangleF(inset, inset, size - (2 * inset) - 1, size - (2 * inset) - 1);
            using var edgePen = new Pen(edge, stroke + 1.5f);
            using var accentPen = new Pen(accent, stroke);
            switch (state)
            {
                case PanelState.InRoom:
                    using (var fill = new SolidBrush(accent))
                    {
                        g.FillEllipse(fill, ring);
                    }

                    using (var outline = new Pen(edge, 1.5f))
                    {
                        g.DrawEllipse(outline, ring);
                    }

                    break;
                case PanelState.NotInRoom:
                    g.DrawEllipse(edgePen, ring);
                    g.DrawEllipse(accentPen, ring);
                    break;
                default:
                    g.DrawEllipse(edgePen, ring);
                    g.DrawEllipse(accentPen, ring);
                    g.DrawLine(edgePen, ring.Left, ring.Bottom, ring.Right, ring.Top);
                    g.DrawLine(accentPen, ring.Left, ring.Bottom, ring.Right, ring.Top);
                    break;
            }

            if (unread > 0)
            {
                string count = unread > 9 ? "9+" : unread.ToString(System.Globalization.CultureInfo.InvariantCulture);
                float badge = size * 0.62f;
                var place = new RectangleF(size - badge, size - badge, badge, badge);
                using var back = new SolidBrush(edge);
                g.FillEllipse(back, place);
                using var font = new Font("Segoe UI", badge * (count.Length > 1 ? 0.42f : 0.55f), FontStyle.Bold, GraphicsUnit.Pixel);
                using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(count, font, Brushes.White, place, format);
            }
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr window);
    }
}
