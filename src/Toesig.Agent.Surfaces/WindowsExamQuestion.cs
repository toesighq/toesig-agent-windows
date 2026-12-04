using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>How many cameras Windows lists, opening none; null, with why, when they cannot be listed.</summary>
public delegate int? CameraLister(out string? why);

/// <summary>
/// The question asking the student what they allow for an exam, on Windows (W35-S11, ADR-0094, as the Mac's grant screen): the one place in
/// the agent where a child is asked rather than told, and where the answer may be no. Asked about the camera alone until this agent has a
/// microphone, in the Mac's words with the microphone taken out (ExamQuestionCopy). The computer is asked before the child is: one with no
/// camera is not asked, and one whose Windows settings refuse the camera is told so, and which setting, with one button. A window of the
/// agent's own, laid out as the Mac's alert in the design the setup window uses, above other windows so it is seen over an exam paper.
/// Consent is given, never inferred: the window never takes the keyboard from whatever the student is typing in and Narrator is told it is
/// there; nothing answers it in the first second after it appears or the student comes back to it; the arrow keys never move to "Allow
/// camera"; Escape, "Not now" and the student's own close refuse; a close for any other reason answers nothing. An exam's end or a release
/// takes it down, answered by nobody, even before it is drawn.
/// </summary>
public sealed class WindowsExamQuestion : IExamAsk, IDisposable
{
    /// <summary>How long after the question appears, or the student comes back to it, before a press or a close answers it.</summary>
    public static readonly TimeSpan Settling = TimeSpan.FromSeconds(1);

    private readonly InterfaceThread _ui;
    private readonly Func<ThemeTokens?> _theme;
    private readonly CameraLister _cameras;
    private readonly Func<Typefaces?> _faces;
    private readonly IndicatorSettings _settings;
    private readonly Func<Rectangle>? _workingArea;
    private readonly TimeSpan _settle;
    private readonly Action<string> _log;
    private readonly Lock _gate = new();

    // The question on the screen and how many have been drawn, touched on the interface thread alone.
    private QuestionForm? _form;
    private int _shows;
    private bool _disposed;

    /// <param name="ui">The interface thread the question is drawn on.</param>
    /// <param name="theme">The school's branding, read when the question is drawn.</param>
    /// <param name="cameras">How many cameras Windows lists, opening none.</param>
    /// <param name="log">The agent's log: why a question was not shown or could not be taken down, and the faces it loads.</param>
    public WindowsExamQuestion(InterfaceThread ui, Func<ThemeTokens?> theme, CameraLister cameras, Action<string>? log = null)
        : this(ui, theme, cameras, () => Typefaces.ForProcess(log ?? (_ => { })), IndicatorSettings.Windows, null, Settling, log)
    {
    }

    /// <summary>The question with its faces, the student's settings, the display's working area and its settling time given, for the tests.</summary>
    internal WindowsExamQuestion(InterfaceThread ui, Func<ThemeTokens?> theme, CameraLister cameras, Func<Typefaces?> faces, IndicatorSettings settings, Func<Rectangle>? workingArea = null, TimeSpan? settle = null, Action<string>? log = null)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _faces = faces ?? throw new ArgumentNullException(nameof(faces));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _workingArea = workingArea;
        _settle = settle ?? Settling;
        _log = log ?? (_ => { });
    }

    private enum Answer
    {
        Allowed,
        Refused,
        TakenDown,
    }

    /// <summary>
    /// The student's answer: the camera granted or refused, the microphone unavailable since this agent has none; the computer's
    /// unavailable when it has no camera or Windows refuses it; null when the question could not be drawn, or when <paramref name="takenDown"/>
    /// took it down before it was answered, which also keeps it from ever being drawn.
    /// </summary>
    public async Task<ExamGrant?> AskAsync(ExamQuestion question, CancellationToken takenDown)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (takenDown.IsCancellationRequested)
        {
            return null;
        }

        // The computer is asked before the child is: a student on a computer with no camera is never asked about one.
        int? cameras;
        string? why;
        try
        {
            cameras = _cameras(out why);
        }
#pragma warning disable CA1031 // A list of cameras that cannot be read is said so, never a question about a camera that may not exist.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            (cameras, why) = (null, $"the list failed ({problem.GetType().Name})");
        }

        if (takenDown.IsCancellationRequested)
        {
            return null;
        }

        if (cameras is not > 0)
        {
            string detail = cameras is null ? $"this computer's cameras could not be listed: {why ?? "no reason was given"}" : "this computer has no camera";
            _log($"the exam's question was not shown: {detail}");
            return new ExamGrant(GrantState.Unavailable, GrantState.Unavailable, detail);
        }

        bool blocked = question.Camera != PrivacyState.Allowed;
        Answer? answer = await Show(question, blocked, takenDown).ConfigureAwait(false);
        return answer switch
        {
            null or Answer.TakenDown => null,
            _ when blocked => new ExamGrant(GrantState.Unavailable, GrantState.Unavailable, "Windows' privacy settings refuse the camera to this agent"),
            Answer.Allowed => new ExamGrant(GrantState.Granted, GrantState.Unavailable, ExamQuestionCopy.MicrophoneNotBuilt),
            _ => new ExamGrant(GrantState.Refused, GrantState.Unavailable, ExamQuestionCopy.MicrophoneNotBuilt),
        };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        TakeDown(() => _form);
    }

    /// <summary>The question as drawn, for the tests: what it says and where, which button has the keyboard and what Narrator reads.</summary>
    internal QuestionDrawing? Drawing() => _ui.Run(() => _form is { IsDisposed: false } form ? form.Drawing() : null);

    /// <summary>Presses one of the question's buttons as the student would, for the tests.</summary>
    internal void Press(string label) => _ui.Run(() => _form?.Press(label));

    /// <summary>The student coming back to the question, as Windows tells a window it is active again, for the tests.</summary>
    internal void ComeBack() => _ui.Run(() => _form?.ComeBack());

    /// <summary>The question laid out again, as a change of the display's scale lays it out, for the tests.</summary>
    internal void LayOutAgain() => _ui.Run(() => _form?.LayOutAgain());

    /// <summary>How many questions have been drawn, for the tests: one drawn and taken down at once is still one drawn.</summary>
    internal int Shows => _ui.Run(() => _shows);

    /// <summary>The question's window, for the tests that send it what Windows or another program would.</summary>
    internal IntPtr Handle => _ui.Run(() => _form is { IsDisposed: false } form ? form.Handle : IntPtr.Zero);

    // The question drawn, and the student's answer once given; null when it was never drawn. A draw that comes after its asker stopped
    // waiting is never drawn late, and one whose exam was taken down first is never drawn at all.
    private async Task<Answer?> Show(ExamQuestion question, bool blocked, CancellationToken takenDown)
    {
        var answered = new TaskCompletionSource<Answer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var turn = new Turn();
        QuestionForm? drawn = null;

        void Draw()
        {
            if (!turn.Take(Turn.Drawing))
            {
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    _ = answered.TrySetResult(null);
                    return;
                }
            }

            if (takenDown.IsCancellationRequested)
            {
                _ = answered.TrySetResult(null);
                return;
            }

            // One question at a time: one left from an exam whose end never came is taken down first.
            _form?.Finish(Answer.TakenDown);
            QuestionForm? form = null;
            try
            {
                bool highContrast = _settings.HighContrast();
                SetupTheme theme = SetupTheme.For(SetupStep.Done, _theme, highContrast);
                string? explained = blocked ? PrivacySettings.Explained(question.Camera, "camera") : null;
                form = new QuestionForm(_faces(), SetupColours.For(highContrast), theme, Math.Clamp(_settings.TextScale(), 100, 225), question.ScanRequired, blocked, explained, _workingArea, _settle, answer =>
                {
                    if (ReferenceEquals(_form, form))
                    {
                        _form = null;
                    }

                    _ = answered.TrySetResult(answer);
                });
                _form = form;
                form.Present();
                _shows++;
                drawn = form;
            }
            catch (Exception)
            {
                // Nothing half drawn is left on the screen, and nobody waits for an answer it cannot give; the failure still goes to the asker.
                if (ReferenceEquals(_form, form))
                {
                    _form = null;
                }

                form?.Dispose();
                _ = answered.TrySetResult(null);
                throw;
            }
        }

        try
        {
            _ui.Run(Draw);
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            // The interface did not answer in time, or is gone: a draw that has not begun never will, and one that has is waited for.
            if (turn.Take(Turn.GaveUp))
            {
                _log($"the exam's question was not shown: the interface did not draw it ({problem.GetType().Name})");
                return null;
            }
        }

        using CancellationTokenRegistration registration = takenDown.Register(() => TakeDown(() => drawn));
        return await answered.Task.ConfigureAwait(false);
    }

    // Takes the question down, answered by nobody: on the interface thread, after anything still drawing it there.
    private void TakeDown(Func<QuestionForm?> form)
    {
        try
        {
            _ui.Run(() => form()?.Finish(Answer.TakenDown));
        }
#pragma warning disable CA1031 // A take-down that cannot reach the interface never throws into an exam's end or a release: queued, it still runs when the interface answers, and the exam is already held ended, so nothing the question says then counts.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            _log($"the exam's question could not be taken down in time ({problem.GetType().Name})");
        }
    }

    // Who has the question's one turn: the interface thread drawing it, or its asker giving up on it.
    private sealed class Turn
    {
        public const int Drawing = 1;
        public const int GaveUp = 2;
        private int _taken;

        public bool Take(int by) => Interlocked.CompareExchange(ref _taken, by, 0) == 0;
    }

    // The question's window: the title and each sentence a paragraph, scrolling together when they would not fit, the buttons at the foot,
    // laid out at the display's scale and the student's text size, above other windows and never taking the keyboard.
    private sealed class QuestionForm : Form
    {
        // Sizes in logical pixels at the display's scale, each named for what it spaces. The title is 22 of the Mac's points and the
        // sentences 15, as the setup window sets running text.
        private const int Width96 = 520;
        private const int Edge = 32;
        private const int AfterTitle = 16;
        private const int BetweenSentences = 12;
        private const int BeforeButtons = 28;
        private const int ButtonGap = 12;
        private const int TopmostStyle = 0x8;
        private const int QueryEndSession = 0x0011;
        private const int EndSession = 0x0016;
        private const int DpiChangedMessage = 0x02E0;

        private readonly Action<Answer> _answered;
        private readonly Func<Rectangle>? _workingArea;
        private readonly Typefaces? _faces;
        private readonly int _percent;
        private readonly int _systemDpi;
        private readonly TimeSpan _settle;
        private readonly WrappedText _title;
        private readonly List<WrappedText> _sentences = [];
        private readonly Column _body;
        private readonly ToesigButton _allow;
        private readonly ToesigButton _refuse;

        // Whether "Allow camera" is offered, held here: a control asked whether it is visible says no while its window is not yet shown,
        // which is when the window is first laid out.
        private readonly bool _offersAllow;
        private Font _titleFace;
        private Font _bodyFace;
        private Font _buttonFace;
        private long _settledAt = long.MaxValue;
        private bool _placed;
        private bool _finished;

        public QuestionForm(Typefaces? faces, SetupColours colours, SetupTheme theme, int percent, bool scanRequired, bool blocked, string? explained, Func<Rectangle>? workingArea, TimeSpan settle, Action<Answer> answered)
        {
            _answered = answered;
            _workingArea = workingArea;
            _faces = faces;
            _percent = percent;
            _settle = settle;
            _offersAllow = !blocked;
            AutoScaleMode = AutoScaleMode.None;

            // The computer's own scale, which a window has before Windows makes it, and which Windows Forms' text drawing counts points in.
            _systemDpi = DeviceDpi;
            (_titleFace, _bodyFace, _buttonFace) = Faces(1f);

            Text = "Toesig";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = colours.Ground;
            ForeColor = colours.Ink;
            AccessibleRole = AccessibleRole.Dialog;
            AccessibleName = ExamQuestionCopy.Title;

            _body = new Column { BackColor = colours.Ground };
            _title = Words(ExamQuestionCopy.Title, _titleFace, colours.Ink, colours.Ground);
            _body.Controls.Add(_title);
            foreach (string sentence in ExamQuestionCopy.Clauses(scanRequired, blocked, explained))
            {
                WrappedText words = Words(sentence, _bodyFace, colours.Muted, colours.Ground);
                _sentences.Add(words);
                _body.Controls.Add(words);
            }

            _allow = new ToesigButton(ButtonKind.Primary, theme, _buttonFace, colours) { Text = ExamQuestionCopy.AllowButton, TabIndex = 1, Visible = _offersAllow };
            _refuse = new ToesigButton(ButtonKind.Secondary, theme, _buttonFace, colours) { Text = blocked ? ExamQuestionCopy.BlockedButton : ExamQuestionCopy.RefuseButton, TabIndex = 0 };
            _allow.Click += (_, _) => Pressed(Answer.Allowed);
            _refuse.Click += (_, _) => Pressed(Answer.Refused);
            Controls.AddRange([_body, _refuse, _allow]);

            // Escape presses "Not now"; nothing presses "Allow camera" for the student (ADR-0094 decision 4).
            CancelButton = _refuse;
            AcceptButton = null;
        }

        // Kept above other windows by its own style rather than the TopMost property, whose setting activates the window, and shown without
        // activation: a question arriving never takes the keyboard from whatever the student is typing in, as the chat panel never does.
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= TopmostStyle;
                return parameters;
            }
        }

        // Presses and the student's close count once this is past: a second after the question appeared, or after the student came back to it.
        private bool Settled => Environment.TickCount64 >= _settledAt;

        public void Present()
        {
            // "Not now" holds the keyboard for when the student comes to the question. The window is laid out once Windows has made it and
            // every part of it (OnCreateControl) and shown without taking the keyboard; Narrator is told it is there.
            ActiveControl = _refuse;
            Show();
            Settle();
            AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
        }

        // The answer given, once: a press, Escape, the student's close or the question taken down; the window then goes.
        public void Finish(Answer answer)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
            _answered(answer);
            Close();
        }

        public void Press(string label)
        {
            if (_offersAllow && label == _allow.Text)
            {
                _allow.PerformClick();
            }
            else if (label == _refuse.Text)
            {
                _refuse.PerformClick();
            }
        }

        public void ComeBack() => OnActivated(EventArgs.Empty);

        public void LayOutAgain() => Refit();

        public QuestionDrawing Drawing()
        {
            ToesigButton[] shown = [.. new[] { _refuse, _allow }.Where(button => button.Visible)];
            return new(
                _title.Text,
                [.. _sentences.Select(sentence => sentence.Text)],
                [.. shown.Select(button => button.Text)],
                ActiveControl is ToesigButton focused ? focused.Text : null,
                Bounds,
                WorkArea(),
                (GetWindowLongW(Handle, -20) & TopmostStyle) != 0,
                GetActiveWindow() == Handle,
                ClientSize,
                RectangleToClient(_title.RectangleToScreen(_title.ClientRectangle)),
                [.. _sentences.Select(sentence => RectangleToClient(sentence.RectangleToScreen(sentence.ClientRectangle)))],
                _body.Bounds,
                [.. shown.Select(button => button.Bounds)],
                _body.DisplayRectangle.Height > _body.ClientSize.Height,
                -_body.AutoScrollPosition.Y,
                Line(),
                [_titleFace.SizeInPoints, _bodyFace.SizeInPoints, _buttonFace.SizeInPoints],
                [(AccessibleName ?? Text, AccessibleRole), .. Controls.OfType<Control>().Concat(_body.Controls.OfType<Control>()).Select(control => (control.AccessibleName ?? control.Text, control.AccessibleRole))]);
        }

        protected override void OnCreateControl()
        {
            // Laid out once Windows has made the window and every part of it: Windows Forms rescales each part's face from the computer's scale
            // to the display's as it makes that part, so faces set before then would be scaled twice (the setup window's note).
            base.OnCreateControl();
            Refit();
        }

        protected override void OnActivated(EventArgs e)
        {
            // Come back to by the student, or by Windows when the window above it went: "Not now" has the keyboard again, and nothing answers in
            // the first second, so keys meant for the window that was there never answer it (the security review).
            Settle();
            ActiveControl = _refuse;
            base.OnActivated(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_finished)
            {
                if (e.CloseReason == CloseReason.UserClosing && !Settled)
                {
                    // The student's close in the first second, like a press there, is not taken: it may have been meant for another window.
                    e.Cancel = true;
                    base.OnFormClosing(e);
                    return;
                }

                // Closed by the student, by its close box or Alt+F4: "Not now", never consent. Closed for any other reason, as by another
                // program, it is taken down, nobody's answer.
                _finished = true;
                _answered(e.CloseReason == CloseReason.UserClosing ? Answer.Refused : Answer.TakenDown);
            }

            base.OnFormClosing(e);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            // The arrow keys never move the keyboard to "Allow camera", as a key pressed for another window could: Up, Down, Page Up, Page Down,
            // Home and End scroll the words when they scroll, and Left and Right do nothing. Tab moves between the buttons.
            if ((keyData & (Keys.Alt | Keys.Control)) == Keys.None)
            {
                switch (keyData & Keys.KeyCode)
                {
                    case Keys.Left or Keys.Right:
                        return true;
                    case Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End:
                        ScrollWords(keyData & Keys.KeyCode);
                        return true;
                }
            }

            return base.ProcessDialogKey(keyData);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case QueryEndSession:
                    // Windows Forms would close the window for the session's end and count it as an answer: answered yes without that, as the
                    // notice does, since the agent's own window hears the real end and ends the process, which takes the question down.
                    m.Result = new IntPtr(1);
                    return;
                case EndSession:
                    return;
                case DpiChangedMessage when IsHandleCreated && (m.WParam.ToInt64() & 0xFFFF) != GetDpiForWindow(Handle):
                    // A scale message that is not the window's scale, as Windows reports it, is another program's: ignored, as the notice and
                    // the banner ignore one, so the words keep a size a person can read.
                    return;
            }

            base.WndProc(ref m);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            Refit();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _titleFace.Dispose();
                _bodyFace.Dispose();
                _buttonFace.Dispose();
            }
        }

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern int GetWindowLongW(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        // Words drawn as they are measured, by Windows' own text drawing, as the setup window draws its words: a plain label draws with
        // Windows Forms' older drawing, whose lines and wrapping differ from what the layout measured.
        private static WrappedText Words(string text, Font face, Color colour, Color ground) => new()
        {
            Text = text,
            Font = face,
            ForeColor = colour,
            BackColor = ground,
            AccessibleName = text,
            AccessibleRole = AccessibleRole.StaticText,
        };

        // A face replaced only when it differs: a control given a face equal to its own keeps the one it has, which must then not be
        // disposed of under it.
        private static Font Swap(Font current, Font next, Action<Font> give)
        {
            if (next.Equals(current))
            {
                next.Dispose();
                return current;
            }

            give(next);
            current.Dispose();
            return next;
        }

        private void Pressed(Answer answer)
        {
            if (Settled)
            {
                Finish(answer);
            }
        }

        private void Settle() => _settledAt = Environment.TickCount64 + (long)_settle.TotalMilliseconds;

        // The work area the window is laid out in: the main display's until it is placed, then the one it is on.
        private Rectangle WorkArea() =>
            _workingArea?.Invoke() ?? (_placed && IsHandleCreated ? Screen.FromHandle(Handle).WorkingArea : Screen.PrimaryScreen?.WorkingArea) ?? new Rectangle(0, 0, 1024, 768);

        // One line of the sentences, as Windows' text drawing sets it.
        private int Line() => TextRenderer.MeasureText("Ag", _bodyFace, Size.Empty, TextFormatFlags.NoPadding).Height;

        private void ScrollWords(Keys key)
        {
            int most = _body.DisplayRectangle.Height - _body.ClientSize.Height;
            if (most <= 0)
            {
                return;
            }

            int line = Line(), now = -_body.AutoScrollPosition.Y;
            int page = Math.Max(line, _body.ClientSize.Height - line);
            int next = key switch
            {
                Keys.Up => now - line,
                Keys.Down => now + line,
                Keys.PageUp => now - page,
                Keys.PageDown => now + page,
                Keys.Home => 0,
                _ => most,
            };
            _body.AutoScrollPosition = new Point(0, Math.Clamp(next, 0, most));
        }

        // The question's three faces at the student's text size and this window's scale: the title 22 of the Mac's points, bold; its
        // sentences 15; its buttons 14 in the mono face, as the setup window's.
        private (Font Title, Font Body, Font Button) Faces(float factor)
        {
            float Size(float macPoints) => macPoints * 0.75f * _percent / 100f * factor;
            return (_faces?.SansFont(Size(22), Typefaces.Weight.Bold) ?? Typefaces.SystemSansFont(Size(22), Typefaces.Weight.Bold),
                _faces?.SansFont(Size(15), Typefaces.Weight.Regular) ?? Typefaces.SystemSansFont(Size(15), Typefaces.Weight.Regular),
                _faces?.MonoFont(Size(14), Typefaces.Weight.Regular) ?? Typefaces.SystemMonoFont(Size(14), Typefaces.Weight.Regular));
        }

        // Faces made again at the window's own scale and given to every part; the window is then laid out again.
        private void Refit()
        {
            (Font title, Font body, Font button) = Faces(Scaling.FontFactor(DeviceDpi, _systemDpi));
            _titleFace = Swap(_titleFace, title, face => _title.Font = face);
            _bodyFace = Swap(_bodyFace, body, face =>
            {
                foreach (WrappedText sentence in _sentences)
                {
                    sentence.Font = face;
                }
            });
            _buttonFace = Swap(_buttonFace, button, face =>
            {
                _allow.Font = face;
                _refuse.Font = face;
            });
            LayOut();
        }

        private int Px(int logical) => (int)Math.Round(logical * DeviceDpi / 96.0, MidpointRounding.AwayFromZero);

        // The window as wide as the Mac's alert reads, never wider than the work area; the title and sentences wrapped whole, room kept for
        // the scroll bar so they never move when it appears; the buttons at the foot, the filled one last; the whole no taller than the work
        // area, the title and sentences scrolling together where they would be, so the buttons are always on the screen.
        private void LayOut()
        {
            Rectangle area = WorkArea();
            int margin = Px(Edge), outer = Width - ClientSize.Width, outerHeight = Height - ClientSize.Height;
            int clientWidth = Math.Min(Px(Width96), area.Width - outer);
            int text = clientWidth - (2 * margin);
            int words = text - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi);

            int y = 0;
            foreach (WrappedText block in new[] { _title }.Concat(_sentences))
            {
                int height = block.HeightFor(words);
                block.Bounds = new Rectangle(0, y, words, height);
                y += height + Px(block == _title ? AfterTitle : BetweenSentences);
            }

            int bodyHeight = Math.Max(0, y - Px(BetweenSentences));
            foreach (ToesigButton button in new[] { _refuse, _allow })
            {
                button.MaximumWidth = (text - Px(ButtonGap)) / 2;
                button.Size = button.GetPreferredSize(Size.Empty);
            }

            int buttonsHeight = Math.Max(_refuse.Height, _offersAllow ? _allow.Height : 0);
            int chrome = margin + Px(BeforeButtons) + buttonsHeight + margin;
            int shownBody = Math.Min(bodyHeight, Math.Max(Px(24), area.Height - outerHeight - chrome));
            _body.Bounds = new Rectangle(margin, margin, text, shownBody);
            ClientSize = new Size(clientWidth, chrome + shownBody);

            int foot = ClientSize.Height - margin - buttonsHeight, right = clientWidth - margin;
            if (_offersAllow)
            {
                _allow.Location = new Point(right - _allow.Width, foot);
                right -= _allow.Width + Px(ButtonGap);
            }

            _refuse.Location = new Point(right - _refuse.Width, foot);

            // Centred the first time; after that it stays where it is, or where the student moved it, only kept inside the work area.
            Point at = _placed ? Location : new Point(area.Left + ((area.Width - Width) / 2), area.Top + ((area.Height - Height) / 2));
            Location = new Point(Math.Clamp(at.X, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(at.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            _placed = true;
        }
    }
}

/// <summary>The question as drawn, for the tests: what it says and in what order, its buttons and which has the keyboard; where the window
/// is, whether it is above other windows and whether it is active; where the title, each sentence, the scrolling words and each button are
/// inside the window; whether the words scroll and how far; one line of the sentences; the sizes of its faces; what Narrator reads of each
/// part.</summary>
internal sealed record QuestionDrawing(
    string Title,
    IReadOnlyList<string> Sentences,
    IReadOnlyList<string> Buttons,
    string? Focused,
    Rectangle Bounds,
    Rectangle Area,
    bool TopMost,
    bool Active,
    Size Client,
    Rectangle TitleBounds,
    IReadOnlyList<Rectangle> SentenceBounds,
    Rectangle Body,
    IReadOnlyList<Rectangle> ButtonBounds,
    bool Scrolls,
    int Scrolled,
    int Line,
    IReadOnlyList<float> Points,
    IReadOnlyList<(string Name, AccessibleRole Role)> Read);
