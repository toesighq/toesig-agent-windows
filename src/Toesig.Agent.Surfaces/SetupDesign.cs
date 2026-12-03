using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The design system's palette (design-system.md section 2), as the website and the macOS agent draw it: one light theme. A school changes
/// only the accent, and only ever as a fill (ADR-0049).
/// </summary>
internal static class ToesigPalette
{
    public static readonly Color Ground = Hex(0xf2efe6);
    public static readonly Color Surface = Hex(0xfbf9f4);
    public static readonly Color Sunken = Hex(0xe7e3d6);
    public static readonly Color Ink = Hex(0x13110b);
    public static readonly Color Muted = Hex(0x4a453b);
    public static readonly Color Hairline = Hex(0xd8d1c3);
    public static readonly Color Edge = Hex(0x625b4f);
    public static readonly Color Accent = Hex(0xef8667);
    public static readonly Color Link = Hex(0x28566e);
    public static readonly Color Live = Hex(0x8a4f0a);
    public static readonly Color LiveSoft = Hex(0xf4dfb2);
    public static readonly Color Danger = Hex(0x962d22);

    /// <summary>A colour from its <c>0xrrggbb</c> value.</summary>
    public static Color Hex(int rgb) => Color.FromArgb((rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff);

    /// <summary>A school's <c>#rrggbb</c>, or null when it does not parse.</summary>
    public static Color? Parse(string? hex)
    {
        string value = (hex ?? "").Trim().TrimStart('#');
        return value.Length == 6 && int.TryParse(value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int rgb) ? Hex(rgb) : null;
    }

    /// <summary><paramref name="top"/> laid over <paramref name="under"/> at <paramref name="amount"/>, as one opaque colour that can be measured.</summary>
    public static Color Blend(Color under, Color top, double amount) => Color.FromArgb(
        (int)Math.Round((under.R * (1 - amount)) + (top.R * amount)),
        (int)Math.Round((under.G * (1 - amount)) + (top.G * amount)),
        (int)Math.Round((under.B * (1 - amount)) + (top.B * amount)));

    /// <summary>WCAG 2's contrast ratio between two opaque colours.</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(int value)
        {
            double s = value / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }
}

/// <summary>The setup window's measures, in pixels at 96 dots per inch, as the macOS agent's SetupLayout sets them.</summary>
internal static class SetupLayout
{
    public static readonly Size WindowSize = new(640, 700);
    public static readonly Size MinimumSize = new(600, 560);
    public const int Margin = 40;
    public const int TopBarHeight = 64;
    public const int FooterHeight = 88;

    /// <summary>WCAG 2.5.8, and what the website's buttons and fields are held to.</summary>
    public const int ControlHeight = 44;

    /// <summary>Roughly 62 characters of the lede: the website's measure.</summary>
    public const int LedeMeasure = 520;
}

/// <summary>
/// Every colour the setup window's controls draw with but the school's two: the design system's palette, or, when Windows' high-contrast
/// mode is on, Windows' own colours, which the person chose and the window must not override (as the indicator does).
/// </summary>
internal sealed record SetupColours(Color Ground, Color Surface, Color Sunken, Color Ink, Color Muted, Color Hairline, Color Edge, Color Danger, bool HighContrast)
{
    /// <summary>The design system's palette.</summary>
    public static SetupColours Toesig { get; } = new(ToesigPalette.Ground, ToesigPalette.Surface, ToesigPalette.Sunken, ToesigPalette.Ink, ToesigPalette.Muted, ToesigPalette.Hairline, ToesigPalette.Edge, ToesigPalette.Danger, false);

    /// <summary>Windows' high-contrast colours, read now.</summary>
    public static SetupColours FromSystem() => new(SystemColors.Window, SystemColors.Window, SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText, true);

    /// <summary>The palette for the setting Windows reports.</summary>
    public static SetupColours For(bool highContrast) => highContrast ? FromSystem() : Toesig;
}

/// <summary>
/// The two colours the setup window takes from a school, and when (as the macOS agent's SetupTheme): before a code is redeemed there is no
/// school, so the product's coral and ink, and a cache left by an earlier install is ignored; after, the school's accent and the server's
/// text colour for it, read from the cache the indicator draws from. Both colours parse or neither is used: a school's accent with the
/// product's ink on it would put together two colours nobody measured. There is no text colour here to offer, so nothing built from it can
/// paint a word in a school's colour.
/// </summary>
internal sealed record SetupTheme(Color Accent, Color OnAccent, string? SchoolName)
{
    /// <summary>The product's own pairing, measured at 7.44:1.</summary>
    public static SetupTheme ProductDefault { get; } = new(ToesigPalette.Accent, ToesigPalette.Ink, null);

    /// <summary>The steps before a code is redeemed, when no school can be known.</summary>
    public static bool BeforeEnrolment(SetupStep step) => step is SetupStep.Welcome or SetupStep.Code;

    /// <summary>Windows' highlight and its text, for high contrast, where a school's colour gives way to the person's own.</summary>
    public static SetupTheme FromSystem() => new(SystemColors.Highlight, SystemColors.HighlightText, null);

    /// <summary>What the window wears at <paramref name="step"/>, from what <paramref name="cached"/> holds; never throws, never nothing.</summary>
    public static SetupTheme For(SetupStep step, Func<ThemeTokens?> cached, bool highContrast = false)
    {
        ArgumentNullException.ThrowIfNull(cached);
        if (highContrast)
        {
            return FromSystem();
        }

        if (BeforeEnrolment(step))
        {
            return ProductDefault;
        }

        ThemeTokens? tokens;
        try
        {
            tokens = cached();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return ProductDefault;
        }

        return tokens is not null && ToesigPalette.Parse(tokens.AccentColour) is { } accent && ToesigPalette.Parse(tokens.ForegroundColour) is { } onAccent
            && ToesigPalette.Contrast(accent, onAccent) >= 4.5
            ? new SetupTheme(accent, onAccent, tokens.DisplayName)
            : ProductDefault;
    }
}

/// <summary>
/// A control that says what its words are painted in and on, so the contrast audit measures what is on the screen rather than a colour
/// property nothing draws with.
/// </summary>
internal interface IDeclaresContrast
{
    /// <summary>The words' colour and the colour under them; null for a control that is not in use (WCAG 1.4.3 exempts it).</summary>
    (Color Foreground, Color Background)? DeclaredContrast { get; }
}

/// <summary>
/// The website's button (design system section 5), drawn by itself and still a Windows Forms button, so Narrator, Enter, Space and Tab treat
/// it as one. Primary: the school's accent as a fill with the server's text colour on it, square, the label in the mono face; hover is a ring
/// inside its edge, never a change of fill, because the text colour was derived against the full accent. Secondary: outlined in ink,
/// inverted on hover. Quiet: a word, underlined so it reads as pressable without colour. Disabled is the website's 45%. Keyboard focus is
/// ink, never the accent, which a school with a pale colour would make invisible.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ToesigButton : Button, IDeclaresContrast
{
    private const double DisabledStrength = 0.45;
    private const int LabelPadding = 24;
    private SetupTheme _theme;
    private bool _hovering;
    private bool _pressed;

    public ToesigButton(ButtonKind kind, SetupTheme theme, Font font, SetupColours colours)
    {
        Kind = kind;
        Colours = colours ?? throw new ArgumentNullException(nameof(colours));
        Backdrop = colours.Ground;
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        Font = font ?? throw new ArgumentNullException(nameof(font));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Height = SetupLayout.ControlHeight;
        Cursor = Cursors.Hand;
    }

    /// <summary>Which of the website's three buttons this is.</summary>
    public ButtonKind Kind { get; }

    /// <summary>The colours a school may change.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SetupTheme Theme
    {
        get => _theme;
        set
        {
            _theme = value ?? throw new ArgumentNullException(nameof(value));
            Invalidate();
        }
    }

    /// <summary>What the button sits on, which its label is measured against when it has no fill of its own.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Backdrop { get; set; }

    /// <summary>The colours it draws with.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SetupColours Colours { get; set; }

    /// <summary>How tall it is, in logical pixels: 44 as everywhere, unless a window has a stated reason to be smaller (WCAG 2.5.8's floor is 24).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int TargetHeight { get; set; } = SetupLayout.ControlHeight;

    /// <summary>The space either side of its label, in logical pixels.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int HorizontalPadding { get; set; } = LabelPadding;

    public (Color Foreground, Color Background)? DeclaredContrast => !Enabled ? null
        : Kind == ButtonKind.Primary ? (_theme.OnAccent, _theme.Accent)
        : (Colours.Ink, Backdrop);

    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = TextRenderer.MeasureText(Text, Font).Width + LogicalToDeviceUnits(HorizontalPadding * 2);
        return new Size(Kind == ButtonKind.Quiet ? width : Math.Max(width, LogicalToDeviceUnits(96)), LogicalToDeviceUnits(TargetHeight));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        var all = new Rectangle(Point.Empty, Size);
        Color under = Backdrop;
        Color text;
        Color Faded(Color colour, Color over) => Enabled ? colour : ToesigPalette.Blend(over, colour, DisabledStrength);
        switch (Kind)
        {
            case ButtonKind.Primary:
                Color fill = Faded(_theme.Accent, Backdrop);
                using (var brush = new SolidBrush(fill))
                {
                    g.FillRectangle(brush, all);
                }

                if (Enabled && (_hovering || _pressed))
                {
                    Stroke(g, all, ToesigPalette.Blend(fill, Colours.Ink, _pressed ? 0.5 : 0.3), LogicalToDeviceUnits(2));
                }

                under = fill;
                text = Faded(_theme.OnAccent, fill);
                break;
            case ButtonKind.Secondary:
                bool inverted = Enabled && _hovering;
                using (var brush = new SolidBrush(inverted ? Colours.Ink : Backdrop))
                {
                    g.FillRectangle(brush, all);
                }

                Stroke(g, all, Faded(Colours.Ink, Backdrop), 1);
                under = inverted ? Colours.Ink : Backdrop;
                text = inverted ? Colours.Surface : Faded(Colours.Ink, Backdrop);
                break;
            default:
                Color wash = Enabled && (_hovering || _pressed) ? Colours.Sunken : Backdrop;
                using (var brush = new SolidBrush(wash))
                {
                    g.FillRectangle(brush, all);
                }

                under = wash;
                text = Faded(Colours.Ink, wash);
                break;
        }

        using Font label = Kind == ButtonKind.Quiet ? new Font(Font, FontStyle.Underline) : new Font(Font, Font.Style);
        TextRenderer.DrawText(g, Text, label, all, text, under, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
        {
            Stroke(g, Rectangle.Inflate(all, -LogicalToDeviceUnits(3), -LogicalToDeviceUnits(3)), Colours.Ink, LogicalToDeviceUnits(2));
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovering = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovering = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        _pressed = true;
        Invalidate();
        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        AccessibleName = Text;
        Invalidate();
        base.OnTextChanged(e);
    }

    /// <summary>A stroke inside <paramref name="area"/>, never a shadow or a bevel.</summary>
    internal static void Stroke(Graphics g, Rectangle area, Color colour, int width)
    {
        using var pen = new Pen(colour, width) { Alignment = PenAlignment.Inset };
        g.DrawRectangle(pen, area.X, area.Y, area.Width - 1, area.Height - 1);
    }
}

/// <summary>Which of the website's buttons.</summary>
internal enum ButtonKind
{
    Primary,
    Secondary,
    Quiet,
}

/// <summary>
/// The website's field (design system section 5): sunken behind it, an edge border because the border is the control, ink and heavier
/// while it has the keyboard, 44 pixels, in the sans. A real Windows text box inside, so typing, the clipboard and Narrator are Windows' own.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ToesigField : Panel, IDeclaresContrast
{
    private const int Inset = 14;

    private readonly SetupColours _colours;

    public ToesigField(Font font, string accessibleName, int maxLength, SetupColours colours)
    {
        _colours = colours ?? throw new ArgumentNullException(nameof(colours));
        // The box first: setting this panel's height lays it out, and the layout places the box.
        Box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = colours.Sunken,
            ForeColor = colours.Ink,
            Font = font,
            MaxLength = maxLength,
            AccessibleName = accessibleName,
        };
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = SetupLayout.ControlHeight;
        BackColor = colours.Sunken;
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => Box.Focus();
    }

    /// <summary>The text box the parent types into.</summary>
    public TextBox Box { get; }

    public (Color Foreground, Color Background)? DeclaredContrast => (_colours.Ink, _colours.Sunken);

    /// <summary>The border, as it is drawn now: the colour and the width.</summary>
    internal (Color Colour, int Width) Border => Box.Focused ? (_colours.Ink, LogicalToDeviceUnits(2)) : (_colours.Edge, LogicalToDeviceUnits(1));

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int height = Box.PreferredHeight, inset = LogicalToDeviceUnits(Inset);
        Box.SetBounds(inset, Math.Max(0, (Height - height) / 2), Math.Max(0, Width - (inset * 2)), height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using (var brush = new SolidBrush(_colours.Sunken))
        {
            e.Graphics.FillRectangle(brush, ClientRectangle);
        }

        (Color colour, int width) = Border;
        ToesigButton.Stroke(e.Graphics, ClientRectangle, colour, width);
    }
}

/// <summary>
/// Words that wrap to the width they are given and size their height to fit, drawn from the edge as the website sets text: for windows laid
/// out by docking, where a label's own sizing would either not wrap or not grow.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WrappedText : Label
{
    private const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

    public WrappedText()
    {
        AutoSize = false;
        UseMnemonic = false;
    }

    /// <summary>Space below the words, in logical pixels.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int After { get; set; }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Fit();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Fit();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        Fit();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using (var ground = new SolidBrush(BackColor))
        {
            e.Graphics.FillRectangle(ground, ClientRectangle);
        }

        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical), ForeColor, BackColor, Flags);
    }

    private void Fit()
    {
        int width = Math.Max(1, Width - Padding.Horizontal);
        int height = TextRenderer.MeasureText(Text.Length == 0 ? " " : Text, Font, new Size(width, int.MaxValue), Flags).Height + Padding.Vertical + LogicalToDeviceUnits(After);
        if (Height != height)
        {
            Height = height;
        }
    }
}

/// <summary>A rule: hairlines separate and identify nothing, so they do not owe 3:1 (design system section 2.1).</summary>
[SupportedOSPlatform("windows")]
internal sealed class Hairline : Control
{
    public Hairline(SetupColours colours)
    {
        ArgumentNullException.ThrowIfNull(colours);
        Height = 1;
        BackColor = colours.Hairline;
        TabStop = false;
        AccessibleRole = AccessibleRole.Separator;
    }
}

/// <summary>The wordmark lozenge from the website's header: a pill, the accent as a fill, the server's text colour on it in mono bold.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WordmarkPill : Control, IDeclaresContrast
{
    private SetupTheme _theme;

    public WordmarkPill(SetupTheme theme, Font font)
    {
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        Font = font ?? throw new ArgumentNullException(nameof(font));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Text = "Toesig";
        AccessibleName = "Toesig";
        AccessibleRole = AccessibleRole.StaticText;
        TabStop = false;
        Size = GetPreferredSize(Size.Empty);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SetupTheme Theme
    {
        get => _theme;
        set
        {
            _theme = value ?? throw new ArgumentNullException(nameof(value));
            Invalidate();
        }
    }

    public (Color Foreground, Color Background)? DeclaredContrast => (_theme.OnAccent, _theme.Accent);

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding);
        return new Size(text.Width + 24, text.Height + 10);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        using (var ground = new SolidBrush(BackColor))
        {
            g.FillRectangle(ground, ClientRectangle);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Height;
        using (var path = new GraphicsPath())
        {
            path.AddArc(0, 0, d, d - 1, 90, 180);
            path.AddArc(Width - d - 1, 0, d, d - 1, 270, 180);
            path.CloseFigure();
            using var brush = new SolidBrush(_theme.Accent);
            g.FillPath(brush, path);
        }

        g.SmoothingMode = SmoothingMode.None;
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, _theme.OnAccent, _theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// One segment for each step, filled in ink up to where the parent is: a graphic, the same fact as the eyebrow's words, so nothing is said by
/// it alone (WCAG 1.4.1). Ink, not the school's accent, so it reads on the bone whatever a school picks.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class StepProgress : Control
{
    private const int SegmentWidth = 24;
    private const int Gap = 4;
    private readonly SetupColours _colours;
    private int _current;
    private int _total = 1;

    public StepProgress(SetupColours colours)
    {
        _colours = colours ?? throw new ArgumentNullException(nameof(colours));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        Height = 4;
    }

    /// <summary>Where the parent is: <paramref name="current"/> steps of <paramref name="total"/> filled.</summary>
    public void Show(int current, int total, string spoken)
    {
        _current = current;
        _total = Math.Max(1, total);
        AccessibleName = spoken;
        Size = new Size(LogicalToDeviceUnits((_total * SegmentWidth) + ((_total - 1) * Gap)), LogicalToDeviceUnits(4));
        Invalidate();
    }

    /// <summary>The segments filled, for the tests.</summary>
    internal int Filled => _current;

    protected override void OnPaint(PaintEventArgs e)
    {
        using var done = new SolidBrush(_colours.Ink);
        using var rest = new SolidBrush(_colours.Hairline);
        using var ground = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(ground, ClientRectangle);
        int width = LogicalToDeviceUnits(SegmentWidth), gap = LogicalToDeviceUnits(Gap);
        for (int i = 0; i < _total; i++)
        {
            e.Graphics.FillRectangle(i < _current ? done : rest, i * (width + gap), 0, width, Height);
        }
    }
}

/// <summary>
/// A message under the thing asked for, of two kinds because they are two things: an error is danger and only for failure; a note (waiting
/// for the school, scroll to the end) is ink on a surface with the school's accent as a 3-pixel bar, a fill, so a parent is not told
/// something went wrong when nothing has. Said to Narrator when it changes.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class NoticeBox : Panel, IDeclaresContrast
{
    private readonly SetupColours _colours;
    private SetupTheme _theme;
    private NoticeKind _kind;

    public NoticeBox(SetupTheme theme, Font font, SetupColours colours)
    {
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _colours = colours ?? throw new ArgumentNullException(nameof(colours));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Words = new Label
        {
            AutoSize = true,
            Font = font,
            BackColor = Color.Transparent,
            LiveSetting = System.Windows.Forms.Automation.AutomationLiveSetting.Assertive,
            UseMnemonic = false,
        };
        Controls.Add(Words);
        Visible = false;
        TabStop = false;
    }

    /// <summary>The words, read by Narrator.</summary>
    public Label Words { get; }

    /// <summary>Which of the two kinds is on show.</summary>
    public NoticeKind Kind => _kind;

    /// <summary>Whether it holds words to show, whether or not its window is on the screen yet.</summary>
    public bool Showing { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SetupTheme Theme
    {
        get => _theme;
        set
        {
            _theme = value ?? throw new ArgumentNullException(nameof(value));
            Invalidate();
        }
    }

    /// <summary>The colour behind the words: the error's danger at a tenth over the page, or the surface.</summary>
    public Color Fill => _colours.HighContrast ? _colours.Ground : _kind == NoticeKind.Error ? ToesigPalette.Blend(_colours.Ground, _colours.Danger, 0.10) : _colours.Surface;

    public (Color Foreground, Color Background)? DeclaredContrast => Showing ? (Words.ForeColor, Fill) : null;

    /// <summary>Shows <paramref name="text"/> as <paramref name="kind"/>, or nothing for an empty text; said to Narrator.</summary>
    public void Say(string text, NoticeKind kind, int width)
    {
        _kind = kind;
        Words.ForeColor = kind == NoticeKind.Error ? _colours.Danger : _colours.Ink;
        int left = LogicalToDeviceUnits(kind == NoticeKind.Error ? 16 : 19), right = LogicalToDeviceUnits(16), pad = LogicalToDeviceUnits(12);
        Words.MaximumSize = new Size(Math.Max(0, width - left - right), 0);
        Words.Text = text;
        Showing = text.Length > 0;
        Visible = Showing;
        if (Showing)
        {
            Words.Location = new Point(left, pad);
            Size = new Size(width, Words.PreferredSize.Height + (pad * 2));
            if (Words.IsHandleCreated)
            {
                Words.AccessibilityObject.RaiseLiveRegionChanged();
            }
        }

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        using (var brush = new SolidBrush(Fill))
        {
            g.FillRectangle(brush, ClientRectangle);
        }

        if (_kind == NoticeKind.Error)
        {
            ToesigButton.Stroke(g, ClientRectangle, ToesigPalette.Blend(Fill, _colours.Danger, 0.4), 1);
        }
        else
        {
            ToesigButton.Stroke(g, ClientRectangle, _colours.Hairline, 1);
            using var bar = new SolidBrush(_theme.Accent);
            g.FillRectangle(bar, 0, 0, LogicalToDeviceUnits(3), Height);
        }
    }
}

/// <summary>A notice's kind.</summary>
internal enum NoticeKind
{
    Note,
    Error,
}

/// <summary>
/// The enrolment code as two groups of four cells and a dash, in the mono face (as the macOS agent's CodeEntryView): the shape of the thing
/// shown before anything is typed, and the wrong cell visible at a glance. What a keystroke or a paste means is <see cref="EnrolmentCodeEntry"/>'s;
/// this draws it and owns the keyboard. Narrator hears one control, "Enrolment code, eight characters", and its value.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class CodeCells : Control
{
    public const int CellSide = 52;
    public const int CellGap = 8;
    public const int GroupGap = 40;

    private readonly SetupColours _colours;

    public CodeCells(Font font, SetupColours colours)
    {
        Font = font ?? throw new ArgumentNullException(nameof(font));
        _colours = colours ?? throw new ArgumentNullException(nameof(colours));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Text;
        AccessibleName = SetupCopy.CodeEntryName;
        AccessibleDescription = SetupCopy.CodeEntryHelp;
        Rectangle last = CellBounds(EnrolmentCodeEntry.Length - 1);
        Size = new Size(last.Right, last.Bottom);
    }

    /// <summary>What the cells hold, and the rules for changing it.</summary>
    public EnrolmentCodeEntry Entry { get; private set; } = new();

    /// <summary>Raised when a keystroke or a paste was refused, with the sentence that says why.</summary>
    public event EventHandler<string>? Refused;

    /// <summary>Raised whenever what the cells hold changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Empties the cells.</summary>
    public void Clear()
    {
        Entry = new EnrolmentCodeEntry();
        AfterChange(null);
    }

    /// <summary>A paste, as Ctrl+V or the context menu gives one: it replaces the whole code, or is refused whole.</summary>
    public void PasteText(string text) => AfterChange(Entry.Paste(text ?? ""));

    /// <summary>Characters typed.</summary>
    public void TypeText(string text) => AfterChange(Entry.Type(text ?? ""));

    /// <summary>Where cell <paramref name="index"/> is drawn, at this display's scale.</summary>
    internal Rectangle CellBounds(int index)
    {
        int side = LogicalToDeviceUnits(CellSide), gap = LogicalToDeviceUnits(CellGap), groupGap = LogicalToDeviceUnits(GroupGap);
        int group = index / EnrolmentCodeEntry.GroupLength, within = index % EnrolmentCodeEntry.GroupLength;
        int groupWidth = (EnrolmentCodeEntry.GroupLength * side) + ((EnrolmentCodeEntry.GroupLength - 1) * gap);
        return new Rectangle((group * (groupWidth + groupGap)) + (within * (side + gap)), 0, side, side);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new Accessible(this);

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Back or Keys.Delete or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert))
        {
            try
            {
                PasteText(Clipboard.ContainsText() ? Clipboard.GetText() : "");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // The clipboard was held by another program for longer than Windows waits: nothing pasted, nothing lost.
            }

            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Back:
                Entry.Backspace();
                break;
            case Keys.Delete:
                Entry.DeleteForward();
                break;
            case Keys.Left:
                Entry.MoveLeft();
                break;
            case Keys.Right:
                Entry.MoveRight();
                break;
            case Keys.Home:
                Entry.Select(0);
                break;
            case Keys.End:
                Entry.Select(Math.Min(Entry.Filled, EnrolmentCodeEntry.Length - 1));
                break;
            default:
                base.OnKeyDown(e);
                return;
        }

        e.Handled = true;
        AfterChange(null);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar))
        {
            TypeText(e.KeyChar.ToString());
            e.Handled = true;
        }

        base.OnKeyPress(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        for (int i = 0; i < EnrolmentCodeEntry.Length; i++)
        {
            if (CellBounds(i).Contains(e.Location))
            {
                Entry.Select(i);
                Invalidate();
                break;
            }
        }

        base.OnMouseDown(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        using (var ground = new SolidBrush(BackColor))
        {
            g.FillRectangle(ground, ClientRectangle);
        }

        using var sunken = new SolidBrush(_colours.Sunken);
        for (int i = 0; i < EnrolmentCodeEntry.Length; i++)
        {
            Rectangle cell = CellBounds(i);
            g.FillRectangle(sunken, cell);
            bool active = Focused && i == Entry.Active && !Entry.AtEnd;
            ToesigButton.Stroke(g, cell, active ? _colours.Ink : _colours.Edge, LogicalToDeviceUnits(active ? 2 : 1));
            if (Entry.Cell(i) is char character)
            {
                TextRenderer.DrawText(g, character.ToString(), Font, cell, _colours.Ink, _colours.Sunken, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        // The dash between the groups is the display's, drawn as a bar so it depends on no face.
        Rectangle lastOfFirst = CellBounds(EnrolmentCodeEntry.GroupLength - 1);
        int dashWidth = LogicalToDeviceUnits(16), dashHeight = LogicalToDeviceUnits(2);
        using var dash = new SolidBrush(_colours.Muted);
        g.FillRectangle(dash, lastOfFirst.Right + ((LogicalToDeviceUnits(GroupGap) - dashWidth) / 2), (lastOfFirst.Height - dashHeight) / 2, dashWidth, dashHeight);
    }

    private void AfterChange((EnrolmentCodeEntry.RefusalKind Kind, string Character)? refusal)
    {
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
        if (IsHandleCreated)
        {
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        }

        if (refusal is { } refused)
        {
            Refused?.Invoke(this, refused.Kind switch
            {
                EnrolmentCodeEntry.RefusalKind.Excluded => SetupCopy.CodeExcluded,
                EnrolmentCodeEntry.RefusalKind.Unused => SetupCopy.CodeUnused(refused.Character),
                _ => SetupCopy.CodeTooLong,
            });
        }
    }

    private sealed class Accessible(CodeCells owner) : ControlAccessibleObject(owner)
    {
        public override string? Value
        {
            get => owner.Entry.Value;
            set
            {
                if (value is not null)
                {
                    owner.PasteText(value);
                }
            }
        }

        public override AccessibleRole Role => AccessibleRole.Text;
    }
}
