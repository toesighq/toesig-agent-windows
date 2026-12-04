namespace Toesig.Agent.Core.Exam;

/// <summary>The formats a camera's frames come in that the exam camera reads itself (ADR-0092 decision 1).</summary>
public enum CameraFormat
{
    /// <summary>A plane of brightness, then one of colour pairs (blue, red) for each two by two block.</summary>
    Nv12,

    /// <summary>Two pixels in four bytes: brightness, blue, brightness, red.</summary>
    Yuy2,

    /// <summary>Four bytes a pixel, blue, green, red and one unused.</summary>
    Rgb32,
}

/// <summary>
/// A camera frame turned into the colour the stills' encoder takes (ADR-0092 decision 2): one frame at a time, only for the picture that
/// is sent. A webcam's YUV is BT.601 in its video range, brightness 16 to 235 and colour 16 to 240, so that is how it is read. Each
/// frame comes in tightly packed, its rows top first; out comes blue, green, red and an opaque alpha, four bytes a pixel.
/// </summary>
public static class CameraPixels
{
    /// <summary>How many bytes a packed frame of <paramref name="format"/> at this size holds.</summary>
    public static long SizeOf(CameraFormat format, int width, int height) => format switch
    {
        CameraFormat.Nv12 => (long)width * height * 3 / 2,
        CameraFormat.Yuy2 => (long)width * height * 2,
        _ => (long)width * height * 4,
    };

    /// <summary>The frame's colour, four bytes a pixel; throws when the frame's size does not match what it says.</summary>
    public static byte[] ToBgra(CameraFormat format, ReadOnlySpan<byte> frame, int width, int height)
    {
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || (format is CameraFormat.Nv12 or CameraFormat.Yuy2 && width % 2 != 0)
            || (format == CameraFormat.Nv12 && height % 2 != 0) || frame.Length < SizeOf(format, width, height))
        {
            throw new ArgumentException("the camera frame's size does not match its bytes");
        }

        byte[] bgra = new byte[width * height * 4];
        switch (format)
        {
            case CameraFormat.Nv12:
                Nv12(frame, width, height, bgra);
                break;
            case CameraFormat.Yuy2:
                Yuy2(frame, width, height, bgra);
                break;
            default:
                for (int at = 0; at < bgra.Length; at += 4)
                {
                    bgra[at] = frame[at];
                    bgra[at + 1] = frame[at + 1];
                    bgra[at + 2] = frame[at + 2];
                    bgra[at + 3] = 255;
                }

                break;
        }

        return bgra;
    }

    private static void Nv12(ReadOnlySpan<byte> frame, int width, int height, byte[] bgra)
    {
        int chroma = width * height;
        for (int y = 0; y < height; y++)
        {
            int pairs = chroma + ((y / 2) * width);
            for (int x = 0; x < width; x++)
            {
                int pair = pairs + ((x / 2) * 2);
                Pixel(frame[(y * width) + x], frame[pair], frame[pair + 1], bgra, ((y * width) + x) * 4);
            }
        }
    }

    private static void Yuy2(ReadOnlySpan<byte> frame, int width, int height, byte[] bgra)
    {
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x += 2)
            {
                int at = ((y * width) + x) * 2;
                byte u = frame[at + 1], v = frame[at + 3];
                Pixel(frame[at], u, v, bgra, ((y * width) + x) * 4);
                Pixel(frame[at + 2], u, v, bgra, ((y * width) + x + 1) * 4);
            }
        }
    }

    // BT.601 in its video range, in fixed point: the usual integer form of the matrix.
    private static void Pixel(byte luma, byte blue, byte red, byte[] bgra, int at)
    {
        int c = luma - 16, d = blue - 128, e = red - 128;
        bgra[at] = Clamp(((298 * c) + (516 * d) + 128) >> 8);
        bgra[at + 1] = Clamp(((298 * c) - (100 * d) - (208 * e) + 128) >> 8);
        bgra[at + 2] = Clamp(((298 * c) + (409 * e) + 128) >> 8);
        bgra[at + 3] = 255;
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
