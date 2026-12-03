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
/// school where setup is from there. The notice is the server's own text in a box the keyboard reaches; its accept opens only once its end
/// has been on the screen, and the version read is what is sent. The indicator step shows the real bar as a preview, nothing captured, and
/// takes it down when the step ends. Nothing here is stored: the flow asks the credential and the server.
/// <para>
/// It looks like the product (ADR-0086, as the macOS agent's setup window): the bone page, a top bar with the wordmark and where the parent
/// is, an eyebrow, a bold title and a muted lede in the website's typefaces, the website's controls, the code as eight cells, and the one
/// action in a footer. Before a code is redeemed the accent is the product's coral; after, the school's, from the cache the indicator draws
/// from; never as text. Under Windows' high contrast it takes Windows' colours instead.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SetupWindow : Form
{
    private const int MaxName = 200;
    private const int MaxRelationship = 100;

    private readonly SetupFlow _flow;
    private readonly Action<bool> _preview;
    private readonly Func<ThemeTokens?> _cached;
    private readonly SetupColours _colours;
    private readonly Fonts _fonts;
    private readonly WordmarkPill _wordmark;
    private readonly StepProgress _progress;
    private readonly Hairline _topRule;
    private readonly Hairline _footerRule;
    private readonly Label _eyebrow;
    private readonly FlushLabel _title;
    private readonly Label _body;
    private readonly Label _codeLabel;
    private readonly CodeCells _cells;
    private readonly Panel _noticeFrame;
    private readonly RichTextBox _notice;
    private readonly Label _nameLabel;
    private readonly ToesigField _name;
    private readonly Label _relationshipLabel;
    private readonly ToesigField _relationship;
    private readonly Label _browsers;
    private readonly Label _hint;
    private readonly NoticeBox _problem;
    private readonly ToesigButton _action;
    private SetupTheme _theme = SetupTheme.ProductDefault;
    private SetupStep? _drawn;
    private int? _readToEnd;
    private bool _busy;

    /// <param name="flow">Setup's flow, not yet resumed: the window asks the school where setup is once it is on the screen.</param>
    /// <param name="preview">Shows (true) or takes down (false) the indicator's preview, on this window's thread.</param>
    /// <param name="cached">The school's branding as the indicator's cache holds it, read once the code is redeemed.</param>
    /// <param name="log">Hears why one of the website's typefaces could not be loaded, if one could not.</param>
    public SetupWindow(SetupFlow flow, Action<bool> preview, Func<ThemeTokens?> cached, Action<string> log)
        : this(flow, preview, Typefaces.ForProcess(log), cached, IndicatorSettings.Windows)
    {
    }

    /// <summary>The window in the system's typefaces with no school's branding, for the tests of its flow.</summary>
    internal SetupWindow(SetupFlow flow, Action<bool> preview)
        : this(flow, preview, null, () => null, IndicatorSettings.Windows)
    {
    }

    /// <param name="flow">Setup's flow, not yet resumed.</param>
    /// <param name="preview">Shows or takes down the indicator's preview.</param>
    /// <param name="typefaces">The website's typefaces, or null for the system's (a face that did not load is the system's too).</param>
    /// <param name="cached">The school's branding as the indicator's cache holds it, read after the code is redeemed.</param>
    /// <param name="settings">Windows' high contrast and text size, as the indicator reads them.</param>
    internal SetupWindow(SetupFlow flow, Action<bool> preview, Typefaces? typefaces, Func<ThemeTokens?> cached, IndicatorSettings settings)
    {
        _flow = flow ?? throw new ArgumentNullException(nameof(flow));
        _preview = preview ?? throw new ArgumentNullException(nameof(preview));
        _cached = cached ?? throw new ArgumentNullException(nameof(cached));
        ArgumentNullException.ThrowIfNull(settings);
        bool highContrast = settings.HighContrast();
        _colours = SetupColours.For(highContrast);
        _theme = SetupTheme.For(SetupStep.Welcome, _cached, highContrast);
        _fonts = new Fonts(typefaces, Math.Clamp(settings.TextScale(), 100, 225));

        Text = "Toesig setup";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = _colours.Ground;
        ForeColor = _colours.Ink;
        Font = _fonts.Lede;
        ClientSize = SetupLayout.WindowSize;
        MinimumSize = SizeFromClientSize(SetupLayout.MinimumSize);

        _wordmark = new WordmarkPill(_theme, _fonts.Wordmark) { BackColor = _colours.Ground };
        _progress = new StepProgress(_colours) { BackColor = _colours.Ground };
        _topRule = new Hairline(_colours);
        _footerRule = new Hairline(_colours);
        _eyebrow = Words(_fonts.Eyebrow, _colours.Muted);
        _title = Words(_fonts.Title, _colours.Ink);
        _title.LiveSetting = AutomationLiveSetting.Polite;

        // The title is set large and short-leaded, as the website sets a heading: 34 to its 30, where Windows would leave more.
        _title.LineHeight = LogicalToDeviceUnits(34 * _fonts.Percent / 100);
        _body = Words(_fonts.Lede, _colours.Muted);
        _codeLabel = Words(_fonts.DataLabel, _colours.Muted);
        _codeLabel.Text = SetupCopy.CodeFieldLabel.ToUpperInvariant();
        _codeLabel.AccessibleName = SetupCopy.CodeFieldLabel;
        _cells = new CodeCells(_fonts.Cells, _colours) { BackColor = _colours.Ground };
        _notice = new RichTextBox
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
        _hint = Words(_fonts.Hint, _colours.Muted);
        _hint.LiveSetting = AutomationLiveSetting.Polite;
        _problem = new NoticeBox(_theme, _fonts.Notice, _colours);
        _action = new ToesigButton(ButtonKind.Primary, _theme, _fonts.Button, _colours);

        _notice.VScroll += (_, _) => NoteScroll();
        _notice.Resize += (_, _) => NoteScroll();
        _notice.KeyUp += (_, _) => NoteScroll();
        _notice.MouseWheel += (_, _) => NoteScroll();
        _cells.Changed += (_, _) => CodeChanged();
        _cells.Refused += (_, said) => Say(said, NoticeKind.Error);
        Controls.AddRange([_wordmark, _progress, _topRule, _eyebrow, _title, _body, _codeLabel, _cells, _noticeFrame, _hint, _nameLabel, _name, _relationshipLabel, _relationship, _browsers, _problem, _footerRule, _action]);
        _action.Click += async (_, _) => await PressAsync().ConfigureAwait(true);
        AcceptButton = _action;
        FormClosed += (_, _) => _preview(false);
        Shown += async (_, _) => await StartAsync().ConfigureAwait(true);
        Resize += (_, _) => Arrange();
        Show(SetupStep.Welcome, SetupCopy.WelcomeTitle, "Checking with your child's school...", "Begin");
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

    /// <summary>The action button's words, for the tests.</summary>
    internal string ActionText => _action.Text;

    /// <summary>Whether the action can be pressed now, for the tests.</summary>
    internal bool ActionEnabled => _action.Enabled;

    /// <summary>The words shown for the browsers, for the tests.</summary>
    internal string BrowsersText => _browsers.Text;

    /// <summary>The line under the notice saying why its accept is still closed, for the tests.</summary>
    internal string Hint => _hint.Text;

    /// <summary>The colours the window wears now, for the tests.</summary>
    internal SetupTheme ThemeShown => _theme;

    /// <summary>The eyebrow as drawn and as Narrator reads it, for the tests.</summary>
    internal (string Drawn, string Spoken) Eyebrow => (_eyebrow.Text, _eyebrow.AccessibleName ?? "");

    /// <summary>
    /// Every control the step on show shows, for the tests' contrast and typeface audits: decided from the step, as the window decides it,
    /// never from a control's Visible, which is false for everything in a window not yet on the screen.
    /// </summary>
    internal IReadOnlyList<Control> ControlsShown => Showing(_flow.Step);

    /// <summary>The code's cells, for the tests.</summary>
    internal CodeCells Cells => _cells;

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
    };

    /// <summary>The window's colours, for the tests.</summary>
    internal SetupColours ColoursShown => _colours;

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

    /// <summary>Moves to the notice's end with the keyboard, for the tests, as the parent would with Ctrl+End.</summary>
    internal void ScrollToEnd()
    {
        _notice.Focus();
        _notice.SelectionStart = _notice.TextLength;
        _notice.ScrollToCaret();
        NoteScroll();
    }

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

        _busy = true;
        _action.Enabled = false;
        string? problem = await Guarded(_flow.Step switch
        {
            SetupStep.Welcome => WelcomeAsync,
            SetupStep.Code => () => _flow.SubmitCodeAsync(_cells.Entry.Value),
            SetupStep.Disclosure => _flow.Shown is null ? _flow.LoadDisclosureAsync : () => _flow.AcceptAsync(_name.Box.Text, _relationship.Box.Text, _readToEnd),
            SetupStep.Browsers => () => Done(_flow.BrowsersDone),
            SetupStep.Indicator => () => _flow.ConfirmIndicatorAsync(seen: true),
            _ => () => Done(Close),
        }).ConfigureAwait(true);
        _busy = false;
        await AfterAsync(problem).ConfigureAwait(true);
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

    private void Say(string text, NoticeKind kind)
    {
        _problem.Say(text, kind, ColumnWidth);
        Arrange();
    }

    // Each step drawn afresh from the flow: its colours, its eyebrow, title and lede, its fields and its one action.
    private void Render()
    {
        SetupStep step = _flow.Step;
        _theme = SetupTheme.For(step, _cached, _colours.HighContrast);
        _wordmark.Theme = _theme;
        _action.Theme = _theme;
        _problem.Theme = _theme;
        _problem.Say("", NoticeKind.Note, ColumnWidth);
        _action.Enabled = true;
        _preview(step == SetupStep.Indicator);
        switch (step)
        {
            case SetupStep.Welcome:
                Show(step, SetupCopy.WelcomeTitle, SetupCopy.WelcomeBody, "Begin");
                break;
            case SetupStep.Code:
                Show(step, SetupCopy.CodeTitle, SetupCopy.CodeBody, "Continue");
                _action.Enabled = _cells.Entry.Complete;
                break;
            case SetupStep.Disclosure:
                Show(step, SetupCopy.DisclosureTitle, SetupCopy.DisclosureBody, _flow.Shown is null ? "Show the notice again" : SetupCopy.AcceptButton);
                string text = _flow.Shown?.Text ?? "";
                if (_notice.Text != text)
                {
                    // A notice fetched again starts at its top and must be read to its end again.
                    _notice.Text = text;
                    _notice.SelectionStart = 0;
                    _notice.ScrollToCaret();
                    _readToEnd = null;
                }

                break;
            case SetupStep.Browsers:
                Show(step, SetupCopy.BrowsersTitle, SetupCopy.BrowsersBody, "Continue");
                _browsers.Text = string.Join(Environment.NewLine + Environment.NewLine, new[]
                {
                    string.Join(Environment.NewLine, _flow.Browsers.Where(b => b.Supported).Select(b => $"{b.Name}: {(b.Added ? "ready for Toesig's extension" : "not reached")}")),
                    SetupCopy.Firefox,
                    SetupCopy.NotAdded(_flow.Browsers) ?? "",
                }.Where(words => words.Length > 0));
                break;
            case SetupStep.Indicator:
                Show(step, SetupCopy.IndicatorTitle, SetupCopy.IndicatorBody, SetupCopy.SeenButton);
                break;
            default:
                Show(step, SetupCopy.DoneTitle, SetupCopy.DoneBody, "Close");
                break;
        }

        bool code = step == SetupStep.Code, disclosure = step == SetupStep.Disclosure;
        IReadOnlyList<Control> showing = Showing(step);
        foreach (Control control in new Control[] { _codeLabel, _cells, _noticeFrame, _hint, _nameLabel, _name, _relationshipLabel, _relationship, _browsers })
        {
            control.Visible = showing.Contains(control);
        }

        Arrange();
        if (disclosure)
        {
            NoteScroll();
        }

        // Focus moves to the new step, and Narrator is told where the parent now is, in the words already on the screen (W18-S8-AC12).
        Control first = code ? _cells : disclosure ? _notice : _action;
        if (first.CanFocus)
        {
            first.Focus();
        }

        if (_drawn != step)
        {
            _drawn = step;
            if (IsHandleCreated)
            {
                _ = AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, $"{SetupCopy.SpokenEyebrow(step)}. {_title.Text}");
            }
        }
    }

    private void Show(SetupStep step, string title, string body, string action)
    {
        IReadOnlyList<string> eyebrow = SetupCopy.Eyebrow(step);
        _eyebrow.Text = string.Join("  //  ", eyebrow.Select(part => part.ToUpperInvariant()));
        _eyebrow.AccessibleName = SetupCopy.SpokenEyebrow(step);
        _progress.Show(step == SetupStep.Done ? SetupCopy.TotalSteps : (int)step + 1, SetupCopy.TotalSteps, SetupCopy.SpokenEyebrow(step));
        _title.Text = title;
        _body.Text = body;
        _action.Text = action;
        AccessibleDescription = title;
        Arrange();
    }

    // The code's cells changed: Continue opens on a whole code and nothing else, and a refusal goes once typing carries on.
    private void CodeChanged()
    {
        if (_flow.Step != SetupStep.Code || _busy)
        {
            return;
        }

        _action.Enabled = _cells.Entry.Complete;
        if (_problem.Kind == NoticeKind.Error && IsCodeRefusal(_problem.Words.Text))
        {
            _problem.Say("", NoticeKind.Note, ColumnWidth);
            Arrange();
        }
    }

    private static bool IsCodeRefusal(string text) =>
        text == SetupCopy.CodeExcluded || text == SetupCopy.CodeTooLong || text.StartsWith("Codes never contain the character", StringComparison.Ordinal);

    // The notice counts as read once its last character has been on the screen: scrolled or moved to, or short enough to need neither.
    // The version read is what the acceptance sends.
    private void NoteScroll()
    {
        if (_flow.Step != SetupStep.Disclosure || _flow.Shown is not { } shown || _busy)
        {
            return;
        }

        if (_notice.TextLength == 0 || _notice.GetPositionFromCharIndex(Math.Max(0, _notice.TextLength - 1)).Y < _notice.ClientSize.Height - (_notice.Font.Height / 2))
        {
            _readToEnd = shown.Version;
        }

        _action.Enabled = _readToEnd == shown.Version;
        // The line under the notice says why its accept is closed, and goes once it opens; a sentence about what went wrong is the
        // problem box's, and stays until the parent has read it.
        string hint = _action.Enabled ? "" : SetupCopy.ScrollToEnd;
        if (_hint.Text != hint)
        {
            _hint.Text = hint;
            Arrange();
            if (hint.Length > 0 && _hint.IsHandleCreated)
            {
                _hint.AccessibilityObject.RaiseLiveRegionChanged();
            }
        }
    }

    // What a step shows: the page's furniture always, the step's own controls, and the problem box while it holds words.
    private List<Control> Showing(SetupStep step)
    {
        var shown = new List<Control> { _wordmark, _progress, _topRule, _eyebrow, _title, _body, _footerRule, _action };
        shown.AddRange(step switch
        {
            SetupStep.Code => [_codeLabel, _cells],
            SetupStep.Disclosure => [_noticeFrame, _hint, _nameLabel, _name, _relationshipLabel, _relationship],
            SetupStep.Browsers => [_browsers],
            _ => [],
        });
        if (_problem.Showing)
        {
            shown.Add(_problem);
        }

        return shown;
    }

    private int Px(int logical) => LogicalToDeviceUnits(logical);

    private int ColumnWidth => Math.Max(0, ClientSize.Width - (Px(SetupLayout.Margin) * 2));

    // Everything placed from the top and the bottom as the macOS agent's constraints place it: the top bar, its rule, the column of eyebrow,
    // title, lede and the step's own controls, and the footer with its rule and the one action. The notice's document takes what is left.
    private void Arrange()
    {
        if (_action is null)
        {
            return;
        }

        int width = ClientSize.Width, height = ClientSize.Height, margin = Px(SetupLayout.Margin), column = ColumnWidth;
        int top = Px(SetupLayout.TopBarHeight), footer = Px(SetupLayout.FooterHeight);
        _wordmark.Size = _wordmark.GetPreferredSize(Size.Empty);
        _wordmark.Location = new Point(margin, (top - _wordmark.Height) / 2);
        _progress.Location = new Point(width - margin - _progress.Width, (top - _progress.Height) / 2);
        _topRule.SetBounds(0, top, width, 1);
        _footerRule.SetBounds(0, height - footer, width, 1);
        Size button = _action.GetPreferredSize(Size.Empty);
        _action.SetBounds(margin, height - footer + ((footer - button.Height) / 2), button.Width, button.Height);

        // What this step shows, from the step itself: a control's Visible is false for anything in a window not yet on the screen.
        SetupStep step = _flow.Step;
        bool code = step == SetupStep.Code, disclosure = step == SetupStep.Disclosure, browsers = step == SetupStep.Browsers;
        int y = top + 1 + Px(32);
        y = Place(_eyebrow, margin, y, column) + Px(12);
        y = Place(_title, margin, y, column) + Px(12);
        y = Place(_body, margin, y, Math.Min(column, Px(SetupLayout.LedeMeasure))) + Px(24);
        int bottom = height - footer - Px(16);
        if (_problem.Showing)
        {
            _problem.Width = column;
            bottom -= _problem.Height;
            _problem.Location = new Point(margin, bottom);
            bottom -= Px(16);
        }

        if (code)
        {
            y = Place(_codeLabel, margin, y, column) + Px(8);
            _cells.Location = new Point(margin, y);
        }

        if (disclosure)
        {
            // From the bottom up: the relationship and the name, each a label over its field, then the hint, then the document takes
            // what is left, never less than 140 so a useful part of it shows beside the title.
            foreach (Control field in new Control[] { _relationship, _relationshipLabel, _name, _nameLabel })
            {
                if (field is Label label)
                {
                    label.Size = Measured(label, column);
                    bottom -= label.Height;
                    label.Location = new Point(margin, bottom);
                    bottom -= Px(field == _nameLabel ? 8 : 12);
                }
                else
                {
                    bottom -= Px(SetupLayout.ControlHeight);
                    field.SetBounds(margin, bottom, column, Px(SetupLayout.ControlHeight));
                    bottom -= Px(6);
                }
            }

            _hint.Size = Measured(_hint, column);
            bottom -= _hint.Height;
            _hint.Location = new Point(margin, bottom);
            bottom -= Px(8);
            _noticeFrame.SetBounds(margin, y, column, Math.Max(Px(140), bottom - y));
        }

        if (browsers)
        {
            Place(_browsers, margin, y, column);
        }
    }

    private static int Place(Label label, int x, int y, int width)
    {
        label.Size = Measured(label, width);
        label.Location = new Point(x, y);
        return y + label.Height;
    }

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
    /// 22.5 here), each scaled by Windows' text size: the title 30 bold, the lede 15, the eyebrow and a field's label 11 mono bold, a
    /// button 14 mono, a field 15, a notice 14, the code's cells 28 mono bold and the wordmark 13 mono bold.
    /// </summary>
    private sealed class Fonts
    {
        public Fonts(Typefaces? faces, int percent)
        {
            Percent = percent;
            float Size(float macPoints) => macPoints * 0.75f * percent / 100f;
            Font Sans(float size, Typefaces.Weight weight) => faces?.SansFont(Size(size), weight) ?? Typefaces.SystemSansFont(Size(size), weight);
            Font Mono(float size, Typefaces.Weight weight) => faces?.MonoFont(Size(size), weight) ?? Typefaces.SystemMonoFont(Size(size), weight);
            Title = Sans(30, Typefaces.Weight.Bold);
            Lede = Sans(15, Typefaces.Weight.Regular);
            Field = Sans(15, Typefaces.Weight.Regular);
            Notice = Sans(14, Typefaces.Weight.Regular);
            Document = Sans(14, Typefaces.Weight.Regular);
            Hint = Sans(13, Typefaces.Weight.Regular);
            Eyebrow = Mono(11, Typefaces.Weight.Bold);
            DataLabel = Mono(11, Typefaces.Weight.Bold);
            Button = Mono(14, Typefaces.Weight.Regular);
            Cells = Mono(28, Typefaces.Weight.Bold);
            Wordmark = Mono(13, Typefaces.Weight.Bold);
        }

        /// <summary>Windows' text size, as a percentage.</summary>
        public int Percent { get; }

        public Font Title { get; }

        public Font Lede { get; }

        public Font Field { get; }

        public Font Notice { get; }

        public Font Document { get; }

        public Font Hint { get; }

        public Font Eyebrow { get; }

        public Font DataLabel { get; }

        public Font Button { get; }

        public Font Cells { get; }

        public Font Wordmark { get; }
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
            int pad = LogicalToDeviceUnits(14);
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
