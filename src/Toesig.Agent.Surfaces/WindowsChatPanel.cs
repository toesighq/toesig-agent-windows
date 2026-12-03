using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Toesig.Agent.Core.Chat;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The conversation with the teacher on the student's screen (W35-S9, as the macOS agent's ChatSurface): the teacher's messages and
/// the student's own lines, a field to reply, and the student's two statements, stepping away and finishing. It never takes the keyboard
/// when a message arrives, so a student typing elsewhere is not interrupted; it is theirs to click into. A link in a message opens only
/// when the student clicks it, and only an http or https one (ChatLinks); nothing opens on its own. Closing it hides it, and messages
/// that arrive then wait, unacknowledged, with their count on the notification-area icon.
/// </summary>
public sealed class WindowsChatPanel : IChatSurface, IDisposable
{
    private readonly InterfaceThread _ui;
    private readonly Func<Uri, bool> _open;
    private ChatForm? _form;

    /// <param name="ui">The interface thread the panel lives on.</param>
    /// <param name="open">Opens a link the student clicked; Windows' own handler for http and https when not given.</param>
    public WindowsChatPanel(InterfaceThread ui, Func<Uri, bool>? open = null)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _open = open ?? OpenWithWindows;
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

    /// <summary>The window's handle, for the tests that ask Windows about it.</summary>
    internal IntPtr Handle => _ui.Run(() => _form?.Handle ?? IntPtr.Zero);

    public bool Present(IReadOnlyList<ChatEntry> entries, string? notice, bool away, bool reopening = false)
    {
        ArgumentNullException.ThrowIfNull(entries);
        try
        {
            return _ui.Run(() =>
            {
                if (_form is null || _form.IsDisposed)
                {
                    _form = new ChatForm(this);
                }

                // Decided here, on the thread the student's close runs on, so a message that raced the close never brings the panel back.
                if (_form.ClosedByStudent && !reopening)
                {
                    return false;
                }

                _form.ClosedByStudent = false;
                _form.Draw(entries, notice, away);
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

    private sealed class ChatForm : Form
    {
        private const int Gap = 8;
        private readonly WindowsChatPanel _owner;
        private readonly FlowLayoutPanel _transcript = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill, AccessibleName = StudentChatCopy.Conversation, AccessibleRole = AccessibleRole.List };
        private readonly Label _scope = new() { Text = StudentChatCopy.Scope, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(Gap), UseMnemonic = false };
        private readonly Label _notice = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(Gap, 2, Gap, 2), UseMnemonic = false, Visible = false };
        private readonly TextBox _reply = new() { MaxLength = 2000, AccessibleName = StudentChatCopy.ReplyLabel, PlaceholderText = StudentChatCopy.ReplyLabel, Width = 300 };
        private readonly Button _send = new() { Text = StudentChatCopy.SendButton, AutoSize = true, MinimumSize = new Size(0, 32) };
        private readonly Button _away = new() { Text = StudentChatCopy.AwayButton, AutoSize = true, MinimumSize = new Size(0, 32) };
        private readonly Button _finish = new() { Text = StudentChatCopy.FinishButton, AutoSize = true, MinimumSize = new Size(0, 32) };
        private readonly Button _close = new() { Text = "Close", AccessibleName = StudentChatCopy.CloseButton, AutoSize = true, MinimumSize = new Size(0, 32) };
        private readonly List<(LinkLabel Label, LinkLabel.Link Link, Uri Address)> _links = [];
        private readonly Font _bold;
        private readonly Font _regular;
        private bool _awayNow;

        public ChatForm(WindowsChatPanel owner)
        {
            _owner = owner;
            Text = StudentChatCopy.Title;
            AccessibleName = StudentChatCopy.Title;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            _regular = new Font("Segoe UI", 9.5f);
            _bold = new Font(_regular, FontStyle.Bold);
            Font = _regular;
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(420, 480);
            MinimumSize = new Size(320, 320);

            var reply = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(Gap / 2), WrapContents = true };
            reply.Controls.AddRange([_reply, _send]);
            var statements = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(Gap / 2), WrapContents = true };
            statements.Controls.AddRange([_away, _finish, _close]);
            Controls.Add(_transcript);
            Controls.Add(_scope);
            Controls.Add(_notice);
            Controls.Add(reply);
            Controls.Add(statements);
            AcceptButton = _send;

            _send.Click += (_, _) => SendTyped();
            _away.Click += (_, _) => _owner.AwayPressed?.Invoke(!_awayNow);
            _finish.Click += (_, _) => _owner.FinishPressed?.Invoke();
            _close.Click += (_, _) => PressClose();
        }

        /// <summary>The student closed it, and nothing but their reopening it draws it again.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ClosedByStudent { get; set; }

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

        public void Draw(IReadOnlyList<ChatEntry> entries, string? notice, bool away)
        {
            _transcript.SuspendLayout();
            foreach (Control old in _transcript.Controls.Cast<Control>().ToArray())
            {
                _transcript.Controls.Remove(old);
                old.Dispose();
            }

            _links.Clear();
            int width = Math.Max(200, ClientSize.Width - (4 * Gap));
            if (entries.Count == 0)
            {
                _transcript.Controls.Add(new Label { Text = StudentChatCopy.NoMessages, AutoSize = true, UseMnemonic = false });
            }

            foreach (ChatEntry entry in entries)
            {
                string who = entry.Author == ChatAuthor.Student
                    ? entry.Confirmed ? StudentChatCopy.You : $"{StudentChatCopy.You} ({StudentChatCopy.Sending})"
                    : entry.ToWholeRoom ? StudentChatCopy.RoomPrefix(entry.From ?? "Your teacher") : entry.From ?? "Your teacher";
                _transcript.Controls.Add(new Label { Text = who, AutoSize = true, Font = _bold, UseMnemonic = false, Margin = new Padding(0, Gap, 0, 0) });
                var body = new LinkLabel { Text = entry.Body, AutoSize = true, MaximumSize = new Size(width, 0), UseMnemonic = false, AccessibleName = $"{who} {entry.Body}" };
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
                _transcript.Controls.Add(body);
            }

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

        public string[] Transcript() => [.. _transcript.Controls.Cast<Control>().Select(c => c.Text)];

        public string[] LinkNames() => [.. _links.Select(l => l.Link.Description ?? "")];

        public void ClickLink(int index)
        {
            if (index >= 0 && index < _links.Count && _links[index].Link.LinkData is Uri address)
            {
                _owner._open(address);
            }
        }

        public void TypeAndSend(string text)
        {
            _reply.Text = text;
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

        public (string Name, Size Size, bool Focusable)[] Reachable() =>
            [.. new Control[] { _reply, _send, _away, _finish, _close }.Select(c => (c.AccessibleName ?? c.Text, c.Size, c.CanSelect))];

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _bold.Dispose();
                _regular.Dispose();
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

        private void SendTyped()
        {
            string text = _reply.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            _reply.Clear();
            _owner.Sent?.Invoke(text);
        }
    }
}
