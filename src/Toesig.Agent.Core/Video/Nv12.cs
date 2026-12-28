using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Toesig.Agent.Core.Video;

/// <summary>A picture for the hardware encoder: in ordinary memory (<see cref="Nv12Frame"/>) or on the graphics card (ADR-0120).</summary>
public interface IVideoFrame
{
    int Width { get; }

    int Height { get; }
}

/// <summary>
/// A picture as the hardware encoder takes it (ADR-0089 decision 2): NV12, a full-size plane of brightness then a half-size plane of
/// colour pairs, each row exactly the picture's width. Video range in BT.709, which the encoder is told, so a decoder shows the colours
/// the screen had. The width and height are even, as the encoder needs.
/// </summary>
public sealed class Nv12Frame : IVideoFrame
{
    public Nv12Frame(int width, int height)
    {
        if (width < 2 || height < 2 || width % 2 != 0 || height % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "an NV12 picture is at least 2 by 2, both even");
        }

        Width = width;
        Height = height;
        Bytes = new byte[checked(width * height * 3 / 2)];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The brightness plane, then the colour pairs (Cb, Cr) at half the size each way.</summary>
    public byte[] Bytes { get; }
}

/// <summary>
/// Converts the screen's BGRA to NV12, pixel for pixel: the screen is read back at the size it is sent at (a halving the graphics card
/// made, ADR-0089 decision 1), so nothing is scaled here. Eight pixels at a time where the processor has vector instructions, the rest
/// one block at a time, the two by the same integer arithmetic, so they give the same bytes.
/// </summary>
public static class Nv12
{
    /// <summary>
    /// The halving of a display <paramref name="displayWidth"/> wide that live video is sent at: the largest no wider than
    /// <paramref name="maximumWidth"/> (0 for the display itself), so the graphics card's own halving is the only scaling. The other way
    /// round from the stills' halving, the smallest at least as wide as their picture, which they then scale down on the processor.
    /// </summary>
    public static int Halving(int displayWidth, int maximumWidth)
    {
        int level = 0;
        while (level < 14 && (displayWidth >> level) > Math.Max(2, maximumWidth))
        {
            level++;
        }

        return level;
    }

    /// <summary>The size a picture read back at <paramref name="width"/> by <paramref name="height"/> is sent at: each made even.</summary>
    public static (int Width, int Height) SizeFor(int width, int height) => (Math.Max(2, width & ~1), Math.Max(2, height & ~1));

    /// <summary>
    /// <paramref name="bgra"/>, <paramref name="sourceWidth"/> by <paramref name="sourceHeight"/> with rows <paramref name="stride"/>
    /// bytes apart, written into <paramref name="into"/>: the source is its size, or one pixel more each way where it was odd and the
    /// picture was made even, that last column or row left out. Each colour pair is computed from the four pixels it stands for.
    /// </summary>
    public static void Convert(ReadOnlySpan<byte> bgra, int sourceWidth, int sourceHeight, int stride, Nv12Frame into) =>
        Convert(bgra, sourceWidth, sourceHeight, stride, into, Fastest);

    /// <summary>The quickest way this processor has: SSE4.1 on nearly every x64 computer, portable vectors elsewhere, else plain.</summary>
    internal static Nv12Path Fastest =>
        Sse41.IsSupported && Ssse3.IsSupported ? Nv12Path.Sse41 : Vector128.IsHardwareAccelerated ? Nv12Path.Portable : Nv12Path.Plain;

    /// <summary>The same, by the way given: the tests hold every way this processor can run to the plain way's bytes.</summary>
    internal static void Convert(ReadOnlySpan<byte> bgra, int sourceWidth, int sourceHeight, int stride, Nv12Frame into, Nv12Path path)
    {
        if (path == Nv12Path.Sse41 && !(Sse41.IsSupported && Ssse3.IsSupported))
        {
            throw new PlatformNotSupportedException("this processor has no SSE4.1");
        }

        ArgumentNullException.ThrowIfNull(into);
        int width = into.Width, height = into.Height;
        if (sourceWidth - width is < 0 or > 1 || sourceHeight - height is < 0 or > 1 || stride < sourceWidth * 4
            || bgra.Length < ((long)stride * (sourceHeight - 1)) + (sourceWidth * 4))
        {
            throw new ArgumentException("the source is not the picture's size, or its rows do not fit the bytes given");
        }

        Span<byte> luma = into.Bytes.AsSpan(0, width * height), chroma = into.Bytes.AsSpan(width * height);
        for (int y = 0; y < height; y += 2)
        {
            ReadOnlySpan<byte> top = bgra.Slice(y * stride, width * 4), bottom = bgra.Slice((y + 1) * stride, width * 4);
            Span<byte> topLuma = luma.Slice(y * width, width), bottomLuma = luma.Slice((y + 1) * width, width), pairs = chroma.Slice(y / 2 * width, width);
            int x = path switch
            {
                Nv12Path.Sse41 => Sse(top, bottom, topLuma, bottomLuma, pairs),
                Nv12Path.Portable => Vectors(top, bottom, topLuma, bottomLuma, pairs),
                _ => 0,
            };
            for (; x < width; x += 2)
            {
                Block(top[(x * 4)..], bottom[(x * 4)..], topLuma[x..], bottomLuma[x..], pairs[x..]);
            }
        }
    }

    // BT.709 in video range: 16 for black, 235 for white; the colour pairs from the sums of the four pixels each stands for.
    private static byte Luma(int r, int g, int b) => (byte)((((47 * r) + (157 * g) + (16 * b) + 128) >> 8) + 16);

    private static byte Blue(int r, int g, int b) => (byte)((((-26 * r) - (87 * g) + (113 * b) + 512) >> 10) + 128);

    private static byte Red(int r, int g, int b) => (byte)((((112 * r) - (102 * g) - (10 * b) + 512) >> 10) + 128);

    // One two-by-two block: its four brightness values and its one colour pair.
    private static void Block(ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom, Span<byte> topLuma, Span<byte> bottomLuma, Span<byte> pairs)
    {
        topLuma[0] = Luma(top[2], top[1], top[0]);
        topLuma[1] = Luma(top[6], top[5], top[4]);
        bottomLuma[0] = Luma(bottom[2], bottom[1], bottom[0]);
        bottomLuma[1] = Luma(bottom[6], bottom[5], bottom[4]);
        int r = top[2] + top[6] + bottom[2] + bottom[6], g = top[1] + top[5] + bottom[1] + bottom[5], b = top[0] + top[4] + bottom[0] + bottom[4];
        pairs[0] = Blue(r, g, b);
        pairs[1] = Red(r, g, b);
    }

    // Eight pixels of each row at a time, as four-pixel vectors of 32-bit lanes; returns where the blocks are to carry on.
    private static int Vectors(ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom, Span<byte> topLuma, Span<byte> bottomLuma, Span<byte> pairs)
    {
        int width = topLuma.Length, x = 0;
        ReadOnlySpan<uint> topPixels = MemoryMarshal.Cast<byte, uint>(top), bottomPixels = MemoryMarshal.Cast<byte, uint>(bottom);
        Vector128<byte> interleave = Vector128.Create((byte)0, 4, 1, 5, 2, 6, 3, 7, 8, 12, 9, 13, 10, 14, 11, 15);
        for (; x + 8 <= width; x += 8)
        {
            Vector128<uint> t0 = Vector128.Create(topPixels.Slice(x, 4)), t1 = Vector128.Create(topPixels.Slice(x + 4, 4));
            Vector128<uint> b0 = Vector128.Create(bottomPixels.Slice(x, 4)), b1 = Vector128.Create(bottomPixels.Slice(x + 4, 4));
            Store(topLuma[x..], Lumas(t0), Lumas(t1));
            Store(bottomLuma[x..], Lumas(b0), Lumas(b1));

            // Each column's two pixels summed, channel by channel, then each pair of columns: four blocks' sums.
            (Vector128<int> r0, Vector128<int> g0, Vector128<int> bl0) = Pairs(t0, b0);
            (Vector128<int> r1, Vector128<int> g1, Vector128<int> bl1) = Pairs(t1, b1);
            Vector128<int> r = Pairwise(r0, r1), g = Pairwise(g0, g1), bl = Pairwise(bl0, bl1);
            Vector128<int> cb = Vector128.ShiftRightArithmetic((r * -26) - (g * 87) + (bl * 113) + Vector128.Create(512), 10) + Vector128.Create(128);
            Vector128<int> cr = Vector128.ShiftRightArithmetic((r * 112) - (g * 102) - (bl * 10) + Vector128.Create(512), 10) + Vector128.Create(128);
            Vector128<byte> narrowed = Vector128.Narrow(Vector128.Narrow(cb, cr), Vector128<short>.Zero).AsByte();
            Vector128<byte> ordered = Vector128.Shuffle(narrowed, interleave);
            MemoryMarshal.Write(pairs[x..], ordered.AsUInt64().GetElement(0));
        }

        return x;
    }

    // The same arithmetic in x64's SSE4.1, where nearly every Windows computer has it: eight pixels of each row at a time, read and
    // written through pointers into the spans' own memory, which the loop's bound keeps inside them.
    private static unsafe int Sse(ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom, Span<byte> topLuma, Span<byte> bottomLuma, Span<byte> pairs)
    {
        int width = topLuma.Length, x = 0;
        Vector128<int> mask = Vector128.Create(0xFF), half = Vector128.Create(128), lift = Vector128.Create(16), round = Vector128.Create(512);
        Vector128<byte> interleave = Vector128.Create((byte)0, 4, 1, 5, 2, 6, 3, 7, 8, 12, 9, 13, 10, 14, 11, 15);
        fixed (byte* t = top, u = bottom, tl = topLuma, bl = bottomLuma, pr = pairs)
        {
            for (; x + 8 <= width; x += 8)
            {
                Vector128<int> t0 = Sse2.LoadVector128((int*)(t + (x * 4))), t1 = Sse2.LoadVector128((int*)(t + (x * 4) + 16));
                Vector128<int> u0 = Sse2.LoadVector128((int*)(u + (x * 4))), u1 = Sse2.LoadVector128((int*)(u + (x * 4) + 16));
                Sse2.StoreScalar((long*)(tl + x), Bytes(Luma4(t0, mask, half, lift), Luma4(t1, mask, half, lift)).AsInt64());
                Sse2.StoreScalar((long*)(bl + x), Bytes(Luma4(u0, mask, half, lift), Luma4(u1, mask, half, lift)).AsInt64());

                Vector128<int> r0 = Sse2.Add(Sse2.And(Sse2.ShiftRightLogical(t0, 16), mask), Sse2.And(Sse2.ShiftRightLogical(u0, 16), mask));
                Vector128<int> g0 = Sse2.Add(Sse2.And(Sse2.ShiftRightLogical(t0, 8), mask), Sse2.And(Sse2.ShiftRightLogical(u0, 8), mask));
                Vector128<int> b0 = Sse2.Add(Sse2.And(t0, mask), Sse2.And(u0, mask));
                Vector128<int> r1 = Sse2.Add(Sse2.And(Sse2.ShiftRightLogical(t1, 16), mask), Sse2.And(Sse2.ShiftRightLogical(u1, 16), mask));
                Vector128<int> g1 = Sse2.Add(Sse2.And(Sse2.ShiftRightLogical(t1, 8), mask), Sse2.And(Sse2.ShiftRightLogical(u1, 8), mask));
                Vector128<int> b1 = Sse2.Add(Sse2.And(t1, mask), Sse2.And(u1, mask));
                Vector128<int> r = Pairs(r0, r1), g = Pairs(g0, g1), b = Pairs(b0, b1);
                Vector128<int> cb = Sse2.Add(Sse2.ShiftRightArithmetic(Sse2.Add(Sse2.Subtract(Sse2.Subtract(Sse41.MultiplyLow(b, Vector128.Create(113)), Sse41.MultiplyLow(r, Vector128.Create(26))), Sse41.MultiplyLow(g, Vector128.Create(87))), round), 10), half);
                Vector128<int> cr = Sse2.Add(Sse2.ShiftRightArithmetic(Sse2.Add(Sse2.Subtract(Sse2.Subtract(Sse41.MultiplyLow(r, Vector128.Create(112)), Sse41.MultiplyLow(g, Vector128.Create(102))), Sse41.MultiplyLow(b, Vector128.Create(10))), round), 10), half);
                Sse2.StoreScalar((long*)(pr + x), Ssse3.Shuffle(Bytes(cb, cr), interleave).AsInt64());
            }
        }

        return x;
    }

    // Four pixels' brightness, as the plain arithmetic computes it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Luma4(Vector128<int> p, Vector128<int> mask, Vector128<int> half, Vector128<int> lift)
    {
        Vector128<int> b = Sse2.And(p, mask), g = Sse2.And(Sse2.ShiftRightLogical(p, 8), mask), r = Sse2.And(Sse2.ShiftRightLogical(p, 16), mask);
        Vector128<int> sum = Sse2.Add(Sse2.Add(Sse41.MultiplyLow(r, Vector128.Create(47)), Sse41.MultiplyLow(g, Vector128.Create(157))), Sse2.Add(Sse2.ShiftLeftLogical(b, 4), half));
        return Sse2.Add(Sse2.ShiftRightArithmetic(sum, 8), lift);
    }

    // Eight values from 0 to 255 in two vectors, as the low eight bytes of one.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Bytes(Vector128<int> first, Vector128<int> second) =>
        Sse2.PackUnsignedSaturate(Sse41.PackUnsignedSaturate(first, second).AsInt16(), Vector128<short>.Zero);

    // Neighbouring lanes added, as Pairwise does, with x64's own shuffles.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Pairs(Vector128<int> first, Vector128<int> second)
    {
        Vector128<int> a = Sse2.Add(Sse2.Shuffle(first, 0b10_00_10_00), Sse2.Shuffle(first, 0b11_01_11_01));
        Vector128<int> b = Sse2.Add(Sse2.Shuffle(second, 0b10_00_10_00), Sse2.Shuffle(second, 0b11_01_11_01));
        return Sse2.UnpackLow(a.AsInt64(), b.AsInt64()).AsInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Lumas(Vector128<uint> pixels)
    {
        Vector128<int> mask = Vector128.Create(0xFF), p = pixels.AsInt32();
        Vector128<int> b = p & mask, g = Vector128.ShiftRightLogical(p, 8) & mask, r = Vector128.ShiftRightLogical(p, 16) & mask;
        return Vector128.ShiftRightArithmetic((r * 47) + (g * 157) + (b * 16) + Vector128.Create(128), 8) + Vector128.Create(16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(Span<byte> into, Vector128<int> first, Vector128<int> second)
    {
        Vector128<byte> bytes = Vector128.Narrow(Vector128.Narrow(first, second), Vector128<short>.Zero).AsByte();
        MemoryMarshal.Write(into, bytes.AsUInt64().GetElement(0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector128<int> R, Vector128<int> G, Vector128<int> B) Pairs(Vector128<uint> top, Vector128<uint> bottom)
    {
        Vector128<int> mask = Vector128.Create(0xFF), t = top.AsInt32(), u = bottom.AsInt32();
        return (
            (Vector128.ShiftRightLogical(t, 16) & mask) + (Vector128.ShiftRightLogical(u, 16) & mask),
            (Vector128.ShiftRightLogical(t, 8) & mask) + (Vector128.ShiftRightLogical(u, 8) & mask),
            (t & mask) + (u & mask));
    }

    // Neighbouring lanes added: the first vector's 0 and 1, its 2 and 3, then the second's: four columns' sums become two blocks' each.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Pairwise(Vector128<int> first, Vector128<int> second)
    {
        Vector128<int> even = Vector128.Create(0, 2, 0, 2), odd = Vector128.Create(1, 3, 1, 3);
        Vector128<int> a = Vector128.Shuffle(first, even) + Vector128.Shuffle(first, odd), b = Vector128.Shuffle(second, even) + Vector128.Shuffle(second, odd);
        return Vector128.Create(a.GetLower(), b.GetLower());
    }
}

/// <summary>How a picture is converted: the plain arithmetic, portable vectors or x64's SSE4.1; all three give the same bytes.</summary>
internal enum Nv12Path
{
    Plain,
    Portable,
    Sse41,
}
