using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// What the household reads when a consent withdrawal stops supervision on Windows (W12-S7-AC3, W35-S22-AC1): the server's headline and
/// body, then this agent's own steps for removing Toesig (WithdrawalCopy), with one button that closes it. A window of the agent's own, laid
/// out as the exam's question is, in the design the setup window uses, so it looks as the agent's other alerts do and as the Mac's notice
/// reads (the bone card, ink and muted words). Unlike the Mac's banner, which fades after eight seconds and holds two lines, it stays until
/// the household closes it, since it carries steps to follow. It is shown above other windows without taking the keyboard, and Narrator is
/// told it is there; Enter, Escape, its button and its close box all close it, and nothing else does.
/// </summary>
public sealed class WindowsWithdrawalNotice : IDisposable
{
    private readonly InterfaceThread _ui;
    private readonly Func<ThemeTokens?> _theme;
    private readonly Func<Typefaces?> _faces;
    private readonly IndicatorSettings _settings;
    private readonly Func<Rectangle>? _workingArea;
    private readonly Action<string> _log;

    // The notice on the screen, touched on the interface thread alone.
    private NoticeForm? _form;

    /// <param name="ui">The interface thread the notice is drawn on.</param>
    /// <param name="theme">The school's branding, read when the notice is drawn, for the button's colour.</param>
    /// <param name="log">The agent's log: why the notice could not be shown, and the faces it loads.</param>
    public WindowsWithdrawalNotice(InterfaceThread ui, Func<ThemeTokens?> theme, Action<string>? log = null)
        : this(ui, theme, () => Typefaces.ForProcess(log ?? (_ => { })), IndicatorSettings.Windows, null, log)
    {
    }

    /// <summary>The notice with its faces, the student's settings and the display's working area given, for the tests.</summary>
    internal WindowsWithdrawalNotice(InterfaceThread ui, Func<ThemeTokens?> theme, Func<Typefaces?> faces, IndicatorSettings settings, Func<Rectangle>? workingArea = null, Action<string>? log = null)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _faces = faces ?? throw new ArgumentNullException(nameof(faces));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _workingArea = workingArea;
        _log = log ?? (_ => { });
    }

    /// <summary>
    /// Shows the notice: the headline, the body's paragraphs and the steps for removing Toesig. Completes once the household has closed it,
    /// or at once if it could not be drawn, which is said in the log; the agent's stop does not wait on a notice nobody can see.
    /// </summary>
    public Task ShowAsync(string headline, IReadOnlyList<string> body)
    {
        ArgumentNullException.ThrowIfNull(headline);
        ArgumentNullException.ThrowIfNull(body);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _ui.Run(() =>
            {
                _form?.Close();
                NoticeForm? form = null;
                try
                {
                    bool highContrast = _settings.HighContrast();
                    SetupTheme theme = SetupTheme.For(SetupStep.Done, _theme, highContrast);
                    form = new NoticeForm(_faces(), SetupColours.For(highContrast), theme, Math.Clamp(_settings.TextScale(), 100, 225), headline, [.. body, WithdrawalCopy.HowToRemove], _workingArea);
                    NoticeForm shown = form;
                    form.FormClosed += (_, _) =>
                    {
                        if (ReferenceEquals(_form, shown))
                        {
                            _form = null;
                        }

                        closed.TrySetResult();
                    };
                    _form = form;
                    form.Present();
                }
                catch (Exception)
                {
                    // Nothing half drawn is left on the screen, and nobody waits on a notice that is not there.
                    if (ReferenceEquals(_form, form))
                    {
                        _form = null;
                    }

                    form?.Dispose();
                    closed.TrySetResult();
                    throw;
                }
            });
        }
#pragma warning disable CA1031 // A notice that cannot be drawn is said and never keeps the agent from stopping: the withdrawal is honoured by the stop.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            _log($"the withdrawal's notice could not be shown ({problem.GetType().Name})");
            closed.TrySetResult();
        }

        return closed.Task;
    }

    /// <summary>The notice as drawn, or null when none is on the screen, for the tests.</summary>
    internal WithdrawalDrawing? Drawing() => _ui.Run(() => _form?.Drawing());

    /// <summary>The notice's window, or zero when none is on the screen, for the tests that listen for what Narrator is told.</summary>
    internal IntPtr Handle => _ui.Run(() => _form is { IsDisposed: false } form ? form.Handle : IntPtr.Zero);

    /// <summary>Presses the notice's button, as the household would, for the tests.</summary>
    internal void Press() => _ui.Run(() => _form?.Press());

    /// <summary>Lays the notice out again, as a change of scale does, for the tests.</summary>
    internal void LayOutAgain() => _ui.Run(() => _form?.LayOutAgain());

    public void Dispose()
    {
        try
        {
            _ui.Run(() => _form?.Close());
        }
        catch (Exception problem) when (problem is TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            // The interface is stuck or gone: the window goes with it.
        }
    }

    private sealed class NoticeForm : Form
    {
        // Sizes in logical pixels at the display's scale, each named for what it spaces, as the exam's question sets them.
        private const int Width96 = 520;
        private const int Edge = 32;
        private const int AfterTitle = 16;
        private const int BetweenSentences = 12;
        private const int BeforeButton = 28;
        private const int TopmostStyle = 0x8;
        private const int QueryEndSession = 0x0011;
        private const int EndSession = 0x0016;
        private const int DpiChangedMessage = 0x02E0;

        private readonly Func<Rectangle>? _workingArea;
        private readonly Typefaces? _faces;
        private readonly int _percent;
        private readonly int _systemDpi;
        private readonly WrappedText _title;
        private readonly List<WrappedText> _sentences = [];
        private readonly Column _body;
        private readonly ToesigButton _close;
        private Font _titleFace;
        private Font _bodyFace;
        private Font _buttonFace;
        private bool _placed;

        public NoticeForm(Typefaces? faces, SetupColours colours, SetupTheme theme, int percent, string headline, IReadOnlyList<string> sentences, Func<Rectangle>? workingArea)
        {
            _workingArea = workingArea;
            _faces = faces;
            _percent = percent;
            AutoScaleMode = AutoScaleMode.None;
            _systemDpi = DeviceDpi;
            (_titleFace, _bodyFace, _buttonFace) = Faces(1f);

            Text = "Toesig";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            Icon = ToesigIcon.Shared;
            StartPosition = FormStartPosition.Manual;
            BackColor = colours.Ground;
            ForeColor = colours.Ink;
            AccessibleRole = AccessibleRole.Dialog;
            AccessibleName = headline;

            _body = new Column { BackColor = colours.Ground };
            _title = Words(headline, _titleFace, colours.Ink, colours.Ground);
            _body.Controls.Add(_title);
            foreach (string sentence in sentences)
            {
                WrappedText words = Words(sentence, _bodyFace, colours.Muted, colours.Ground);
                _sentences.Add(words);
                _body.Controls.Add(words);
            }

            _close = new ToesigButton(ButtonKind.Primary, theme, _buttonFace, colours) { Text = WithdrawalCopy.Close, TabIndex = 0 };
            _close.Click += (_, _) => Close();
            Controls.AddRange([_body, _close]);
            AcceptButton = _close;
            CancelButton = _close;
        }

        // Kept above other windows by its own style and shown without activation, as the exam's question is: it never takes the keyboard
        // from whatever the family is typing in.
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

        public void Present()
        {
            ActiveControl = _close;
            Show();
            AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
        }

        public void Press() => _close.PerformClick();

        public void LayOutAgain() => Refit();

        public WithdrawalDrawing Drawing() => new(
            _title.Text,
            [.. _sentences.Select(sentence => sentence.Text)],
            _close.Text,
            Bounds,
            WorkArea(),
            (GetWindowLongW(Handle, -20) & TopmostStyle) != 0,
            GetActiveWindow() == Handle,
            ClientSize,
            _body.Bounds,
            _close.Bounds,
            _body.DisplayRectangle.Height > _body.ClientSize.Height,
            [_titleFace.SizeInPoints, _bodyFace.SizeInPoints, _buttonFace.SizeInPoints],
            [(AccessibleName ?? Text, AccessibleRole), .. Controls.OfType<Control>().Concat(_body.Controls.OfType<Control>()).Select(control => (control.AccessibleName ?? control.Text, control.AccessibleRole))]);

        protected override void OnCreateControl()
        {
            // Laid out once Windows has made the window and every part of it, as the exam's question is, so no face is scaled twice.
            base.OnCreateControl();
            Refit();
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case QueryEndSession:
                    // Answered yes, as the agent's other windows answer: the agent's own window hears the real end and ends the process.
                    m.Result = new IntPtr(1);
                    return;
                case EndSession:
                    return;
                case DpiChangedMessage when IsHandleCreated && (m.WParam.ToInt64() & 0xFFFF) != GetDpiForWindow(Handle):
                    // A scale message that is not the window's own scale is another program's, and is ignored.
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

        // Words drawn as they are measured, by Windows' own text drawing, as the exam's question draws its words.
        private static WrappedText Words(string text, Font face, Color colour, Color ground) => new()
        {
            Text = text,
            Font = face,
            ForeColor = colour,
            BackColor = ground,
            AccessibleName = text,
            AccessibleRole = AccessibleRole.StaticText,
        };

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

        private Rectangle WorkArea() =>
            _workingArea?.Invoke() ?? (_placed && IsHandleCreated ? Screen.FromHandle(Handle).WorkingArea : Screen.PrimaryScreen?.WorkingArea) ?? new Rectangle(0, 0, 1024, 768);

        // The title 22 of the Mac's points, bold; the sentences 15; the button 14 in the mono face, as the exam's question sets them.
        private (Font Title, Font Body, Font Button) Faces(float factor)
        {
            float Size(float macPoints) => macPoints * 0.75f * _percent / 100f * factor;
            return (_faces?.SansFont(Size(22), Typefaces.Weight.Bold) ?? Typefaces.SystemSansFont(Size(22), Typefaces.Weight.Bold),
                _faces?.SansFont(Size(15), Typefaces.Weight.Regular) ?? Typefaces.SystemSansFont(Size(15), Typefaces.Weight.Regular),
                _faces?.MonoFont(Size(14), Typefaces.Weight.Regular) ?? Typefaces.SystemMonoFont(Size(14), Typefaces.Weight.Regular));
        }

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
            _buttonFace = Swap(_buttonFace, button, face => _close.Font = face);
            LayOut();
        }

        private int Px(int logical) => (int)Math.Round(logical * DeviceDpi / 96.0, MidpointRounding.AwayFromZero);

        // As the exam's question lays itself out: as wide as the Mac's alert reads and never wider than the work area, the words wrapped whole
        // with room kept for the scroll bar, the button at the foot, the whole no taller than the work area, the words scrolling where they
        // would be, so the button is always on the screen; centred the first time.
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
            _close.MaximumWidth = text;
            _close.Size = _close.GetPreferredSize(Size.Empty);
            int chrome = margin + Px(BeforeButton) + _close.Height + margin;
            int shownBody = Math.Min(bodyHeight, Math.Max(Px(24), area.Height - outerHeight - chrome));
            _body.Bounds = new Rectangle(margin, margin, text, shownBody);
            ClientSize = new Size(clientWidth, chrome + shownBody);
            _close.Location = new Point(clientWidth - margin - _close.Width, ClientSize.Height - margin - _close.Height);

            Point at = _placed ? Location : new Point(area.Left + ((area.Width - Width) / 2), area.Top + ((area.Height - Height) / 2));
            Location = new Point(Math.Clamp(at.X, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(at.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            _placed = true;
        }
    }
}

/// <summary>The notice as drawn, for the tests: its title, its sentences and its button; where it is, whether it is above other windows and
/// whether it is active; its size, where its words and its button are; whether the words scroll; the sizes of its faces; what Narrator reads
/// of each part.</summary>
internal sealed record WithdrawalDrawing(
    string Title,
    IReadOnlyList<string> Sentences,
    string Button,
    Rectangle Bounds,
    Rectangle Area,
    bool TopMost,
    bool Active,
    Size Client,
    Rectangle Body,
    Rectangle ButtonBounds,
    bool Scrolls,
    IReadOnlyList<float> Points,
    IReadOnlyList<(string Name, AccessibleRole Role)> Read);
