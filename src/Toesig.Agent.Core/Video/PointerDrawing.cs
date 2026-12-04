using System.Buffers;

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
/// bytes and its bytes. Its hot spot is not kept: Windows gives the pointer's position as the shape's top-left corner, never as the hot
/// spot (DXGI_OUTDUPL_POINTER_POSITION), so drawing never needs it.</summary>
public sealed record PointerShape(PointerKind Kind, int Width, int Height, int Pitch, byte[] Bytes)
{
    /// <summary>The longest row a shape may have: a 256-pixel colour row at four bytes a pixel, with room for Windows' alignment.</summary>
    public const int MostPitch = 4096;

    /// <summary>Whether the bytes hold the shape the other fields describe; a shape that does not is never drawn.</summary>
    public bool Whole =>
        Width is > 0 and <= 256 && Height is > 0 and <= 256 && Pitch is > 0 and <= MostPitch && Bytes is not null
        && Kind switch
        {
            PointerKind.Monochrome => Pitch >= (Width + 7) / 8 && Bytes.Length >= (long)Pitch * Height * 2,
            PointerKind.Colour or PointerKind.MaskedColour => Pitch >= Width * 4 && Bytes.Length >= (long)Pitch * Height,
            _ => false,
        };
}

/// <summary>
/// The pointer as Desktop Duplication tells it (ADR-0089 as amended): where its shape's top-left corner is and the shape, each told once, to
/// whichever of the stills and live video acquires the frame that carries it, and counted, so live video draws it again when only it
/// changed on a still screen. A hidden pointer is one value wherever Windows says it is, since its position means nothing then. A shape
/// that cannot be used, or the end of the duplication that told it, leaves no pointer drawn rather than the last one.
/// <para>A shape handed out is good until the next <see cref="Take"/>: its bytes are reused for the shape after the next, so a pointer that
/// keeps changing allocates nothing.</para>
/// </summary>
public sealed class PointerTracker
{
    /// <summary>The largest shape taken: a 256 by 256 colour pointer at four bytes a pixel.</summary>
    public const int MostShapeBytes = 256 * 256 * 4;

    private byte[] _spare = [];

    /// <summary>Reads the shape Windows holds into <paramref name="buffer"/>: its type code, width, height (a monochrome shape's as both
    /// masks together, as Windows gives it) and row length; false when it could not be read.</summary>
    public delegate bool ShapeReader(byte[] buffer, out int type, out int width, out int height, out int pitch);

    /// <summary>Where the pointer's shape is drawn from, in the display's own pixels, and whether it is shown.</summary>
    public (int X, int Y, bool Visible) Position { get; private set; }

    /// <summary>The shape to draw, or none.</summary>
    public PointerShape? Shape { get; private set; }

    /// <summary>How many times the position or the shape has changed, so a picture drawn at one count is known to be out of date at the next.</summary>
    public long Changes { get; private set; }

    /// <summary>
    /// What one frame says of the pointer: nothing when <paramref name="lastMouseUpdate"/> is 0; else where it is, and, when
    /// <paramref name="shapeBytes"/> is not 0, its new shape, read by <paramref name="read"/> before the frame is released, since Windows
    /// tells it only once.
    /// </summary>
    public void Take(long lastMouseUpdate, int x, int y, bool visible, uint shapeBytes, ShapeReader read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (lastMouseUpdate == 0)
        {
            return;
        }

        (int X, int Y, bool Visible) now = visible ? (x, y, true) : (0, 0, false);
        if (now != Position)
        {
            Position = now;
            Changes++;
        }

        if (shapeBytes == 0)
        {
            return;
        }

        PointerShape? next = null;
        if (shapeBytes <= MostShapeBytes)
        {
            byte[] buffer = _spare.Length == MostShapeBytes ? _spare : new byte[MostShapeBytes];
            _spare = buffer;
            if (read(buffer, out int type, out int width, out int height, out int pitch) && type is 1 or 2 or 4)
            {
                var kind = (PointerKind)type;
                var shape = new PointerShape(kind, width, kind == PointerKind.Monochrome ? height / 2 : height, pitch, buffer);
                if (shape.Whole)
                {
                    next = shape;
                    _spare = Shape?.Bytes is { Length: MostShapeBytes } previous ? previous : [];
                }
            }
        }

        Shape = next;
        Changes++;
    }

    /// <summary>Forgets the pointer, as when the duplication that told it ends: until a new one tells it again, none is drawn.</summary>
    public void Clear()
    {
        Position = default;
        Shape = null;
        Changes++;
    }
}

/// <summary>
/// The pointer drawn into live video's picture (ADR-0089 as amended; the Mac's live video shows it): Desktop Duplication leaves it out of
/// its frames, so its shape is drawn here, at the picture's halving, onto the NV12 the encoder takes, in BT.709's video range as the
/// picture is. A colour pointer is blended by its alpha; a monochrome or masked one is drawn as Windows draws it, except that an XOR is
/// drawn as the brightness beneath inverted, its colour kept. Never past the picture's edges.
/// </summary>
public static class PointerDrawing
{
    /// <summary>
    /// Draws <paramref name="shape"/> into <paramref name="frame"/> with its top-left corner at (<paramref name="x"/>, <paramref name="y"/>)
    /// in the display's own pixels, as Windows gives the pointer's position, the picture being the display halved <paramref name="level"/>
    /// times.
    /// </summary>
    public static void Draw(Nv12Frame frame, PointerShape shape, int x, int y, int level)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(shape);
        if (!shape.Whole || level is < 0 or > 14)
        {
            return;
        }

        // A shift halves towards minus infinity, so a pointer partly past the top or left edge stays where it is.
        int scale = 1 << level;
        int left = x >> level, top = y >> level;
        int width = (shape.Width + scale - 1) >> level, height = (shape.Height + scale - 1) >> level;
        byte[] bytes = frame.Bytes;
        int frameWidth = frame.Width, frameHeight = frame.Height, chroma = frameWidth * frameHeight;
        if ((long)left + width <= 0 || left >= frameWidth || (long)top + height <= 0 || top >= frameHeight)
        {
            return;
        }

        // The colour pairs the pointer touches, each four pixels' worth: the alpha laid on it and the alpha-weighted colours, so each pair is
        // blended once by the share of its pixels the pointer covers. The conversion being affine, that is the pointer drawn on the screen
        // before the picture was converted.
        int pairLeft = left >> 1, pairTop = top >> 1;
        int pairsWide = ((left + width - 1) >> 1) - pairLeft + 1, pairsHigh = ((top + height - 1) >> 1) - pairTop + 1;
        int[] pairs = ArrayPool<int>.Shared.Rent(pairsWide * pairsHigh * 3);
        try
        {
            Array.Clear(pairs, 0, pairsWide * pairsHigh * 3);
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

                    // The shape's pixel at the middle of the block this picture pixel stands for, at a halving.
                    int sx = Math.Min(shape.Width - 1, (column << level) + (scale >> 1)), sy = Math.Min(shape.Height - 1, (row << level) + (scale >> 1));
                    (int alpha, int r, int g, int b, bool invert) = Pixel(shape, sx, sy);
                    int luma = (py * frameWidth) + px;
                    if (invert)
                    {
                        bytes[luma] = (byte)(16 + 235 - Math.Clamp((int)bytes[luma], 16, 235));
                        continue;
                    }

                    if (alpha == 0)
                    {
                        continue;
                    }

                    bytes[luma] = Blend(bytes[luma], Luma(r, g, b), alpha);
                    int cell = ((((py >> 1) - pairTop) * pairsWide) + ((px >> 1) - pairLeft)) * 3;
                    pairs[cell] += alpha;
                    pairs[cell + 1] += alpha * Blue(r, g, b);
                    pairs[cell + 2] += alpha * Red(r, g, b);
                }
            }

            for (int cell = 0; cell < pairsWide * pairsHigh; cell++)
            {
                int laid = pairs[cell * 3];
                if (laid == 0)
                {
                    continue;
                }

                int at = chroma + (((cell / pairsWide) + pairTop) * frameWidth) + (((cell % pairsWide) + pairLeft) * 2);
                bytes[at] = (byte)(((bytes[at] * (1020 - laid)) + pairs[(cell * 3) + 1] + 510) / 1020);
                bytes[at + 1] = (byte)(((bytes[at + 1] * (1020 - laid)) + pairs[(cell * 3) + 2] + 510) / 1020);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(pairs);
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
