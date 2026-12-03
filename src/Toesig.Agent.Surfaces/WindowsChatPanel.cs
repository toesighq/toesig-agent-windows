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
/// for the student's, a fill and never a word's colour; the sender in the mono face over the words; the field with a visible Send; the two
/// statements and Close as quiet words under a rule; and its notices ochre on a soft ochre ground, never red, since neither is the student's
/// fault. Under Windows' high contrast it takes Windows' colours.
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
    private ChatForm? _form;

    /// <param name="ui">The interface thread the panel lives on.</param>
    /// <param name="open">Opens a link the student clicked; Windows' own handler for http and https when not given.</param>
    /// <param name="cached">The school's branding as the indicator's cache holds it; the product's colours when not given or unreadable.</param>
    /// <param name="log">Hears why one of the website's typefaces could not be loaded, the first time the panel draws.</param>
    public WindowsChatPanel(InterfaceThread ui, Func<Uri, bool>? open = null, Func<ThemeTokens?>? cached = null, Action<string>? log = null)
        : this(ui, open, cached, () => Typefaces.ForProcess(log ?? (_ => { })), IndicatorSettings.Windows)
    {
    }

    /// <summary>The panel with its typefaces and Windows' settings given, for the tests.</summary>
    internal WindowsChatPanel(InterfaceThread ui, Func<Uri, bool>? open, Func<ThemeTokens?>? cached, Func<Typefaces?> faces, IndicatorSettings settings)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _open = open ?? OpenWithWindows;
        _cached = cached ?? (() => null);
        _faces = faces ?? throw new ArgumentNullException(nameof(faces));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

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

    /// <summary>The links the transcript offers, by their accessible names, for the tests.</summary>
    internal string[] LinkNames() => _ui.Run(() => _form?.LinkNames() ?? []);

    /// <summary>The notice under the conversation, or empty.</summary>
    internal string Notice() => _ui.Run(() => _form?.NoticeText ?? "");

    /// <summary>The words on the away button.</summary>
    internal string AwayButtonText() => _ui.Run(() => _form?.AwayText ?? "");

    /// <summary>Clicks the link at <paramref name="index"/>, as the student would.</summary>
    internal void ClickLink(int index) => _ui.Run(() => _form?.ClickLink(index));

    /// <summary>Types <paramref name="text"/> and presses Send, as the student would.</summary>
    internal void TypeAndSend(string text) => _ui.Run(() => _form?.TypeAndSend(text));

    internal void PressAway() => _ui.Run(() => _form?.PressAway());

    internal void PressFinish() => _ui.Run(() => _form?.PressFinish());

    internal void PressClose() => _ui.Run(() => _form?.PressClose());

    /// <summary>Each control the student can reach, its accessible name and size, for the accessibility audit.</summary>
    internal (string Name, Size Size, bool Focusable)[] Controls() => _ui.Run(() => _form?.Reachable() ?? []);

    /// <summary>The face each part is drawn in, for the tests.</summary>
    internal IReadOnlyDictionary<string, Font> FacesShown() => _ui.Run(() => _form?.FacesShown() ?? new Dictionary<string, Font>());

    /// <summary>Each word on show with the colour it is drawn in and the colour it is drawn on, and each rule's colour, for the tests.</summary>
    internal (List<(string Text, Color Foreground, Color Background)> Words, List<(bool Student, Color Rule)> Rules) Colours() =>
        _ui.Run(() => _form?.ColoursShown() ?? ([], []));

    /// <summary>The colours the panel wears now, for the tests.</summary>
    internal SetupTheme? ThemeShown => _ui.Run(() => _form?.Theme);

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
                if (_form is null || _form.IsDisposed)
                {
                    _form = new ChatForm(this, _faces(), SetupColours.For(_settings.HighContrast()));
                }

                // Decided here, on the thread the student's close runs on, so a message that raced the close never brings the panel back.
                if (_form.ClosedByStudent && !reopening)
                {
                    return false;
                }

                _form.ClosedByStudent = false;
                _form.Draw(entries, notice, away, SetupTheme.For(SetupStep.Done, _cached, _settings.HighContrast()));
                return true;
            });
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            throw new ChatSurfaceException("the interface did not answer, so the conversation was not drawn", problem);
        }
    }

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
            Margin = new Padding(0, 0, 0, 10);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public Label Sender { get; }

        public LinkLabel Body { get; }

        public Color Rule { get; }

        public bool Student { get; }

        /// <summary>Lays the row out at <paramref name="width"/>: the sender, the words wrapped under it, and the row as tall as both.</summary>
        public void Fit(int width)
        {
            int left = LogicalToDeviceUnits(Indent);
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

    private sealed class ChatForm : Form
    {
        private const int Pad = 12;
        private readonly WindowsChatPanel _owner;
        private readonly SetupColours _colours;
        private readonly Font _eyebrowFont;
        private readonly Font _scopeFont;
        private readonly Font _senderFont;
        private readonly Font _bodyFont;
        private readonly Font _noticeFont;
        private readonly Font _replyFont;
        private readonly Font _sendFont;
        private readonly Font _quietFont;
        private readonly FlowLayoutPanel _transcript;
        private readonly WrappedText _eyebrow;
        private readonly WrappedText _scope;
        private readonly WrappedText _notice;
        private readonly ToesigField _reply;
        private readonly ToesigButton _send;
        private readonly ToesigButton _away;
        private readonly ToesigButton _finish;
        private readonly ToesigButton _close;
        private readonly List<(LinkLabel Label, LinkLabel.Link Link, Uri Address)> _links = [];
        private bool _awayNow;

        public ChatForm(WindowsChatPanel owner, Typefaces? faces, SetupColours colours)
        {
            _owner = owner;
            _colours = colours;
            Theme = SetupTheme.ProductDefault;
            Text = StudentChatCopy.Title;
            AccessibleName = StudentChatCopy.Title;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = colours.Surface;
            ForeColor = colours.Ink;
            Padding = new Padding(Pad);
            Size = new Size(420, 480);
            MinimumSize = new Size(320, 320);

            // The website's sizes, in points as Windows counts them (the Mac's 13 is 9.75 here), each in the face the website sets it in.
            Font Sans(float macPoints, Typefaces.Weight weight = Typefaces.Weight.Regular) => faces?.SansFont(macPoints * 0.75f, weight) ?? Typefaces.SystemSansFont(macPoints * 0.75f, weight);
            Font Mono(float macPoints, Typefaces.Weight weight = Typefaces.Weight.Regular) => faces?.MonoFont(macPoints * 0.75f, weight) ?? Typefaces.SystemMonoFont(macPoints * 0.75f, weight);
            _eyebrowFont = Mono(11, Typefaces.Weight.Bold);
            _scopeFont = Sans(12);
            _senderFont = Mono(11, Typefaces.Weight.Bold);
            _bodyFont = Sans(13);
            _noticeFont = Sans(12, Typefaces.Weight.Medium);
            _replyFont = Sans(13);
            _sendFont = Mono(13);
            _quietFont = Mono(11);
            Font = _bodyFont;

            _eyebrow = new WrappedText { Text = StudentChatCopy.Title, Font = _eyebrowFont, ForeColor = colours.Muted, BackColor = colours.Surface, Dock = DockStyle.Top, After = 4 };
            _scope = new WrappedText { Text = StudentChatCopy.Scope, Font = _scopeFont, ForeColor = colours.Muted, BackColor = colours.Surface, Dock = DockStyle.Top, After = 8 };
            _transcript = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill, AccessibleName = StudentChatCopy.Conversation, AccessibleRole = AccessibleRole.List, BackColor = colours.Surface, Padding = new Padding(0, 10, 0, 0) };
            _notice = new WrappedText { Font = _noticeFont, ForeColor = colours.HighContrast ? colours.Ink : ToesigPalette.Live, BackColor = colours.HighContrast ? colours.Surface : ToesigPalette.LiveSoft, Dock = DockStyle.Bottom, Padding = new Padding(8, 6, 8, 6), Visible = false, LiveSetting = System.Windows.Forms.Automation.AutomationLiveSetting.Polite };
            _reply = new ToesigField(_replyFont, StudentChatCopy.ReplyLabel, 2000, colours) { Dock = DockStyle.Fill };
            _reply.Box.PlaceholderText = StudentChatCopy.ReplyLabel;
            _reply.Height = LogicalToDeviceUnits(36);
            _send = new ToesigButton(ButtonKind.Primary, Theme, _sendFont, colours) { Text = StudentChatCopy.SendButton, TargetHeight = 36, HorizontalPadding = 18, Dock = DockStyle.Right, Backdrop = colours.Surface };
            _away = Quiet(StudentChatCopy.AwayButton);
            _finish = Quiet(StudentChatCopy.FinishButton);
            _close = Quiet("Close");
            _close.AccessibleName = StudentChatCopy.CloseButton;

            var replyRow = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(36), BackColor = colours.Surface, Margin = Padding.Empty };
            replyRow.Controls.Add(_reply);
            replyRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = LogicalToDeviceUnits(8), BackColor = colours.Surface });
            replyRow.Controls.Add(_send);
            var gap = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(10), BackColor = colours.Surface };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, BackColor = colours.Surface, Padding = new Padding(0, 4, 0, 0) };
            actions.Controls.AddRange([_away, _finish, _close]);

            // Docked from the edges in: the eyebrow and the scope at the top, then the actions under their rule, the reply and any notice at
            // the bottom, and the conversation taking what is left.
            Controls.Add(_transcript);
            Controls.Add(new Hairline(colours) { Dock = DockStyle.Top });
            Controls.Add(_scope);
            Controls.Add(_eyebrow);
            Controls.Add(gap);
            Controls.Add(_notice);
            Controls.Add(replyRow);
            Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(10), BackColor = colours.Surface });
            Controls.Add(new Hairline(colours) { Dock = DockStyle.Bottom });
            Controls.Add(actions);
            AcceptButton = _send;

            _send.Click += (_, _) => SendTyped();
            _away.Click += (_, _) => _owner.AwayPressed?.Invoke(!_awayNow);
            _finish.Click += (_, _) => _owner.FinishPressed?.Invoke();
            _close.Click += (_, _) => PressClose();
            _transcript.Resize += (_, _) => FitRows();
        }

        /// <summary>The student closed it, and nothing but their reopening it draws it again.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ClosedByStudent { get; set; }

        /// <summary>The colours worn now: the school's once known, the product's before, Windows' own under high contrast.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public SetupTheme Theme { get; private set; }

        public string NoticeText => _notice.Visible ? _notice.Text : "";

        public string AwayText => _away.Text;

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

        public void Draw(IReadOnlyList<ChatEntry> entries, string? notice, bool away, SetupTheme theme)
        {
            Theme = theme;
            _send.Theme = theme;
            _transcript.SuspendLayout();
            foreach (Control old in _transcript.Controls.Cast<Control>().ToArray())
            {
                _transcript.Controls.Remove(old);
                old.Dispose();
            }

            _links.Clear();
            if (entries.Count == 0)
            {
                _transcript.Controls.Add(new Label { Text = StudentChatCopy.NoMessages, AutoSize = true, Font = _bodyFont, ForeColor = _colours.Muted, BackColor = _colours.Surface, UseMnemonic = false });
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
                    Font = _bodyFont,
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
                _transcript.Controls.Add(new ChatRow(who, _senderFont, body, student ? theme.Accent : _colours.Ink, _colours, student));
            }

            FitRows();
            _transcript.ResumeLayout();
            if (_transcript.Controls.Count > 0)
            {
                _transcript.ScrollControlIntoView(_transcript.Controls[^1]);
            }

            _notice.Text = notice ?? "";
            _notice.Visible = notice is not null;
            _awayNow = away;
            _away.Text = away ? StudentChatCopy.BackButton : StudentChatCopy.AwayButton;
            if (!Visible)
            {
                Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
                Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
                Show();
            }
        }

        public void Withdraw() => Hide();

        public string[] Transcript() =>
            [.. _transcript.Controls.Cast<Control>().SelectMany(c => c is ChatRow row ? new[] { row.Sender.Text, row.Body.Text } : [c.Text])];

        public string[] LinkNames() => [.. _links.Select(l => l.Link.Description ?? "")];

        public Dictionary<string, Font> FacesShown() => new()
        {
            ["eyebrow"] = _eyebrowFont,
            ["scope"] = _scopeFont,
            ["sender"] = _senderFont,
            ["body"] = _bodyFont,
            ["notice"] = _noticeFont,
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

        public void PressAway() => _away.PerformClick();

        public void PressFinish() => _finish.PerformClick();

        public void PressClose()
        {
            ClosedByStudent = true;
            Hide();
            _owner.Closed?.Invoke();
        }

        // The reply is its whole field, which a click anywhere in focuses; the rest are the buttons themselves.
        public (string Name, Size Size, bool Focusable)[] Reachable() =>
        [
            (_reply.Box.AccessibleName ?? "", _reply.Size, _reply.Box.CanSelect),
            .. new Control[] { _send, _away, _finish, _close }.Select(c => (c.AccessibleName ?? c.Text, c.Size, c.CanSelect)),
        ];

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                foreach (Font font in new[] { _eyebrowFont, _scopeFont, _senderFont, _bodyFont, _noticeFont, _replyFont, _sendFont, _quietFont })
                {
                    font.Dispose();
                }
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

        private ToesigButton Quiet(string text) =>
            new(ButtonKind.Quiet, Theme, _quietFont, _colours) { Text = text, TargetHeight = 28, HorizontalPadding = 6, Backdrop = _colours.Surface, AutoSize = false };

        // Each message as wide as the conversation, its words wrapped to that width, so the rows read down the panel.
        private void FitRows()
        {
            int width = Math.Max(LogicalToDeviceUnits(160), _transcript.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - LogicalToDeviceUnits(4));
            foreach (ChatRow row in _transcript.Controls.OfType<ChatRow>())
            {
                row.Fit(width);
            }

            foreach (ToesigButton button in new[] { _away, _finish, _close })
            {
                button.Size = button.GetPreferredSize(Size.Empty);
            }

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
