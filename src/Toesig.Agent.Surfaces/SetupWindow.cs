using System.Drawing;
using System.Runtime.Versioning;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// Setup's window (W35-S8-AC1), for the parent: one step at a time in the macOS agent's order and words, each step's action on one button,
/// a sentence when something did not go through (announced to Narrator), and no way past a step that must be true. It opens at once and
/// asks the school where setup is from there. The notice is the server's own text in a box the keyboard reaches; its accept opens only once
/// its end has been on the screen, and the version read is what is sent. The indicator step shows the real bar as a preview, nothing
/// captured, and takes it down when the step ends. Nothing here is stored: the flow asks the credential and the server.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SetupWindow : Form
{
    private readonly SetupFlow _flow;
    private readonly Action<bool> _preview;
    private readonly Label _title = new() { AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(580, 0), Padding = new Padding(0, 0, 0, 8) };
    private readonly Label _body = new() { AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(580, 0), Padding = new Padding(0, 0, 0, 8) };
    private readonly Panel _content = new() { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8) };
    private readonly Label _problem = new() { AutoSize = true, Dock = DockStyle.Bottom, MaximumSize = new Size(580, 0), ForeColor = SystemColors.HotTrack, LiveSetting = AutomationLiveSetting.Assertive, Padding = new Padding(0, 8, 0, 8) };
    private readonly Button _action = new() { Dock = DockStyle.Bottom, Height = 36 };
    private readonly Label _codeLabel = new() { AutoSize = true, Dock = DockStyle.Top, Text = SetupCopy.CodeTitle };
    private readonly TextBox _code = new() { Dock = DockStyle.Top, MaxLength = 20, Font = new Font(FontFamily.GenericMonospace, 14f), AccessibleName = SetupCopy.CodeTitle };
    private readonly RichTextBox _notice = new() { Dock = DockStyle.Fill, ReadOnly = true, TabStop = true, BorderStyle = BorderStyle.FixedSingle, AccessibleName = SetupCopy.DisclosureTitle, DetectUrls = false };
    private readonly Label _nameLabel = new() { AutoSize = true, Dock = DockStyle.Bottom, Text = SetupCopy.NameLabel };
    private readonly TextBox _name = new() { Dock = DockStyle.Bottom, MaxLength = 200, AccessibleName = SetupCopy.NameLabel };
    private readonly Label _relationshipLabel = new() { AutoSize = true, Dock = DockStyle.Bottom, Text = SetupCopy.RelationshipLabel };
    private readonly TextBox _relationship = new() { Dock = DockStyle.Bottom, MaxLength = 100, AccessibleName = SetupCopy.RelationshipLabel };
    private readonly Label _browsers = new() { AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(580, 0) };
    private int? _readToEnd;
    private bool _busy;

    /// <param name="flow">Setup's flow, not yet resumed: the window asks the school where setup is once it is on the screen.</param>
    /// <param name="preview">Shows (true) or takes down (false) the indicator's preview, on this window's thread.</param>
    public SetupWindow(SetupFlow flow, Action<bool> preview)
    {
        _flow = flow ?? throw new ArgumentNullException(nameof(flow));
        _preview = preview ?? throw new ArgumentNullException(nameof(preview));
        Text = "Toesig setup";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(620, 600);
        MinimumSize = new Size(520, 480);
        Padding = new Padding(20);
        Font = SystemFonts.MessageBoxFont ?? Font;
        _title.Font = new Font(Font.FontFamily, Font.Size * 1.6f, FontStyle.Bold);
        _notice.VScroll += (_, _) => NoteScroll();
        _notice.Resize += (_, _) => NoteScroll();
        _notice.KeyUp += (_, _) => NoteScroll();
        _notice.MouseWheel += (_, _) => NoteScroll();
        Controls.Add(_content);
        Controls.Add(_problem);
        Controls.Add(_action);
        Controls.Add(_body);
        Controls.Add(_title);
        _action.Click += async (_, _) => await PressAsync().ConfigureAwait(true);
        AcceptButton = _action;
        FormClosed += (_, _) => _preview(false);
        Shown += async (_, _) => await StartAsync().ConfigureAwait(true);
        Show(SetupCopy.WelcomeTitle, "Checking with your child's school...", "Begin");
        _action.Enabled = false;
    }

    /// <summary>Whether the window has asked the school where setup is and is ready for the parent, for the tests.</summary>
    internal bool Ready { get; private set; }

    /// <summary>The step on show, for the tests.</summary>
    internal SetupStep StepShown => _flow.Step;

    /// <summary>The sentence on show when something did not go through, for the tests.</summary>
    internal string Problem => _problem.Text;

    /// <summary>The action button's words, for the tests.</summary>
    internal string ActionText => _action.Text;

    /// <summary>Whether the action can be pressed now, for the tests.</summary>
    internal bool ActionEnabled => _action.Enabled;

    /// <summary>The words shown for the browsers, for the tests.</summary>
    internal string BrowsersText => _browsers.Text;

    /// <summary>Types into the step's fields, for the tests: the code, or the name and relationship.</summary>
    internal void Type(string first, string? second = null)
    {
        if (_flow.Step == SetupStep.Code)
        {
            _code.Text = first;
        }
        else
        {
            _name.Text = first;
            _relationship.Text = second ?? "";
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
            SetupStep.Code => () => _flow.SubmitCodeAsync(_code.Text),
            SetupStep.Disclosure => _flow.Shown is null ? _flow.LoadDisclosureAsync : () => _flow.AcceptAsync(_name.Text, _relationship.Text, _readToEnd),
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
            Say(problem);
        }
    }

    private void Say(string text)
    {
        _problem.Text = text;
        if (text.Length > 0 && IsHandleCreated)
        {
            _problem.AccessibilityObject.RaiseLiveRegionChanged();
        }
    }

    // Each step drawn afresh from the flow: its title, its words, its fields and its one action.
    private void Render()
    {
        _content.Controls.Clear();
        _problem.Text = "";
        _action.Enabled = true;
        _preview(_flow.Step == SetupStep.Indicator);
        switch (_flow.Step)
        {
            case SetupStep.Welcome:
                Show(SetupCopy.WelcomeTitle, SetupCopy.WelcomeBody, "Begin");
                break;
            case SetupStep.Code:
                Show(SetupCopy.CodeTitle, SetupCopy.CodeBody, "Continue");
                _content.Controls.Add(_code);
                _content.Controls.Add(_codeLabel);
                _code.Focus();
                break;
            case SetupStep.Disclosure:
                Show(SetupCopy.DisclosureTitle, SetupCopy.DisclosureBody, _flow.Shown is null ? "Show the notice again" : SetupCopy.AcceptButton);
                string text = _flow.Shown?.Text ?? "";
                if (_notice.Text != text)
                {
                    // A notice fetched again starts at its top and must be read to its end again.
                    _notice.Text = text;
                    _notice.SelectionStart = 0;
                    _notice.ScrollToCaret();
                    _readToEnd = null;
                }

                _content.Controls.Add(_notice);
                _content.Controls.Add(_relationship);
                _content.Controls.Add(_relationshipLabel);
                _content.Controls.Add(_name);
                _content.Controls.Add(_nameLabel);
                NoteScroll();
                break;
            case SetupStep.Browsers:
                Show(SetupCopy.BrowsersTitle, SetupCopy.BrowsersBody, "Continue");
                _browsers.Text = string.Join(Environment.NewLine + Environment.NewLine, new[]
                {
                    string.Join(Environment.NewLine, _flow.Browsers.Where(b => b.Supported).Select(b => $"{b.Name}: {(b.Added ? "ready for Toesig's extension" : "not reached")}")),
                    SetupCopy.Firefox,
                    SetupCopy.NotAdded(_flow.Browsers) ?? "",
                }.Where(words => words.Length > 0));
                _content.Controls.Add(_browsers);
                break;
            case SetupStep.Indicator:
                Show(SetupCopy.IndicatorTitle, SetupCopy.IndicatorBody, SetupCopy.SeenButton);
                break;
            default:
                Show(SetupCopy.DoneTitle, SetupCopy.DoneBody, "Close");
                break;
        }
    }

    private void Show(string title, string body, string action)
    {
        _title.Text = title;
        _body.Text = body;
        _action.Text = action;
        AccessibleDescription = title;
    }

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
        // Said only where nothing else is: a sentence about what went wrong stays until the parent has read it.
        if (!_action.Enabled && _problem.Text.Length == 0)
        {
            Say(SetupCopy.ScrollToEnd);
        }
        else if (_action.Enabled && _problem.Text == SetupCopy.ScrollToEnd)
        {
            _problem.Text = "";
        }
    }
}
