using System.Drawing;
using System.Runtime.Versioning;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// Setup's window (W35-S8-AC1), for the parent: one step at a time in the macOS agent's order and words, each step's action on one button,
/// a sentence when something did not go through (said to Narrator), and no way past a step that must be true. It opens at once and asks the
/// school where setup is from there. The notice is the server's own text in a box the keyboard reaches; its accept opens only once the
/// notice's last line has been on the screen (inside the box, what the column shows, the window and the display's working area, with two
/// lines of the notice showing at least), or from the start for a person whose screen reader is running, who is told to read it first
/// (W18-S6-AC3); the version read is what is sent. The indicator step shows the real bar as a preview, nothing captured, and takes it down
/// when the step ends; there the keyboard does not start on "I have seen it" and Return does not press it, since a key held from the step
/// before would confirm what the parent has not looked at. Nothing here is stored: the flow asks the credential and the server.
/// <para>
/// It looks like the product (ADR-0086, as the macOS agent's setup window): the bone page; a top bar with the wordmark and where the parent
/// is; an eyebrow, a bold title and a muted lede in the website's typefaces; the website's controls; the code as eight cells with a refusal
/// directly under them; the two fields side by side; and the one action in a footer, the notice's hint beside it. Before a code is redeemed
/// the accent is the product's coral; after, the school's, from the cache the indicator draws from; never as text. Under Windows' high
/// contrast it takes Windows' colours instead.
/// </para>
/// <para>
/// It is laid out by hand at its display's scale and Windows' text size, and its column scrolls when a step cannot fit, so nothing is placed
/// outside the window or over another control: at large text sizes the fields go one under the other, the code's second group under the
/// first and the hint over the action. Running text is never under 15 pixels, below which Windows' text drawing rounds Plus Jakarta Sans's
/// narrow space to two pixels and words run together; and a notice with letters the sans lacks (Tshivenda's, with a dot or a line below) is
/// set in Segoe UI, since Windows' text box draws a missing letter as a box.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SetupWindow : Form
{
    private const int MaxName = 200;
    private const int MaxRelationship = 100;
    private const int SettingChange = 0x001A;

    /// <summary>The settings the flow tests give: no high contrast, Windows' own text size and no screen reader, whatever this computer has.</summary>
    private static readonly IndicatorSettings _plain = new(() => false, () => 100, () => false);

    private readonly SetupFlow _flow;
    private readonly Func<bool, bool> _preview;

    // Whether the indicator's preview reached the screen on the indicator step, and a close asked for while the school was being asked
    // something, made once it has answered (W35-S22-AC3, AC7).
    private bool _previewShown;
    private bool _closeWhenAnswered;
    private bool _closingItself;
    private readonly Func<ThemeTokens?> _cached;
    private readonly Typefaces? _typefaces;
    private readonly int _percent;
    private readonly Func<bool> _screenReader;
    private readonly Func<Rectangle>? _workingArea;
    private readonly Func<long> _now;
    private readonly SetupColours _colours;
    private readonly WordmarkPill _wordmark;
    private readonly Hairline _topRule;
    private readonly Hairline _footerRule;
    private readonly Column _column;
    private readonly FlushLabel _eyebrow;
    private readonly FlushLabel _title;
    private readonly FlushLabel _body;
    private readonly FlushLabel _codeLabel;
    private readonly FlushLabel _schoolLabel;
    private readonly ToesigField _school;
    private readonly CodeCells _cells;
    private readonly RefusalLine _refusal;
    private readonly FramedBox _noticeFrame;
    private readonly DocumentBox _notice;
    private readonly FlushLabel _nameLabel;
    private readonly ToesigField _name;
    private readonly FlushLabel _relationshipLabel;
    private readonly ToesigField _relationship;
    private readonly FlushLabel _browsers;
    private readonly FlushLabel _hint;
    private readonly NoticeBox _problem;
    private readonly ToesigButton _action;
    private readonly List<string> _announced = [];
    private readonly int _systemDpi;
    private Fonts _fonts;
    private int _scaledFor;
    private Rectangle _progressArea;
    private int _progressFilled;
    private SetupTheme _theme = SetupTheme.ProductDefault;
    private SetupStep? _drawn;
    private int? _readToEnd;
    private bool _assisted;
    private string? _noticeGiven;
    private long _indicatorFrom;
    private bool _busy;
    private bool _drawing;
    private int _quiet;
    private bool _noticeFresh;
    private bool _noticeWhole = true;
    private string _noticeShown = "";
    private bool _arranging;
    private bool _arrangeAgain;
    private bool _schoolBySetup;
    private (int Column, Size Button, int Room, Size Hint, bool Beside, int Footer) _footerMeasured;

    /// <param name="flow">Setup's flow, not yet resumed: the window asks the school where setup is once it is on the screen.</param>
    /// <param name="preview">Shows (true) or takes down (false) the indicator's preview, on this window's thread.</param>
    /// <param name="cached">The school's branding as the indicator's cache holds it, read once the code is redeemed.</param>
    /// <param name="log">Hears why one of the website's typefaces could not be loaded, if one could not.</param>
    public SetupWindow(SetupFlow flow, Action<bool> preview, Func<ThemeTokens?> cached, Action<string> log)
        : this(flow, AsPreview(preview), Typefaces.ForProcess(log), cached, IndicatorSettings.Windows)
    {
    }

    /// <param name="flow">Setup's flow, not yet resumed.</param>
    /// <param name="preview">
    /// Shows (true) or takes down (false) the indicator's preview, on this window's thread, and says whether it is on the screen once shown:
    /// a parent is never asked to say they have seen a notice that did not appear (W18-S8-AC13, W35-S22-AC3).
    /// </param>
    /// <param name="cached">The school's branding as the indicator's cache holds it.</param>
    /// <param name="log">Hears why one of the website's typefaces could not be loaded.</param>
    public SetupWindow(SetupFlow flow, Func<bool, bool> preview, Func<ThemeTokens?> cached, Action<string> log)
        : this(flow, preview, Typefaces.ForProcess(log), cached, IndicatorSettings.Windows)
    {
    }

    /// <summary>
    /// The window in the system's typefaces with no school's branding and the plain settings, for the tests of its flow, on a clock that
    /// <paramref name="now"/> gives in milliseconds.
    /// </summary>
    internal SetupWindow(SetupFlow flow, Action<bool> preview, Func<long> now)
        : this(flow, AsPreview(preview), null, () => null, _plain, now)
    {
    }

    /// <summary>The window with a preview that says nothing back, taken as shown, for the tests of its other steps.</summary>
    internal SetupWindow(SetupFlow flow, Action<bool> preview, Typefaces? typefaces, Func<ThemeTokens?> cached, IndicatorSettings settings, Func<long>? now = null, Func<Rectangle>? workingArea = null)
        : this(flow, AsPreview(preview), typefaces, cached, settings, now, workingArea)
    {
    }

    // A preview that says nothing back is taken as on the screen, as every test of the other steps expects.
    private static Func<bool, bool> AsPreview(Action<bool> preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return show =>
        {
            preview(show);
            return true;
        };
    }

    /// <param name="flow">Setup's flow, not yet resumed.</param>
    /// <param name="preview">Shows or takes down the indicator's preview.</param>
    /// <param name="typefaces">The website's typefaces, or null for the system's (a face that did not load is the system's too).</param>
    /// <param name="cached">The school's branding as the indicator's cache holds it, read after the code is redeemed.</param>
    /// <param name="settings">Windows' high contrast, text size and screen reader, as the indicator reads them.</param>
    /// <param name="now">The clock, in milliseconds: Windows' own unless the tests give one.</param>
    /// <param name="workingArea">The working area of the display the window is on: the display's own unless the tests give one.</param>
    internal SetupWindow(SetupFlow flow, Func<bool, bool> preview, Typefaces? typefaces, Func<ThemeTokens?> cached, IndicatorSettings settings, Func<long>? now = null, Func<Rectangle>? workingArea = null)
    {
        _flow = flow ?? throw new ArgumentNullException(nameof(flow));
        _preview = preview ?? throw new ArgumentNullException(nameof(preview));
        _cached = cached ?? throw new ArgumentNullException(nameof(cached));
        ArgumentNullException.ThrowIfNull(settings);
        _typefaces = typefaces;
        _screenReader = settings.ScreenReaderRunning;
        _now = now ?? (() => Environment.TickCount64);
        _workingArea = workingArea;
        bool highContrast = settings.HighContrast();
        _colours = SetupColours.For(highContrast);
        _theme = SetupTheme.For(SetupStep.Welcome, _cached, highContrast);
        _percent = Math.Clamp(settings.TextScale(), 100, 225);

        // The computer's own scale, which a window has before Windows makes it, and which Windows Forms' text drawing counts points in.
        _systemDpi = DeviceDpi;
        _fonts = new Fonts(typefaces, _percent, Scaling.FontFactor(DeviceDpi, _systemDpi));
        _scaledFor = DeviceDpi;

        Text = "Toesig setup";
        Icon = ToesigIcon.Shared;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        BackColor = _colours.Ground;
        ForeColor = _colours.Ink;
        Font = _fonts.Lede;

        _wordmark = new WordmarkPill(_theme, _fonts.Wordmark) { BackColor = _colours.Ground };
        _topRule = new Hairline(_colours);
        _footerRule = new Hairline(_colours);
        _column = new Column { BackColor = _colours.Ground };
        _eyebrow = Words(_fonts.Eyebrow, _colours.Muted);
        _title = Words(_fonts.Title, _colours.Ink);

        // The title is set large and short-leaded, as the website sets a heading: 34 to its 30, where Windows would leave more.
        _title.LineHeight = Px(34 * _percent / 100);
        _body = Words(_fonts.Lede, _colours.Muted);
        _codeLabel = Words(_fonts.DataLabel, _colours.Muted);
        _codeLabel.Text = SetupCopy.CodeFieldLabel.ToUpperInvariant();
        _codeLabel.AccessibleName = SetupCopy.CodeFieldLabel;
        _schoolLabel = Words(_fonts.DataLabel, _colours.Muted);
        _schoolLabel.Text = SetupCopy.SchoolFieldLabel.ToUpperInvariant();
        _schoolLabel.AccessibleName = SetupCopy.SchoolFieldLabel;
        // Long enough for the whole code: a parent may paste all of it here, and it is taken apart.
        _school = new ToesigField(_fonts.Field, SetupCopy.SchoolFieldLabel, MaxName, _colours);
        _cells = new CodeCells(_fonts.Cells, _colours) { BackColor = _colours.Ground, TextPercent = _percent };
        _refusal = new RefusalLine(_fonts.Notice, _fonts.NoticeMono, _colours);
        _notice = new DocumentBox
        {
            ReadOnly = true,
            TabStop = true,
            BorderStyle = BorderStyle.None,
            BackColor = _colours.Surface,
            ForeColor = _colours.Ink,
            Font = _fonts.Document,
            AccessibleName = SetupCopy.DisclosureTitle,
            DetectUrls = false,
        };
        _noticeFrame = new FramedBox(_notice, _colours);
        _nameLabel = Words(_fonts.DataLabel, _colours.Muted);
        _nameLabel.Text = SetupCopy.NameLabel.ToUpperInvariant();
        _nameLabel.AccessibleName = SetupCopy.NameLabel;
        _name = new ToesigField(_fonts.Field, SetupCopy.NameLabel, MaxName, _colours);
        _relationshipLabel = Words(_fonts.DataLabel, _colours.Muted);
        _relationshipLabel.Text = SetupCopy.RelationshipLabel.ToUpperInvariant();
        _relationshipLabel.AccessibleName = SetupCopy.RelationshipLabel;
        _relationship = new ToesigField(_fonts.Field, SetupCopy.RelationshipLabel, MaxRelationship, _colours);
        _browsers = Words(_fonts.Notice, _colours.Ink);

        // Not live: why Accept is closed is the button's own description, which Narrator reads with it, and its opening is said once.
        _hint = Words(_fonts.Hint, _colours.Muted);
        _problem = new NoticeBox(_theme, _fonts.Notice, _colours);
        _action = new ToesigButton(ButtonKind.Primary, _theme, _fonts.Button, _colours);

        _notice.VScroll += (_, _) => NoteScroll(announce: true);
        _notice.Resize += (_, _) => NoteScroll(announce: true);
        _notice.KeyUp += (_, _) => NoteScroll(announce: true);
        _notice.MouseWheel += (_, _) => NoteScroll(announce: true);
        _notice.GotFocus += (_, _) => _column.ScrollControlIntoView(_noticeFrame);
        // After the box has finished making itself: it applies its own face to all its text once its handle exists, after this event.
        _notice.HandleCreated += (_, _) => _notice.BeginInvoke(Settle);

        // Scrolling the column moves what is in it, so the notice's frame moving is the column scrolled, however it was scrolled.
        _noticeFrame.LocationChanged += (_, _) => NoteScroll(announce: true);
        _column.Scroll += (_, _) => NoteScroll(announce: true);
        _cells.Changed += (_, _) => CodeChanged();
        _cells.Refused += (_, said) => Refuse(said);
        _school.Box.TextChanged += (_, _) => SchoolChanged();
        _column.Controls.AddRange([_eyebrow, _title, _body, _schoolLabel, _school, _codeLabel, _cells, _refusal, _nameLabel, _name, _relationshipLabel, _relationship, _browsers, _problem, _noticeFrame]);
        Controls.AddRange([_wordmark, _topRule, _column, _footerRule, _action, _hint]);

        // The keyboard's order: what the step asks for, then its action.
        _column.TabIndex = 0;
        _action.TabIndex = 1;
        _school.TabIndex = 0;
        _cells.TabIndex = 1;
        _noticeFrame.TabIndex = 2;
        _name.TabIndex = 3;
        _relationship.TabIndex = 4;
        _action.Click += async (_, _) => await PressAsync().ConfigureAwait(true);
        AcceptButton = _action;
        FormClosed += (_, _) => _preview(false);
        Shown += async (_, _) => await StartAsync().ConfigureAwait(true);
        Resize += (_, _) => Arrange();
        Move += (_, _) => NoteScroll(announce: true);
        MinimumSize = SizeFromClientSize(MinimumClient());
        ClientSize = OpeningClient();
        Present(SetupStep.Welcome, SetupCopy.WelcomeTitle, "Checking with your child's school...", "Begin");
        Display(SetupStep.Welcome);
        Arrange();
        _action.Enabled = false;
    }

    /// <summary>Whether the window has asked the school where setup is and is ready for the parent, for the tests.</summary>
    internal bool Ready { get; private set; }

    /// <summary>The step on show, for the tests.</summary>
    internal SetupStep StepShown => _flow.Step;

    /// <summary>The sentence on show when something did not go through, for the tests.</summary>
    internal string Problem => _problem.Showing ? _problem.Words.Text : "";

    /// <summary>Whether that sentence is shown as a failure rather than a note, for the tests.</summary>
    internal NoticeKind ProblemKind => _problem.Kind;

    /// <summary>The sentence under the code's cells saying why a keystroke was refused, or empty, for the tests.</summary>
    internal string Refusal => _refusal.Text;

    /// <summary>The refusal under the cells, for the tests that look at its faces and where it is.</summary>
    internal RefusalLine RefusalShown => _refusal;

    /// <summary>The action button's words, for the tests.</summary>
    internal string ActionText => _action.Text;

    /// <summary>Whether the action can be pressed now, for the tests.</summary>
    internal bool ActionEnabled => _action.Enabled;

    /// <summary>The action, for the tests of its focus ring.</summary>
    internal ToesigButton Action => _action;

    /// <summary>Whether Return presses the action on the step on show, for the tests.</summary>
    internal bool ReturnPresses => AcceptButton == _action;

    /// <summary>The words shown for the browsers, for the tests.</summary>
    internal string BrowsersText => _browsers.Text;

    /// <summary>The line beside the action saying why the notice's accept is still closed, or how it opened, for the tests.</summary>
    internal string Hint => _hint.Text;

    /// <summary>What the window has asked Narrator to say, in order, for the tests.</summary>
    internal IReadOnlyList<string> Announced => _announced;

    /// <summary>The colours the window wears now, for the tests.</summary>
    internal SetupTheme ThemeShown => _theme;

    /// <summary>The eyebrow as drawn and as Narrator reads it, for the tests.</summary>
    internal (string Drawn, string Spoken) Eyebrow => (_eyebrow.Text, _eyebrow.AccessibleName ?? "");

    /// <summary>How many of the steps' segments are filled, for the tests.</summary>
    internal int ProgressFilled => _progressFilled;

    /// <summary>
    /// Every control the step on show shows, for the tests' contrast, typeface and layout audits: decided from the step, as the window decides
    /// it, never from a control's Visible, which is false for everything in a window not yet on the screen.
    /// </summary>
    internal IReadOnlyList<Control> ControlsShown => Showing(Drawn);

    /// <summary>The code's cells, for the tests.</summary>
    internal CodeCells Cells => _cells;

    /// <summary>The school's short name, for the tests.</summary>
    internal TextBox SchoolField => _school.Box;

    /// <summary>The notice's box, for the tests that scroll it.</summary>
    internal RichTextBox NoticeDocument => _notice;

    /// <summary>The column, for the tests that scroll it.</summary>
    internal Panel ColumnShown => _column;

    /// <summary>The control the keyboard is on, or null for none, for the tests.</summary>
    internal Control? KeyboardOn => ActiveControl;

    /// <summary>The fields, for the tests.</summary>
    internal (TextBox Name, TextBox Relationship) Fields => (_name.Box, _relationship.Box);

    /// <summary>The face each part of the window is drawn in, for the tests.</summary>
    internal IReadOnlyDictionary<string, Font> FacesShown => new Dictionary<string, Font>
    {
        ["title"] = _title.Font,
        ["lede"] = _body.Font,
        ["eyebrow"] = _eyebrow.Font,
        ["field label"] = _nameLabel.Font,
        ["field"] = _name.Box.Font,
        ["action"] = _action.Font,
        ["cells"] = _cells.Font,
        ["wordmark"] = _wordmark.Font,
        ["hint"] = _hint.Font,
        ["notice"] = _problem.Words.Font,
        ["document"] = _notice.Font,
        ["refusal"] = _refusal.Font,
    };

    /// <summary>The window's colours, for the tests.</summary>
    internal SetupColours ColoursShown => _colours;

    /// <summary>
    /// Where each control the step shows is laid out, for the layout tests: in the window for the top bar and the footer, and in the column
    /// as though it were scrolled to its top for what it holds; with the column's place in the window and the height of what it holds.
    /// </summary>
    internal (List<(Control Control, Rectangle Bounds, bool InColumn)> Placed, Rectangle Column, int Content) LayoutShown()
    {
        var placed = new List<(Control, Rectangle, bool)>();
        foreach (Control control in ControlsShown)
        {
            bool inColumn = control.Parent == _column;
            Rectangle bounds = control.Bounds;
            if (inColumn)
            {
                Point offset = ColumnOffset;
                bounds.Offset(-offset.X, -offset.Y);
            }

            placed.Add((control, bounds, inColumn));
        }

        return (placed, _column.Bounds, _column.AutoScrollMinSize.Height);
    }

    /// <summary>What the last layout measured, for a failing layout test to say; worked out only when asked for.</summary>
    internal string Measures
    {
        get
        {
            (int column, Size button, int room, Size hint, bool beside, int footer) = _footerMeasured;
            return $"column {column}, button {button}, room {room}, hint {hint} {(beside ? "beside" : "over")}, footer {footer}, client {ClientSize}, "
                + $"fields side by side {SideBySide(column)}: half {(column - Px(SetupLayout.FieldGap)) / 2}, name {OneLine(_nameLabel)}, relationship {OneLine(_relationshipLabel)}";
        }
    }

    /// <summary>The least height of the notice's box at this scale and text size, for the tests.</summary>
    internal int DocumentLeast => DocumentFloor();

    /// <summary>Types into the step's fields, for the tests: the code, as a paste, or the name and relationship.</summary>
    internal void Type(string first, string? second = null)
    {
        if (_flow.Step == SetupStep.Code)
        {
            _cells.Clear();
            _cells.PasteText(first);
        }
        else
        {
            _name.Box.Text = first;
            _relationship.Box.Text = second ?? "";
        }
    }

    /// <summary>
    /// Scrolls the notice to its end as the parent would with its scroll bar, by Windows' own message, for the tests: the gate opens on what
    /// the box then reports, as it would for the parent, never because this was called.
    /// </summary>
    internal void ScrollToEnd()
    {
        _notice.Focus();
        _column.ScrollControlIntoView(_noticeFrame);
        _notice.ScrollToBottom();
    }

    /// <summary>The rectangles the gate cuts the box to, on the screen: the box, what the column shows, the window and the working area.</summary>
    internal (Rectangle Box, Rectangle Column, Rectangle Window, Rectangle Working) SeenParts() =>
        (_notice.RectangleToScreen(_notice.ClientRectangle), _column.RectangleToScreen(_column.ClientRectangle), RectangleToScreen(ClientRectangle), _workingArea?.Invoke() ?? Screen.FromControl(_notice).WorkingArea);

    /// <summary>Asks the school where setup is, then shows that step: run once the window is on the screen.</summary>
    internal async Task StartAsync()
    {
        if (Ready)
        {
            return;
        }

        _busy = true;
        string? said = await Guarded(_flow.ResumeAsync).ConfigureAwait(true);
        _busy = false;
        if (CloseIfAsked())
        {
            return;
        }

        await AfterAsync(said).ConfigureAwait(true);
        Ready = true;
    }

    /// <summary>Presses the step's action, as the parent would.</summary>
    internal async Task PressAsync()
    {
        if (_busy || !Ready)
        {
            return;
        }

        // "I have seen it" pressed within a double-click of its step appearing is the second click of the press before it: ignored, so the
        // parent is never taken to have seen a bar that had not yet been on the screen.
        if (_flow.Step == SetupStep.Indicator && _now() - _indicatorFrom < SystemInformation.DoubleClickTime)
        {
            return;
        }

        // "I have seen it" is true only of a notice that reached the screen: with none there, the press tries the preview again and finishes
        // nothing, as on the Mac (W18-S8-AC13, W35-S22-AC3).
        if (_flow.Step == SetupStep.Indicator && !_previewShown)
        {
            _previewShown = _preview(true);
            if (_previewShown)
            {
                Say("", NoticeKind.Note);
            }
            else
            {
                Say(SetupCopy.IndicatorPreviewFailed, NoticeKind.Error);
            }

            return;
        }

        _busy = true;
        _action.Enabled = false;
        string? problem = await Guarded(_flow.Step switch
        {
            SetupStep.Welcome => WelcomeAsync,
            SetupStep.Code => () => _flow.SubmitCodeAsync(_flow.FindsServer ? new NamedCode(SchoolTyped, _cells.Entry.Value).Text : _cells.Entry.Sent),
            SetupStep.Disclosure => HasNotice ? () => _flow.AcceptAsync(_name.Box.Text, _relationship.Box.Text, _readToEnd) : _flow.LoadDisclosureAsync,
            SetupStep.Browsers => () => Done(_flow.BrowsersDone),
            SetupStep.Indicator => () => _flow.ConfirmIndicatorAsync(seen: true),
            _ => () => Done(CloseItself),
        }).ConfigureAwait(true);
        _busy = false;
        if (CloseIfAsked())
        {
            return;
        }

        await AfterAsync(problem).ConfigureAwait(true);
    }

    // A close the parent asked for while the school was being asked something is made now that it has answered, whatever it said: what it
    // answered is already kept (the credential, the agreement), so nothing is lost by closing. True when the window closed.
    // The window closing itself at setup's end, which Windows reports as a user's close: never held as a parent's close is, and never said as
    // one waiting for the school (the senior review of W35's fifty-first milestone, L4).
    private void CloseItself()
    {
        _closingItself = true;
        Close();
    }

    private bool CloseIfAsked()
    {
        if (!_closeWhenAnswered || IsDisposed)
        {
            return false;
        }

        _closeWhenAnswered = false;
        Close();
        return true;
    }

    // Closed by the parent while the school is being asked something (a code redeemed, the agreement recorded): held until it has answered,
    // so a code is never spent with nothing saved (W18-S8-AC10, W35-S22-AC7), and said; a close for any other reason, as Windows' own at the
    // end of the session, is never held.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_busy && !_closingItself && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _closeWhenAnswered = true;
            Say(SetupCopy.ClosingOnceAnswered, NoticeKind.Note);
        }

        base.OnFormClosing(e);
    }

    // Made on a display at another scale from the one the computer started at: laid out again at this one's before it is seen, once Windows
    // has made the window and everything in it. Not as the window alone is made: Windows Forms then makes each part, rescaling its face from
    // the computer's scale to the display's as it does, over the faces set here, which scaled them twice.
    protected override void OnCreateControl()
    {
        base.OnCreateControl();
        ScaleToDisplay();
    }

    private void ScaleToDisplay()
    {
        if (DeviceDpi == _scaledFor)
        {
            return;
        }

        Rescale();
        MinimumSize = SizeFromClientSize(MinimumClient());
        ClientSize = OpeningClient();
        if (!Visible)
        {
            CenterToScreen();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // Windows gives the size for the new display; the window is then drawn again at that display's scale, faces and all.
        base.OnDpiChanged(e);
        Rescale();
        MinimumSize = SizeFromClientSize(MinimumClient());
    }

    // The size Windows gives for a new display is the old one scaled by the displays' ratio, which is what this window wants.
    protected override bool OnGetDpiScaledSize(int deviceDpiOld, int deviceDpiNew, ref Size desiredSize) => false;

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPaint(e);
        StepProgress.Paint(e.Graphics, _progressArea, _progressFilled, SetupCopy.TotalSteps, _colours, Px);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // The column a page at a time, when it cannot show the whole step, from anywhere but the notice, which pages itself.
        if (e.KeyCode is Keys.PageUp or Keys.PageDown && e.Modifiers == Keys.None && !_notice.Focused && _column.VerticalScroll.Visible)
        {
            int page = Math.Max(Px(40), _column.ClientSize.Height - Px(40)), now = -_column.AutoScrollPosition.Y;
            _column.AutoScrollPosition = new Point(0, Math.Max(0, now + (e.KeyCode == Keys.PageDown ? page : -page)));
            e.Handled = true;
            NoteScroll(announce: true);
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);

        // A screen reader started while the notice is on the screen opens its accept, as one running from the start does.
        if (m.Msg == SettingChange)
        {
            NoteScroll(announce: true);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _fonts.Dispose();
        }
    }

    private static Task<string?> Done(Action next)
    {
        next();
        return Task.FromResult<string?>(null);
    }

    // On from the welcome: to the code, or, when a credential is kept (the school could not be asked), the school asked again.
    private async Task<string?> WelcomeAsync()
    {
        if (_flow.Begin())
        {
            return null;
        }

        // Asked again: a credential the server has now said twice it does not know is forgotten, and the parent goes on to the code.
        string? said = await _flow.ResumeAsync().ConfigureAwait(true);
        if (_flow.Step == SetupStep.Welcome && _flow.Begin())
        {
            return null;
        }

        return said ?? (_flow.Step == SetupStep.Welcome ? SetupCopy.ForAnswer(DeviceAnswer.Unreachable) : null);
    }

    // Whatever a step meets, the window stays usable: an answer nobody foresaw is a sentence, never a dead button.
    private static async Task<string?> Guarded(Func<Task<string?>> step)
    {
        try
        {
            return await step().ConfigureAwait(true);
        }
#pragma warning disable CA1031 // The parent is told something went wrong and can try again; nothing is half done by a step that threw.
        catch (Exception)
#pragma warning restore CA1031
        {
            return SetupCopy.ForAnswer(DeviceAnswer.Failed);
        }
    }

    // The browsers registered off this window's thread the first time their step is reached, then the step drawn and its sentence said.
    private async Task AfterAsync(string? problem)
    {
        if (IsDisposed)
        {
            return;
        }

        if (_flow.Step == SetupStep.Browsers && _flow.Browsers.Count == 0)
        {
            try
            {
                await Task.Run(_flow.AddToBrowsers).ConfigureAwait(true);
            }
#pragma warning disable CA1031 // A registration that fails leaves every browser said as not reached, which the step shows.
            catch (Exception)
#pragma warning restore CA1031
            {
                problem ??= SetupCopy.ForAnswer(DeviceAnswer.Failed);
            }
        }

        if (IsDisposed)
        {
            return;
        }

        Render();
        if (problem is not null)
        {
            Say(problem, problem == SetupCopy.Waiting ? NoticeKind.Note : NoticeKind.Error);
        }
    }

    // A sentence under what it is about, scrolled into view when the column scrolls.
    private void Say(string text, NoticeKind kind)
    {
        _problem.Say(text, kind, ColumnWidth);
        Display(Drawn);
        Arrange();
        if (_problem.Showing)
        {
            _column.ScrollControlIntoView(_problem);
        }
    }

    // Each step drawn afresh from the flow: its colours, its eyebrow, title and lede, its fields and its one action.
    private void Render()
    {
        _drawing = true;
        try
        {
            Draw();
        }
        finally
        {
            _drawing = false;
        }
    }

    private void Draw()
    {
        SetupStep step = _flow.Step;
        bool changed = _drawn != step;
        _drawn = step;

        // A new step starts at the column's top, whatever the step before had scrolled to.
        if (changed && _column.IsHandleCreated)
        {
            _column.AutoScrollPosition = Point.Empty;
        }

        _theme = SetupTheme.For(step, _cached, _colours.HighContrast);
        _wordmark.Theme = _theme;
        _action.Theme = _theme;
        _problem.Theme = _theme;
        _problem.Say("", NoticeKind.Note, ColumnWidth);
        _action.Enabled = true;
        _action.AccessibleDescription = null;
        bool previewed = _preview(step == SetupStep.Indicator);
        _previewShown = step == SetupStep.Indicator && previewed;
        if (changed)
        {
            _refusal.Say("");
            if (step == SetupStep.Code)
            {
                // A code from an earlier visit to this step is spent or was refused: the cells start empty, and the school is the one found.
                _cells.Clear();
                PutSchool(_flow.School ?? "");
            }
        }

        switch (step)
        {
            case SetupStep.Welcome:
                Present(step, SetupCopy.WelcomeTitle, SetupCopy.WelcomeBody, "Begin");
                break;
            case SetupStep.Code:
                Present(step, SetupCopy.CodeTitle, _flow.FindsServer ? SetupCopy.CodeBodyWithSchool : SetupCopy.CodeBody, "Continue");
                _action.Enabled = CodeReady;
                break;
            case SetupStep.Disclosure:
                Present(step, SetupCopy.DisclosureTitle, SetupCopy.DisclosureBody, HasNotice ? SetupCopy.AcceptButton : "Show the notice again");
                string text = _flow.Shown?.Text ?? "";
                if (_noticeGiven != text)
                {
                    // A notice fetched again starts at its top and must be read to its end again: the gate is shut before the box is
                    // touched. What was given is kept, not read back from the box, which hands back its line endings changed.
                    _noticeGiven = text;
                    _noticeShown = Displayable(text);
                    _readToEnd = null;
                    _assisted = false;
                    _hint.Text = "";
                    _noticeFresh = true;
                    Quietly(() =>
                    {
                        _notice.Font = DocumentFace(_noticeShown);
                        _notice.Text = _noticeShown;
                    });
                    Settle();
                }

                break;
            case SetupStep.Browsers:
                Present(step, SetupCopy.BrowsersTitle, SetupCopy.BrowsersBody, "Continue");
                _browsers.Text = string.Join(Environment.NewLine + Environment.NewLine, SetupCopy.BrowserParagraphs(_flow.Browsers));
                break;
            case SetupStep.Indicator:
                Present(step, SetupCopy.IndicatorTitle, SetupCopy.IndicatorBody, SetupCopy.SeenButton);
                if (changed)
                {
                    _indicatorFrom = _now();
                }

                // A notice that could not be drawn is said, so the parent is not asked about a notice that is not there.
                if (!_previewShown)
                {
                    _problem.Say(SetupCopy.IndicatorPreviewFailed, NoticeKind.Error, ColumnWidth);
                }

                break;
            default:
                Present(step, SetupCopy.DoneTitle, SetupCopy.DoneBody, "Close");
                break;
        }

        Display(step);
        Arrange();
        if (step == SetupStep.Disclosure)
        {
            NoteScroll(announce: false);
        }

        // Where the keyboard starts (W18-S8-AC12, as the macOS agent's): the cells, so a parent can paste at once; the notice, so Space and the
        // arrows scroll it, or, when the step is drawn again after something the parent pressed, the first field still empty, since the notice
        // is read by then, or with both filled the action, to try again; on the indicator's step nowhere, since "I have seen it" completes
        // setup; elsewhere the action. Return presses the action on every step but the indicator's.
        AcceptButton = step == SetupStep.Indicator ? null : _action;
        Control? first = step switch
        {
            // The school first, where it is asked for and not yet known; either takes the whole code as a paste.
            SetupStep.Code => _flow.FindsServer && SchoolTyped.Length == 0 ? _school.Box : _cells,
            SetupStep.Disclosure => changed ? _notice : (Control?)FirstEmpty() ?? (_action.Enabled ? _action : _notice),
            SetupStep.Indicator => null,
            _ => _action,
        };
        if (first is null)
        {
            ActiveControl = null;
        }
        else if (first.CanFocus)
        {
            first.Focus();
        }

        // The column put back at its top again once the keyboard has its place: the step before's controls going moved the keyboard to
        // whatever came next in the column, and Windows scrolled the column to show it, on a window too short to show it at once. Then moved
        // only as far as shows where the keyboard starts, when that is in the column.
        if (changed && _column.IsHandleCreated)
        {
            _column.AutoScrollPosition = Point.Empty;
            if (first is not null && _column.Contains(first))
            {
                _column.ScrollControlIntoView(first == _notice ? _noticeFrame : first);
            }
        }

        // Narrator is told where the parent now is, once a step, in the words already on the screen.
        if (changed)
        {
            Announce($"{SetupCopy.SpokenEyebrow(step)}. {_title.Text}", this);
        }
    }

    private void Present(SetupStep step, string title, string body, string action)
    {
        IReadOnlyList<string> eyebrow = SetupCopy.Eyebrow(step);
        _eyebrow.Text = string.Join("  //  ", eyebrow.Select(part => part.ToUpperInvariant()));
        _eyebrow.AccessibleName = SetupCopy.SpokenEyebrow(step);
        _progressFilled = step == SetupStep.Done ? SetupCopy.TotalSteps : (int)step + 1;
        _title.Text = title;
        _body.Text = body;
        _action.Text = action;
        AccessibleDescription = title;
        Invalidate(_progressArea);
    }

    // Which of the steps' own controls are on the window: decided from the step alone, in the constructor too, so a window still waiting for
    // the school shows the welcome and nothing of any other step.
    private void Display(SetupStep step)
    {
        bool code = step == SetupStep.Code, disclosure = step == SetupStep.Disclosure;
        _schoolLabel.Visible = code && _flow.FindsServer;
        _school.Visible = code && _flow.FindsServer;
        _codeLabel.Visible = code;
        _cells.Visible = code;
        _refusal.Visible = code && _refusal.Showing;
        foreach (Control control in new Control[] { _noticeFrame, _nameLabel, _name, _relationshipLabel, _relationship })
        {
            control.Visible = disclosure;
        }

        _hint.Visible = disclosure && _hint.Text.Length > 0;
        _browsers.Visible = step == SetupStep.Browsers;
        _problem.Visible = _problem.Showing;
    }

    private TextBox? FirstEmpty() =>
        string.IsNullOrWhiteSpace(_name.Box.Text) ? _name.Box : string.IsNullOrWhiteSpace(_relationship.Box.Text) ? _relationship.Box : null;

    private bool HasNotice => _flow.Shown is { } shown && !string.IsNullOrWhiteSpace(shown.Text) && _noticeWhole;

    // What Narrator is asked to say, and kept for the tests; said only by a window Windows has made.
    private void Announce(string text, Control from)
    {
        _announced.Add(text);
        if (from.IsHandleCreated)
        {
            _ = from.AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, text);
        }
    }

    // A refusal under the cells, scrolled into view when the column scrolls.
    private void Refuse(string said)
    {
        _refusal.Say(said);
        Display(Drawn);
        Arrange();
        _column.ScrollControlIntoView(_refusal);
    }

    // The code's cells changed: Continue opens on a whole code and nothing else, and a refusal goes once typing carries on (a keystroke refused
    // again says it again, straight after).
    private void CodeChanged()
    {
        if (Drawn != SetupStep.Code || _busy)
        {
            return;
        }

        // The whole code was pasted into the cells: its first part is the school.
        if (_flow.FindsServer && _cells.Entry.School is { } school && school != SchoolTyped)
        {
            PutSchool(school);
        }

        _action.Enabled = CodeReady;
        if (_refusal.Showing)
        {
            _refusal.Say("");
            Display(Drawn);
            Arrange();
        }
    }

    // The school's short name as it was typed, in small letters and with nothing round it: a phone or a person may put a capital in front.
    private string SchoolTyped => _school.Box.Text.Trim().ToLowerInvariant();

    // A whole code and, where the school is asked for, a name that a school can have.
    private bool CodeReady => _cells.Entry.Complete && (!_flow.FindsServer || ServerCard.IsShortName(SchoolTyped));

    // The school's field filled by setup, not by the parent.
    private void PutSchool(string school)
    {
        _schoolBySetup = true;
        try
        {
            _school.Box.Text = school;
        }
        finally
        {
            _schoolBySetup = false;
        }
    }

    // The school's field changed by the parent. The whole code, pasted here or typed out: its last part goes to the cells. Any other name
    // takes the place of one that came with a paste.
    private void SchoolChanged()
    {
        if (_schoolBySetup || Drawn != SetupStep.Code || _busy)
        {
            return;
        }

        if (NamedCode.TryRead(_school.Box.Text, out NamedCode? named))
        {
            PutSchool(named.School);
            _cells.PasteText(named.Text);
        }
        else
        {
            _cells.Entry.ForgetSchool();
        }

        _action.Enabled = CodeReady;
    }

    // Opens the notice's accept once its last line has been on the screen, or for a person whose screen reader is running; never closes it,
    // so a parent who scrolls back to read a line again has not un-read the notice. The version read is what the acceptance sends. Said once
    // when it opens, in words true of the way it opened, except on the first look, where a notice that fits was never closed.
    private void NoteScroll(bool announce)
    {
        if (Drawn != SetupStep.Disclosure || _flow.Shown is not { } shown || !HasNotice || _busy || _action is null || _quiet > 0)
        {
            return;
        }

        bool opened = false;
        if (_readToEnd != shown.Version)
        {
            if (_screenReader())
            {
                (_readToEnd, _assisted, opened) = (shown.Version, true, true);
            }
            else if (EndOnScreen())
            {
                (_readToEnd, _assisted, opened) = (shown.Version, false, true);
            }
        }

        bool open = _readToEnd == shown.Version;
        _action.Enabled = open;
        string hint = !open ? SetupCopy.ScrollToEnd : _assisted ? SetupCopy.AcceptAvailableAssistive : "";
        _action.AccessibleDescription = hint.Length > 0 ? hint : null;
        if (_hint.Text != hint)
        {
            _hint.Text = hint;
            Display(Drawn);
            Arrange();
        }

        // Never while the step is being drawn: laying the box out raises its own events before the first look, and a notice that opens as it is
        // drawn was never closed.
        if (opened && announce && !_drawing)
        {
            Announce(_assisted ? SetupCopy.AcceptAvailableAssistive : SetupCopy.AcceptAvailable, _action);
        }
    }

    // The notice's last line on the screen: its middle inside the box, what the column shows, the window and the display's working area, with
    // two of the notice's lines showing at least, so a sliver at the window's edge counts for nothing.
    private bool EndOnScreen()
    {
        // A box zoomed out (by another program, since the box refuses Ctrl with the wheel) shows a whole notice in a strip nobody can read.
        if (_notice.TextLength == 0 || !_notice.IsHandleCreated || !_notice.Visible || Math.Abs(_notice.ZoomFactor - 1f) > 0.001f)
        {
            return false;
        }

        Point last = _notice.PointToScreen(_notice.GetPositionFromCharIndex(_notice.TextLength - 1));
        (Rectangle box, Rectangle column, Rectangle window, Rectangle working) = SeenParts();
        return LastLineSeen(box, column, window, working, last, DocumentLine);
    }

    /// <summary>
    /// Whether a notice's last character, whose top left is at <paramref name="last"/> on a line <paramref name="line"/> high, has been on the
    /// screen: what is seen of the box is the box cut to what the column shows, the window and the display's working area (all on the screen);
    /// that must be two lines high and half the box wide at least, and the last character inside it, its line's middle and its own left edge.
    /// </summary>
    internal static bool LastLineSeen(Rectangle box, Rectangle column, Rectangle window, Rectangle working, Point last, int line)
    {
        Rectangle seen = box;
        seen.Intersect(column);
        seen.Intersect(window);
        seen.Intersect(working);
        if (seen.Height < 2 * line || seen.Width < box.Width / 2)
        {
            return false;
        }

        int middle = last.Y + (line / 2);
        return middle >= seen.Top && middle <= seen.Bottom && last.X >= seen.Left && last.X <= seen.Right;
    }

    // What a step shows: the page's furniture always, the step's own controls and the problem box while it holds words.
    private List<Control> Showing(SetupStep step)
    {
        var shown = new List<Control> { _wordmark, _topRule, _eyebrow, _title, _body, _footerRule, _action };
        switch (step)
        {
            case SetupStep.Code:
                if (_flow.FindsServer)
                {
                    shown.AddRange([_schoolLabel, _school]);
                }

                shown.AddRange([_codeLabel, _cells]);
                if (_refusal.Showing)
                {
                    shown.Add(_refusal);
                }

                break;
            case SetupStep.Disclosure:
                shown.AddRange([_noticeFrame, _nameLabel, _name, _relationshipLabel, _relationship]);
                if (_hint.Text.Length > 0)
                {
                    shown.Add(_hint);
                }

                break;
            case SetupStep.Browsers:
                shown.Add(_browsers);
                break;
        }

        if (_problem.Showing)
        {
            shown.Add(_problem);
        }

        return shown;
    }

    private int Px(int logical) => LogicalToDeviceUnits(logical);

    private int ColumnWidth => Math.Max(Px(160), ClientSize.Width - (Px(SetupLayout.Margin) * 2));

    private int DocumentLine => TextRenderer.MeasureText("Ag", _notice.Font, Size.Empty, TextFormatFlags.NoPadding).Height;

    // The notice's box is never shorter than the Mac's 140 or four of its lines, and never so short that two lines do not show.
    private int DocumentFloor() => Math.Max(Px(SetupLayout.DocumentFloor), (4 * DocumentLine) + (2 * Px(SetupLayout.DocumentPad)));

    private int Readable() => (2 * DocumentLine) + (2 * Px(SetupLayout.DocumentPad)) + Px(4);

    private Font DocumentFace(string text) => Typefaces.Covers(_fonts.Document, text) ? _fonts.Document : _fonts.DocumentFallback;

    /// <summary>
    /// A section heading in the notice, as the macOS agent judges one from the text itself: a paragraph of one line, every letter a capital,
    /// eighty characters at most. A mistake is cosmetic and bounded: a paragraph taken for a heading is set in the mono face, no word moved.
    /// </summary>
    internal static bool IsHeading(string paragraph)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        char[] letters = [.. paragraph.Where(char.IsLetter)];
        return letters.Length > 0 && letters.All(letter => char.ToUpperInvariant(letter) == letter) && !paragraph.Contains((char)10, StringComparison.Ordinal) && paragraph.Length <= 80;
    }

    // The notice's section headings set as the Mac sets them, in the mono face, bold and muted, where the mono has every letter of the heading;
    // the rest stays in the document's face. Read from the box's own text, whose line breaks are single characters whatever was given. Each
    // heading is selected to be styled, which moves the box, so the gate does not look meanwhile and the box is put back where it was.
    private void StyleHeadings()
    {
        if (!_notice.IsHandleCreated || _notice.TextLength == 0)
        {
            return;
        }

        Quietly(() =>
        {
            Point at = _notice.ScrollPosition;
            int selected = _notice.SelectionStart, selectedLength = _notice.SelectionLength;
            string shown = _notice.Text, gap = new((char)10, 2);
            int start = 0;
            foreach (string paragraph in shown.Split(gap))
            {
                if (IsHeading(paragraph) && Typefaces.Covers(_fonts.DataLabel, paragraph))
                {
                    _notice.Select(start, paragraph.Length);
                    _notice.SelectionFont = _fonts.DataLabel;
                    _notice.SelectionColor = _colours.Muted;
                }

                start += paragraph.Length + gap.Length;
            }

            _notice.Select(selected, selectedLength);
            _notice.ScrollPosition = at;
        });
    }

    // The box, once Windows has made it, made ready to be read: its headings styled; a new notice at its top; whether it holds the whole
    // notice; and then the gate looks once at where the box has come to rest.
    private void Settle()
    {
        if (!_notice.IsHandleCreated || IsDisposed)
        {
            return;
        }

        StyleHeadings();
        if (_noticeFresh)
        {
            _noticeFresh = false;
            Quietly(() =>
            {
                _notice.Select(0, 0);
                _notice.ScrollPosition = Point.Empty;
            });
        }

        // A box that does not hold the whole notice cannot have it accepted: the gate stays shut, the parent is told, and the one thing left
        // to press fetches the notice again.
        bool whole = Whole(_noticeShown, _notice.Text);
        if (whole != _noticeWhole)
        {
            _noticeWhole = whole;
            if (_flow.Step == SetupStep.Disclosure)
            {
                _action.Text = whole ? SetupCopy.AcceptButton : "Show the notice again";
                _action.Enabled = !whole;
                if (!whole)
                {
                    Say(SetupCopy.NoticeNotShown, NoticeKind.Error);
                }
            }
        }

        NoteScroll(announce: false);
    }

    // The box moved by the window itself (its text set, its headings styled, its faces made again): the gate does not look while it moves,
    // since a scroll nobody made shows nobody the notice.
    private void Quietly(Action move)
    {
        _quiet++;
        try
        {
            move();
        }
        finally
        {
            _quiet--;
        }
    }

    /// <summary>
    /// The notice as the box can show it whole: a control character other than a line's end or a tab ends Windows' rich text box's text
    /// where it stands, so a NUL in the school's own words would hide every clause after it; a direction override or isolate reorders
    /// what is read; and half of a character is no character. None of those is shown; the words, and the version the acceptance names,
    /// are the server's.
    /// </summary>
    internal static string Displayable(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var kept = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                kept.Append(c).Append(text[++i]);
                continue;
            }

            bool lineOrTab = c is (char)9 or (char)10 or (char)13;
            bool reorders = c is (>= (char)0x202A and <= (char)0x202E) or (>= (char)0x2066 and <= (char)0x2069);
            if ((char.IsControl(c) && !lineOrTab) || reorders || char.IsSurrogate(c))
            {
                continue;
            }

            kept.Append(c);
        }

        return kept.ToString();
    }

    /// <summary>Whether the box holds the whole of what it was given, line endings aside, which the box changes as it pleases.</summary>
    internal static bool Whole(string given, string held)
    {
        ArgumentNullException.ThrowIfNull(given);
        ArgumentNullException.ThrowIfNull(held);
        static string Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return Lines(given) == Lines(held);
    }

    // The window's size when it opens: the design's, grown with Windows' text size up to half as large again, never beyond the working area
    // of the display it opens on.
    private Size OpeningClient()
    {
        float grow = Math.Clamp(_percent / 100f, 1f, 1.5f);
        return Within(new Size(Px((int)(SetupLayout.WindowSize.Width * grow)), Px((int)(SetupLayout.WindowSize.Height * grow))));
    }

    // The smallest the window may be made: the Mac's 600 by 560, grown with Windows' text size as the opening size is, so a larger text never
    // leaves the column too little room for the notice; never beyond the working area.
    private Size MinimumClient()
    {
        float grow = Math.Clamp(_percent / 100f, 1f, 1.5f);
        return Within(new Size(Px((int)(SetupLayout.MinimumSize.Width * grow)), Px((int)(SetupLayout.MinimumSize.Height * grow))));
    }

    /// <summary>The client size the window opens at on its display, and the smallest it may be made there, for the tests.</summary>
    internal (Size Opening, Size Smallest) SizesShown => (OpeningClient(), MinimumClient());

    /// <summary>
    /// The window laid out at <paramref name="client"/>, for the tests. Windows Forms never makes a window larger than the display of the
    /// computer running them, nor its smallest size larger than that display's working area (CI's display is 1,024 by 768), whatever display
    /// the window was given; this lays a window given a larger display out at the size it has there, where Windows makes it that size.
    /// </summary>
    internal void LayOutAt(Size client)
    {
        Size frame = SizeFromClientSize(Size.Empty);
        UpdateBounds(Left, Top, client.Width + frame.Width, client.Height + frame.Height, client.Width, client.Height);
    }

    // A client size whose window, frame included, fits the working area of the display it is on, or opens on.
    private Size Within(Size client) =>
        Within(client, _workingArea?.Invoke() ?? (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.FromPoint(Cursor.Position)).WorkingArea, SizeFromClientSize(Size.Empty), Px(320));

    /// <summary>
    /// <paramref name="client"/> cut so the window, its <paramref name="frame"/> included, fits <paramref name="working"/>; never below
    /// <paramref name="floor"/> either way, so a window on a tiny display is still a window.
    /// </summary>
    internal static Size Within(Size client, Rectangle working, Size frame, int floor) => new(
        Math.Min(client.Width, Math.Max(floor, working.Width - frame.Width)),
        Math.Min(client.Height, Math.Max(floor, working.Height - frame.Height)));

    // The faces made again for the display's scale, and everything laid out again with them.
    private void Rescale()
    {
        Fonts old = _fonts;
        _fonts = new Fonts(_typefaces, _percent, Scaling.FontFactor(DeviceDpi, _systemDpi));
        _scaledFor = DeviceDpi;
        Font = _fonts.Lede;
        _wordmark.Font = _fonts.Wordmark;
        _eyebrow.Font = _fonts.Eyebrow;
        _title.Font = _fonts.Title;
        _title.LineHeight = Px(34 * _percent / 100);
        _body.Font = _fonts.Lede;
        _codeLabel.Font = _fonts.DataLabel;
        _schoolLabel.Font = _fonts.DataLabel;
        _school.Box.Font = _fonts.Field;
        _cells.Font = _fonts.Cells;
        _refusal.Font = _fonts.Notice;
        _refusal.Mono = _fonts.NoticeMono;
        Quietly(() =>
        {
            // The parent's place kept: the first character they could see at the top is at the top again in the new faces.
            int first = _notice.IsHandleCreated ? _notice.GetCharIndexFromPosition(Point.Empty) : 0;
            _notice.Font = DocumentFace(_noticeShown);
            StyleHeadings();
            if (_notice.IsHandleCreated)
            {
                _notice.ScrollPosition = new Point(0, _notice.GetPositionFromCharIndex(first).Y - _notice.GetPositionFromCharIndex(0).Y);
            }
        });
        _nameLabel.Font = _fonts.DataLabel;
        _name.Box.Font = _fonts.Field;
        _relationshipLabel.Font = _fonts.DataLabel;
        _relationship.Box.Font = _fonts.Field;
        _browsers.Font = _fonts.Notice;
        _hint.Font = _fonts.Hint;
        _problem.Words.Font = _fonts.Notice;
        _action.Font = _fonts.Button;
        old.Dispose();
        Arrange();
    }

    // Everything placed as the macOS agent's constraints place it: the top bar and its rule; the footer with its rule, the one action and, on
    // the notice's step, the hint beside it, or over it when there is no room beside; and between the rules the column of eyebrow, title,
    // lede and the step's own controls, which scrolls when the step cannot fit and where the notice's document takes what is left.
    private void Arrange()
    {
        if (_action is null)
        {
            return;
        }

        // Placing the notice's box resizes it, which can open its accept and change the hint, which asks for the window to be laid out again
        // in the middle of this layout: that request waits for this one to finish, and then it is laid out again from the start, so a layout
        // never finishes with numbers an inner one has already changed. The hint changes once at most, so twice more is plenty.
        if (_arranging)
        {
            _arrangeAgain = true;
            return;
        }

        _arranging = true;
        try
        {
            int passes = 0;
            do
            {
                _arrangeAgain = false;
                ArrangeOnce();
            }
            while (_arrangeAgain && ++passes < 3);
        }
        finally
        {
            _arranging = false;
        }
    }

    private void ArrangeOnce()
    {
        SetupStep step = Drawn;
        bool hinting = step == SetupStep.Disclosure && _hint.Text.Length > 0;
        int width = ClientSize.Width, height = ClientSize.Height, margin = Px(SetupLayout.Margin), column = ColumnWidth;
        _wordmark.Size = _wordmark.GetPreferredSize(Size.Empty);
        int top = Math.Max(Px(SetupLayout.TopBarHeight), _wordmark.Height + Px(16));
        _wordmark.Location = new Point(margin, Math.Max(0, (top - _wordmark.Height) / 2));
        Size progress = StepProgress.Measure(SetupCopy.TotalSteps, Px);
        _progressArea = new Rectangle(width - margin - progress.Width, (top - progress.Height) / 2, progress.Width, progress.Height);
        _topRule.SetBounds(0, top, width, 1);

        _action.MaximumWidth = column;
        Size button = _action.GetPreferredSize(Size.Empty);
        int gap = Px(SetupLayout.FooterGap), room = column - button.Width - gap;
        // Beside the action as on the Mac, unless the hint would be so narrow there that the footer took more of the window than with the hint
        // over the action, which a large text size can make it.
        Size hint = Size.Empty;
        bool beside = true;
        if (hinting)
        {
            Size over = Measured(_hint, column);
            Size by = room >= Px(SetupLayout.HintNarrowest) ? Measured(_hint, Math.Min(room, Px(SetupLayout.HintMeasure * _percent / 100))) : Size.Empty;
            beside = by != Size.Empty && Math.Max(button.Height, by.Height) <= over.Height + gap + button.Height;
            hint = beside ? by : over;
        }

        int content = !hinting ? button.Height : beside ? Math.Max(button.Height, hint.Height) : hint.Height + gap + button.Height;
        int footer = Math.Max(Px(SetupLayout.FooterHeight), content + Px(SetupLayout.FooterHeight - SetupLayout.ControlHeight));
        _footerMeasured = (column, button, room, hint, beside, footer);
        int footerTop = height - footer;
        _footerRule.SetBounds(0, footerTop, width, 1);
        if (hinting && !beside)
        {
            int start = footerTop + ((footer - content) / 2);
            _hint.SetBounds(margin, start, hint.Width, hint.Height);
            _action.SetBounds(margin, start + hint.Height + gap, button.Width, button.Height);
        }
        else
        {
            _action.SetBounds(margin, footerTop + ((footer - button.Height) / 2), button.Width, button.Height);
            if (hinting)
            {
                _hint.SetBounds(margin + button.Width + gap, footerTop + ((footer - hint.Height) / 2), hint.Width, hint.Height);
            }
        }

        _column.SetBounds(0, top + 1, width, Math.Max(0, footerTop - top - 1));
        LayOutColumn(step, column, margin);
        Invalidate(new Rectangle(0, 0, width, top));
    }

    // How far the column is scrolled, as what it holds is shifted, down and (though it never scrolls sideways, its contents can still be offset
    // when the window narrows) across. Windows Forms moves a scrolled column's controls only once Windows has made them; before then the column
    // is laid out from its top.
    private Point ColumnOffset => _column.IsHandleCreated ? _column.AutoScrollPosition : Point.Empty;

    // The step on the screen, which layout follows: the flow's own changes on another thread while the school is asked, before it is drawn.
    private SetupStep Drawn => _drawn ?? SetupStep.Welcome;

    // The column, from its top; what it holds placed where it would be were the column at its top, then shifted by how far it is scrolled.
    private void LayOutColumn(SetupStep step, int column, int margin)
    {
        Point offset = ColumnOffset;
        int shift = offset.Y, viewport = _column.ClientSize.Height, after = Px(SetupLayout.AfterThing);
        int Place(Control control, int y, int x, int w, int h)
        {
            control.SetBounds(x + offset.X, y + shift, w, h);
            return y + h;
        }

        int Words(FlushLabel label, int y, int w) => Place(label, y, margin, w, Measured(label, w).Height);

        int y = Px(SetupLayout.ColumnTop);
        y = Words(_eyebrow, y, column) + Px(SetupLayout.AfterEyebrow);
        y = Words(_title, y, column) + Px(SetupLayout.AfterTitle);
        y = Words(_body, y, Math.Min(column, Px(SetupLayout.LedeMeasure * _percent / 100))) + Px(SetupLayout.AfterLede);
        int problem = 0;
        if (_problem.Showing)
        {
            _problem.Rewrap(column);
            problem = _problem.Height + after;
        }

        switch (step)
        {
            case SetupStep.Code:
                if (_flow.FindsServer)
                {
                    y = Words(_schoolLabel, y, column) + Px(SetupLayout.LabelGap);
                    y = Place(_school, y, margin, column, Math.Max(Px(SetupLayout.ControlHeight), _school.Box.PreferredHeight + Px(12))) + after;
                }

                y = Words(_codeLabel, y, column) + Px(SetupLayout.LabelGap);
                _cells.Fit(column);
                y = Place(_cells, y, margin, _cells.Width, _cells.Height) + after;
                if (_refusal.Showing)
                {
                    y = Place(_refusal, y, margin, column, _refusal.HeightFor(column)) + after;
                }

                break;
            case SetupStep.Disclosure:
                // The document takes what the fields, any sentence and the floor leave: never more than the column shows at once, so the whole
                // box can be on the screen together, and never less than its floor where the column has room for it.
                int below = after + PlaceFields(0, column, margin + offset.X, shift, place: false) + problem + Px(SetupLayout.ColumnFloor);
                int frame = Math.Min(Math.Max(DocumentFloor(), viewport - y - below), Math.Max(Readable(), viewport - Px(8)));
                y = Place(_noticeFrame, y, margin, column, frame) + after;
                y = PlaceFields(y, column, margin + offset.X, shift, place: true) + after;
                break;
            case SetupStep.Browsers:
                y = Words(_browsers, y, column) + after;
                break;
        }

        if (_problem.Showing)
        {
            y = Place(_problem, y, margin, column, _problem.Height) + after;
        }

        _column.AutoScrollMinSize = new Size(0, y - after + Px(SetupLayout.ColumnFloor));
    }

    // The two fields, each a label over its field: side by side as on the Mac while both labels fit their half on one line, else one under the
    // other. Returns where they end; places them only when asked.
    private int PlaceFields(int y, int column, int margin, int shift, bool place)
    {
        int field = Math.Max(Px(SetupLayout.ControlHeight), _name.Box.PreferredHeight + Px(12)), labelGap = Px(SetupLayout.LabelGap);
        int gap = Px(SetupLayout.FieldGap), half = (column - gap) / 2;
        if (SideBySide(column))
        {
            int labels = Math.Max(Measured(_nameLabel, half).Height, Measured(_relationshipLabel, half).Height), other = margin + half + gap;
            if (place)
            {
                _nameLabel.SetBounds(margin, y + shift, half, labels);
                _relationshipLabel.SetBounds(other, y + shift, column - half - gap, labels);
                _name.SetBounds(margin, y + labels + labelGap + shift, half, field);
                _relationship.SetBounds(other, y + labels + labelGap + shift, column - half - gap, field);
            }

            return y + labels + labelGap + field;
        }

        int nameLabel = Measured(_nameLabel, column).Height, relationshipLabel = Measured(_relationshipLabel, column).Height;
        int relationshipTop = y + nameLabel + labelGap + field + Px(SetupLayout.AfterThing);
        if (place)
        {
            _nameLabel.SetBounds(margin, y + shift, column, nameLabel);
            _name.SetBounds(margin, y + nameLabel + labelGap + shift, column, field);
            _relationshipLabel.SetBounds(margin, relationshipTop + shift, column, relationshipLabel);
            _relationship.SetBounds(margin, relationshipTop + relationshipLabel + labelGap + shift, column, field);
        }

        return relationshipTop + relationshipLabel + labelGap + field;
    }

    // The fields side by side, as on the Mac, while each label fits its half on one line.
    private bool SideBySide(int column)
    {
        int half = (column - Px(SetupLayout.FieldGap)) / 2;
        return half >= Px(SetupLayout.HintNarrowest) && OneLine(_nameLabel) <= half && OneLine(_relationshipLabel) <= half;
    }

    private static int OneLine(Label label) =>
        TextRenderer.MeasureText(label.Text, label.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;

    private static Size Measured(Label label, int width)
    {
        if (label is FlushLabel { LineHeight: > 0 } tight)
        {
            return new Size(width, tight.HeightFor(width));
        }

        Size text = TextRenderer.MeasureText(label.Text.Length == 0 ? " " : label.Text, label.Font, new Size(width, int.MaxValue), FlushLabel.Flags);
        return new Size(width, text.Height);
    }

    private FlushLabel Words(Font font, Color colour) => new()
    {
        AutoSize = false,
        Font = font,
        ForeColor = colour,
        BackColor = _colours.Ground,
        UseMnemonic = false,
    };

    /// <summary>
    /// The website's sizes, as the macOS agent sets them in points of 1/72 inch on a display Windows counts at 96 dots an inch (so its 30 is
    /// 22.5 here), each scaled by Windows' text size and the display's scale: the title 30 bold, the lede and a field 15, a button 14 mono, the
    /// eyebrow and a field's label 11 mono bold, the code's cells 28 mono bold and the wordmark 13 mono bold. Running text (the notice, its
    /// hint, a sentence, the browsers) is 15 where the Mac sets 13 or 14: below 15 pixels Windows' text drawing rounds the sans's narrow space
    /// to two and words run together, where the Mac's fractional spacing never does.
    /// </summary>
    private sealed class Fonts : IDisposable
    {
        public Fonts(Typefaces? faces, int percent, float scale)
        {
            float Size(float macPoints) => macPoints * 0.75f * percent / 100f * scale;
            Font Sans(float size, Typefaces.Weight weight) => faces?.SansFont(Size(size), weight) ?? Typefaces.SystemSansFont(Size(size), weight);
            Font Mono(float size, Typefaces.Weight weight) => faces?.MonoFont(Size(size), weight) ?? Typefaces.SystemMonoFont(Size(size), weight);
            Title = Sans(30, Typefaces.Weight.Bold);
            Lede = Sans(15, Typefaces.Weight.Regular);
            Field = Sans(15, Typefaces.Weight.Regular);
            Notice = Sans(15, Typefaces.Weight.Regular);
            NoticeMono = Mono(15, Typefaces.Weight.Bold);
            Document = Sans(15, Typefaces.Weight.Regular);
            DocumentFallback = Typefaces.SystemSansFont(Size(15));
            Hint = Sans(15, Typefaces.Weight.Regular);
            Eyebrow = Mono(11, Typefaces.Weight.Bold);
            DataLabel = Mono(11, Typefaces.Weight.Bold);
            Button = Mono(14, Typefaces.Weight.Regular);
            Cells = Mono(28, Typefaces.Weight.Bold);
            Wordmark = Mono(13, Typefaces.Weight.Bold);
        }

        public Font Title { get; }

        public Font Lede { get; }

        public Font Field { get; }

        public Font Notice { get; }

        public Font NoticeMono { get; }

        public Font Document { get; }

        public Font DocumentFallback { get; }

        public Font Hint { get; }

        public Font Eyebrow { get; }

        public Font DataLabel { get; }

        public Font Button { get; }

        public Font Cells { get; }

        public Font Wordmark { get; }

        public void Dispose()
        {
            foreach (Font font in new[] { Title, Lede, Field, Notice, NoticeMono, Document, DocumentFallback, Hint, Eyebrow, DataLabel, Button, Cells, Wordmark })
            {
                font.Dispose();
            }
        }
    }

    /// <summary>
    /// The notice's box: Windows' rich text box, read only, which Ctrl with the wheel (or a touchpad's pinch, which Windows sends as that)
    /// cannot zoom, since a notice zoomed out shows its end in a strip nobody can read; and whose scroll position is read and set exactly,
    /// so the window can put it back where the parent left it.
    /// </summary>
    private sealed class DocumentBox : RichTextBox
    {
        private const int Wheel = 0x020A;
        private const int ControlHeld = 0x0008;
        private const int GetScroll = 0x0400 + 221;
        private const int SetScroll = 0x0400 + 222;

        /// <summary>Where the box is scrolled to, in its own pixels from the top of the notice.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Point ScrollPosition
        {
            get
            {
                Point at = Point.Empty;
                if (IsHandleCreated)
                {
                    _ = SendPoint(Handle, GetScroll, 0, ref at);
                }

                return at;
            }

            set
            {
                if (IsHandleCreated)
                {
                    _ = SendPoint(Handle, SetScroll, 0, ref value);
                }
            }
        }

        /// <summary>Scrolls to the end by Windows' own scroll message, as the box's scroll bar does.</summary>
        public void ScrollToBottom()
        {
            if (IsHandleCreated)
            {
                _ = SendWord(Handle, 0x0115, 7, 0);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Wheel && (m.WParam.ToInt64() & ControlHeld) != 0)
            {
                return;
            }

            base.WndProc(ref m);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern nint SendPoint(nint window, int message, nint wParam, ref Point point);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern nint SendWord(nint window, int message, nint wParam, nint lParam);
    }

    /// <summary>
    /// A label whose words start at its edge: Windows pads a label's text by a share of its size, which put the title a few pixels in from
    /// the eyebrow above it. Drawn and measured with the same flags, so the height laid out is the height drawn.
    /// </summary>
    private sealed class FlushLabel : Label
    {
        public const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;
        private const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        /// <summary>The distance from one line to the next when set tighter than Windows' own; nought for Windows' own.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int LineHeight { get; set; }

        /// <summary>How tall the words are at <paramref name="width"/>, each line <see cref="LineHeight"/> below the one before.</summary>
        public int HeightFor(int width)
        {
            int lines = Lines(width).Count, natural = TextRenderer.MeasureText(" ", Font, Size.Empty, Line).Height;
            return ((Math.Max(1, lines) - 1) * LineHeight) + natural;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var ground = new SolidBrush(BackColor))
            {
                e.Graphics.FillRectangle(ground, ClientRectangle);
            }

            if (LineHeight <= 0)
            {
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, BackColor, Flags);
                return;
            }

            // Each line over the ground already painted, with no box of its own: set tighter than Windows' leading, a line's box would paint
            // over the foot of the line above.
            List<string> lines = Lines(Width);
            for (int i = 0; i < lines.Count; i++)
            {
                TextRenderer.DrawText(e.Graphics, lines[i], Font, new Point(0, i * LineHeight), ForeColor, Line);
            }
        }

        // The words wrapped at spaces to fit the width, a word wider than the width on a line of its own.
        private List<string> Lines(int width)
        {
            var lines = new List<string>();
            foreach (string paragraph in Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                string current = "";
                foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    string tried = current.Length == 0 ? word : current + " " + word;
                    if (current.Length > 0 && TextRenderer.MeasureText(tried, Font, Size.Empty, Line).Width > width)
                    {
                        lines.Add(current);
                        current = word;
                    }
                    else
                    {
                        current = tried;
                    }
                }

                lines.Add(current);
            }

            return lines;
        }
    }

    /// <summary>The notice's document in a frame: an edge border, ink and heavier while it has the keyboard, as the website's field.</summary>
    private sealed class FramedBox : Panel
    {
        private readonly Control _inner;
        private readonly SetupColours _colours;

        public FramedBox(Control inner, SetupColours colours)
        {
            _inner = inner;
            _colours = colours;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = colours.Surface;
            Controls.Add(inner);
            inner.GotFocus += (_, _) => Invalidate();
            inner.LostFocus += (_, _) => Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int pad = LogicalToDeviceUnits(SetupLayout.DocumentPad);
            _inner.SetBounds(pad, pad, Math.Max(0, Width - (pad * 2)), Math.Max(0, Height - (pad * 2)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var brush = new SolidBrush(_colours.Surface))
            {
                e.Graphics.FillRectangle(brush, ClientRectangle);
            }

            bool focused = _inner.Focused;
            ToesigButton.Stroke(e.Graphics, ClientRectangle, focused ? _colours.Ink : _colours.Edge, LogicalToDeviceUnits(focused ? 2 : 1));
        }
    }
}
