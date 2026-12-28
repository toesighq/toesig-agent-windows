using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The indicator on Windows (W35-S6-AC2, ADR-0083): a bar at the top centre of the primary display's work area, above other windows,
/// never taking the keyboard, never in the taskbar, in the school's colours. Closing, minimising, moving, hiding, dropping it below
/// other windows and making it transparent are refused where Windows lets a window refuse, and a watchdog puts it back within a second
/// where it does not and Windows lets it, counting each time it went from seen to unseen. Once capture has started, a banner that cannot
/// be seen and cannot be put back is not acted on (the independent review of W44, R3-1; ADR-0106 is the owner's to decide). That is detected where Windows reports it and put right, not
/// impossible: a program can still cover the screen, and an overlay that is both layered and click-through is not seen by the check.
/// <para>
/// <see cref="IsShowing"/> is asked of Windows and the screen each time, so that capture never starts on a claim: visible, not
/// minimised, not on another virtual desktop, still above other windows, not transparent, wholly inside a display's work area,
/// actually the window at its own centre or at most of its corners, on the desktop the student is using, and no full-screen game in
/// front of it. A call that times out still runs on the interface thread afterwards: a show still shows and a clear still clears.
/// </para>
/// </summary>
public sealed class WindowsIndicator(InterfaceThread ui) : IIndicatorSurface, IDisposable
{
    private readonly InterfaceThread _ui = ui;
    private readonly IndicatorSettings _settings = IndicatorSettings.Windows;

    /// <summary>An indicator that reads the student's settings from <paramref name="settings"/>, for the tests.</summary>
    internal WindowsIndicator(InterfaceThread ui, IndicatorSettings settings)
        : this(ui)
    {
        _settings = settings;
    }

    /// <summary>
    /// The banner with Windows' settings, the display's working area and, if they give one, what Windows says a window's scale is,
    /// for the tests.
    /// </summary>
    internal WindowsIndicator(InterfaceThread ui, IndicatorSettings settings, Func<Rectangle> workingArea, Func<IntPtr, int>? scaleOf = null)
        : this(ui, settings)
    {
        _workingArea = workingArea;
        _scaleOf = scaleOf;
    }

    private readonly Func<Rectangle>? _workingArea;
    private readonly Func<IntPtr, int>? _scaleOf;
    private IndicatorForm? _form;

    /// <summary>Whether the screen is locked, as Windows says it; the tests say it for themselves.</summary>
    internal Func<bool> Locked { get; init; } = () => ScreenLock.Read(_screenLock);

    private static readonly WindowsScreenLock _screenLock = new();

    /// <summary>
    /// Windows said the displays changed, to the banner while it is on the screen (W35-S23-AC5): raised on the interface thread once the
    /// banner has been laid out for the new screen, for capture to follow the displays as the macOS agent's display-change observer has it.
    /// </summary>
    public event Action? DisplaysChanged;

    public bool IsShowing
    {
        get
        {
            try
            {
                return _ui.Run(() => _form is { Meant: true } form && form.Seen());
            }
            catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    // The banner's window while it is meant to be on the screen, or none: read by any thread, and written as it is shown and taken away.
    private IntPtr _meantWindow;

    /// <summary>Asked of Windows about the window alone, from whichever thread asks: none of the three waits for the interface thread.</summary>
    public bool ShowsNow
    {
        get
        {
            IntPtr window = Volatile.Read(ref _meantWindow);
            return window != IntPtr.Zero && NativeMethods.IsWindowVisible(window) && !NativeMethods.IsIconic(window)
                && NativeMethods.DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked == 0;
        }
    }

    /// <summary>How many times something took the indicator from the screen and the watchdog put it back.</summary>
    public int Restorations => _ui.Run(() => _form?.Restorations ?? 0);

    /// <summary>The window's handle, for the tests that ask Windows about it directly.</summary>
    internal IntPtr Handle => _ui.Run(() => _form?.Handle ?? IntPtr.Zero);

    /// <summary>
    /// Where the banner is on the screen and its window, while it is meant to be shown and is visible; null otherwise: what a notice to the
    /// student keeps clear of, and stays beneath where it cannot (W52-S15-AC2, the Mac's D229). Asked on the interface thread.
    /// </summary>
    internal (Rectangle Bounds, IntPtr Window)? Placement() =>
        _ui.Run<(Rectangle Bounds, IntPtr Window)?>(() => _form is { Meant: true, IsDisposed: false, Visible: true } form ? (form.Bounds, form.Handle) : null);

    /// <summary>What the banner drew, for the tests: each line's words, place in the banner, face, size and alignment; where the logo,
    /// the words and the size control are; the control's colours and border; the banner's size and its window's class style.</summary>
    internal BannerDrawing Drawing() => _ui.Run(() => _form?.Drawing() ?? new BannerDrawing([], Rectangle.Empty, Rectangle.Empty, Rectangle.Empty, Color.Empty, Color.Empty, false, Size.Empty, Color.Empty, 0, 0, IndicatorSize.Full, "no banner"));

    /// <summary>The banner as Windows would put it on the screen, for the tests' look at what is really drawn.</summary>
    internal Bitmap Picture() => _ui.Run(() =>
    {
        Form form = _form ?? throw new InvalidOperationException("no banner");
        var picture = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
        return picture;
    });

    /// <summary>The colours the bar would be drawn in for <paramref name="content"/>, for the tests that measure them.</summary>
    internal static (Color Back, Color Fore) IndicatorFormPalette(IndicatorContent content, bool highContrast) => IndicatorForm.Palette(content, highContrast);

    /// <summary>The colours each line is drawn in, as the window's own controls hold them, for the tests that measure their contrast.</summary>
    internal (Color Back, Color Fore)[] DrawnColours => _ui.Run(() => _form?.DrawnColours() ?? []);

    /// <summary>The banner's size now, for the tests.</summary>
    internal IndicatorSize CurrentSize => _ui.Run(() => _form?.CurrentSize ?? IndicatorSize.Full);

    /// <summary>The size control's window and a line's, for the tests that send them what another program could.</summary>
    internal (IntPtr Control, IntPtr Line) Parts() => _ui.Run(() => _form?.Parts() ?? (IntPtr.Zero, IntPtr.Zero));

    /// <summary>Presses the size control, as the student would.</summary>
    internal void PressSize() => _ui.Run(() => _form?.ToggleSize());

    /// <summary>Drags the banner by this much with the student's mouse, through the same code the mouse runs.</summary>
    internal void DragBy(int dx, int dy) => _ui.Run(() => _form?.DragBy(dx, dy));

    /// <summary>The size control's name, size and whether it is a tab stop, for the tests.</summary>
    internal (string Name, Size Size, bool TabStop) SizeControl() => _ui.Run(() => _form?.SizeControl() ?? ("", Size.Empty, false));

    /// <summary>The size in points of each line's font, for the tests that check the student's text size is honoured.</summary>
    internal float[] DrawnFontSizes => _ui.Run(() => _form?.DrawnFontSizes() ?? []);

    public void Show(IndicatorContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string? unseen;
        try
        {
            unseen = _ui.Run(() =>
            {
                // A window something destroyed is replaced, never kept: every later show would otherwise fail for a reason it would not say.
                if (_form is { IsDisposed: true })
                {
                    _form = null;
                }

                _form ??= new IndicatorForm(_settings, _workingArea, _scaleOf) { HeardDisplayChange = () => DisplaysChanged?.Invoke(), Locked = Locked };
                _form.Present(content);
                Volatile.Write(ref _meantWindow, _form.Handle);
                return _form.Unseen();
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            throw new IndicatorException("the interface did not answer, so the indicator may not be on the screen", problem);
        }

        if (unseen is not null)
        {
            throw new IndicatorException($"the indicator is not on the screen after being shown: {unseen}");
        }
    }

    public void Clear()
    {
        bool gone;
        Volatile.Write(ref _meantWindow, IntPtr.Zero);
        try
        {
            gone = _ui.Run(() =>
            {
                if (_form is not { IsDisposed: false } form)
                {
                    return true;
                }

                form.Withdraw();
                return !NativeMethods.IsWindowVisible(form.Handle);
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            throw new IndicatorException("the interface did not answer, so the indicator may still be on the screen", problem);
        }

        if (!gone)
        {
            throw new IndicatorException("the indicator is still on the screen after being cleared");
        }
    }

    public void Dispose()
    {
        Volatile.Write(ref _meantWindow, IntPtr.Zero);
        try
        {
            _ui.Run(() =>
            {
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

    private sealed class IndicatorForm : Form
    {
        // The Mac's measures (IndicatorSurface.swift), in logical pixels: 13-pixel words 18 apart, 16 at each side and 7 above and below,
        // the size control 8 in from the right and 5 down in a gutter of its own, 16 down from the display's top; and, ours alone, the
        // logo 12 from the words.
        private const float Words = 9.75f;
        private const int LineHeight = 18;
        private const int Side = 16;
        private const int Above = 7;
        private const int ControlRight = 8;
        private const int ControlTop = 5;
        private const int LogoGap = 12;
        private const int EdgeInset = 16;

        // The most of one line drawn: more than any field the protocol bounds the banner's words to (the watchers, 300), so no line the
        // protocol bounds is cut. The banner itself is never more than half the display's work area high (Apply): where its words would
        // be, it is drawn smaller, then in smaller text, and where not even that fits, capture is refused rather than a line cut away.
        private const int MaximumCharacters = 300;
        private readonly Panel _lines = new();
        private readonly System.Windows.Forms.Timer _watchdog = new() { Interval = 1000 };
        private readonly IndicatorSettings _settings;
        private readonly Func<Rectangle>? _workingArea;
        private readonly Func<IntPtr, int> _scaleOf;
        private readonly int _systemDpi;
        private bool _fits = true;
        private IndicatorSize _drawn = IndicatorSize.Full;
        private Font _strong;
        private Font _regular;
        private int _textScale;
        private int _scaledFor;
        private readonly PictureBox _logo = new() { SizeMode = PictureBoxSizeMode.Zoom, Visible = false, AccessibleRole = AccessibleRole.Graphic };
        private byte[]? _logoBytes;
        private bool _moving;
        private bool _wasSeen;
        private IndicatorContent? _content;
        private string? _announced;

        // The banner's size and place, the student's (W35-S10-AC1, as W24-S8 on macOS): each admission starts full, at the top centre.
        private readonly SizeButton _sizeControl = new() { FlatStyle = FlatStyle.Flat, TabStop = false, UseMnemonic = false, AccessibleRole = AccessibleRole.PushButton };
        private long _lastToggle;
        private IndicatorSize _size = IndicatorSize.Full;
        private Point? _placed;

        // Since when it has been out of sight with no lock over it, however often it was put back meanwhile.
        private long? _unseenSince;
        private Point _dragFrom;
        private Point _dragStart;
        private bool _dragging;

        /// <summary>What the bar is, as a screen reader describes it.</summary>
        internal const string Description = "Toesig's indicator, shown while this computer is supervised.";

        public IndicatorForm(IndicatorSettings settings, Func<Rectangle>? workingArea, Func<IntPtr, int>? scaleOf)
        {
            _settings = settings;
            _workingArea = workingArea;
            _scaleOf = scaleOf ?? (window => (int)NativeMethods.GetDpiForWindow(window));
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            ControlBox = false;

            // Laid out by hand at its display's scale, as setup's window and the chat panel are (ADR-0086, ADR-0087): Windows Forms' own
            // scaling scaled the empty window and never the size set after. The faces are Windows' own, as the Mac's banner carries its
            // system's: the one panel that may not fail registers no font on its way to the screen.
            AutoScaleMode = AutoScaleMode.None;
            _systemDpi = DeviceDpi;
            (_strong, _regular) = Faces(100, 1f);
            _textScale = 100;
            _scaledFor = DeviceDpi;
            AccessibleRole = AccessibleRole.Alert;
            Text = "Toesig";
            Controls.Add(_logo);
            Controls.Add(_lines);
            Controls.Add(_sizeControl);
            _sizeControl.RealDpi = Dpi;
            _sizeControl.Click += (_, _) =>
            {
                // Any press: the mouse's, and Narrator's, Voice Access's, a switch's or the on-screen keyboard's through accessibility, so
                // the student who cannot use a mouse can make it smaller too. The smaller banner still names the school and says it can see
                // this screen, and is full again whenever what it says changes, so a press by another program shows the student no less.
                // Presses closer together than a third of a second are one press.
                if (Environment.TickCount64 - _lastToggle > 300)
                {
                    _lastToggle = Environment.TickCount64;
                    ToggleSize();
                }
            };
            Hook(this);
            Hook(_logo);
            Hook(_lines);
            _watchdog.Tick += (_, _) => Guard();
        }

        /// <summary>The banner's size now.</summary>
        public IndicatorSize CurrentSize => _size;

        public (IntPtr Control, IntPtr Line) Parts() => (_sizeControl.Handle, _lines.Controls.Count > 0 ? _lines.Controls[0].Handle : IntPtr.Zero);

        /// <summary>The size control's name, size and whether it is a tab stop, for the tests.</summary>
        public (string Name, Size Size, bool TabStop) SizeControl() => (_sizeControl.AccessibleName ?? "", _sizeControl.Size, _sizeControl.TabStop);

        public BannerDrawing Drawing() => new(
            [.. _lines.Controls.OfType<BannerLine>().Select(l => new BannerLineDrawn(l.Text, new Rectangle(_lines.Left + l.Left, _lines.Top + l.Top, l.Width, l.Height), l.Font.Name, l.Font.Bold, l.Font.SizeInPoints))],
            _lines.Bounds,
            _logo.Visible ? _logo.Bounds : Rectangle.Empty,
            _sizeControl.Bounds,
            _sizeControl.BackColor,
            _sizeControl.ForeColor,
            _sizeControl.Plus,
            ClientSize,
            BackColor,
            IsHandleCreated ? (int)NativeMethods.GetClassLongPtrW(Handle, NativeMethods.ClassStyleIndex) : 0,
            Dpi(),
            _drawn,
            Unseen());

        /// <summary>The student pressed the size control: the same banner at the other size, from where it is; it closes nothing.</summary>
        public void ToggleSize()
        {
            if (!Meant || _content is null)
            {
                return;
            }

            // Made smaller where it is: at the top centre if the student has not moved it, where they put it if they have.
            _size = IndicatorLayout.Toggled(_size);
            _moving = true;
            try
            {
                Apply(_content);
                Place();
            }
            finally
            {
                _moving = false;
            }

            Announce(Message(_content, _size));
        }

        /// <summary>A drag by the student's own mouse on the banner's body, by this much, as the mouse handlers make it.</summary>
        public void DragBy(int dx, int dy)
        {
            StartDrag(Point.Empty);
            DragTo(new Point(dx, dy));
            _dragging = false;
        }

        // The student's mouse on the banner's body (not its control) moves it: the banner moves itself, so every other program's move is
        // still refused, and every place it goes is clamped wholly inside the display's work area.
        private void Hook(Control control)
        {
            control.MouseDown += (_, e) =>
            {
                // Only the student's own mouse, touch or pen moves it: a message another program posted or injected does not.
                if (e.Button == MouseButtons.Left && FromStudent())
                {
                    control.Capture = true;
                    StartDrag(Cursor.Position);
                }
            };
            control.MouseMove += (_, _) =>
            {
                // A drag ends when the button is up, whatever became of the mouse's capture.
                if (_dragging && (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _dragging = false;
                }

                if (_dragging && FromStudent())
                {
                    DragTo(Cursor.Position);
                }
            };
            control.MouseUp += (_, _) =>
            {
                _dragging = false;
                control.Capture = false;
            };
            control.MouseCaptureChanged += (_, _) => _dragging = false;
        }

        // Whether the message being handled came from a mouse, touch screen or pen in the student's hand, not posted or injected by a
        // program (Windows 8 and later say where each input came from).
        private static bool FromStudent() =>
            NativeMethods.GetCurrentInputMessageSource(out NativeMethods.InputSource source)
            && source.DeviceType is NativeMethods.MouseDevice or NativeMethods.TouchDevice or NativeMethods.PenDevice or NativeMethods.TouchpadDevice
            && source.Origin == NativeMethods.HardwareOrigin;

        private void StartDrag(Point pointer)
        {
            if (!Meant)
            {
                return;
            }

            _dragging = true;
            _dragFrom = pointer;
            _dragStart = Location;
        }

        private void DragTo(Point pointer)
        {
            if (!_dragging || !Meant)
            {
                return;
            }

            var wanted = new Point(_dragStart.X + pointer.X - _dragFrom.X, _dragStart.Y + pointer.Y - _dragFrom.Y);
            _placed = IndicatorLayout.Clamp(wanted, Size, PrimaryArea());
            _unseenSince = null;
            _moving = true;
            try
            {
                Location = _placed.Value;
            }
            finally
            {
                _moving = false;
            }
        }

        // The primary display's work area: the only place the banner may be, so a student cannot drag it to a display they never look at
        // (a dummy plug, a projector turned away) while every other check still passes.
        private Rectangle PrimaryArea() => _workingArea?.Invoke() ?? Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);

        public bool Meant { get; private set; }

        public int Restorations { get; private set; }

        /// <summary>Told when Windows says the displays changed while the banner is meant to be on the screen, after it is laid out again.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Action? HeardDisplayChange { get; init; }

        /// <summary>Whether the screen is locked.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public required Func<bool> Locked { get; init; }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                // A tool window that never takes activation and stays above others: it does not steal the keyboard or sit in Alt+Tab.
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= (int)(NativeMethods.ToolWindow | NativeMethods.NoActivate | NativeMethods.Topmost);

                // Windows' drop shadow, as the Mac keeps its own: the bar floats over whatever the student has open, and nothing may make
                // it easier to miss.
                parameters.ClassStyle |= NativeMethods.DropShadow;
                return parameters;
            }
        }

        // Made at a scale other than its display's: laid out again once Windows has made the window and everything in it, since Windows
        // Forms rescales each part's face as it makes that part (setup's window and the chat panel, ADR-0086).
        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            if (Dpi() != _scaledFor)
            {
                Relayout();
            }
        }

        // The window's scale as Windows reports it, never as a message says it is, within what any display has.
        internal int Dpi() => Math.Clamp(IsHandleCreated ? _scaleOf(Handle) : DeviceDpi, 48, 480);

        // Logical pixels at the window's scale, rounded as Windows Forms rounds them.
        private int Px(int logical) => (int)Math.Round(logical * Dpi() / 96.0, MidpointRounding.AwayFromZero);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            // Windows 11's small round corners, its nearest to the design system's 3 pixels; Windows 10 refuses the attribute and draws
            // them square, which is no fault.
            int round = NativeMethods.RoundSmall;
            _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.CornerPreference, ref round, sizeof(int));
        }

        public void Present(IndicatorContent content)
        {
            // What the banner says changed (enhanced view starting, another watcher): full again, so the student reads the whole of it.
            if (_content is not null && !_content.Lines.SequenceEqual(content.Lines))
            {
                _size = IndicatorSize.Full;
            }

            _moving = true;
            try
            {
                _content = content;
                Apply(content);
                Place();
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
            Announce(Message(content, _size));
        }

        public void Withdraw()
        {
            Meant = false;
            _announced = null;
            _size = IndicatorSize.Full;
            _placed = null;
            _dragging = false;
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

        // What the student can actually see of it.
        public bool Seen() => Unseen() is null;

        // Why the student cannot see the bar, in fixed words, or null when they can.
        public string? Unseen()
        {
            IntPtr window = Handle;
            if (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window))
            {
                return "not visible, or minimised";
            }

            long extended = NativeMethods.GetWindowLongPtrW(window, NativeMethods.ExtendedStyle).ToInt64();
            if ((extended & NativeMethods.Topmost) == 0 || (extended & (NativeMethods.Layered | NativeMethods.Transparent)) != 0)
            {
                return "not above other windows, or made transparent";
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
                return "its words do not fit the display's work area at any size";
            }

            Rectangle bounds = Bounds;
            if (bounds.Width < 40 || bounds.Height < 16 || !PrimaryArea().Contains(bounds))
            {
                return $"too small, or not wholly inside the main display's work area ({bounds} in {PrimaryArea()})";
            }

            // Every word the banner says drawn whole inside it, at a size a person can read, in a colour that can be told from its fill: a
            // banner whose words fit the display at no size, or that something has made too small or the colour of its ground, tells the
            // student nothing whatever its window does.
            var inside = new Rectangle(Point.Empty, ClientSize);
            if (!inside.Contains(_lines.Bounds) || _lines.Controls.Cast<Control>().Any(line => !new Rectangle(Point.Empty, _lines.Size).Contains(line.Bounds)))
            {
                return "its words are not wholly inside it";
            }

            if (TextRenderer.MeasureText("Ag", _regular, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height < Px(10))
            {
                return "its words are too small to read";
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

            // The window really at its own centre, or at three of its five points, must be this one or a part of it: a small toolbar or
            // tooltip over one corner is not the bar hidden.
            Point[] points =
            [
                new(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2)),
                new(bounds.Left + 2, bounds.Top + 2), new(bounds.Right - 3, bounds.Top + 2),
                new(bounds.Left + 2, bounds.Bottom - 3), new(bounds.Right - 3, bounds.Bottom - 3),
            ];
            bool[] ours = [.. points.Select(p => NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(p), 2) == window)];
            return ours[0] && ours.Count(o => o) >= 3 ? null : $"covered by another window at {(ours[0] ? "its corners" : "its centre")}";
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case NativeMethods.QueryEndSession:
                    // Windows Forms would mark the window as closing for the end of the session and let any close through after, and any
                    // program can send both (the security review of W35-S11): answered yes without it, never holding the session back,
                    // since the agent's own end-of-session window hears the real end and ends the program.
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
                    // Another program's hide, which Windows refuses below: not let through to Windows Forms either, which would
                    // otherwise believe it hidden.
                    return;
                case NativeMethods.SizeMessage when Meant && !_moving && m.WParam == NativeMethods.Minimised:
                    // Minimised by a route Windows does not let a window refuse: put back now, counted, rather than at the next tick.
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
                    // Its extended style kept: above others, a tool window, never activated, never transparent.
                    var style = Marshal.PtrToStructure<NativeMethods.StyleChange>(m.LParam);
                    style.New = (int)((style.New | NativeMethods.ToolWindow | NativeMethods.NoActivate | NativeMethods.Topmost) & ~(NativeMethods.Layered | NativeMethods.Transparent));
                    Marshal.StructureToPtr(style, m.LParam, false);
                    break;
                case NativeMethods.DpiChanged when (m.WParam.ToInt64() & 0xFFFF) != Dpi():
                    // A scale message that is not the window's scale, as Windows reports it: another program's, sent to make the words too
                    // small to read or large enough to cover the screen. Ignored, so the words keep the window's real scale.
                    return;
                case NativeMethods.DisplayChange or NativeMethods.SettingChange or NativeMethods.DpiChanged when Meant:
                    // Windows' own resizing for a new scale is let through, then the bar is laid out and placed again for the new screen.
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
                    if (m.Msg == NativeMethods.DisplayChange && HeardDisplayChange is { } heard)
                    {
                        // After the layout, so capture reads the displays the banner has just been placed on (W35-S23-AC5).
                        BeginInvoke(heard);
                    }

                    return;
            }

            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Only the agent takes the indicator away, by clearing it and, at its end, disposing of it, which closes nothing: no close is
            // let through for any reason, a session's end included, which another program can claim (the security review of W35-S11).
            e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _watchdog.Dispose();
                DisposeLabels();
                _logo.Image?.Dispose();
            }

            base.Dispose(disposing);
            if (disposing)
            {
                _strong.Dispose();
                _regular.Dispose();
            }
        }

        private static bool OnInputDesktop()
        {
            // The desktop the student is using must be the ordinary one: on the lock screen or the secure desktop it is not, and the
            // indicator cannot be seen whatever its window says.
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

        /// <summary>
        /// The colours the bar is drawn in (W35-S6-AC5): with a high-contrast theme on, the theme's highlight colours, which it makes
        /// readable and sets apart from ordinary windows, so the bar never melts into a window of the same colour; otherwise the
        /// school's, but only when its text can be read on its accent at least 4.5 to 1 (WCAG 2's AA for body text), and Toesig's own
        /// when it cannot, whatever the content says.
        /// </summary>
        internal static (Color Back, Color Fore) Palette(IndicatorContent content, bool highContrast)
        {
            if (highContrast)
            {
                return (SystemColors.Highlight, SystemColors.HighlightText);
            }

            if (Toesig.Agent.Core.Theme.ThemeBranding.IsReadable(content.AccentColour, content.ForegroundColour))
            {
                return (Parse(content.AccentColour, IndicatorContent.DefaultAccent), Parse(content.ForegroundColour, IndicatorContent.DefaultForeground));
            }

            return (Parse(IndicatorContent.DefaultAccent, IndicatorContent.DefaultAccent), Parse(IndicatorContent.DefaultForeground, IndicatorContent.DefaultForeground));
        }

        private static Color Parse(string text, string fallback) =>
            IndicatorContent.Colour(text) is { } c ? Color.FromArgb(c.Red, c.Green, c.Blue)
            : IndicatorContent.Colour(fallback) is { } f ? Color.FromArgb(f.Red, f.Green, f.Blue)
            : Color.Black;

        private void Relayout()
        {
            if (!Meant || IsDisposed || _content is null)
            {
                return;
            }

            _moving = true;
            try
            {
                Apply(_content);
                Place();
            }
            finally
            {
                _moving = false;
            }
        }

        // Put back if anything took it from the screen while it is meant to be there. Counted once each time it goes from seen to
        // unseen; the lock screen, the secure desktop and another virtual desktop are not tampering and cannot be put right, so they
        // are left to read as not showing.
        private void Guard()
        {
            if (!Meant || IsDisposed)
            {
                return;
            }

            bool seen = Seen();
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

                    NativeMethods.EnableWindow(Handle, true);

                    _ = NativeMethods.SetWindowRgn(Handle, IntPtr.Zero, true);
                    long extended = NativeMethods.GetWindowLongPtrW(Handle, NativeMethods.ExtendedStyle).ToInt64();
                    long wanted = (extended | NativeMethods.ToolWindow | NativeMethods.NoActivate | NativeMethods.Topmost) & ~(NativeMethods.Layered | NativeMethods.Transparent);
                    if (wanted != extended)
                    {
                        NativeMethods.SetWindowLongPtrW(Handle, NativeMethods.ExtendedStyle, new IntPtr(wanted));
                    }

                    if (_content is not null)
                    {
                        Apply(_content);
                    }

                    // It is put back where the student left it first. The lock screen is a window over it like any other, and what lies under
                    // that is not lost from sight for being where it is (W60-S5-AC2, F44). Still unseen at the next look, with no lock
                    // over it, something keeps it from being seen there, and it goes to the top centre.
                    _unseenSince = Locked() ? null : _unseenSince ?? Environment.TickCount64;
                    if (Environment.TickCount64 - _unseenSince >= 800)
                    {
                        _placed = null;
                    }

                    Place();
                    Show();
                    NativeMethods.SetWindowPos(Handle, NativeMethods.TopmostWindow, Left, Top, 0, 0, NativeMethods.NoSize | NativeMethods.NoActivateFlag | NativeMethods.ShowWindowFlag);
                }
                finally
                {
                    _moving = false;
                }
            }

            _unseenSince = seen ? null : _unseenSince;
            _wasSeen = seen;
        }

        private void Apply(IndicatorContent content)
        {
            (Color accent, Color foreground) = Palette(content, _settings.HighContrast());
            Rectangle area = PrimaryArea();

            // The banner at the student's size and Windows' text size; where its whole will not fit half the display's work area, the
            // smaller banner, then smaller text, down to Windows' own size; and where not even that fits, it says so, and capture is refused
            // (Unseen): a line is never cut away and the banner never covers the screen.
            IndicatorSize size = _size;
            int percent = Math.Clamp(_settings.TextScale(), 100, 225);
            Planned plan;
            while (true)
            {
                Scale(percent);
                plan = Plan(content, size, area);
                if (plan.Fits)
                {
                    break;
                }

                if (size == IndicatorSize.Full)
                {
                    size = IndicatorSize.Compact;
                }
                else if (percent > 100)
                {
                    percent = Math.Max(100, percent - 25);
                }
                else
                {
                    break;
                }
            }

            _fits = plan.Fits;
            _drawn = size;
            BackColor = accent;
            ForeColor = foreground;
            _lines.SuspendLayout();
            DisposeLabels();
            int top = 0;
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                // The face set once the line is Windows', since Windows Forms rescales a line's face as it makes the line at a display's
                // scale other than the computer's, which the face already carries.
                var label = new BannerLine { ForeColor = foreground, BackColor = accent, RealDpi = Dpi };
                _lines.Controls.Add(label);
                label.Font = plan.Lines[i].Font;
                label.Text = plan.Lines[i].Text;
                label.Bounds = new Rectangle(0, top, plan.WordsWide, plan.Heights[i]);
                Hook(label);
                top += plan.Heights[i];
            }

            _lines.BackColor = accent;
            _lines.Bounds = new Rectangle(plan.LogoArea + plan.Side, plan.Above, plan.WordsWide, plan.Heights.Sum());
            _lines.ResumeLayout();

            if (_logo.Image is { } image)
            {
                _logo.Bounds = new Rectangle(plan.Side, (plan.Height - image.Height) / 2, image.Width, image.Height);
                _logo.AccessibleName = $"{content.DisplayName} logo";
                _logo.BackColor = accent;
                _logo.Visible = true;
            }
            else
            {
                _logo.Visible = false;
            }

            // The one control a student has: smaller, or larger again. A borderless minus or plus in the words' own colour, as the Mac's,
            // 26 logical pixels square at the top right, grown with Windows' text size, named for which way it goes.
            _sizeControl.Plus = size != IndicatorSize.Full;
            _sizeControl.Text = "";
            _sizeControl.AccessibleName = IndicatorLayout.ControlLabel(size);
            _sizeControl.BackColor = accent;
            _sizeControl.ForeColor = foreground;
            _sizeControl.Bounds = new Rectangle(plan.Width - plan.ControlSide - Px(ControlRight), Px(ControlTop), plan.ControlSide, plan.ControlSide);

            Size = new Size(plan.Width, plan.Height);
            // What Narrator reads: the bar's own words as its name, and what the bar is as its description (W35-S6-AC5).
            AccessibleName = Message(content, size);
            AccessibleDescription = Description;
        }

        // One way of laying the banner out, at a size and the faces as they are now, and whether it fits half the display's work area.
        private sealed record Planned(
            List<(string Text, Font Font)> Lines, List<int> Heights, int WordsWide, int LogoArea, int Side, int Above, int ControlSide, int Width, int Height, bool Fits);

        private Planned Plan(IndicatorContent content, IndicatorSize size, Rectangle area)
        {
            // The school's logo, which is not on the macOS indicator (ADR-0002 asks it of the native agents, ADR-0087 keeps it): at most 32
            // by 96 logical pixels at the left of the words, decoded once for each logo and kept at the size drawn; one that will not
            // decode is left out, never a fault.
            int logoHeight = Px(32), logoWidest = Px(96);
            bool same = content.Logo is null ? _logoBytes is null : _logoBytes is not null && content.Logo.AsSpan().SequenceEqual(_logoBytes);
            if (!same || _logo.Image is { } stale && stale.Height != logoHeight)
            {
                // A logo that will not decode is remembered as such too, so it is not decoded again at every repair.
                Image? previous = _logo.Image;
                _logo.Image = Drawn(content.Logo, logoHeight, logoWidest);
                previous?.Dispose();
                _logoBytes = content.Logo;
            }

            int logoArea = _logo.Image is { } logo ? logo.Width + Px(LogoGap) : 0;

            // As the Mac lays it out: the words as wide as the widest line, up to what the display allows less the sides, the gutter for
            // the size control and the logo; a line wider than that wraps at it and the banner grows down by it.
            int side = Px(Side), above = Px(Above), controlSide = Px(IndicatorLayout.ControlSide * _textScale / 100);
            int gutter = controlSide + Px(ControlRight);
            // One line's height measured as one line: measured wrapping at no width, "Ag" broke into two and every line stood twice apart.
            int line = Math.Max(Px(LineHeight * _textScale / 100), TextRenderer.MeasureText("Ag", _regular, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height);
            int widestAllowed = Math.Max(Px(200), area.Width - (2 * Px(EdgeInset)));
            int available = Math.Max(Px(120), widestAllowed - (2 * side) - gutter - logoArea);
            bool roomFirst = !string.IsNullOrWhiteSpace(content.RoomName) && size == IndicatorSize.Full;
            List<(string Text, Font Font)> lines = [.. Drawn(content, size).Select((text, index) => (text, index == 0 && roomFirst ? _strong : _regular))];
            int natural = lines.Count == 0 ? 0 : lines.Max(l => TextRenderer.MeasureText(l.Text, l.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width);
            int wordsWide = Math.Min(natural, available);
            List<int> heights = [.. lines.Select(l => Math.Max(line, BannerLine.HeightFor(l.Text, l.Font, wordsWide)))];
            int height = Math.Max(Math.Max((2 * above) + heights.Sum(), controlSide + Px(10)), logoArea > 0 ? logoHeight + (2 * above) : 0);
            int width = logoArea + wordsWide + (2 * side) + gutter;
            bool fits = width <= area.Width - (2 * Px(EdgeInset)) && height <= area.Height / 2;
            return new Planned(lines, heights, wordsWide, logoArea, side, above, controlSide, width, height, fits);
        }

        public (Color Back, Color Fore)[] DrawnColours() =>
            [.. _lines.Controls.Cast<Control>().Select(line => (line.BackColor, line.ForeColor)), (BackColor, ForeColor), (_sizeControl.BackColor, _sizeControl.ForeColor)];

        /// <summary>
        /// The lines as the bar draws them at a size: every one, each whole, a line wider than the bar wrapping (W30-S8-AC1); only a line of
        /// more than 300 characters, more than the protocol lets any of the banner's words be, is cut, with an ellipsis.
        /// </summary>
        internal static IReadOnlyList<string> Drawn(IndicatorContent content, IndicatorSize size = IndicatorSize.Full) =>
            [.. IndicatorLayout.Lines(content, size).Select(line => line.Length > MaximumCharacters ? string.Concat(line.AsSpan(0, MaximumCharacters - 1), "\u2026") : line)];

        /// <summary>
        /// What the bar says, read as its name and announced: exactly the lines it draws, one sentence after another, so a student using
        /// Narrator hears what a student who can see the bar reads and nothing more.
        /// </summary>
        internal static string Message(IndicatorContent content, IndicatorSize size = IndicatorSize.Full) =>
            string.Join(" ", Drawn(content, size).Select(line => line.Length > 0 && ".?!:;\u2026".Contains(line[^1], StringComparison.Ordinal) ? line : line + "."));

        // The faces at the size the student chose for text in Windows' settings, from 100% to 225%, and at the display's scale over the
        // computer's own, which Windows Forms' text drawing counts points in.
        private void Scale(int percent)
        {
            percent = Math.Clamp(percent, 100, 225);
            if (percent == _textScale && Dpi() == _scaledFor)
            {
                return;
            }

            Font strong = _strong, regular = _regular;
            (_strong, _regular) = Faces(percent, Scaling.FontFactor(Dpi(), _systemDpi));
            _textScale = percent;
            _scaledFor = Dpi();
            DisposeLabels();
            strong.Dispose();
            regular.Dispose();
        }

        // Segoe UI for the words and Segoe UI Semibold for the room's line, the Mac's medium and semibold in Windows' own faces; Segoe UI
        // in bold where Semibold is not installed.
        private static (Font Strong, Font Regular) Faces(int percent, float factor)
        {
            float size = Words * percent / 100f * factor;
            var regular = new Font("Segoe UI", size, FontStyle.Regular);
            var strong = new Font("Segoe UI Semibold", size, FontStyle.Regular);
            if (!string.Equals(strong.Name, "Segoe UI Semibold", StringComparison.Ordinal))
            {
                strong.Dispose();
                strong = new Font("Segoe UI", size, FontStyle.Bold);
            }

            return (strong, regular);
        }

        public float[] DrawnFontSizes() => [.. _lines.Controls.Cast<Control>().Select(line => line.Font.SizeInPoints)];

        // Narrator is told when the bar appears or what it says changes, as an alert from a window whose name is what it says, so a
        // student who cannot see the screen still learns that it is supervised (W35-S6-AC5, as W13-S5-AC5 on macOS). Only the alert:
        // Windows passes it on to UI Automation as a system alert, and a notification beside it would be spoken a second time.
        private void Announce(string message)
        {
            if (message == _announced)
            {
                return;
            }

            _announced = message;
            AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
        }

        private static string Hex(Color colour) => $"#{colour.R:x2}{colour.G:x2}{colour.B:x2}";

        private static Bitmap? Drawn(byte[]? logo, int height, int widest)
        {
            if (logo is null)
            {
                return null;
            }

            try
            {
                // The bytes were measured and bounded before they were kept (ThemeBranding); only then is Windows asked to decode them,
                // and the picture is kept only at the size drawn.
                using var stream = new MemoryStream(logo, writable: false);
                using var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
                int width = Math.Min(widest, Math.Max(1, (int)((long)decoded.Width * height / Math.Max(1, decoded.Height))));
                var drawn = new Bitmap(width, height);
                using (Graphics g = Graphics.FromImage(drawn))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    float scale = Math.Min((float)width / decoded.Width, (float)height / decoded.Height);
                    float w = decoded.Width * scale, h = decoded.Height * scale;
                    g.DrawImage(decoded, (width - w) / 2, (height - h) / 2, w, h);
                }

                return drawn;
            }
            catch (Exception error) when (error is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                return null;
            }
        }

        private void DisposeLabels()
        {
            Control[] old = [.. _lines.Controls.Cast<Control>()];
            _lines.Controls.Clear();
            foreach (Control label in old)
            {
                label.Dispose();
            }
        }

        // Where the student put it, kept wholly inside that display's work area as the screens change; otherwise the top centre of the
        // primary display's work area, so it never sits under the taskbar.
        private void Place()
        {
            if (_placed is { } placed)
            {
                // Wholly on the screen there is now, the place itself kept: a display asleep behind a lock can be a smaller one until it wakes.
                Location = IndicatorLayout.Clamp(placed, Size, PrimaryArea());
                return;
            }

            Rectangle area = PrimaryArea();
            Location = IndicatorLayout.Clamp(new Point(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Px(EdgeInset)), Size, area);
        }
    }

    // The size control: never focused, so no keystroke the student types elsewhere reaches it; a borderless minus or plus in its words'
    // colour on the banner's own fill, as the Mac's.
    private sealed class SizeButton : Button
    {
        public SizeButton() => SetStyle(ControlStyles.Selectable, false);

        /// <summary>Whether it shows a plus, the banner made smaller, rather than a minus.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Plus { get; set; }

        /// <summary>The window's scale as Windows reports it, against which a scale message is checked.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Func<int>? RealDpi { get; set; }

        // A child's scale message whose scale is not the window's, as Windows reports it: another program's, sent to have Windows Forms
        // rescale this part's face. Refused, as the window refuses its own (WindowsIndicator.WndProc).
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E2 && RealDpi is { } real && (m.WParam.ToInt64() & 0xFFFF) != real())
            {
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            ArgumentNullException.ThrowIfNull(pevent);
            using (var ground = new SolidBrush(BackColor))
            {
                pevent.Graphics.FillRectangle(ground, ClientRectangle);
            }

            // Two fifths of the control wide and a thirteenth of it thick (2 pixels at 100%), centred.
            int length = Math.Max(4, Width * 2 / 5), thick = Math.Max(2, Width / 13);
            using var ink = new SolidBrush(ForeColor);
            pevent.Graphics.FillRectangle(ink, (Width - length) / 2, (Height - thick) / 2, length, thick);
            if (Plus)
            {
                pevent.Graphics.FillRectangle(ink, (Width - thick) / 2, (Height - length) / 2, thick, length);
            }
        }
    }

    /// <summary>
    /// A line of the banner, centred, drawn with the flags it was measured with, so a line measured to fit is drawn whole: a label's own
    /// padding drew a line that fitted its measurement exactly one character short on the Mac (W26-S3-AC1).
    /// </summary>
    private sealed class BannerLine : Label
    {
        private const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl | TextFormatFlags.HorizontalCenter;

        public BannerLine()
        {
            AutoSize = false;
            UseMnemonic = false;
            Margin = Padding.Empty;
            Padding = Padding.Empty;
            TextAlign = ContentAlignment.TopCenter;
        }

        /// <summary>The window's scale as Windows reports it, against which a scale message is checked.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Func<int>? RealDpi { get; set; }

        // A child's scale message whose scale is not the window's, as Windows reports it: another program's, sent to have Windows Forms
        // rescale this part's face. Refused, as the window refuses its own (WindowsIndicator.WndProc).
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E2 && RealDpi is { } real && (m.WParam.ToInt64() & 0xFFFF) != real())
            {
                return;
            }

            base.WndProc(ref m);
        }

        /// <summary>How tall <paramref name="text"/> is in <paramref name="font"/> wrapped at <paramref name="width"/>.</summary>
        public static int HeightFor(string text, Font font, int width) =>
            TextRenderer.MeasureText(text, font, new Size(Math.Max(1, width), int.MaxValue), Flags).Height;

        protected override void OnPaint(PaintEventArgs e)
        {
            ArgumentNullException.ThrowIfNull(e);
            using (var ground = new SolidBrush(BackColor))
            {
                e.Graphics.FillRectangle(ground, ClientRectangle);
            }

            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, BackColor, Flags);
        }
    }

    private static class NativeMethods
    {
        public const int MouseDevice = 2;
        public const int TouchDevice = 4;
        public const int PenDevice = 8;
        public const int TouchpadDevice = 0x10;
        public const int HardwareOrigin = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct InputSource
        {
            public int DeviceType;
            public int Origin;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCurrentInputMessageSource(out InputSource source);

        public const int ExtendedStyle = -20;
        public const int DropShadow = 0x00020000;
        public const int CornerPreference = 33;
        public const int RoundSmall = 3;

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public const int ClassStyleIndex = -26;

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr GetClassLongPtrW(IntPtr window, int index);

        public const long Topmost = 0x8;
        public const long Transparent = 0x20;
        public const long ToolWindow = 0x80;
        public const long Layered = 0x80000;
        public const long NoActivate = 0x08000000;
        public const int SystemCommandMessage = 0x0112;
        public const int WindowPositionChanging = 0x0046;
        public const int ShowWindowMessage = 0x0018;
        public const int SizeMessage = 0x0005;
        public static readonly IntPtr Minimised = new(1);
        public const int StyleChanging = 0x007C;
        public const int DisplayChange = 0x007E;
        public const int SettingChange = 0x001A;
        public const int QueryEndSession = 0x0011;
        public const int EndSession = 0x0016;
        public const int DpiChanged = 0x02E0;
        public const uint NoSize = 0x1;
        public const uint NoMove = 0x2;
        public const uint NoZOrder = 0x4;
        public const uint NoActivateFlag = 0x10;
        public const uint ShowWindowFlag = 0x40;
        public const uint HideWindowFlag = 0x80;
        public static readonly IntPtr TopmostWindow = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct WindowPosition
        {
            public IntPtr Window, InsertAfter;
            public int X, Y, Width, Height;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct StyleChange
        {
            public int Old, New;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        public static extern int GetWindowRgn(IntPtr window, IntPtr region);

        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr window, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(Point point);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr SetParent(IntPtr child, IntPtr parent);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnableWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool enable);

        [DllImport("user32.dll")]
        public static extern IntPtr OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserObjectInformationW(IntPtr handle, int index, [Out] char[] info, int length, out int needed);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

        [DllImport("shell32.dll")]
        public static extern int SHQueryUserNotificationState(out int state);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr handle);
    }
}

/// <summary>
/// What the program's windows read of the person's settings: whether a high-contrast theme is on, the text size chosen in Windows' settings
/// and whether a screen reader says it is running, each asked of Windows directly every time, never from a value kept since the start.
/// </summary>
internal sealed record IndicatorSettings(Func<bool> HighContrast, Func<int> TextScale, Func<bool>? ScreenReader = null)
{
    public static readonly IndicatorSettings Windows = new(ReadHighContrast, ReadTextScale, ReadScreenReader);

    /// <summary>Whether a screen reader (Narrator, NVDA, JAWS) has told Windows it is running, as each sets the flag Windows keeps for it.</summary>
    public bool ScreenReaderRunning() => ScreenReader?.Invoke() ?? false;

    private static bool ReadScreenReader()
    {
        int running = 0;
        return SystemParametersInfoW(0x0046, 0, ref running, 0) && running != 0;
    }

    private static bool ReadHighContrast()
    {
        var contrast = new HighContrastInfo { Size = (uint)Marshal.SizeOf<HighContrastInfo>() };
        return SystemParametersInfoW(0x0042, contrast.Size, ref contrast, 0) && (contrast.Flags & 0x1) != 0;
    }

    private static int ReadTextScale()
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
            return key?.GetValue("TextScaleFactor") is int percent ? percent : 100;
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return 100;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr Scheme;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint param, ref HighContrastInfo value, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint param, ref int value, uint flags);
}

/// <summary>One line of the banner as drawn, for the tests.</summary>
internal sealed record BannerLineDrawn(string Text, Rectangle Bounds, string Face, bool Bold, float Points);

/// <summary>The banner as drawn, for the tests.</summary>
internal sealed record BannerDrawing(
    IReadOnlyList<BannerLineDrawn> Lines,
    Rectangle Words,
    Rectangle Logo,
    Rectangle Control,
    Color ControlBack,
    Color ControlFore,
    bool Plus,
    Size Client,
    Color Fill,
    int ClassStyle,
    int Dpi,
    IndicatorSize Size,
    string? Unseen);
