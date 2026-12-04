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

/// <summary>
/// The setup window's measures, in pixels at 96 dots per inch, as the macOS agent's SetupLayout and its column's spacing set them. Windows
/// stacks what the Mac sets side by side only when Windows' text size leaves no room, and scrolls the column only when the step cannot fit.
/// </summary>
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

    /// <summary>The column's top below the top bar's rule and the least space kept above the footer's rule.</summary>
    public const int ColumnTop = 32;

    public const int ColumnFloor = 24;

    /// <summary>The gaps after the eyebrow, the title, the lede and each thing the step asks for (the Mac's 14, 16, 28 and 16).</summary>
    public const int AfterEyebrow = 14;

    public const int AfterTitle = 16;

    public const int AfterLede = 28;

    public const int AfterThing = 16;

    /// <summary>Between the two fields set side by side and between a field's label and the field.</summary>
    public const int FieldGap = 16;

    public const int LabelGap = 8;

    /// <summary>Between the action and the hint beside it in the footer; the hint's widest and narrowest there.</summary>
    public const int FooterGap = 12;

    public const int HintMeasure = 240;

    public const int HintNarrowest = 160;

    /// <summary>The notice's document is never shorter than this, so a useful part of it shows beside the title (the Mac's 140).</summary>
    public const int DocumentFloor = 140;

    /// <summary>The space inside the document's frame.</summary>
    public const int DocumentPad = 14;
}

/// <summary>
/// How the program's hand-laid-out windows scale (ADR-0086): every length is in pixels at 96 dots per inch and scaled to the display's own,
/// and every face by the display's dots per inch over the computer's own, which Windows Forms' text drawing counts a face's points in, so a
/// window on a display at a scale other than the one the computer started with is still drawn at its own. A window reads the computer's
/// own as its scale before Windows makes it, when it is that. Windows Forms' own scaling is off for these windows: it scales a window the
/// moment it is asked to, before anything is in it, and never the size set after.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Scaling
{
    /// <summary>What a face's size is multiplied by on a display at <paramref name="deviceDpi"/> on a computer at <paramref name="systemDpi"/>.</summary>
    public static float FontFactor(int deviceDpi, int systemDpi) => deviceDpi / (float)Math.Max(1, systemDpi);

    /// <summary>A face's ascent in pixels as Windows' text drawing sets it, for putting two faces on one baseline.</summary>
    public static float Ascent(Font font)
    {
        ArgumentNullException.ThrowIfNull(font);
        FontFamily family = font.FontFamily;
        int ascent = family.GetCellAscent(font.Style), descent = family.GetCellDescent(font.Style);
        int height = TextRenderer.MeasureText("Ag", font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height;
        return ascent + descent == 0 ? height : height * ascent / (float)(ascent + descent);
    }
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
/// a ring in the colour of the button's own words, which reads against what is under it: on a primary button the server's text colour
/// for the accent, held to 4.5:1 against it, so neither a pale school colour nor a dark one hides it; elsewhere ink. Under Windows' high
/// contrast every colour is Windows' own, a disabled button in its grey text. A label too long for the width it is given wraps.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ToesigButton : Button, IDeclaresContrast
{
    private const double DisabledStrength = 0.45;
    private const int LabelPadding = 24;
    private const int VerticalPadding = 12;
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

    /// <summary>The widest it may be, in pixels, nought for no limit: a label wider than this wraps rather than leaving the window.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int MaximumWidth { get; set; }

    public (Color Foreground, Color Background)? DeclaredContrast => !Enabled ? null
        : Kind == ButtonKind.Primary ? (_theme.OnAccent, _theme.Accent)
        : (Colours.Ink, Backdrop);

    /// <summary>The colour of the keyboard's ring as it is drawn now, for the tests.</summary>
    internal Color FocusRing => Kind == ButtonKind.Primary ? _theme.OnAccent : Colours.Ink;

    public override Size GetPreferredSize(Size proposedSize)
    {
        int pad = LogicalToDeviceUnits(HorizontalPadding);
        Size line = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        int width = line.Width + (pad * 2), words = line.Height;
        if (MaximumWidth > 0 && width > MaximumWidth)
        {
            width = MaximumWidth;
            words = TextRenderer.MeasureText(Text, Font, new Size(Math.Max(1, width - (pad * 2)), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        }

        int height = Math.Max(LogicalToDeviceUnits(TargetHeight), words + LogicalToDeviceUnits(VerticalPadding));
        return new Size(Kind == ButtonKind.Quiet ? width : Math.Max(width, Math.Min(LogicalToDeviceUnits(96), MaximumWidth > 0 ? MaximumWidth : int.MaxValue)), height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        var all = new Rectangle(Point.Empty, Size);
        Color under = Backdrop;
        Color text;
        bool system = Colours.HighContrast;
        Color Faded(Color colour, Color over) => Enabled ? colour : system ? SystemColors.GrayText : ToesigPalette.Blend(over, colour, DisabledStrength);
        switch (Kind)
        {
            case ButtonKind.Primary:
                // Disabled under high contrast is Windows' grey text outlined on the page, never a blend Windows' colours do not have.
                Color fill = system && !Enabled ? Backdrop : Faded(_theme.Accent, Backdrop);
                using (var brush = new SolidBrush(fill))
                {
                    g.FillRectangle(brush, all);
                }

                if (system && !Enabled)
                {
                    Stroke(g, all, SystemColors.GrayText, 1);
                }
                else if (Enabled && (_hovering || _pressed))
                {
                    Stroke(g, all, system ? _theme.OnAccent : ToesigPalette.Blend(fill, Colours.Ink, _pressed ? 0.5 : 0.3), LogicalToDeviceUnits(2));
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
        int pad = LogicalToDeviceUnits(HorizontalPadding), inner = Math.Max(1, Width - (pad * 2));
        if (TextRenderer.MeasureText(Text, label, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width <= inner || Kind == ButtonKind.Quiet)
        {
            TextRenderer.DrawText(g, Text, label, all, text, under, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
        else
        {
            // Wrapped, and centred by hand: Windows centres only a single line.
            const TextFormatFlags wrapped = TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix;
            int height = TextRenderer.MeasureText(Text, label, new Size(inner, int.MaxValue), wrapped).Height;
            TextRenderer.DrawText(g, Text, label, new Rectangle(pad, Math.Max(0, (Height - height) / 2), inner, height), text, under, wrapped);
        }

        if (Focused && ShowFocusCues)
        {
            Stroke(g, Rectangle.Inflate(all, -LogicalToDeviceUnits(3), -LogicalToDeviceUnits(3)), Enabled ? FocusRing : text, LogicalToDeviceUnits(2));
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
/// A prompt shown while it is empty is drawn in the muted colour, never in the grey Windows would draw it in, which is under 4.5:1 here.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ToesigField : Panel, IDeclaresContrast
{
    private const int Inset = 14;

    private readonly SetupColours _colours;
    private readonly PromptedBox _box;

    public ToesigField(Font font, string accessibleName, int maxLength, SetupColours colours)
    {
        _colours = colours ?? throw new ArgumentNullException(nameof(colours));
        // The box first: setting this panel's height lays it out, and the layout places the box.
        Box = _box = new PromptedBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = colours.Sunken,
            ForeColor = colours.Ink,
            Font = font,
            MaxLength = maxLength,
            AccessibleName = accessibleName,
            PromptColour = colours.Muted,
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

    /// <summary>The prompt shown while the field is empty and does not have the keyboard, in the muted colour.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Placeholder
    {
        get => _box.Prompt;
        set
        {
            _box.Prompt = value ?? "";
            _box.Invalidate();
        }
    }

    /// <summary>The prompt's colour.</summary>
    public Color PlaceholderColour => _box.PromptColour;

    /// <summary>Whether the prompt is drawn now: the field empty and without the keyboard.</summary>
    public bool PlaceholderShowing => _box.Prompting;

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

    /// <summary>A Windows text box that draws its own prompt, in a colour of the design's, after Windows has drawn the box.</summary>
    private sealed class PromptedBox : TextBox
    {
        private const int PaintMessage = 0x000F;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Prompt { get; set; } = "";

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color PromptColour { get; set; }

        public bool Prompting => Prompt.Length > 0 && TextLength == 0 && !Focused;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == PaintMessage && Prompting)
            {
                using Graphics g = CreateGraphics();
                TextRenderer.DrawText(g, Prompt, Font, ClientRectangle, PromptColour, BackColor, TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }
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

    /// <summary>How tall the words, their padding and the space below them are when the label is <paramref name="width"/> wide.</summary>
    public int HeightFor(int width) =>
        TextRenderer.MeasureText(Text.Length == 0 ? " " : Text, Font, new Size(Math.Max(1, width - Padding.Horizontal), int.MaxValue), Flags).Height + Padding.Vertical + LogicalToDeviceUnits(After);

    private void Fit()
    {
        int height = HeightFor(Width);
        if (Height != height)
        {
            Height = height;
        }
    }
}

/// <summary>A rule: hairlines separate and identify nothing, so they do not owe 3:1 (design system section 2.1).</summary>
/// <summary>
/// What scrolls up and down when its words cannot fit, never sideways, drawn without flicker: setup's column between its top bar and footer,
/// and the chat panel's body on a display too short for it. Sideways scrolling is switched off outright, since Windows Forms otherwise shows a
/// sideways bar beside the upright one when the upright one narrows the column, whatever is in it.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Column : Panel
{
    public Column()
    {
        AutoScroll = true;
        TabStop = false;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }

    // Sideways scrolling switched off once Windows has made the column with its window: asked for before, Windows makes the column there and
    // then, on its own at the scale of the computer's first display, with everything later put in it, before the window exists.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        AutoScroll = false;
        HorizontalScroll.Enabled = false;
        HorizontalScroll.Visible = false;
        HorizontalScroll.Maximum = 0;
        AutoScroll = true;
    }
}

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
        return new Size(text.Width + LogicalToDeviceUnits(24), text.Height + LogicalToDeviceUnits(10));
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
/// it alone (WCAG 1.4.1). Ink, not the school's accent, so it reads on the bone whatever a school picks. Painted by the window rather than
/// being a control, so Narrator, which hears the eyebrow, is not told the same thing twice. Under Windows' high contrast the steps still to
/// come are outlined rather than filled, since there both colours are Windows' one text colour.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StepProgress
{
    private const int SegmentWidth = 24;
    private const int SegmentHeight = 4;
    private const int Gap = 4;

    /// <summary>How much room the segments take, at the scale <paramref name="px"/> gives.</summary>
    public static Size Measure(int total, Func<int, int> px)
    {
        ArgumentNullException.ThrowIfNull(px);
        total = Math.Max(1, total);
        return new Size(px((total * SegmentWidth) + ((total - 1) * Gap)), Math.Max(2, px(SegmentHeight)));
    }

    /// <summary>The segments in <paramref name="area"/>: <paramref name="current"/> of <paramref name="total"/> filled.</summary>
    public static void Paint(Graphics g, Rectangle area, int current, int total, SetupColours colours, Func<int, int> px)
    {
        ArgumentNullException.ThrowIfNull(g);
        ArgumentNullException.ThrowIfNull(colours);
        ArgumentNullException.ThrowIfNull(px);
        total = Math.Max(1, total);
        int width = px(SegmentWidth), gap = px(Gap);
        using var done = new SolidBrush(colours.Ink);
        using var rest = new SolidBrush(colours.Hairline);
        for (int i = 0; i < total; i++)
        {
            var segment = new Rectangle(area.X + (i * (width + gap)), area.Y, width, area.Height);
            if (i < current)
            {
                g.FillRectangle(done, segment);
            }
            else if (colours.HighContrast)
            {
                ToesigButton.Stroke(g, segment, colours.Ink, 1);
            }
            else
            {
                g.FillRectangle(rest, segment);
            }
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

    /// <summary>
    /// Shows <paramref name="text"/> as <paramref name="kind"/>, or nothing for an empty text; said to Narrator once. The label says its own
    /// change (Windows Forms raises it for a live label whose accessible object exists, so that object is made first); the same words said
    /// again, after something the parent pressed, are said again.
    /// </summary>
    public void Say(string text, NoticeKind kind, int width)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool again = text.Length > 0 && Words.Text == text;
        if (Words.IsHandleCreated)
        {
            _ = Words.AccessibilityObject;
        }

        _kind = kind;
        Words.ForeColor = kind == NoticeKind.Error ? _colours.Danger : _colours.Ink;
        Words.Text = text;
        Showing = text.Length > 0;
        Visible = Showing;
        Rewrap(width);
        if (again && Words.IsHandleCreated)
        {
            Words.AccessibilityObject.RaiseLiveRegionChanged();
        }

        Invalidate();
    }

    /// <summary>The words wrapped again to <paramref name="width"/>, said to nobody: the window was resized, nothing new was said.</summary>
    public void Rewrap(int width)
    {
        int left = LogicalToDeviceUnits(_kind == NoticeKind.Error ? 16 : 19), right = LogicalToDeviceUnits(16), pad = LogicalToDeviceUnits(12);
        Words.MaximumSize = new Size(Math.Max(1, width - left - right), 0);
        if (Showing)
        {
            Words.Location = new Point(left, pad);
            Size = new Size(width, Words.PreferredSize.Height + (pad * 2));
        }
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
            ToesigButton.Stroke(g, ClientRectangle, _colours.HighContrast ? _colours.Ink : ToesigPalette.Blend(Fill, _colours.Danger, 0.4), 1);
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
/// this draws it and owns the keyboard, and a right-click offers Paste, as a text box would. Narrator hears one control, "Enrolment code,
/// eight characters", and its value. The cells grow with Windows' text size, and when a row of eight would not fit the window the second
/// group goes under the first.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class CodeCells : Control
{
    public const int CellSide = 52;
    public const int CellGap = 8;
    public const int GroupGap = 40;

    /// <summary>Between the two groups when one is under the other.</summary>
    public const int RowGap = 12;

    private readonly SetupColours _colours;
    private int _percent = 100;
    private bool _stacked;
    private char? _firstHalf;

    public CodeCells(Font font, SetupColours colours)
    {
        Font = font ?? throw new ArgumentNullException(nameof(font));
        _colours = colours ?? throw new ArgumentNullException(nameof(colours));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Text;
        AccessibleName = SetupCopy.CodeEntryName;
        AccessibleDescription = SetupCopy.CodeEntryHelp;
        var paste = new ToolStripMenuItem("Paste", null, (_, _) => PasteFromClipboard()) { AccessibleName = "Paste" };
        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Items.Add(paste);
        ContextMenuStrip.Opening += (_, _) => paste.Enabled = ClipboardHoldsText();
        Size = Natural(stacked: false);
    }

    /// <summary>Windows' text size, as a percentage: the cells grow with the characters in them.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int TextPercent
    {
        get => _percent;
        set
        {
            _percent = Math.Clamp(value, 100, 225);
            Size = Natural(_stacked);
            Invalidate();
        }
    }

    /// <summary>Whether the second group is under the first, for the tests.</summary>
    internal bool Stacked => _stacked;

    /// <summary>
    /// The cell stroked as the keyboard's, or none while the cells do not have it: the cell the next character lands in, and with the code
    /// complete the last, so the cells never show the keyboard nowhere (WCAG 2.4.7).
    /// </summary>
    internal int FocusedCell => !Focused ? -1 : Entry.AtEnd ? EnrolmentCodeEntry.Length - 1 : Entry.Active;

    /// <summary>Sizes the cells for <paramref name="width"/>: one row of eight when it fits, the second group under the first when not.</summary>
    public void Fit(int width)
    {
        _stacked = Natural(stacked: false).Width > width;
        Size = Natural(_stacked);
        Invalidate();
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

    /// <summary>Where cell <paramref name="index"/> is drawn, at this display's scale and Windows' text size.</summary>
    internal Rectangle CellBounds(int index) => CellBounds(index, _stacked);

    protected override AccessibleObject CreateAccessibilityInstance() => new Accessible(this);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ContextMenuStrip?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Back or Keys.Delete or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert))
        {
            PasteFromClipboard();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static bool ClipboardHoldsText()
    {
        try
        {
            return Clipboard.ContainsText();
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    private void PasteFromClipboard()
    {
        try
        {
            PasteText(Clipboard.ContainsText() ? Clipboard.GetText() : "");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // The clipboard was held by another program for longer than Windows waits: nothing pasted, nothing lost.
        }
    }

    private int Scaled(int logical) => LogicalToDeviceUnits(logical * _percent / 100);

    private Rectangle CellBounds(int index, bool stacked)
    {
        int side = Scaled(CellSide), gap = Scaled(CellGap), groupGap = Scaled(GroupGap), rowGap = Scaled(RowGap);
        int group = index / EnrolmentCodeEntry.GroupLength, within = index % EnrolmentCodeEntry.GroupLength;
        int groupWidth = (EnrolmentCodeEntry.GroupLength * side) + ((EnrolmentCodeEntry.GroupLength - 1) * gap);
        return stacked
            ? new Rectangle(within * (side + gap), group * (side + rowGap), side, side)
            : new Rectangle((group * (groupWidth + groupGap)) + (within * (side + gap)), 0, side, side);
    }

    private Size Natural(bool stacked)
    {
        Rectangle last = CellBounds(EnrolmentCodeEntry.Length - 1, stacked), endOfFirst = CellBounds(EnrolmentCodeEntry.GroupLength - 1, stacked);
        return new Size(Math.Max(last.Right, endOfFirst.Right), last.Bottom);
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
        char typed = e.KeyChar;
        if (char.IsHighSurrogate(typed))
        {
            // The first half of a character beyond the first plane (an emoji, a mathematical letter): Windows sends its second half next,
            // and only the two together are a character.
            _firstHalf = typed;
            e.Handled = true;
        }
        else if (char.IsLowSurrogate(typed))
        {
            if (_firstHalf is char first)
            {
                TypeText(string.Concat(first, typed));
            }

            _firstHalf = null;
            e.Handled = true;
        }
        else
        {
            _firstHalf = null;
            if (!char.IsControl(typed))
            {
                TypeText(typed.ToString());
                e.Handled = true;
            }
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
            bool active = i == FocusedCell;
            ToesigButton.Stroke(g, cell, active ? _colours.Ink : _colours.Edge, LogicalToDeviceUnits(active ? 2 : 1));
            if (Entry.Cell(i) is char character)
            {
                TextRenderer.DrawText(g, character.ToString(), Font, cell, _colours.Ink, _colours.Sunken, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        // The dash between the groups is the display's, drawn as a bar so it depends on no face; with one group under the other, the rows
        // part them instead.
        if (!_stacked)
        {
            Rectangle lastOfFirst = CellBounds(EnrolmentCodeEntry.GroupLength - 1);
            int dashWidth = Scaled(16), dashHeight = Math.Max(1, Scaled(2));
            using var dash = new SolidBrush(_colours.Muted);
            g.FillRectangle(dash, lastOfFirst.Right + ((Scaled(GroupGap) - dashWidth) / 2), (lastOfFirst.Height - dashHeight) / 2, dashWidth, dashHeight);
        }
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

/// <summary>
/// Why a keystroke or a paste in the code was refused, directly under the cells so it is read with them (as the macOS agent's): danger on
/// the page, and when the sentence is about O, 0, I, 1 and L, those five characters in the mono face, which tells them apart where the sans
/// cannot. A live label, so Narrator hears each refusal, once, and again when the same key is refused again.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class RefusalLine : Label, IDeclaresContrast
{
    private const TextFormatFlags Piece = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    public RefusalLine(Font sans, Font mono, SetupColours colours)
    {
        ArgumentNullException.ThrowIfNull(colours);
        Font = sans ?? throw new ArgumentNullException(nameof(sans));
        Mono = mono ?? throw new ArgumentNullException(nameof(mono));
        AutoSize = false;
        UseMnemonic = false;
        ForeColor = colours.Danger;
        BackColor = colours.Ground;
        LiveSetting = System.Windows.Forms.Automation.AutomationLiveSetting.Assertive;
        Visible = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    /// <summary>The face the five characters are set in.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Font Mono { get; set; }

    /// <summary>Whether it holds a refusal, whether or not its window is on the screen yet.</summary>
    public bool Showing => Text.Length > 0;

    public (Color Foreground, Color Background)? DeclaredContrast => Showing ? (ForeColor, BackColor) : null;

    /// <summary>Each piece of the sentence and the face it is set in, for the tests.</summary>
    internal IReadOnlyList<(string Text, Font Font)> PiecesShown => [.. Pieces(Text)];

    /// <summary>Shows <paramref name="text"/>, or nothing for an empty one.</summary>
    public void Say(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool again = text.Length > 0 && Text == text;
        if (IsHandleCreated)
        {
            // Made before the change, so the label says its own change once (Windows Forms raises it only for an object that exists).
            _ = AccessibilityObject;
        }

        Text = text;
        AccessibleName = text;
        Visible = text.Length > 0;
        if (again && IsHandleCreated)
        {
            AccessibilityObject.RaiseLiveRegionChanged();
        }

        Invalidate();
    }

    /// <summary>How tall the sentence is when wrapped to <paramref name="width"/>.</summary>
    public int HeightFor(int width) => Lay(width).Height;

    protected override void OnPaint(PaintEventArgs e)
    {
        using (var ground = new SolidBrush(BackColor))
        {
            e.Graphics.FillRectangle(ground, ClientRectangle);
        }

        foreach ((string text, Font font, Point at) in Lay(Width).Runs)
        {
            TextRenderer.DrawText(e.Graphics, text, font, at, ForeColor, Piece);
        }
    }

    // The sentence as pieces, each in its face: the five characters in the mono when the sentence is about them, the rest in the sans.
    private IEnumerable<(string Text, Font Font)> Pieces(string text)
    {
        const string phrase = "O, 0, I, 1 or L";
        int at = text == SetupCopy.CodeExcluded ? text.IndexOf(phrase, StringComparison.Ordinal) : -1;
        if (at < 0)
        {
            yield return (text, Font);
            yield break;
        }

        yield return (text[..at], Font);
        foreach (char c in phrase)
        {
            yield return (c.ToString(), EnrolmentCodeEntry.Excluded.Contains(c) ? Mono : Font);
        }

        yield return (text[(at + phrase.Length)..], Font);
    }

    // The pieces laid out a word at a time, each line as tall as its tallest face and every piece on one baseline.
    private (List<(string Text, Font Font, Point At)> Runs, int Height) Lay(int width)
    {
        var words = new List<List<(string Text, Font Font)>> { new() };
        foreach ((string text, Font font) in Pieces(Text))
        {
            string[] parts = text.Split(' ');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                {
                    words.Add([]);
                }

                if (parts[i].Length > 0)
                {
                    words[^1].Add((parts[i], font));
                }
            }
        }

        int space = TextRenderer.MeasureText("a a", Font, Size.Empty, Piece).Width - TextRenderer.MeasureText("aa", Font, Size.Empty, Piece).Width;
        float ascent = Math.Max(Scaling.Ascent(Font), Scaling.Ascent(Mono));
        int line = Math.Max(TextRenderer.MeasureText("Ag", Font, Size.Empty, Piece).Height, TextRenderer.MeasureText("Ag", Mono, Size.Empty, Piece).Height);
        var runs = new List<(string, Font, Point)>();
        int x = 0, y = 0;
        foreach (List<(string Text, Font Font)> word in words.Where(w => w.Count > 0))
        {
            int[] widths = [.. word.Select(p => TextRenderer.MeasureText(p.Text, p.Font, Size.Empty, Piece).Width)];
            int wordWidth = widths.Sum();
            if (x > 0 && x + space + wordWidth > width)
            {
                x = 0;
                y += line;
            }
            else if (x > 0)
            {
                x += space;
            }

            for (int i = 0; i < word.Count; i++)
            {
                runs.Add((word[i].Text, word[i].Font, new Point(x, y + (int)Math.Round(ascent - Scaling.Ascent(word[i].Font)))));
                x += widths[i];
            }
        }

        return (runs, Text.Length == 0 ? 0 : y + line);
    }
}
