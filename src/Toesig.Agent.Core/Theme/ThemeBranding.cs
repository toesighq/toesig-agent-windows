using System.Globalization;
using System.Text;

namespace Toesig.Agent.Core.Theme;

/// <summary>
/// The school's branding as the indicator may show it (W35-S6-AC3, as W1-S1-AC4 and W21-S4 on macOS): the rules the macOS agent's
/// ThemeBranding holds, the same numbers. A name cleaned of control and invisible characters and at most 120 characters; colours that are
/// each <c>#rrggbb</c> with the text at least 4.5 to 1 against the accent; tokens at most 16 KiB; a logo at most 512 KiB and 2,048 by
/// 2,048 pixels (no side over 4,096), measured from its own header before any decoder is given it, and only PNG, JPEG or WebP.
/// </summary>
public static class ThemeBranding
{
    public const int MaximumNameCharacters = 120;
    public const int MaximumTokensBytes = 16 * 1024;
    public const int MaximumLogoBytes = 512 * 1024;
    public const int MaximumLogoPixels = 2048 * 2048;
    public const int MaximumLogoSide = 4096;
    public const double MinimumContrast = 4.5;

    private static readonly System.Buffers.SearchValues<char> _hexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>
    /// The school's name as it may be shown, or null when nothing visible is left or it is too long: at most 120 UTF-16 units, as the
    /// server counts them.
    /// </summary>
    public static string? CleanedName(string? raw) => CleanedText(raw) is { } cleaned && cleaned.Length <= MaximumNameCharacters ? cleaned : null;

    /// <summary>
    /// Text as a name may be shown, at any length: controls that space words become a space, every other control, format, separator,
    /// surrogate, private-use and unassigned character is dropped, spaces collapsed, and null when nothing that draws is left. The school's
    /// name and the names of a layer-3 match are cleaned so (the security review of W50's second round, T4).
    /// </summary>
    public static string? CleanedText(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        var kept = new StringBuilder(raw.Length);
        foreach (Rune rune in raw.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Control)
            {
                if (rune.Value is '\t' or '\n' or '\r' or 0x0B or 0x0C)
                {
                    kept.Append(' ');
                }
            }
            else if (category is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                     or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned))
            {
                kept.Append(rune.ToString());
            }
        }

        string collapsed = string.Join(' ', kept.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        bool visible = collapsed.EnumerateRunes().Any(r => !Rune.IsWhiteSpace(r) && !DrawsNothing(r.Value));
        return visible ? collapsed : null;
    }

    // Letters and marks that Unicode leaves default-ignorable or blank: the Braille blank, the Hangul fillers, the combining grapheme
    // joiner, variation selectors and the Mongolian and Khmer ones that draw nothing. A name of only these would show as a gap.
    private static bool DrawsNothing(int c) =>
        c is 0x2800 or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x034F or 0x17B4 or 0x17B5
            or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    /// <summary>A colour written <c>#rrggbb</c> as red, green and blue from 0 to 1, or null.</summary>
    public static (double Red, double Green, double Blue)? Rgb(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#' || hex.AsSpan(1).IndexOfAnyExcept(_hexDigits) >= 0
            || !int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value))
        {
            return null;
        }

        return (((value >> 16) & 0xFF) / 255.0, ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0);
    }

    /// <summary>The contrast of the text on the accent as WCAG 2 measures it, from 1 to 21, or null when either colour is unreadable.</summary>
    public static double? Contrast(string? accent, string? foreground)
    {
        if (Rgb(accent) is not { } a || Rgb(foreground) is not { } f)
        {
            return null;
        }

        double one = Luminance(a), two = Luminance(f);
        return (Math.Max(one, two) + 0.05) / (Math.Min(one, two) + 0.05);
    }

    /// <summary>Whether the text can be read on the accent: at least 4.5 to 1.</summary>
    public static bool IsReadable(string? accent, string? foreground) => Contrast(accent, foreground) is >= MinimumContrast;

    /// <summary>Whether the bytes begin as a PNG, a JPEG or a WebP.</summary>
    public static bool LooksLikeLogo(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])
        || bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
        || (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8));

    /// <summary>A logo's width and height read from its own header, never decoded; null when the header cannot be read.</summary>
    public static (int Width, int Height)? LogoDimensions(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 24 && b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]))
        {
            return b[12..16].SequenceEqual("IHDR"u8) ? (Be32(b, 16), Be32(b, 20)) : null;
        }

        if (b.Length >= 3 && b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return Jpeg(b);
        }

        if (b.Length >= 20 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8))
        {
            ReadOnlySpan<byte> kind = b[12..16];
            const int data = 20;
            if (kind.SequenceEqual("VP8X"u8))
            {
                return b.Length >= data + 10 ? (Le24(b, data + 4) + 1, Le24(b, data + 7) + 1) : null;
            }

            if (kind.SequenceEqual("VP8L"u8))
            {
                if (b.Length < data + 5 || b[data] != 0x2F)
                {
                    return null;
                }

                int width = 1 + (b[data + 1] | ((b[data + 2] & 0x3F) << 8));
                int height = 1 + ((b[data + 2] >> 6) | (b[data + 3] << 2) | ((b[data + 4] & 0x0F) << 10));
                return (width, height);
            }

            if (kind.SequenceEqual("VP8 "u8))
            {
                return b.Length >= data + 10 && b[data + 3] == 0x9D && b[data + 4] == 0x01 && b[data + 5] == 0x2A
                    ? (Le16(b, data + 6) & 0x3FFF, Le16(b, data + 8) & 0x3FFF)
                    : null;
            }
        }

        return null;
    }

    /// <summary>Whether a logo of this size may be decoded: at least a pixel, no side over 4,096, at most 2,048 by 2,048 in all.</summary>
    public static bool IsWithinPixelCap(int width, int height) =>
        width >= 1 && height >= 1 && width <= MaximumLogoSide && height <= MaximumLogoSide && (long)width * height <= MaximumLogoPixels;

    private static double Luminance((double Red, double Green, double Blue) c)
    {
        static double Channel(double v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return (0.2126 * Channel(c.Red)) + (0.7152 * Channel(c.Green)) + (0.0722 * Channel(c.Blue));
    }

    private static (int Width, int Height)? Jpeg(ReadOnlySpan<byte> b)
    {
        int at = 2;
        for (int segments = 0; at + 4 <= b.Length && segments < 4096; segments++)
        {
            if (b[at] != 0xFF)
            {
                return null;
            }

            byte marker = b[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }

            if (marker is 0x00 or 0x01 or 0xD8 or (>= 0xD0 and <= 0xD7))
            {
                at += 2;
                continue;
            }

            if (marker is 0xD9 or 0xDA)
            {
                return null;
            }

            int length = (b[at + 2] << 8) | b[at + 3];
            if (length < 2)
            {
                return null;
            }

            bool frame = marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
            if (frame)
            {
                return length >= 8 && at + 9 <= b.Length ? ((b[at + 7] << 8) | b[at + 8], (b[at + 5] << 8) | b[at + 6]) : null;
            }

            at += 2 + length;
        }

        return null;
    }

    private static int Be32(ReadOnlySpan<byte> b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

    private static int Le16(ReadOnlySpan<byte> b, int at) => b[at] | (b[at + 1] << 8);

    private static int Le24(ReadOnlySpan<byte> b, int at) => Le16(b, at) | (b[at + 2] << 16);
}
