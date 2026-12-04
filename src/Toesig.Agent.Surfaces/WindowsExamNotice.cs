using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The exam notice on Windows, which is also the camera's indicator (W35-S11-AC1, AC2, ADR-0091): drawn as the Mac's camera indicator, a
/// panel at the bottom centre of the main display's work area in the school's accent, a border and a dot in its words' colour and one
/// sentence in D117's words, set apart from the banner at the top in shape and place. Clicks pass through it, as through the Mac's, so it
/// never stands over an exam paper's buttons. Closing, minimising, hiding, moving, dropping it below other windows and changing its style
/// are refused where Windows lets a window refuse, and a watchdog puts it back within a second where it does not.
/// <para>
/// <see cref="IsShowing"/> is asked of Windows and the screen each time, without asking which window is under a point, since a window clicks
/// pass through is never the answer: visible, above other windows and at full opacity, not on another virtual desktop, inside the main
/// display's work area, on the desktop the student is using, no full-screen game in front, its dot and its words covered by no visible window
/// above it in Windows' order and its words wholly inside it at a size a person can read, in a colour that can be told from its fill.
/// </para>
/// </summary>
public sealed class WindowsExamNotice(InterfaceThread ui, Func<ThemeTokens?> theme) : IExamNotice, IDisposable
{
    private readonly InterfaceThread _ui = ui;
    private readonly Func<ThemeTokens?> _theme = theme;
    private readonly IndicatorSettings _settings = IndicatorSettings.Windows;
    private readonly Func<Rectangle>? _workingArea;
    private readonly Func<IntPtr, int>? _scaleOf;
    private NoticeForm? _form;
    private bool _disposed;

    /// <summary>The notice with the student's settings, the display's working area and Windows' scale given, for the tests.</summary>
    internal WindowsExamNotice(InterfaceThread ui, Func<ThemeTokens?> theme, IndicatorSettings settings, Func<Rectangle>? workingArea = null, Func<IntPtr, int>? scaleOf = null)
        : this(ui, theme)
    {
        _settings = settings;
        _workingArea = workingArea;
        _scaleOf = scaleOf;
    }

    public bool IsShowing
    {
        get
        {
            try
            {
                return _ui.Run(() => _form is { Meant: true } form && form.Unseen() is null);
            }
            catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// What the notice allows the camera now, asked of the interface in one turn: taken away (never shown, cleared or its window gone), drawn
    /// but not seen (covered, the screen locked, a full-screen game in front), or seen. An interface that does not answer gives drawn but
    /// not seen, so no picture goes while it cannot be asked.
    /// </summary>
    public NoticeSight Sight()
    {
        try
        {
            return _ui.Run(() => _form is { Meant: true, IsDisposed: false } form ? (form.Unseen() is null ? NoticeSight.Seen : NoticeSight.Unseen) : NoticeSight.Gone);
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            return NoticeSight.Unseen;
        }
    }

    /// <summary>How many times something took the notice from the screen and the watchdog put it back.</summary>
    public int Restorations
    {
        get
        {
            try
            {
                return _ui.Run(() => _form?.Restorations ?? 0);
            }
            catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
            {
                return 0;
            }
        }
    }

    /// <summary>The window's handle, for the tests that ask Windows about it directly.</summary>
    internal IntPtr Handle => _ui.Run(() => _form?.Handle ?? IntPtr.Zero);

    /// <summary>Why the student cannot see the notice, or null when they can, for the tests.</summary>
    internal string? Why() => _ui.Run(() => _form is { IsDisposed: false } form ? form.Unseen() : "no notice");

    /// <summary>What the notice drew, for the tests.</summary>
    internal NoticeDrawing Drawing() => _ui.Run(() => _form?.Drawing() ?? new NoticeDrawing("", Rectangle.Empty, Rectangle.Empty, Rectangle.Empty, Color.Empty, Color.Empty, 0, 0f, Rectangle.Empty, 0));

    /// <summary>The notice as Windows would put it on the screen, for the tests' look at what is really drawn.</summary>
    internal Bitmap Picture() => _ui.Run(() =>
    {
        Form form = _form ?? throw new InvalidOperationException("no notice");
        var picture = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
        return picture;
    });

    /// <summary>Draws <paramref name="line"/>: null when it is on the screen, else why not.</summary>
    public string? Show(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        ThemeTokens? tokens = Read();
        try
        {
            return _ui.Run(() =>
            {
                if (_disposed)
                {
                    return "the exam notice has been closed for good";
                }

                // A window something destroyed is replaced, never kept: every later show would otherwise fail for a reason it would not say.
                if (_form is { IsDisposed: true })
                {
                    _form = null;
                }

                _form ??= new NoticeForm(_settings, _workingArea, _scaleOf);
                _form.Present(line, tokens);
                return _form.Unseen() is { } unseen ? $"the exam notice is not on the screen after being shown: {unseen}" : null;
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            return "the interface did not answer, so the exam notice may not be on the screen";
        }
    }

    /// <summary>Takes it off the screen: null when it is off, else why it may still be on.</summary>
    public string? Clear()
    {
        try
        {
            return _ui.Run(() =>
            {
                if (_form is not { IsDisposed: false } form)
                {
                    return null;
                }

                form.Withdraw();
                return NativeMethods.IsWindowVisible(form.Handle) ? "the exam notice is still on the screen after being cleared" : null;
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            // Never said to be off when it could not be asked: an exam's end or a release waits on this answer (the senior review of W35-S11).
            return "the interface did not answer, so the exam notice may still be on the screen";
        }
    }

    public void Dispose()
    {
        try
        {
            _ui.Run(() =>
            {
                _disposed = true;
                _form?.Withdraw();
                _form?.Dispose();
                _form = null;
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            // The interface is stuck or gone; the thread's own end takes the window with it.
        }
    }

    private ThemeTokens? Read()
    {
        try
        {
            return _theme();
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The colours the notice is drawn in: with a high-contrast theme on, Windows' highlight colours; otherwise the school's accent and its
    /// foreground when its words read on it at 4.5 to 1, else Toesig's own (the banner's rule, ADR-0087).
    /// </summary>
    internal static (Color Back, Color Fore) Palette(ThemeTokens? tokens, bool highContrast) =>
        highContrast ? (SystemColors.Highlight, SystemColors.HighlightText)
        : tokens is not null && ThemeBranding.IsReadable(tokens.AccentColour, tokens.ForegroundColour) ? (Parse(tokens.AccentColour), Parse(tokens.ForegroundColour))
        : (Parse(IndicatorContent.DefaultAccent), Parse(IndicatorContent.DefaultForeground));

    private static Color Parse(string text) =>
        IndicatorContent.Colour(text) is { } c ? Color.FromArgb(c.Red, c.Green, c.Blue) : Color.Black;

    private sealed class NoticeForm : Form
    {
        // The Mac's measures (CameraIndicatorSurface.swift), in logical pixels: 13-pixel semibold words in a panel 34 high, a 10-pixel dot 14
        // in from the left, 8 between the dot and the words (so the words start 32 in), 24 from the words' end to the right edge (the Mac's
        // panel is its words and 56), a 2-pixel border, 24 up from the bottom of the work area and 20 from each side of it at most. The dot,
        // the gap and the panel's height grow with Windows' text size, as the words do.
        private const float Words = 9.75f;
        private const int PanelHeight = 34;
        private const int DotLeft = 14;
        private const int DotSide = 10;
        private const int DotGap = 8;
        private const int WordsRight = 24;
        private const int Border = 2;
        private const int EdgeInset = 24;
        private const int SideInset = 20;
        private const TextFormatFlags Wrapping = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private readonly System.Windows.Forms.Timer _watchdog = new() { Interval = 1000 };
        private readonly IndicatorSettings _settings;
        private readonly Func<Rectangle>? _workingArea;
        private readonly Func<IntPtr, int> _scaleOf;
        private readonly int _systemDpi;
        private Font _face;
        private string _line = "";
        private ThemeTokens? _tokens;
        private Rectangle _words;
        private Rectangle _dot;
        private bool _fits = true;
        private bool _moving;
        private bool _wasSeen;
        private string? _announced;

        public NoticeForm(IndicatorSettings settings, Func<Rectangle>? workingArea, Func<IntPtr, int>? scaleOf)
        {
            _settings = settings;
            _workingArea = workingArea;
            _scaleOf = scaleOf ?? (window => (int)NativeMethods.GetDpiForWindow(window));
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            ControlBox = false;

            // Laid out by hand at its display's scale, as the banner is (ADR-0087), in Windows' own face, as the Mac's notice is in its
            // system's: a panel shown whenever a camera may be on registers no font on its way to the screen.
            AutoScaleMode = AutoScaleMode.None;
            _systemDpi = DeviceDpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _face = Face(100, 1f);
            // An alert, as the banner is, so Narrator speaks it when it appears or its sentence changes.
            AccessibleRole = AccessibleRole.Alert;
            Text = "Toesig";
            _watchdog.Tick += (_, _) => Guard();
        }

        public bool Meant { get; private set; }

        public int Restorations { get; private set; }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                // A tool window that never takes activation and stays above others, out of the taskbar and Alt+Tab; layered and transparent,
                // so the mouse goes through it to the exam paper beneath, as the Mac's notice ignores the mouse.
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= (int)(NativeMethods.ToolWindow | NativeMethods.NoActivate | NativeMethods.Topmost | NativeMethods.Layered | NativeMethods.Transparent);
                parameters.ClassStyle |= NativeMethods.DropShadow;
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            // Wholly opaque: a layered window is drawn by Windows at the opacity set here.
            _ = NativeMethods.SetLayeredWindowAttributes(Handle, 0, 255, NativeMethods.LayeredAlpha);
            int round = NativeMethods.RoundSmall;
            _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.CornerPreference, ref round, sizeof(int));
        }

        // The window's scale as Windows reports it, never as a message says it is, within what any display has.
        internal int Dpi() => Math.Clamp(IsHandleCreated ? _scaleOf(Handle) : DeviceDpi, 48, 480);

        private int Px(int logical) => (int)Math.Round(logical * Dpi() / 96.0, MidpointRounding.AwayFromZero);

        private Rectangle PrimaryArea() => _workingArea?.Invoke() ?? Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);

        public NoticeDrawing Drawing() => new(_line, Bounds, _words, _dot, BackColor, ForeColor, Px(Border), _face.SizeInPoints, PrimaryArea(), Dpi());

        public void Present(string line, ThemeTokens? tokens)
        {
            _moving = true;
            try
            {
                // The window made first, so it is laid out at the scale Windows reports for it, never the computer's before it exists.
                _ = Handle;
                _line = line;
                _tokens = tokens;
                AccessibleName = line;
                LayOut(line);
                Meant = true;
                _wasSeen = true;
                Show();
                NativeMethods.SetWindowPos(Handle, NativeMethods.TopmostWindow, Left, Top, 0, 0, NativeMethods.NoSize | NativeMethods.NoActivateFlag | NativeMethods.ShowWindowFlag);
            }
            finally
            {
                _moving = false;
            }

            _watchdog.Start();
            Announce(line);
            Invalidate();
        }

        public void Withdraw()
        {
            Meant = false;
            _announced = null;
            _watchdog.Stop();
            _moving = true;
            try
            {
                Hide();
            }
            finally
            {
                _moving = false;
            }
        }

        // Why the student cannot see the notice, in fixed words, or null when they can.
        public string? Unseen()
        {
            IntPtr window = Handle;
            if (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window))
            {
                return "not visible, or minimised";
            }

            long extended = NativeMethods.GetWindowLongPtrW(window, NativeMethods.ExtendedStyle).ToInt64();
            if ((extended & NativeMethods.Topmost) == 0)
            {
                return "not above other windows";
            }

            if ((extended & NativeMethods.Layered) != 0 && (!NativeMethods.GetLayeredWindowAttributes(window, out _, out byte alpha, out uint how) || ((how & NativeMethods.LayeredAlpha) != 0 && alpha != 255) || (how & NativeMethods.LayeredColourKey) != 0))
            {
                return "made see-through";
            }

            if (NativeMethods.DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return "on another virtual desktop";
            }

            IntPtr region = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            try
            {
                if (NativeMethods.GetWindowRgn(window, region) != 0)
                {
                    return "cut to a shape";
                }
            }
            finally
            {
                NativeMethods.DeleteObject(region);
            }

            if (!_fits)
            {
                return "its words do not fit the display's work area";
            }

            Rectangle bounds = Bounds;
            if (bounds.Width < 40 || bounds.Height < 16 || !PrimaryArea().Contains(bounds))
            {
                return $"too small, or not wholly inside the main display's work area ({bounds} in {PrimaryArea()})";
            }

            if (!new Rectangle(Point.Empty, ClientSize).Contains(_words) || TextRenderer.MeasureText("Ag", _face, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height < Px(10))
            {
                return "its words are not wholly inside it, or are too small to read";
            }

            if (ThemeBranding.Contrast(Hex(BackColor), Hex(ForeColor)) is not >= 3)
            {
                return "its words cannot be told from its fill";
            }

            if (NativeMethods.SHQueryUserNotificationState(out int state) == 0 && state == 3)
            {
                return "behind a full-screen game";
            }

            if (!OnInputDesktop())
            {
                return "not on the desktop the student is using";
            }

            var words = new Rectangle(bounds.Left + _words.Left, bounds.Top + _words.Top, _words.Width, _words.Height);
            var dot = new Rectangle(bounds.Left + _dot.Left, bounds.Top + _dot.Top, _dot.Width, _dot.Height);
            return Covered(window, words, dot);
        }

        // Whether any visible window above this one in Windows' order covers any of its dot or its words (the security review of W35-S11):
        // asked of a snapshot of every top-level window, top first, since the mouse goes through this window and Windows never names it as
        // the window under a point. The parts left uncovered are a region: each covering window's rectangle taken from it. Too many windows to
        // tell, or this window missing from the snapshot, is covered: the answer fails closed.
        private static string? Covered(IntPtr window, Rectangle words, Rectangle dot)
        {
            var order = new List<IntPtr>();
            bool complete = NativeMethods.EnumWindows((found, _) =>
            {
                order.Add(found);
                return order.Count < 65536;
            }, IntPtr.Zero) && order.Count < 65536;
            int own = order.IndexOf(window);
            if (!complete || own < 0)
            {
                return "Windows' order of windows could not be read whole";
            }

            IntPtr open = NativeMethods.CreateRectRgn(Math.Min(words.Left, dot.Left), Math.Min(words.Top, dot.Top), Math.Max(words.Right, dot.Right), Math.Max(words.Bottom, dot.Bottom));
            IntPtr cut = NativeMethods.CreateRectRgn(0, 0, 0, 0), part = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            try
            {
                for (int i = 0; i < own; i++)
                {
                    IntPtr above = order[i];
                    if (!NativeMethods.IsWindowVisible(above) || NativeMethods.IsIconic(above)
                        || (NativeMethods.DwmGetWindowAttribute(above, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                    {
                        continue;
                    }

                    // A window drawn wholly transparent by its own setting draws nothing over this one; any other above it counts, the
                    // rest of what Windows cannot say about a window's look counting as covering, so the answer fails closed.
                    long style = NativeMethods.GetWindowLongPtrW(above, NativeMethods.ExtendedStyle).ToInt64();
                    if ((style & NativeMethods.Layered) != 0 && NativeMethods.GetLayeredWindowAttributes(above, out _, out byte alpha, out uint how) && (how & NativeMethods.LayeredAlpha) != 0 && (how & NativeMethods.LayeredColourKey) == 0 && alpha == 0)
                    {
                        continue;
                    }

                    // Its visible frame, as Windows' compositor draws it, not its invisible resizing border; where that cannot be asked, its
                    // whole rectangle, which errs towards covering.
                    if (NativeMethods.DwmGetWindowAttribute(above, 9, out NativeMethods.Rect rect, Marshal.SizeOf<NativeMethods.Rect>()) == 0
                        || NativeMethods.GetWindowRect(above, out rect))
                    {
                        _ = NativeMethods.SetRectRgn(cut, rect.Left, rect.Top, rect.Right, rect.Bottom);
                        _ = NativeMethods.CombineRgn(open, open, cut, NativeMethods.Difference);
                    }
                }

                foreach (Rectangle needed in new[] { words, dot })
                {
                    _ = NativeMethods.SetRectRgn(part, needed.Left, needed.Top, needed.Right, needed.Bottom);
                    if (NativeMethods.CombineRgn(part, part, open, NativeMethods.Difference) != NativeMethods.EmptyRegion)
                    {
                        return needed == words ? "covered by another window over its words" : "covered by another window over its dot";
                    }
                }

                return null;
            }
            finally
            {
                NativeMethods.DeleteObject(part);
                NativeMethods.DeleteObject(cut);
                NativeMethods.DeleteObject(open);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            int border = Px(Border), width = ClientSize.Width, height = ClientSize.Height;
            using (var edge = new SolidBrush(ForeColor))
            {
                // Flush to all four edges, as the Mac's border is.
                graphics.FillRectangle(edge, 0, 0, width, border);
                graphics.FillRectangle(edge, 0, height - border, width, border);
                graphics.FillRectangle(edge, 0, 0, border, height);
                graphics.FillRectangle(edge, width - border, 0, border, height);
            }

            System.Drawing.Drawing2D.SmoothingMode was = graphics.SmoothingMode;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var dot = new SolidBrush(ForeColor))
            {
                graphics.FillEllipse(dot, _dot);
            }

            graphics.SmoothingMode = was;
            TextRenderer.DrawText(graphics, _line, _face, _words, ForeColor, BackColor, Wrapping | TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case NativeMethods.QueryEndSession:
                    // Windows Forms would mark the window as closing for the end of the session and let any close through after (the security
                    // review of W35-S11): answered yes without it, since the agent's own window hears the real end and ends the process.
                    m.Result = new IntPtr(1);
                    return;
                case NativeMethods.EndSession:
                    return;
                case NativeMethods.SystemCommandMessage:
                    // Close, minimise, maximise, move and size from the system menu or a program: refused.
                    int command = (int)(m.WParam.ToInt64() & 0xFFF0);
                    if (command is 0xF060 or 0xF020 or 0xF030 or 0xF010 or 0xF000)
                    {
                        return;
                    }

                    break;
                case NativeMethods.ShowWindowMessage when Meant && !_moving && m.WParam == IntPtr.Zero:
                    return;
                case NativeMethods.SizeMessage when Meant && !_moving && m.WParam == NativeMethods.Minimised:
                    base.WndProc(ref m);
                    BeginInvoke(Guard);
                    return;
                case NativeMethods.WindowPositionChanging when Meant && !_moving:
                    // Another program's hide, move, resize or drop below other windows: refused, keeping it where the agent put it.
                    var position = Marshal.PtrToStructure<NativeMethods.WindowPosition>(m.LParam);
                    position.Flags &= ~NativeMethods.HideWindowFlag;
                    position.Flags |= NativeMethods.NoMove | NativeMethods.NoSize;
                    position.Flags &= ~NativeMethods.NoZOrder;
                    position.InsertAfter = NativeMethods.TopmostWindow;
                    Marshal.StructureToPtr(position, m.LParam, false);
                    break;
                case NativeMethods.StyleChanging when Meant && m.WParam.ToInt64() == NativeMethods.ExtendedStyle:
                    // Its extended style kept: above others, a tool window, never activated, layered and transparent to the mouse.
                    var style = Marshal.PtrToStructure<NativeMethods.StyleChange>(m.LParam);
                    style.New = (int)(style.New | NativeMethods.ToolWindow | NativeMethods.NoActivate | NativeMethods.Topmost | NativeMethods.Layered | NativeMethods.Transparent);
                    Marshal.StructureToPtr(style, m.LParam, false);
                    break;
                case NativeMethods.DpiChanged when (m.WParam.ToInt64() & 0xFFFF) != Dpi():
                    // A scale message that is not the window's scale, as Windows reports it: ignored, so the words keep the window's real scale.
                    return;
                case NativeMethods.DisplayChange or NativeMethods.SettingChange or NativeMethods.DpiChanged when Meant:
                    _moving = true;
                    try
                    {
                        base.WndProc(ref m);
                    }
                    finally
                    {
                        _moving = false;
                    }

                    BeginInvoke(Relayout);
                    return;
            }

            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Only the agent takes the notice away, by clearing it and, at its end, disposing of it, which closes nothing: no close is let
            // through for any reason, a session's end included, which another program can claim.
            e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _watchdog.Dispose();
            }

            base.Dispose(disposing);
            if (disposing)
            {
                _face.Dispose();
            }
        }

        // The sentence laid out at the window's scale and the student's text size: one line where the work area allows, else wrapped at the
        // widest it may be (a word too long for the line broken too, never cut), the notice growing up by it. Placed at the bottom centre of
        // the work area, 24 up.
        private void LayOut(string line)
        {
            (BackColor, ForeColor) = Palette(_tokens, _settings.HighContrast());
            int percent = Math.Clamp(_settings.TextScale(), 100, 225);
            Font next = Face(percent, Scaling.FontFactor(Dpi(), _systemDpi));
            Font old = _face;
            _face = next;
            old.Dispose();

            int grown(int logical) => Px(logical) * percent / 100;
            int dot = grown(DotSide), wordsLeft = Px(DotLeft) + dot + grown(DotGap), wordsRight = grown(WordsRight);
            Rectangle area = PrimaryArea();
            int widest = Math.Max(Px(120), area.Width - (2 * Px(SideInset)));
            int textWidest = Math.Max(Px(40), widest - wordsLeft - wordsRight);
            Size single = TextRenderer.MeasureText(line, _face, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int textWidth = Math.Min(single.Width, textWidest);
            Size wrapped = TextRenderer.MeasureText(line, _face, new Size(textWidth, int.MaxValue), Wrapping);
            int lineHeight = TextRenderer.MeasureText("Ag", _face, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height;
            int height = Math.Max(grown(PanelHeight), wrapped.Height + grown(PanelHeight) - lineHeight);
            _fits = height <= area.Height / 2 && wrapped.Width <= textWidth;
            Size = new Size(wordsLeft + textWidth + wordsRight, Math.Min(height, Math.Max(Px(16), area.Height / 2)));
            _words = new Rectangle(wordsLeft, (ClientSize.Height - wrapped.Height) / 2, textWidth, wrapped.Height);
            _dot = new Rectangle(Px(DotLeft), (ClientSize.Height - dot) / 2, dot, dot);
            Location = IndicatorLayout.Clamp(new Point(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Bottom - Px(EdgeInset) - Height), Size, area);
        }

        private void Relayout()
        {
            if (!Meant || IsDisposed)
            {
                return;
            }

            _moving = true;
            try
            {
                LayOut(_line);
            }
            finally
            {
                _moving = false;
            }

            Invalidate();
        }

        // Every second while it is meant to be shown: where something took it from the screen, put back, counted.
        private void Guard()
        {
            if (!Meant || IsDisposed)
            {
                return;
            }

            bool seen = Unseen() is null;
            bool repairable = OnInputDesktop() && !(NativeMethods.DwmGetWindowAttribute(Handle, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0);
            if (!seen && repairable)
            {
                if (_wasSeen)
                {
                    Restorations++;
                }

                _moving = true;
                try
                {
                    if (NativeMethods.IsIconic(Handle))
                    {
                        NativeMethods.ShowWindow(Handle, 4);
                    }

                    if (NativeMethods.GetParent(Handle) != IntPtr.Zero)
                    {
                        NativeMethods.SetParent(Handle, IntPtr.Zero);
                    }

                    _ = NativeMethods.SetWindowRgn(Handle, IntPtr.Zero, true);
                    long extended = NativeMethods.GetWindowLongPtrW(Handle, NativeMethods.ExtendedStyle).ToInt64();
                    long wanted = extended | NativeMethods.ToolWindow | NativeMethods.NoActivate | NativeMethods.Topmost | NativeMethods.Layered | NativeMethods.Transparent;
                    if (wanted != extended)
                    {
                        NativeMethods.SetWindowLongPtrW(Handle, NativeMethods.ExtendedStyle, new IntPtr(wanted));
                    }

                    _ = NativeMethods.SetLayeredWindowAttributes(Handle, 0, 255, NativeMethods.LayeredAlpha);
                    LayOut(_line);
                    Show();
                    NativeMethods.SetWindowPos(Handle, NativeMethods.TopmostWindow, Left, Top, 0, 0, NativeMethods.NoSize | NativeMethods.NoActivateFlag | NativeMethods.ShowWindowFlag);
                }
                finally
                {
                    _moving = false;
                }

                Invalidate();
                seen = Unseen() is null;
            }

            _wasSeen = seen;
        }

        private void Announce(string message)
        {
            if (message == _announced)
            {
                return;
            }

            _announced = message;
            AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
        }

        private static Font Face(int percent, float factor)
        {
            float size = Words * percent / 100f * factor;
            var strong = new Font("Segoe UI Semibold", size, FontStyle.Regular);
            if (!string.Equals(strong.Name, "Segoe UI Semibold", StringComparison.Ordinal))
            {
                strong.Dispose();
                strong = new Font("Segoe UI", size, FontStyle.Bold);
            }

            return strong;
        }

        private static string Hex(Color colour) => $"#{colour.R:x2}{colour.G:x2}{colour.B:x2}";

        private static bool OnInputDesktop()
        {
            IntPtr desktop = NativeMethods.OpenInputDesktop(0, false, 0x0001);
            if (desktop == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                char[] name = new char[64];
                return NativeMethods.GetUserObjectInformationW(desktop, 2, name, name.Length * 2, out _)
                    && new string(name).TrimEnd('\0').Equals("Default", StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                NativeMethods.CloseDesktop(desktop);
            }
        }
    }

    private static class NativeMethods
    {
        public const int ExtendedStyle = -20;
        public const long ToolWindow = 0x00000080;
        public const long NoActivate = 0x08000000;
        public const long Topmost = 0x00000008;
        public const long Layered = 0x00080000;
        public const long Transparent = 0x00000020;
        public const int DropShadow = 0x00020000;
        public const uint LayeredColourKey = 0x1;
        public const uint LayeredAlpha = 0x2;
        public const int CornerPreference = 33;
        public const int RoundSmall = 3;
        public const uint Previous = 3;
        public const int QueryEndSession = 0x0011;
        public const int EndSession = 0x0016;
        public const int Difference = 4;
        public const int EmptyRegion = 1;
        public const int SystemCommandMessage = 0x0112;
        public const int ShowWindowMessage = 0x0018;
        public const int SizeMessage = 0x0005;
        public const int WindowPositionChanging = 0x0046;
        public const int StyleChanging = 0x007C;
        public const int DpiChanged = 0x02E0;
        public const int DisplayChange = 0x007E;
        public const int SettingChange = 0x001A;
        public const uint NoSize = 0x0001;
        public const uint NoMove = 0x0002;
        public const uint NoZOrder = 0x0004;
        public const uint NoActivateFlag = 0x0010;
        public const uint ShowWindowFlag = 0x0040;
        public const uint HideWindowFlag = 0x0080;
        public static readonly IntPtr Minimised = new(1);
        public static readonly IntPtr TopmostWindow = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct Point
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WindowPosition
        {
            public IntPtr Window;
            public IntPtr InsertAfter;
            public int X;
            public int Y;
            public int Width;
            public int Height;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct StyleChange
        {
            public int Old;
            public int New;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr SetParent(IntPtr child, IntPtr parent);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr window, uint relation);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        public static extern int GetWindowRgn(IntPtr window, IntPtr region);

        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr window, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserObjectInformationW(IntPtr handle, int index, [Out] char[] info, int length, out int needed);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetRectRgn(IntPtr region, int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        public static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int mode);

        public delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc found, IntPtr parameter);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr gdiObject);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("shell32.dll")]
        public static extern int SHQueryUserNotificationState(out int state);
    }
}

/// <summary>What the exam notice drew, for the tests: its words, where the window, the words and the dot are, its colours, the border's
/// width, the face's size in points, the work area and the window's scale.</summary>
internal sealed record NoticeDrawing(string Line, Rectangle Bounds, Rectangle Words, Rectangle Dot, Color Back, Color Fore, int Border, float FaceSize, Rectangle Area, int Dpi);
