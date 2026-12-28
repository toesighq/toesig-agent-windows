using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// What the block list did, told to the student in a notice of Toesig's own (W52-S15-AC2, as the Mac's StudentNotice since W52-S14-AC9, F27;
/// ADR-0018: nothing on a family's computer is closed silently). Until W52-S15 this was a notification balloon from the icon, which Windows
/// holds back in front of a full-screen program by default and never shows at all where its notifications are switched off, while the agent
/// counted it as shown once Windows had taken it.
/// <para>
/// The Mac's card: the bone surface, the headline bold in ink and the sentence in the muted colour, both in Windows' own
/// face as the Mac's are in its system's, 420 wide, or 520 or 640 where a long one would not otherwise fit the screen's height; at the top
/// centre of the main display's work area, 80 down, clear of the banner and of the notices still up, and beneath the banner in Windows' order
/// where the screen has no clear place left, never over it (the Mac's D229). Above other windows and over a full-screen program, as the banner
/// is; it never takes the keyboard or the mouse, so the student's work goes on beneath it; and it goes after the time its words take to read
/// (NoticeTiming). Its edge is a heavy frame in ink and not the Mac's hairline, which on a white window filling the screen went unnoticed at the
/// Windows sitting (O34, W60-S5-AC6). Narrator is told it is there. It is shown only while the student's own desktop takes the input: a notice drawn behind the
/// lock screen would be gone before anyone could read it, so it is refused, and the block list tells the student again at its next pass.
/// </para>
/// </summary>
public sealed class WindowsStudentNotice : IDisposable
{
    private readonly InterfaceThread _ui;
    private readonly Func<(Rectangle Bounds, IntPtr Window)?> _banner;
    private readonly IndicatorSettings _settings;
    private readonly Func<Rectangle>? _workingArea;
    private readonly Func<string, string, TimeSpan> _lasts;
    private readonly Func<string?> _unseeable;
    private readonly Action<string> _log;

    // Who has a notice's one turn: the interface thread drawing it, or its asker giving up on it.
    private const int Drawing = 1;
    private const int GaveUp = 2;

    // The notices on the screen, touched on the interface thread alone, and why the last one could not be seen, said once a stretch.
    private readonly List<CardForm> _cards = [];
    private string? _saidUnseeable;
    private bool _disposed;

    /// <param name="ui">The interface thread the notices are drawn on.</param>
    /// <param name="banner">The banner, which a notice keeps clear of and stays beneath while it is on the screen.</param>
    /// <param name="log">The agent's log: why a notice was not shown.</param>
    public WindowsStudentNotice(InterfaceThread ui, WindowsIndicator? banner, Action<string>? log = null)
        : this(ui, banner is null ? null : banner.Placement, IndicatorSettings.Windows, null, null, null, log)
    {
    }

    /// <summary>
    /// The notice with the student's settings, the display's work area, how long a notice stays and why nothing of Toesig's can be seen now
    /// (null when it can) given, for the tests.
    /// </summary>
    internal WindowsStudentNotice(InterfaceThread ui, Func<(Rectangle Bounds, IntPtr Window)?>? banner, IndicatorSettings settings, Func<Rectangle>? workingArea, Func<string, string, TimeSpan>? lasts, Func<string?>? unseeable, Action<string>? log)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _banner = banner ?? (() => null);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _workingArea = workingArea;
        _lasts = lasts ?? NoticeTiming.OnScreen;
        _unseeable = unseeable ?? NativeMethods.Unseeable;
        _log = log ?? (_ => { });
    }

    /// <summary>
    /// Shows the notice headed <paramref name="title"/> saying <paramref name="detail"/>: true when it is on the screen, visible and above other
    /// windows; false when the interface did not draw it in time, nothing of Toesig's can be seen now (the student's own desktop does not take
    /// the input, as when the screen is locked, or Windows says a full-screen Direct3D program is in front, over which nothing of Toesig's was
    /// seen in W53's measurement) or it is not on the screen once drawn, which the log says once a stretch, so whoever had something to tell
    /// can try again.
    /// </summary>
    public bool Show(string title, string detail)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(detail);

        // What is drawn is one plain line each, held to what the notification it replaced held (63 and 255 characters, D209): the words
        // carry an application's own name, which any program the student runs chooses, so it can neither break the card's lines nor fill
        // the screen with words of its own for two minutes (the security review of W53, finding 2).
        string heading = WindowsStatusIcon.Fitted(ThemeBranding.CleanedText(title) ?? IndicatorContent.DefaultDisplayName, WindowsStatusIcon.MostInTitle);
        string sentence = WindowsStatusIcon.Fitted(ThemeBranding.CleanedText(detail) ?? "", WindowsStatusIcon.MostInText);

        // One turn for the drawing and the asker: a draw the interface comes to only after its asker stopped waiting is never drawn late, as
        // the Mac's notice is given up on after its five seconds (W52-S9-AC2), so the block list's try at its next pass never draws a second
        // beside it (the senior review of W53, finding 2).
        int turn = 0;
        try
        {
            return _ui.Run(() =>
            {
                if (Interlocked.CompareExchange(ref turn, Drawing, 0) != 0 || _disposed)
                {
                    return false;
                }

                if (_unseeable() is { } why)
                {
                    NotShown(why);
                    return false;
                }

                _cards.RemoveAll(card => card.IsDisposed);
                var card = new CardForm(_settings, _workingArea, heading, sentence);
                try
                {
                    (Rectangle Bounds, IntPtr Window)? banner = Banner();
                    card.Present(Clear(card, banner), banner?.Window ?? IntPtr.Zero);
                }
                catch (Exception)
                {
                    card.Dispose();
                    throw;
                }

                // One that is not on the screen once drawn is taken down at once, so the try at the next pass never stacks a second beneath
                // it (the security review of W53, finding 3).
                if (!(OnScreenCheck?.Invoke(card.Handle) ?? card.OnScreen()))
                {
                    card.Withdraw();
                    NotShown("it was not on the screen once drawn");
                    return false;
                }

                _saidUnseeable = null;
                _cards.Add(card);
                var timer = new System.Windows.Forms.Timer { Interval = (int)Math.Clamp(_lasts(heading, sentence).TotalMilliseconds, 1, int.MaxValue) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    _ = _cards.Remove(card);
                    card.Withdraw();
                };
                timer.Start();
                return true;
            });
        }
        catch (TimeoutException) when (Interlocked.CompareExchange(ref turn, GaveUp, 0) == 0)
        {
            _log("a notice to the student was not shown: the interface did not draw it in time, and it never will; it is tried again");
            return false;
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException or ExternalException or ArgumentException)
        {
            _log($"a notice to the student could not be shown ({problem.GetType().Name}); it is tried again");
            return false;
        }
    }

    /// <summary>Whether a notice just drawn is on the screen, in place of Windows' own answer, for the tests; Windows' own when not set.</summary>
    internal Func<IntPtr, bool>? OnScreenCheck { get; set; }

    /// <summary>The notices on the screen as drawn, oldest first, for the tests.</summary>
    internal IReadOnlyList<StudentNoticeDrawing> Drawings() => _ui.Run(() => (IReadOnlyList<StudentNoticeDrawing>)[.. _cards.Where(card => !card.IsDisposed).Select(card => card.Drawing())]);

    /// <summary>The notices' windows, oldest first, for the tests that ask Windows about them.</summary>
    internal IReadOnlyList<IntPtr> Handles() => _ui.Run(() => (IReadOnlyList<IntPtr>)[.. _cards.Where(card => !card.IsDisposed).Select(card => card.Handle)]);

    public void Dispose()
    {
        try
        {
            _ui.Run(() =>
            {
                _disposed = true;
                foreach (CardForm card in _cards)
                {
                    card.Withdraw();
                }

                _cards.Clear();
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            // The interface is stuck or gone; its thread's end takes the windows with it.
        }
    }

    // Why a notice was not shown, said once for each stretch of the same reason, however often the block list tries again (the reviews of
    // W53): a different reason is said at once, and the same one again only after a notice was shown.
    private void NotShown(string why)
    {
        if (why != _saidUnseeable)
        {
            _saidUnseeable = why;
            _log($"a notice to the student was not shown: {why}; it is tried again");
        }
    }

    private (Rectangle Bounds, IntPtr Window)? Banner()
    {
        try
        {
            return _banner();
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    // The card's place: the top centre of the work area, 80 down, then below whatever of the banner and the other notices it would touch,
    // as often as it takes; where that runs off the work area, as low as it can stand, beneath the banner in Windows' order.
    private Point Clear(CardForm card, (Rectangle Bounds, IntPtr Window)? banner)
    {
        Rectangle area = card.WorkArea();
        int between = card.Px(CardForm.Between);
        var others = new List<Rectangle>();
        if (banner is { } shown)
        {
            others.Add(shown.Bounds);
        }

        others.AddRange(_cards.Where(other => !other.IsDisposed && other.Visible).Select(other => other.Bounds));
        var at = new Rectangle(area.Left + Math.Max(0, (area.Width - card.Width) / 2), area.Top + card.Px(CardForm.FromTop), card.Width, card.Height);
        for (int tries = 0; tries <= others.Count; tries++)
        {
            Rectangle near = Rectangle.Inflate(at, between, between);
            Rectangle[] touched = [.. others.Where(other => other.IntersectsWith(near))];
            if (touched.Length == 0)
            {
                break;
            }

            at.Y = touched.Max(other => other.Bottom) + between;
        }

        return new Point(Math.Clamp(at.X, area.Left, Math.Max(area.Left, area.Right - at.Width)), Math.Clamp(at.Y, area.Top, Math.Max(area.Top, area.Bottom - at.Height)));
    }

    private sealed class CardForm : Form
    {
        // The Mac's measures (StudentNotice.swift), in logical pixels at the display's scale: 18 at each side, 16 above the headline, 6 between
        // the headline and the sentence and 14 below it; 420 wide, then 520 and 640 for a notice too tall for the screen; 80 down from the top
        // of the screen; and 12 kept clear of the banner and of another notice. The headline is 15 of the Mac's points, bold, the sentence 13.
        public const int Side = 18;
        public const int Above = 16;
        public const int Gap = 6;
        public const int Below = 14;
        public const int FromTop = 80;
        public const int Between = 12;
        public const int Frame = 4;
        private const float HeadlinePoints = 15f;
        private const float SentencePoints = 13f;
        private const TextFormatFlags Wrapping = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private static readonly int[] _widths = [420, 520, 640];

        private readonly IndicatorSettings _settings;
        private readonly Func<Rectangle>? _workingArea;
        private readonly string _title;
        private readonly string _detail;
        private readonly SetupColours _colours;
        private readonly int _systemDpi;
        private Font _headline;
        private Font _sentence;
        private Rectangle _headlineAt;
        private Rectangle _sentenceAt;

        public CardForm(IndicatorSettings settings, Func<Rectangle>? workingArea, string title, string detail)
        {
            _settings = settings;
            _workingArea = workingArea;
            _title = title;
            _detail = detail;
            _colours = SetupColours.For(settings.HighContrast());
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            ControlBox = false;
            AutoScaleMode = AutoScaleMode.None;
            _systemDpi = DeviceDpi;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = _colours.Surface;
            ForeColor = _colours.Ink;
            (_headline, _sentence) = Faces(100, 1f);

            // An alert, as the banner and the exam notice are, so Narrator says it as it appears: the headline and the sentence as one.
            AccessibleRole = AccessibleRole.Alert;
            AccessibleName = $"{title}. {detail}";
            Text = "Toesig";

            // Made now, so it is laid out at the scale Windows reports for its own window.
            _ = Handle;
            LayOut();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                // As the exam notice: a tool window that never takes activation and stays above others, out of the taskbar and Alt+Tab;
                // layered and transparent, so the mouse goes through it to the student's work beneath, as the Mac's notice ignores the mouse.
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= (int)(NativeMethods.ToolWindow | NativeMethods.NoActivate | NativeMethods.Topmost | NativeMethods.Layered | NativeMethods.Transparent);
                parameters.ClassStyle |= NativeMethods.DropShadow;
                return parameters;
            }
        }

        public int Px(int logical) => (int)Math.Round(logical * Dpi() / 96.0, MidpointRounding.AwayFromZero);

        public Rectangle WorkArea() => _workingArea?.Invoke() ?? Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);

        public void Present(Point at, IntPtr banner)
        {
            Location = at;
            Show();

            // Beneath the banner where there is one, so the banner is never covered by a notice of its own (the Mac's D229), and otherwise at
            // the top of the windows kept above others; never activated either way. Only beneath a banner that is itself kept above others:
            // put after one that is not, for the moment another program has taken its style, a notice would lose its own place above the
            // student's windows, so it goes to the top instead, and to the top again if it lost its place all the same.
            IntPtr after = banner != IntPtr.Zero && Topmost(banner) ? banner : NativeMethods.TopmostWindow;
            _ = NativeMethods.SetWindowPos(Handle, after, Left, Top, 0, 0, NativeMethods.NoSize | NativeMethods.NoActivateFlag | NativeMethods.ShowWindowFlag);
            if (!Topmost(Handle))
            {
                _ = NativeMethods.SetWindowPos(Handle, NativeMethods.TopmostWindow, Left, Top, 0, 0, NativeMethods.NoSize | NativeMethods.NoActivateFlag | NativeMethods.ShowWindowFlag);
            }
            AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
            Invalidate();
        }

        public void Withdraw()
        {
            if (!IsDisposed)
            {
                Hide();
                Dispose();
            }
        }

        // On the screen: visible, not minimised, above other windows by its style and wholly opaque.
        public bool OnScreen()
        {
            IntPtr window = Handle;
            long extended = NativeMethods.GetWindowLongPtrW(window, NativeMethods.ExtendedStyle).ToInt64();
            return NativeMethods.IsWindowVisible(window) && !NativeMethods.IsIconic(window) && (extended & NativeMethods.Topmost) != 0
                && (extended & NativeMethods.Transparent) != 0 && NativeMethods.GetLayeredWindowAttributes(window, out _, out byte alpha, out _) && alpha == 255;
        }

        public StudentNoticeDrawing Drawing()
        {
            long extended = NativeMethods.GetWindowLongPtrW(Handle, NativeMethods.ExtendedStyle).ToInt64();
            return new StudentNoticeDrawing(_title, _detail, Bounds, _headlineAt, _sentenceAt, _headline.SizeInPoints, _sentence.SizeInPoints, _headline.Bold, BackColor, _colours.Ink, _colours.Muted, _colours.Ink, Px(Frame),
                (extended & NativeMethods.Topmost) != 0, (extended & NativeMethods.NoActivate) != 0, (extended & NativeMethods.Transparent) != 0 && (extended & NativeMethods.Layered) != 0, (extended & NativeMethods.ToolWindow) != 0,
                AccessibleRole, AccessibleName ?? "", WorkArea(), Dpi());
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            // Wholly opaque: a layered window is drawn by Windows at the opacity set here.
            _ = NativeMethods.SetLayeredWindowAttributes(Handle, 0, 255, NativeMethods.LayeredAlpha);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            using (var frame = new Pen(_colours.Ink, Px(Frame)) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset })
            {
                g.DrawRectangle(frame, 0, 0, ClientSize.Width, ClientSize.Height);
            }

            TextRenderer.DrawText(g, _title, _headline, _headlineAt, _colours.Ink, BackColor, Wrapping);
            TextRenderer.DrawText(g, _detail, _sentence, _sentenceAt, _colours.Muted, BackColor, Wrapping);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case NativeMethods.QueryEndSession:
                    // Answered yes, as the agent's other windows answer: the agent's own window hears the real end and ends the process.
                    m.Result = new IntPtr(1);
                    return;
                case NativeMethods.EndSession:
                    return;
            }

            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Only the notice's own time takes it away, or the agent at its end, each by disposing of it, which closes nothing: no close is let
            // through for any reason, as for the exam notice, since another program can send one.
            e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _headline.Dispose();
                _sentence.Dispose();
            }
        }

        // Whether a window is kept above others by its own style.
        private static bool Topmost(IntPtr window) => (NativeMethods.GetWindowLongPtrW(window, NativeMethods.ExtendedStyle).ToInt64() & NativeMethods.Topmost) != 0;

        // The window's scale as Windows reports it, within what any display has.
        private int Dpi() => Math.Clamp(IsHandleCreated ? (int)NativeMethods.GetDpiForWindow(Handle) : DeviceDpi, 48, 480);

        // The headline and the sentence at the student's text size and the window's scale: the Mac's points, three quarters of them in
        // Windows' points, as the agent's other alerts convert them.
        private static (Font Headline, Font Sentence) Faces(int percent, float factor)
        {
            float Size(float macPoints) => macPoints * 0.75f * percent / 100f * factor;
            return (new Font("Segoe UI", Size(HeadlinePoints), FontStyle.Bold), new Font("Segoe UI", Size(SentencePoints), FontStyle.Regular));
        }

        // As the Mac's makeNoticeContent: each text measured at the width it is given, the card as tall as the two; one too tall for the
        // screen at 420 is tried wider before it is allowed to be cut.
        private void LayOut()
        {
            int percent = Math.Clamp(_settings.TextScale(), 100, 225);
            (Font headline, Font sentence) = Faces(percent, Scaling.FontFactor(Dpi(), _systemDpi));
            (_headline, Font oldHeadline) = (headline, _headline);
            (_sentence, Font oldSentence) = (sentence, _sentence);
            oldHeadline.Dispose();
            oldSentence.Dispose();

            Rectangle area = WorkArea();
            int tallest = Math.Max(Px(160), area.Height - Px(120));
            int width = Px(_widths[0]), headlineHeight = 0, sentenceHeight = 0;
            foreach (int candidate in _widths)
            {
                width = Math.Min(Px(candidate), Math.Max(Px(120), area.Width - (2 * Px(Between))));
                int text = width - (2 * Px(Side));
                headlineHeight = TextRenderer.MeasureText(_title, _headline, new Size(text, int.MaxValue), Wrapping).Height;
                sentenceHeight = TextRenderer.MeasureText(_detail, _sentence, new Size(text, int.MaxValue), Wrapping).Height;
                if (Px(Above) + headlineHeight + Px(Gap) + sentenceHeight + Px(Below) <= tallest)
                {
                    break;
                }
            }

            int height = Math.Min(tallest, Px(Above) + headlineHeight + Px(Gap) + sentenceHeight + Px(Below));
            ClientSize = new Size(width, height);
            int inner = width - (2 * Px(Side));
            _headlineAt = new Rectangle(Px(Side), Px(Above), inner, headlineHeight);
            _sentenceAt = new Rectangle(Px(Side), Px(Above) + headlineHeight + Px(Gap), inner, Math.Max(0, height - Px(Above) - headlineHeight - Px(Gap) - Px(Below)));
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
        public const uint LayeredAlpha = 0x2;
        public const int QueryEndSession = 0x0011;
        public const int EndSession = 0x0016;
        public const uint NoSize = 0x0001;
        public const uint NoActivateFlag = 0x0010;
        public const uint ShowWindowFlag = 0x0040;
        public static readonly IntPtr TopmostWindow = new(-1);

        // Why nothing of Toesig's can be seen now, or null when it can: the student's own desktop does not take the input, or Windows says a
        // full-screen Direct3D program is in front (SHQueryUserNotificationState's 3), over which W53's measurement saw nothing of Toesig's
        // on the screen, though its window was above in Windows' order. Windows' other answers say nothing about Toesig's own windows:
        // over a borderless full-screen window and Edge in full screen ("busy") the notice was seen (ADR-0106's part two found the same).
        public static string? Unseeable() =>
            !OwnDesktopTakesInput() ? "their own desktop does not take the input (the screen may be locked)"
            : SHQueryUserNotificationState(out int state) == 0 && state == FullScreenDirect3D ? "Windows says a full-screen Direct3D program is in front, over which nothing of Toesig's can be seen"
            : null;

        public const int FullScreenDirect3D = 3;

        // Whether the student's own desktop, which Windows names Default, takes the keyboard and the mouse now, as the exam notice asks.
        public static bool OwnDesktopTakesInput()
        {
            IntPtr desktop = OpenInputDesktop(0, false, 0x0001);
            if (desktop == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                char[] name = new char[64];
                return GetUserObjectInformationW(desktop, 2, name, name.Length * 2, out _)
                    && new string(name).TrimEnd('\0').Equals("Default", StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                _ = CloseDesktop(desktop);
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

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
        public static extern uint GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserObjectInformationW(IntPtr handle, int index, [Out] char[] info, int length, out int needed);

        [DllImport("shell32.dll")]
        public static extern int SHQueryUserNotificationState(out int state);
    }
}

/// <summary>A notice as drawn, for the tests: its words, where the window, the headline and the sentence are, the faces' sizes in points and
/// whether the headline is bold, its colours, whether it is above other windows, never activated, click-through and a tool window, what
/// Narrator is given, the work area and the window's scale.</summary>
internal sealed record StudentNoticeDrawing(
    string Title,
    string Detail,
    Rectangle Bounds,
    Rectangle Headline,
    Rectangle Sentence,
    float HeadlinePoints,
    float SentencePoints,
    bool HeadlineBold,
    Color Back,
    Color HeadlineColour,
    Color SentenceColour,
    Color Frame,
    int FrameWidth,
    bool TopMost,
    bool NoActivate,
    bool ClickThrough,
    bool ToolWindow,
    AccessibleRole Role,
    string Name,
    Rectangle Area,
    int Dpi);
