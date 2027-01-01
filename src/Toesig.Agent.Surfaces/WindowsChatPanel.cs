using System.Diagnostics;
using System.Drawing;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The conversation with the teacher on the student's screen (W35-S9, as the macOS agent's ChatSurface): the teacher's messages and
/// the student's own lines, a field to reply, and the student's two statements, stepping away and finishing. It never takes the keyboard
/// when a message arrives, so a student typing elsewhere is not interrupted; it is theirs to click into. A link in a message opens only
/// when the student clicks it, and only an http or https one (ChatLinks); nothing opens on its own. Closing it hides it, and messages
/// that arrive then wait, unacknowledged, with their count on the notification-area icon.
/// <para>
/// It looks like the product and reads as a conversation (ADR-0086, as W18-S4-AC7 on the Mac): the website's two typefaces, registered
/// the first time the panel draws and never at the agent's start; a rule beside each message, ink for the teacher's and the school's accent
/// for the student's, a fill and never a word's colour; the sender in the mono face over the words; the field with its prompt in the muted
/// colour and a Send that opens once there is something to send; the two statements and Close as quiet words under a rule; and its notices
/// ochre on a soft ochre ground, never red, since neither is the student's fault. Under Windows' high contrast it takes Windows' colours, and
/// is made again in them if that setting changes while the panel exists. It is laid out at its display's scale and Windows' text size, and
/// its running text is never under 15 pixels, below which Windows' text drawing runs the sans's words together.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsChatPanel : IChatSurface, IDisposable
{
    private readonly InterfaceThread _ui;
    private readonly Func<Uri, bool> _open;
    private readonly Func<ThemeTokens?> _cached;
    private readonly Func<Typefaces?> _faces;
    private readonly IndicatorSettings _settings;
    private readonly Func<Rectangle>? _workingArea;
    private ChatForm? _form;
    private (IReadOnlyList<ChatEntry> Entries, string? Notice, bool Away)? _last;

    /// <param name="ui">The interface thread the panel lives on.</param>
    /// <param name="open">Opens a link the student clicked; Windows' own handler for http and https when not given.</param>
    /// <param name="cached">The school's branding as the indicator's cache holds it; the product's colours when not given or unreadable.</param>
    /// <param name="log">Hears why one of the website's typefaces could not be loaded, the first time the panel draws.</param>
    public WindowsChatPanel(InterfaceThread ui, Func<Uri, bool>? open = null, Func<ThemeTokens?>? cached = null, Action<string>? log = null)
        : this(ui, open, cached, () => Typefaces.ForProcess(log ?? (_ => { })), IndicatorSettings.Windows)
    {
    }

    /// <summary>The panel with its typefaces, Windows' settings and, if they give one, the display's working area given, for the tests.</summary>
    internal WindowsChatPanel(InterfaceThread ui, Func<Uri, bool>? open, Func<ThemeTokens?>? cached, Func<Typefaces?> faces, IndicatorSettings settings, Func<Rectangle>? workingArea = null)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _open = open ?? OpenWithWindows;
        _cached = cached ?? (() => null);
        _faces = faces ?? throw new ArgumentNullException(nameof(faces));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _workingArea = workingArea;
    }

    // The working area of the display the panel opens on: the primary display's, unless the tests give one.
    private Rectangle WorkingArea() => _workingArea?.Invoke() ?? Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);

    // The working area of the screen the window is on, which a student may have moved it to.
    private Rectangle WorkingAreaOf(Control window) => _workingArea?.Invoke() ?? Screen.FromControl(window).WorkingArea;

    public event Action<string>? Sent;

    public event Action<bool>? AwayPressed;

    public event Action? FinishPressed;

    public event Action? Closed;

    public bool IsShowing
    {
        get
        {
            try
            {
                return _ui.Run(() => _form is { IsDisposed: false, Visible: true });
            }
            catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>Whether the panel has drawn yet, and so whether the typefaces have been asked for: never before the first message.</summary>
    internal bool Drawn => _ui.Run(() => _form is not null);

    /// <summary>What the transcript shows now, line by line, for the tests.</summary>
    internal string[] Transcript() => _ui.Run(() => _form?.Transcript() ?? []);

    /// <summary>How far the transcript is scrolled, and how far it could be, for the tests (W35-S22-AC5).</summary>
    internal (int Scrolled, int Most) ScrollPosition() => _ui.Run(() => _form?.ScrollPosition() ?? (0, 0));

    /// <summary>Scrolls the transcript to its top, as a student reading back does, for the tests.</summary>
    internal void ScrollToTop() => _ui.Run(() => _form?.ScrollToTop());

    /// <summary>Scrolls the transcript to its end, as a student does, for the tests.</summary>
    internal void ScrollToEnd() => _ui.Run(() => _form?.ScrollToEnd());

    /// <summary>The links the transcript offers, by their accessible names, for the tests.</summary>
    internal string[] LinkNames() => _ui.Run(() => _form?.LinkNames() ?? []);

    /// <summary>The notice under the conversation, or empty.</summary>
    internal string Notice() => _ui.Run(() => _form?.NoticeText ?? "");

    /// <summary>The words on the away button.</summary>
    internal string AwayButtonText() => _ui.Run(() => _form?.AwayText ?? "");

    /// <summary>The quiet buttons' words with their width and the width their words need, for the tests.</summary>
    internal (string Text, int Width, int Needed)[] QuietFits() => _ui.Run(() => _form?.QuietFits() ?? []);

    /// <summary>Clicks the link at <paramref name="index"/>, as the student would.</summary>
    internal void ClickLink(int index) => _ui.Run(() => _form?.ClickLink(index));

    /// <summary>Types <paramref name="text"/> and presses Send, as the student would.</summary>
    internal void TypeAndSend(string text) => _ui.Run(() => _form?.TypeAndSend(text));

    /// <summary>Types <paramref name="text"/> into the reply and sends nothing, for the tests.</summary>
    internal void TypeOnly(string text) => _ui.Run(() => _form?.TypeOnly(text));

    /// <summary>Whether Send can be pressed now, for the tests.</summary>
    internal bool SendEnabled => _ui.Run(() => _form?.SendEnabled ?? false);

    /// <summary>What is typed in the reply now, for the tests.</summary>
    internal string ReplyText => _ui.Run(() => _form?.ReplyText ?? "");

    internal void PressAway() => _ui.Run(() => _form?.PressAway());

    internal void PressFinish() => _ui.Run(() => _form?.PressFinish());

    internal void PressClose() => _ui.Run(() => _form?.PressClose());

    /// <summary>Each control a Tab press reaches, in Windows' own order, with its accessible name and size, for the accessibility audit.</summary>
    internal (string Name, Size Size, bool Focusable)[] Controls() => _ui.Run(() => _form?.Reachable() ?? []);

    /// <summary>The face each part is drawn in, for the tests.</summary>
    internal IReadOnlyDictionary<string, Font> FacesShown() => _ui.Run(() => _form?.FacesShown() ?? new Dictionary<string, Font>());

    /// <summary>Each word on show with the colour it is drawn in and the colour it is drawn on, and each rule's colour, for the tests.</summary>
    internal (List<(string Text, Color Foreground, Color Background)> Words, List<(bool Student, Color Rule)> Rules) Colours() =>
        _ui.Run(() => _form?.ColoursShown() ?? ([], []));

    /// <summary>The colours the panel wears now, for the tests.</summary>
    internal SetupTheme? ThemeShown => _ui.Run(() => _form?.Theme);

    /// <summary>Where each of the panel's controls is, in the window, with the window's client area, for the layout tests.</summary>
    internal (List<(string Name, Rectangle Bounds)> Placed, Rectangle Client) LayoutShown() => _ui.Run(() => _form?.LayoutShown() ?? ([], Rectangle.Empty));

    /// <summary>Whether the panel's body scrolls, for the tests: its parts needing more height than the panel shows.</summary>
    internal bool BodyScrolls => _ui.Run(() => _form?.BodyScrolls ?? false);

    /// <summary>The window's handle, for the tests that ask Windows about it.</summary>
    internal IntPtr Handle => _ui.Run(() => _form?.Handle ?? IntPtr.Zero);

    public bool Present(IReadOnlyList<ChatEntry> entries, string? notice, bool away, bool reopening = false)
    {
        ArgumentNullException.ThrowIfNull(entries);
        try
        {
            return _ui.Run(() =>
            {
                // The typefaces are asked for here, the first time the panel draws, and never at the agent's start (ADR-0086 decision 3).
                bool contrast = _settings.HighContrast(), keyboard = false;
                if (_form is null || _form.IsDisposed)
                {
                    _form = Build(contrast);
                }
                else if (_form.HighContrast != contrast)
                {
                    // Windows' high contrast turned on or off since the panel was made: made again in the colours now asked for, where it was,
                    // with the student's close, anything they had typed and the keyboard, if they were in it, kept.
                    ChatForm old = _form;
                    keyboard = old.ContainsFocus;
                    _form = Build(contrast);
                    _form.Carry(old);
                    old.Withdraw();
                    old.Dispose();
                }

                // Decided here, on the thread the student's close runs on, so a message that raced the close never brings the panel back.
                if (_form.ClosedByStudent && !reopening)
                {
                    return false;
                }

                _form.ClosedByStudent = false;
                _form.Draw(entries, notice, away, SetupTheme.For(SetupStep.Done, _cached, contrast));
                _last = (entries, notice, away);
                if (keyboard)
                {
                    _form.TakeKeyboard();
                }

                return true;
            });
        }
#pragma warning disable CA1031 // Whatever drawing meets, the conversation was not drawn, and the controller is told so: it acknowledges nothing it was not shown.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            throw new ChatSurfaceException("the conversation could not be drawn", problem);
        }
    }

    /// <summary>
    /// Windows' settings changed while the panel was on the screen: made again at once if its colours are no longer the ones high contrast
    /// asks for, from the conversation it last drew, rather than waiting for the next message. On the interface thread.
    /// </summary>
    internal void Remake()
    {
        if (_form is { IsDisposed: false, Visible: true } form && form.HighContrast != _settings.HighContrast() && _last is { } last)
        {
            try
            {
                _ = Present(last.Entries, last.Notice, last.Away);
            }
            catch (ChatSurfaceException)
            {
                // Not drawn now: the next message draws it in the colours asked for.
            }
        }
    }

    /// <summary>Gives the reply the keyboard, as the student's click would, for the tests.</summary>
    internal void TakeKeyboard() => _ui.Run(() => _form?.TakeKeyboard());

    /// <summary>Whether the panel holds the keyboard, for the tests.</summary>
    internal bool HasKeyboard => _ui.Run(() => _form?.ContainsFocus ?? false);

    public void Hide()
    {
        try
        {
            _ui.Run(() =>
            {
                // Taken away by the agent, at a release: the student's close belonged to that room, and the next starts open.
                if (_form is not null)
                {
                    _form.ClosedByStudent = false;
                    _form.Withdraw();
                }
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            throw new ChatSurfaceException("the interface did not answer, so the conversation may still be on the screen", problem);
        }
    }

    public void Dispose()
    {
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
            // The interface is stuck or gone; its thread's end takes the window with it.
        }
    }

    // A link opens in the student's own browser, by Windows' handler for its scheme, which ChatLinks has already limited to http and https.
    private static bool OpenWithWindows(Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        try
        {
            using Process? started = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception problem) when (problem is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    // The panel in the website's typefaces, or, when building it with them meets anything at all, in the system's: a face that cannot be used
    // costs the panel nothing but the face.
    private ChatForm Build(bool contrast)
    {
        int percent = Math.Clamp(_settings.TextScale(), 100, 225);
        try
        {
            return new ChatForm(this, _faces(), SetupColours.For(contrast), percent);
        }
#pragma warning disable CA1031 // GDI+ reports a face it cannot use in several ways, out of memory among them; the system's faces are the answer to each.
        catch (Exception)
#pragma warning restore CA1031
        {
            return new ChatForm(this, null, SetupColours.For(contrast), percent);
        }
    }

    /// <summary>
    /// One message: a rule down its left, ink for the teacher's and the school's accent for the student's (a fill, never a word's colour),
    /// the sender in the mono face and the words in the sans below; Narrator reads it as one line, sender and words.
    /// </summary>
    private sealed class ChatRow : Panel
    {
        private const int RuleWidth = 3;
        private const int Indent = 11;

        public ChatRow(string sender, Font senderFont, LinkLabel body, Color rule, SetupColours colours, bool student)
        {
            Rule = rule;
            Student = student;
            BackColor = colours.Surface;
            Sender = new Label { Text = sender, AutoSize = true, Font = senderFont, ForeColor = colours.Ink, BackColor = colours.Surface, UseMnemonic = false };
            Body = body;
            Body.BackColor = colours.Surface;
            Controls.Add(Sender);
            Controls.Add(Body);
            AccessibleRole = AccessibleRole.ListItem;
            AccessibleName = $"{sender} {body.Text}";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public Label Sender { get; }

        public LinkLabel Body { get; }

        public Color Rule { get; }

        public bool Student { get; }

        /// <summary>Lays the row out at <paramref name="width"/>: the sender, the words wrapped under it and the row as tall as both.</summary>
        public void Fit(int width)
        {
            int left = LogicalToDeviceUnits(Indent);
            Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(10));
            Sender.Location = new Point(left, 0);
            Body.MaximumSize = new Size(Math.Max(1, width - left), 0);
            Body.Location = new Point(left, Sender.PreferredHeight + LogicalToDeviceUnits(2));
            Size = new Size(width, Body.Bottom);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var ground = new SolidBrush(BackColor))
            {
                e.Graphics.FillRectangle(ground, ClientRectangle);
            }

            using var rule = new SolidBrush(Rule);
            e.Graphics.FillRectangle(rule, 0, 0, LogicalToDeviceUnits(RuleWidth), Height);
        }
    }

    /// <summary>
    /// The website's sizes, in points as Windows counts them (the Mac's 13 is 9.75 here), each in the face the website sets it in, scaled by
    /// Windows' text size and the display's scale. The words of a message, the field, the scope and the notice are 15 where the Mac sets 12 or
    /// 13: below 15 pixels Windows' text drawing rounds the sans's narrow space to two and words run together.
    /// </summary>
    private sealed class ChatFonts : IDisposable
    {
        public ChatFonts(Typefaces? faces, int percent, float scale)
        {
            float Size(float macPoints) => macPoints * 0.75f * percent / 100f * scale;
            Font Sans(float macPoints, Typefaces.Weight weight = Typefaces.Weight.Regular) => faces?.SansFont(Size(macPoints), weight) ?? Typefaces.SystemSansFont(Size(macPoints), weight);
            Font Mono(float macPoints, Typefaces.Weight weight = Typefaces.Weight.Regular) => faces?.MonoFont(Size(macPoints), weight) ?? Typefaces.SystemMonoFont(Size(macPoints), weight);
            Eyebrow = Mono(11, Typefaces.Weight.Bold);
            Scope = Sans(15);
            Sender = Mono(11, Typefaces.Weight.Bold);
            Body = Sans(15);
            Notice = Sans(15, Typefaces.Weight.Medium);
            Reply = Sans(15);
            Send = Mono(13);
            Quiet = Mono(11);
        }

        public Font Eyebrow { get; }

        public Font Scope { get; }

        public Font Sender { get; }

        public Font Body { get; }

        public Font Notice { get; }

        public Font Reply { get; }

        public Font Send { get; }

        public Font Quiet { get; }

        public void Dispose()
        {
            foreach (Font font in new[] { Eyebrow, Scope, Sender, Body, Notice, Reply, Send, Quiet })
            {
                font.Dispose();
            }
        }
    }

    private sealed class ChatForm : Form
    {
        private const int Pad = 12;
        private readonly WindowsChatPanel _owner;
        private readonly SetupColours _colours;
        private readonly Typefaces? _faces;
        private readonly int _percent;
        private readonly FlowLayoutPanel _transcript;

        // The ids of the lines last drawn.
        private HashSet<string> _drawn = [];

        // Where the panel last put the conversation in following it, or -1. A student who has not moved it from there is still with the
        // newest message, even one too tall for its end to be in view.
        private int _followedTo = -1;
        private readonly WrappedText _eyebrow;
        private readonly WrappedText _scope;
        private readonly WrappedText _notice;
        private readonly ToesigField _reply;
        private readonly ToesigButton _send;
        private readonly ToesigButton _away;
        private readonly ToesigButton _finish;
        private readonly ToesigButton _close;
        private readonly Panel _replyRow;
        private readonly Panel _replyGap;
        private readonly Panel _noticeGap;
        private readonly Panel _ruleGap;
        private readonly FlowLayoutPanel _actions;
        private readonly Column _body;
        private readonly Panel _content;
        private readonly List<(LinkLabel Label, LinkLabel.Link Link, Uri Address)> _links = [];
        private readonly int _systemDpi;
        private ChatFonts _fonts;
        private int _scaledFor;
        private bool _awayNow;
        private bool _keepPlace;
        private bool _noticeShowing;

        public ChatForm(WindowsChatPanel owner, Typefaces? faces, SetupColours colours, int percent)
        {
            _owner = owner;
            _colours = colours;
            _faces = faces;
            _percent = percent;
            Theme = SetupTheme.ProductDefault;
            Text = StudentChatCopy.Title;
            AccessibleName = StudentChatCopy.Title;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = true;
            Icon = ToesigIcon.Shared;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = colours.Surface;
            ForeColor = colours.Ink;
            _systemDpi = DeviceDpi;
            _fonts = new ChatFonts(faces, percent, Scaling.FontFactor(DeviceDpi, _systemDpi));
            _scaledFor = DeviceDpi;
            Font = _fonts.Body;

            _eyebrow = new WrappedText { Text = StudentChatCopy.Title, Font = _fonts.Eyebrow, ForeColor = colours.Muted, BackColor = colours.Surface, Dock = DockStyle.Top, After = 4 };
            _scope = new WrappedText { Text = StudentChatCopy.Scope, Font = _fonts.Scope, ForeColor = colours.Muted, BackColor = colours.Surface, Dock = DockStyle.Top, After = 8 };
            _transcript = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill, AccessibleName = StudentChatCopy.Conversation, AccessibleRole = AccessibleRole.List, BackColor = colours.Surface };
            _notice = new WrappedText { Font = _fonts.Notice, ForeColor = colours.HighContrast ? colours.Ink : ToesigPalette.Live, BackColor = colours.HighContrast ? colours.Surface : ToesigPalette.LiveSoft, Dock = DockStyle.Bottom, Visible = false, LiveSetting = System.Windows.Forms.Automation.AutomationLiveSetting.Polite };
            _reply = new ToesigField(_fonts.Reply, StudentChatCopy.ReplyLabel, 2000, colours) { Dock = DockStyle.Fill, Placeholder = StudentChatCopy.ReplyLabel };
            _send = new ToesigButton(ButtonKind.Primary, Theme, _fonts.Send, colours) { Text = StudentChatCopy.SendButton, TargetHeight = 36, HorizontalPadding = 18, Dock = DockStyle.Right, Backdrop = colours.Surface, Enabled = false };
            _away = Quiet(StudentChatCopy.AwayButton);
            _finish = Quiet(StudentChatCopy.FinishButton);
            _close = Quiet("Close");
            _close.AccessibleName = StudentChatCopy.CloseButton;

            _replyRow = new Panel { Dock = DockStyle.Bottom, BackColor = colours.Surface, Margin = Padding.Empty };
            _replyGap = new Panel { Dock = DockStyle.Right, BackColor = colours.Surface };
            _replyRow.Controls.Add(_reply);
            _replyRow.Controls.Add(_replyGap);
            _replyRow.Controls.Add(_send);
            _noticeGap = new Panel { Dock = DockStyle.Bottom, BackColor = colours.Surface };
            _ruleGap = new Panel { Dock = DockStyle.Bottom, BackColor = colours.Surface };
            _actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, BackColor = colours.Surface };
            _actions.Controls.AddRange([_away, _finish, _close]);

            // Docked from the edges in: the eyebrow and the scope at the top, then the actions under their rule, the reply and any notice at
            // the bottom, and the conversation taking what is left. All of it in a body that scrolls up and down when the display is too short
            // for every part at Windows' text size (a laptop 768 pixels high, with text at 175%), so a part is never drawn over another or cut
            // off.
            _content = new Panel { Dock = DockStyle.Fill, BackColor = colours.Surface, Margin = Padding.Empty };
            _content.Controls.Add(_transcript);
            _content.Controls.Add(new Hairline(colours) { Dock = DockStyle.Top });
            _content.Controls.Add(_scope);
            _content.Controls.Add(_eyebrow);
            _content.Controls.Add(_noticeGap);
            _content.Controls.Add(_notice);
            _content.Controls.Add(_replyRow);
            _content.Controls.Add(_ruleGap);
            _content.Controls.Add(new Hairline(colours) { Dock = DockStyle.Bottom });
            _content.Controls.Add(_actions);
            _body = new Column { Dock = DockStyle.Fill, BackColor = colours.Surface };
            _body.Controls.Add(_content);
            Controls.Add(_body);
            AcceptButton = _send;

            _send.Click += (_, _) => SendTyped();
            _reply.Box.TextChanged += (_, _) => _send.Enabled = !string.IsNullOrWhiteSpace(_reply.Box.Text);
            _away.Click += (_, _) => _owner.AwayPressed?.Invoke(!_awayNow);
            _finish.Click += (_, _) => _owner.FinishPressed?.Invoke();
            _close.Click += (_, _) => PressClose();
            _transcript.Resize += (_, _) => FitRows();
            _content.Layout += (_, _) => FitParts();
            Measures();
            Size = Opening();
        }

        /// <summary>The student closed it, and nothing but their reopening it draws it again.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ClosedByStudent { get; set; }

        /// <summary>The colours worn now: the school's once known, the product's before, Windows' own under high contrast.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public SetupTheme Theme { get; private set; }

        /// <summary>Whether it was made in Windows' high-contrast colours.</summary>
        public bool HighContrast => _colours.HighContrast;

        public string NoticeText => _notice.Visible ? _notice.Text : "";

        public string AwayText => _away.Text;

        public bool SendEnabled => _send.Enabled;

        public string ReplyText => _reply.Box.Text;

        // A message arriving never takes the keyboard from whatever the student is typing in: shown without activation, and kept above
        // other windows by its own style rather than the TopMost property, whose setting activates the window. A click in it is the
        // student's own, and activates it as any window does.
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= 0x8;
                return parameters;
            }
        }

        /// <summary>Takes over from <paramref name="old"/>: where it was, whether the student had closed it and what they had typed.</summary>
        public void Carry(ChatForm old)
        {
            ClosedByStudent = old.ClosedByStudent;
            _reply.Box.Text = old._reply.Box.Text;
            if (old.Visible)
            {
                // Where the student had put it, kept through the first draw rather than sent back to the corner a new panel opens in.
                Bounds = old.Bounds;
                _keepPlace = true;
            }
        }

        public void Draw(IReadOnlyList<ChatEntry> entries, string? notice, bool away, SetupTheme theme)
        {
            Theme = theme;
            _send.Theme = theme;

            // The away button's words are set before anything is measured, so the button is sized for the words it shows.
            _awayNow = away;
            _away.Text = away ? StudentChatCopy.BackButton : StudentChatCopy.AwayButton;

            // Where the student had scrolled to, and whether that was the end, taken before the rows are made again (W18-S8-AC11,
            // W35-S22-AC5): the transcript follows a new message only when the student was at its end or the message is their own, so a
            // teacher's message never pulls a student who is reading back, and an acknowledgement, which adds no message, moves nothing.
            //
            // A new line is told by its id, never by how many lines there are: the controller keeps fifty, so past that the number stands
            // still. A line of the student's that the server has acknowledged takes another id and is not new. A conversation with new lines
            // and none that was drawn before is another one, the next room's, and starts as a first draw does.
            ChatEntry[] added = [.. entries.Where(e => !_drawn.Contains(e.Id) && e is not { Author: ChatAuthor.Student, Confirmed: true })];
            int scrolled = -_transcript.AutoScrollPosition.Y;
            bool another = _drawn.Count == 0 || (added.Length > 0 && !entries.Any(e => _drawn.Contains(e.Id)));
            bool atEnd = another || scrolled == _followedTo || scrolled >= _transcript.DisplayRectangle.Height - _transcript.ClientSize.Height - Px(8);
            bool ownNew = added.Length > 0 && added[^1] == entries[^1] && entries[^1].Author == ChatAuthor.Student;
            bool follows = added.Length > 0 && (atEnd || ownNew);
            _transcript.SuspendLayout();
            foreach (Control old in _transcript.Controls.Cast<Control>().ToArray())
            {
                _transcript.Controls.Remove(old);
                old.Dispose();
            }

            _links.Clear();
            if (entries.Count == 0)
            {
                _transcript.Controls.Add(new Label { Text = StudentChatCopy.NoMessages, AutoSize = true, Font = _fonts.Body, ForeColor = _colours.Muted, BackColor = _colours.Surface, UseMnemonic = false });
            }

            foreach (ChatEntry entry in entries)
            {
                bool student = entry.Author == ChatAuthor.Student;
                string who = student
                    ? entry.Confirmed ? StudentChatCopy.You : $"{StudentChatCopy.You} ({StudentChatCopy.Sending})"
                    : entry.ToWholeRoom ? StudentChatCopy.RoomPrefix(entry.From ?? "Your teacher") : entry.From ?? "Your teacher";
                var body = new LinkLabel
                {
                    Text = entry.Body,
                    AutoSize = true,
                    UseMnemonic = false,
                    Font = _fonts.Body,
                    ForeColor = _colours.Ink,
                    LinkColor = _colours.HighContrast ? SystemColors.HotTrack : ToesigPalette.Link,
                    ActiveLinkColor = _colours.HighContrast ? SystemColors.HotTrack : ToesigPalette.Link,
                    VisitedLinkColor = _colours.HighContrast ? SystemColors.HotTrack : ToesigPalette.Link,
                    LinkBehavior = LinkBehavior.AlwaysUnderline,
                    AccessibleName = $"{who} {entry.Body}",
                };
                body.Links.Clear();
                foreach ((int start, int length, Uri address) in ChatLinks.Openable(entry.Body))
                {
                    LinkLabel.Link link = body.Links.Add(start, length, address);
                    link.Description = StudentChatCopy.OpenLink(address.IdnHost);
                    _links.Add((body, link, address));
                }

                // Only the student's click opens a link, and only one ChatLinks found.
                body.LinkClicked += (_, e) =>
                {
                    if (e.Link?.LinkData is Uri address && _links.Exists(l => l.Address == address))
                    {
                        _owner._open(address);
                    }
                };
                _transcript.Controls.Add(new ChatRow(who, _fonts.Sender, body, student ? theme.Accent : _colours.Ink, _colours, student));
            }

            FitRows();
            _transcript.ResumeLayout();

            // The notice's label says its own change once: its accessible object is made first, since Windows Forms raises the change only
            // for an object that exists.
            if (_notice.IsHandleCreated)
            {
                _ = _notice.AccessibilityObject;
            }

            _notice.Text = notice ?? "";
            _notice.Visible = notice is not null;

            // The smallest size and the body's height for what is shown now: the notice, its words and the away button's all change them.
            _noticeShowing = notice is not null;
            int tall = Height;
            FitMinimum();
            if (!Visible)
            {
                if (!_keepPlace)
                {
                    Rectangle area = _owner.WorkingArea();
                    Location = new Point(area.Right - Width - Px(16), area.Bottom - Height - Px(16));
                }

                _keepPlace = false;
                Show();
            }

            // A panel made taller where it stands, as a notice makes it (the longer sentence about who can read the chat leaves less room
            // for one), is moved up rather than left past the screen's foot; one that still fits stays where the student put it.
            Rectangle screen = _owner.WorkingAreaOf(this);
            if (Height > tall && Bottom > screen.Bottom)
            {
                Location = new Point(Left, Math.Max(screen.Top, screen.Bottom - Height - Px(16)));
            }

            // The conversation is scrolled once the window is at the size it keeps: a notice takes room from it, and scrolled before the
            // notice did, it was left short of its end, so that the next message was not followed.
            if (_transcript.Controls.Count > 0 && (atEnd || ownNew))
            {
                _transcript.ScrollControlIntoView(_transcript.Controls[^1]);
                _followedTo = -_transcript.AutoScrollPosition.Y;
            }
            else
            {
                _transcript.AutoScrollPosition = new Point(0, scrolled);
                _followedTo = -1;
            }

            // A new message the conversation follows is brought into view in the panel's body too, which scrolls at a large text size on a
            // small screen: drawn below what shows, it would be reported to the teacher as delivered with nobody able to see it (the senior
            // review of W63-S1-AC8). A redraw with nothing new moves the body nowhere.
            if (follows && _transcript.Controls.Count > 0)
            {
                _body.ScrollControlIntoView(_transcript.Controls[^1]);
            }

            _drawn = [.. entries.Select(e => e.Id)];
        }

        public void Withdraw() => Hide();

        public (int Scrolled, int Most) ScrollPosition() => (-_transcript.AutoScrollPosition.Y, Math.Max(0, _transcript.DisplayRectangle.Height - _transcript.ClientSize.Height));

        public void ScrollToTop() => _transcript.AutoScrollPosition = Point.Empty;

        public void ScrollToEnd() => _transcript.AutoScrollPosition = new Point(0, Math.Max(0, _transcript.DisplayRectangle.Height - _transcript.ClientSize.Height));

        public string[] Transcript() =>
            [.. _transcript.Controls.Cast<Control>().SelectMany(c => c is ChatRow row ? new[] { row.Sender.Text, row.Body.Text } : [c.Text])];

        public string[] LinkNames() => [.. _links.Select(l => l.Link.Description ?? "")];

        public (string Text, int Width, int Needed)[] QuietFits() =>
            [.. new[] { _away, _finish, _close }.Select(b => (b.Text, b.Width, b.GetPreferredSize(Size.Empty).Width))];

        public Dictionary<string, Font> FacesShown() => new()
        {
            ["eyebrow"] = _eyebrow.Font,
            ["scope"] = _scope.Font,
            ["sender"] = _fonts.Sender,
            ["body"] = _fonts.Body,
            ["notice"] = _notice.Font,
            ["reply"] = _reply.Box.Font,
            ["send"] = _send.Font,
            ["quiet"] = _away.Font,
        };

        public (List<(string Text, Color Foreground, Color Background)> Words, List<(bool Student, Color Rule)> Rules) ColoursShown()
        {
            var words = new List<(string, Color, Color)>
            {
                (_eyebrow.Text, _eyebrow.ForeColor, _eyebrow.BackColor),
                (_scope.Text, _scope.ForeColor, _scope.BackColor),
            };
            if (_notice.Visible)
            {
                words.Add((_notice.Text, _notice.ForeColor, _notice.BackColor));
            }

            if (_reply.PlaceholderShowing)
            {
                words.Add((_reply.Placeholder, _reply.PlaceholderColour, _colours.Sunken));
            }

            var rules = new List<(bool, Color)>();
            foreach (ChatRow row in _transcript.Controls.OfType<ChatRow>())
            {
                words.Add((row.Sender.Text, row.Sender.ForeColor, row.Sender.BackColor));
                words.Add((row.Body.Text, row.Body.ForeColor, row.Body.BackColor));
                if (row.Body.Links.Count > 0)
                {
                    words.Add((row.Body.Text, row.Body.LinkColor, row.Body.BackColor));
                }

                rules.Add((row.Student, row.Rule));
            }

            foreach (ToesigButton button in new[] { _send, _away, _finish, _close })
            {
                if (button.DeclaredContrast is { } pair)
                {
                    words.Add((button.Text, pair.Foreground, pair.Background));
                }
            }

            return (words, rules);
        }

        /// <summary>Where each part is in the body, which scrolls when it is taller than the panel shows, and the body's whole extent.</summary>
        public (List<(string Name, Rectangle Bounds)> Placed, Rectangle Client) LayoutShown()
        {
            var placed = new List<(string, Rectangle)>();
            foreach (Control control in new Control[] { _eyebrow, _scope, _transcript, _notice, _reply, _send, _away, _finish, _close }.Where(c => c.Visible || c == _notice && _notice.Text.Length > 0))
            {
                placed.Add((control.AccessibleName ?? control.Text, _content.RectangleToClient(control.Parent!.RectangleToScreen(control.Bounds))));
            }

            return (placed, _content.ClientRectangle);
        }

        /// <summary>Whether the body scrolls, its parts needing more height than the panel shows.</summary>
        public bool BodyScrolls => _body.VerticalScroll.Visible;

        public void ClickLink(int index)
        {
            if (index >= 0 && index < _links.Count && _links[index].Link.LinkData is Uri address)
            {
                _owner._open(address);
            }
        }

        public void TypeAndSend(string text)
        {
            _reply.Box.Text = text;
            SendTyped();
        }

        public void TypeOnly(string text) => _reply.Box.Text = text;

        public void TakeKeyboard()
        {
            Activate();
            _ = _reply.Box.Focus();
        }

        public void PressAway() => _away.PerformClick();

        public void PressFinish() => _finish.PerformClick();

        public void PressClose()
        {
            ClosedByStudent = true;
            Hide();
            _owner.Closed?.Invoke();
        }

        // What a Tab press reaches, in Windows' own order: each control that takes the keyboard, the reply being its whole field, which a
        // click anywhere in focuses. A disabled Send is still listed, unfocusable, since it is there for the student to see. A link inside a
        // message is reached too, as words in a sentence, which WCAG 2.5.8 exempts from the size rule; it is audited with the words instead.
        public (string Name, Size Size, bool Focusable)[] Reachable()
        {
            var reached = new List<(string, Size, bool)>();
            Control? at = null;
            while ((at = GetNextControl(at, forward: true)) is not null)
            {
                if (at.TabStop && at.Visible && at is not (Panel or Label))
                {
                    reached.Add((at.AccessibleName ?? at.Text, at == _reply.Box ? _reply.Size : at.Size, at.CanSelect));
                }
            }

            return [.. reached];
        }

        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            if (DeviceDpi != _scaledFor)
            {
                // Made on a display at another scale from the one the computer started at: laid out again at this one's, once Windows has
                // made the panel and everything in it, since Windows Forms rescales each part's face as it makes that part (setup's window).
                Rescale();
                Size = Opening();
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            Rescale();
        }

        protected override bool OnGetDpiScaledSize(int deviceDpiOld, int deviceDpiNew, ref Size desiredSize) => false;

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _fonts.Dispose();
            }
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            // The body's height for the new size, before the panel lays out what is in it.
            if (_body is not null)
            {
                FitBody();
            }

            base.OnClientSizeChanged(e);
        }

        // What is docked above and below the conversation sized for the width it is about to be given, before it is docked, so the docking
        // places each part at the height it will really be: sized afterwards, from inside the docking, the buttons and the wrapped words were
        // placed at their old heights, over each other and past the panel's edge. Run as the body's contents begin their layout.
        private void FitParts()
        {
            int inner = Math.Max(1, _content.ClientSize.Width - _content.Padding.Horizontal);
            FitButtons(inner);
            foreach (WrappedText words in new[] { _eyebrow, _scope, _notice })
            {
                // The width and the height together: a wrapped label fits its height to its own width the moment either changes, so a
                // height set alone would be fitted back to the old width.
                var size = new Size(inner, words.HeightFor(inner));
                if (words.Size != size)
                {
                    words.Size = size;
                }
            }
        }

        // The body as tall as its parts need at the width they will be given (the upright bar's width taken off when they need more than the
        // panel shows), so it scrolls exactly when they do not fit; set outside any layout, which it asks for itself.
        private void FitBody()
        {
            int full = Math.Max(1, ClientSize.Width - _content.Padding.Horizontal);
            int needed = Needed(full);
            if (needed > ClientSize.Height)
            {
                needed = Needed(Math.Max(1, full - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi)));
            }

            if (_body.AutoScrollMinSize.Height != needed)
            {
                _body.AutoScrollMinSize = new Size(0, needed);
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            // Windows' settings changed, high contrast among them: the panel asks to be made again in the colours now asked for, once this
            // message is done with rather than inside it.
            if (m.Msg == 0x001A && IsHandleCreated)
            {
                _ = BeginInvoke(_owner.Remake);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // The window's own close box hides it, as the panel's Close does: the student's choice, which tells nobody anything.
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                PressClose();
                return;
            }

            base.OnFormClosing(e);
        }

        private int Px(int logical) => LogicalToDeviceUnits(logical);

        // The panel's size when it first opens: the design's 420 by 480, grown with Windows' text size up to half as large again, never
        // beyond the working area of the display.
        private Size Opening()
        {
            float grow = Math.Clamp(_percent / 100f, 1f, 1.5f);
            Rectangle area = _owner.WorkingArea();
            return new Size(Math.Min(Px((int)(420 * grow)), area.Width - Px(32)), Math.Min(Px((int)(480 * grow)), area.Height - Px(32)));
        }

        // The panel's measures at its display's scale: its padding, the gaps between its parts and the reply's row (as tall as its words need,
        // never under 36), with every row and button fitted again and its smallest size worked out from them.
        private void Measures()
        {
            _content.Padding = new Padding(Px(Pad));
            _transcript.Padding = new Padding(0, Px(10), 0, 0);
            _notice.Padding = new Padding(Px(8), Px(6), Px(8), Px(6));
            int row = Math.Max(Px(36), _reply.Box.PreferredHeight + Px(12));
            _replyRow.Height = row;
            _reply.Height = row;
            _send.Height = row;
            _replyGap.Width = Px(8);
            _noticeGap.Height = Px(10);
            _ruleGap.Height = Px(10);
            _actions.Padding = new Padding(0, Px(4), 0, 0);
            FitRows();
            FitMinimum();
        }

        // The smallest the panel may be made at its scale and Windows' text size: 320 wide, and as tall as its parts need at that width, never
        // taller than the display's working area allows; on a display too short for them, the body scrolls. The body's height follows.
        private void FitMinimum()
        {
            int width = Px(320), needed = Needed(width - _content.Padding.Horizontal);
            int most = _owner.WorkingArea().Height - Px(32) - SizeFromClientSize(Size.Empty).Height;
            MinimumSize = SizeFromClientSize(new Size(width, Math.Max(Px(120), Math.Min(needed, most))));
            FitBody();
        }

        // How tall the body's parts are at the width they are given: every part docked above and below the conversation (the notice too while
        // it shows) and two lines of conversation, so a message is never drawn where the student cannot see it; the quiet buttons wrapped to
        // that width rather than leave it.
        private int Needed(int inner)
        {
            int Line(Font face) => TextRenderer.MeasureText("Ag", face, Size.Empty, TextFormatFlags.NoPadding).Height;
            int conversation = _transcript.Padding.Vertical + (2 * (Line(_fonts.Sender) + Px(2) + Line(_fonts.Body) + Px(10)));
            int x = 0, row = 0, actions = _actions.Padding.Vertical;
            foreach (ToesigButton button in new[] { _away, _finish, _close })
            {
                // Measured at the width the buttons will be given there, as FitButtons gives it, and left as they were.
                int was = button.MaximumWidth;
                button.MaximumWidth = Math.Max(Px(60), inner - button.Margin.Horizontal);
                Size wanted = button.GetPreferredSize(Size.Empty);
                button.MaximumWidth = was;
                int across = wanted.Width + button.Margin.Horizontal;
                if (x > 0 && x + across > inner)
                {
                    actions += row;
                    (x, row) = (0, 0);
                }

                x += across;
                row = Math.Max(row, wanted.Height + button.Margin.Vertical);
            }

            return _content.Padding.Vertical + _eyebrow.HeightFor(inner) + _scope.HeightFor(inner) + 1 + conversation
                + (_noticeShowing ? _noticeGap.Height + _notice.HeightFor(inner) : 0) + _replyRow.Height + _ruleGap.Height + 1 + actions + row;
        }

        // The faces made again for the display's scale and given to everything that shows words; then the measures taken again.
        private void Rescale()
        {
            ChatFonts old = _fonts;
            _fonts = new ChatFonts(_faces, _percent, Scaling.FontFactor(DeviceDpi, _systemDpi));
            _scaledFor = DeviceDpi;
            Font = _fonts.Body;
            _eyebrow.Font = _fonts.Eyebrow;
            _scope.Font = _fonts.Scope;
            _notice.Font = _fonts.Notice;
            _reply.Box.Font = _fonts.Reply;
            _send.Font = _fonts.Send;
            foreach (ToesigButton quiet in new[] { _away, _finish, _close })
            {
                quiet.Font = _fonts.Quiet;
            }

            foreach (Control shown in _transcript.Controls)
            {
                if (shown is ChatRow row)
                {
                    row.Sender.Font = _fonts.Sender;
                    row.Body.Font = _fonts.Body;
                }
                else
                {
                    shown.Font = _fonts.Body;
                }
            }

            Measures();
            old.Dispose();
        }

        // Each quiet button as wide as its words, wrapped to the width the panel gives it.
        private void FitButtons(int inner)
        {
            foreach (ToesigButton button in new[] { _away, _finish, _close })
            {
                button.MaximumWidth = Math.Max(Px(60), inner - button.Margin.Horizontal);
                button.Size = button.GetPreferredSize(Size.Empty);
            }
        }

        private ToesigButton Quiet(string text) =>
            new(ButtonKind.Quiet, Theme, _fonts.Quiet, _colours) { Text = text, TargetHeight = 28, HorizontalPadding = 6, Backdrop = _colours.Surface, AutoSize = false };

        // Each message as wide as the conversation, its words wrapped to that width, so the rows read down the panel; each button as wide as
        // its words.
        private void FitRows()
        {
            int width = Math.Max(Px(160), _transcript.ClientSize.Width - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi) - Px(4));
            foreach (ChatRow row in _transcript.Controls.OfType<ChatRow>())
            {
                row.Fit(width);
            }

            FitButtons(Math.Max(1, _content.ClientSize.Width - _content.Padding.Horizontal));
            _send.Width = _send.GetPreferredSize(Size.Empty).Width;
        }

        private void SendTyped()
        {
            string text = _reply.Box.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            _reply.Box.Clear();
            _owner.Sent?.Invoke(text);
        }
    }
}
