namespace Toesig.Agent.Core.Video;

/// <summary>How a pointer's shape is coded, as Desktop Duplication gives it (DXGI_OUTDUPL_POINTER_SHAPE_TYPE).</summary>
public enum PointerKind
{
    /// <summary>One bit a pixel: an AND mask above an XOR mask, the shape's height given as both together.</summary>
    Monochrome = 1,

    /// <summary>32 bits a pixel, blue, green, red and alpha, blended on the screen by its alpha.</summary>
    Colour = 2,

    /// <summary>32 bits a pixel, whose alpha says how: 0, the pixel's colour replaces the screen's; 255, it is XORed with it.</summary>
    MaskedColour = 4,
}

/// <summary>A pointer's shape: its kind, its size in pixels (a monochrome shape's height is its own, not both masks'), its rows' length in
/// bytes, the point in it that is the pointer's position, and its bytes.</summary>
public sealed record PointerShape(PointerKind Kind, int Width, int Height, int Pitch, int HotX, int HotY, byte[] Bytes)
{
    /// <summary>Whether the bytes hold the shape the other fields describe; a shape that does not is never drawn.</summary>
    public bool Whole =>
        Width is > 0 and <= 256 && Height is > 0 and <= 256 && Pitch > 0 && Bytes is not null
        && Kind switch
        {
            PointerKind.Monochrome => Pitch >= (Width + 7) / 8 && Bytes.Length >= Pitch * Height * 2,
            PointerKind.Colour or PointerKind.MaskedColour => Pitch >= Width * 4 && Bytes.Length >= Pitch * Height,
            _ => false,
        };
}

/// <summary>
/// The pointer drawn into live video's picture (ADR-0089 as amended, the Mac's live video shows it): Desktop Duplication leaves it out of
/// its frames, so its shape and position are drawn here, at the picture's halving, onto the NV12 the encoder takes. In BT.709's video range,
/// as the picture is: a colour pointer blended by its alpha, a monochrome or masked one as Windows draws it, its XOR inverting the
/// brightness beneath. Never past the picture's edges.
/// </summary>
public static class PointerDrawing
{
    /// <summary>
    /// Draws <paramref name="shape"/> into <paramref name="frame"/> with its hot spot at (<paramref name="x"/>, <paramref name="y"/>) in the
    /// display's own pixels, the picture being the display halved <paramref name="level"/> times.
    /// </summary>
    public static void Draw(Nv12Frame frame, PointerShape shape, int x, int y, int level)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(shape);
        if (!shape.Whole || level is < 0 or > 14)
        {
            return;
        }

        int scale = 1 << level;
        int left = (x - shape.HotX) / scale, top = (y - shape.HotY) / scale;
        int width = Math.Max(1, shape.Width / scale), height = Math.Max(1, shape.Height / scale);
        byte[] bytes = frame.Bytes;
        int frameWidth = frame.Width, frameHeight = frame.Height, chroma = frameWidth * frameHeight;
        for (int row = 0; row < height; row++)
        {
            int py = top + row;
            if (py < 0 || py >= frameHeight)
            {
                continue;
            }

            for (int column = 0; column < width; column++)
            {
                int px = left + column;
                if (px < 0 || px >= frameWidth)
                {
                    continue;
                }

                // The shape's pixel this picture pixel stands for, nearest at a halving.
                (int alpha, int r, int g, int b, bool invert) = Pixel(shape, column * scale, row * scale);
                if (alpha == 0 && !invert)
                {
                    continue;
                }

                int luma = (py * frameWidth) + px;
                int pair = chroma + ((py / 2) * frameWidth) + ((px / 2) * 2);
                if (invert)
                {
                    bytes[luma] = (byte)(16 + 235 - Math.Clamp((int)bytes[luma], 16, 235));
                    continue;
                }

                bytes[luma] = Blend(bytes[luma], Luma(r, g, b), alpha);

                // The colour pair is shared by four pixels: each of the pointer's pixels moves it a quarter of its weight.
                bytes[pair] = Blend(bytes[pair], Blue(r, g, b), alpha / 4);
                bytes[pair + 1] = Blend(bytes[pair + 1], Red(r, g, b), alpha / 4);
            }
        }
    }

    // What the shape says at (x, y): an alpha and a colour to blend, or that the screen beneath is inverted.
    private static (int Alpha, int R, int G, int B, bool Invert) Pixel(PointerShape shape, int x, int y)
    {
        switch (shape.Kind)
        {
            case PointerKind.Monochrome:
                {
                    int at = (y * shape.Pitch) + (x / 8), bit = 0x80 >> (x % 8);
                    bool and = (shape.Bytes[at] & bit) != 0, xor = (shape.Bytes[at + (shape.Pitch * shape.Height)] & bit) != 0;

                    // AND 0, XOR 0: black; AND 0, XOR 1: white; AND 1, XOR 0: the screen; AND 1, XOR 1: the screen inverted.
                    return (and, xor) switch
                    {
                        (false, false) => (255, 0, 0, 0, false),
                        (false, true) => (255, 255, 255, 255, false),
                        (true, false) => (0, 0, 0, 0, false),
                        _ => (0, 0, 0, 0, true),
                    };
                }

            case PointerKind.Colour:
                {
                    int at = (y * shape.Pitch) + (x * 4);
                    return (shape.Bytes[at + 3], shape.Bytes[at + 2], shape.Bytes[at + 1], shape.Bytes[at], false);
                }

            default:
                {
                    int at = (y * shape.Pitch) + (x * 4);
                    bool xor = shape.Bytes[at + 3] == 0xFF;
                    int r = shape.Bytes[at + 2], g = shape.Bytes[at + 1], b = shape.Bytes[at];

                    // Masked: a pixel XORed with black changes nothing, and one XORed with any colour is drawn as the screen inverted.
                    return xor ? (0, 0, 0, 0, (r | g | b) != 0) : (255, r, g, b, false);
                }
        }
    }

    private static byte Blend(byte under, byte over, int alpha) => (byte)(((under * (255 - alpha)) + (over * alpha) + 127) / 255);

    private static byte Luma(int r, int g, int b) => (byte)((((47 * r) + (157 * g) + (16 * b) + 128) >> 8) + 16);

    // As the picture's own colour pairs are made (Nv12), from four pixels' sums: here four of the one pixel.
    private static byte Blue(int r, int g, int b) => (byte)(((((-26 * r) - (87 * g) + (113 * b)) * 4) + 512 >> 10) + 128);

    private static byte Red(int r, int g, int b) => (byte)(((((112 * r) - (102 * g) - (10 * b)) * 4) + 512 >> 10) + 128);
}
