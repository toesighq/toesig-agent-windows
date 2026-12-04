using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S12-AC1) What live video sends, as the relay checks it (ADR-0070, as the macOS agent's): its payload rules read from the schema
/// copy's frame description, which the protocol package exports from the constants of the relay's own check; each picture in the envelope
/// as live video, under its larger limit; an encoder's pictures packed as the relay reads them, the parameter sets only in a keyframe's
/// description; and the agent's own copy of the relay's check refusing each break the relay refuses, for the reason it refuses it (ADR-0089
/// decision 5). The pictures are a hardware encoder's, made from drawn frames (Fixtures/LiveVideo); no display is captured here.
/// </summary>
internal static class LiveVideoEncodingTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");

    private static readonly string _fixtures = Path.Combine(Repository.Root(), "tests", "Toesig.Agent.Tests", "Fixtures", "LiveVideo");

    public static void Run(Harness h)
    {
        Rules(h);
        Envelope(h);
        Packed(h);
        Packer(h);
        Check(h);
        Converted(h);
        Pointed(h);
        Tracked(h);
    }

    private static void Pointed(Harness h)
    {
        h.Section("the pointer drawn into live video's picture with its shape's corner where Windows says the pointer is, as Windows draws it but for an XOR, drawn as the brightness inverted, at the picture's halving and never past its edges (W35-S12-AC1)");

        static Nv12Frame Black(int width, int height)
        {
            var frame = new Nv12Frame(width, height);
            Array.Fill(frame.Bytes, (byte)16, 0, width * height);
            Array.Fill(frame.Bytes, (byte)128, width * height, width * height / 2);
            return frame;
        }

        static byte Y(Nv12Frame frame, int x, int y) => frame.Bytes[(y * frame.Width) + x];

        // The colour pair covering (x, y): its blue difference and its red.
        static (byte Cb, byte Cr) C(Nv12Frame frame, int x, int y)
        {
            int at = (frame.Width * frame.Height) + ((y / 2) * frame.Width) + ((x / 2) * 2);
            return (frame.Bytes[at], frame.Bytes[at + 1]);
        }

        // A colour pointer: a 4 by 4 square, opaque red.
        byte[] red = [.. Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 0, 0, 255, 255 })];
        var square = new PointerShape(PointerKind.Colour, 4, 4, 16, red);
        Nv12Frame frame = Black(32, 32);
        PointerDrawing.Draw(frame, square, 10, 10, 0);
        h.Expect(Y(frame, 10, 10) == 63 && Y(frame, 13, 13) == 63 && Y(frame, 9, 10) == 16 && Y(frame, 14, 13) == 16 && Y(frame, 10, 9) == 16, "a colour pointer is drawn with its shape's top-left corner where Windows says the pointer is, never moved by its hot spot (DXGI gives the corner), in BT.709's video range (red's brightness 63), and nowhere else");
        h.Equal(C(frame, 10, 10), ((byte)102, (byte)240), "and a colour pair it covers wholly takes its colour exactly as the picture's conversion would: red's 102 and 240");

        Nv12Frame part = Black(32, 32);
        PointerDrawing.Draw(part, new PointerShape(PointerKind.Colour, 1, 2, 4, red[..8]), 10, 10, 0);
        h.Equal(C(part, 10, 10), ((byte)115, (byte)184), "a pair it covers by half moves half way to its colour, the pair blended once for the pixels of it the pointer covers");

        byte[] half = [.. Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 255, 255, 255, 128 })];
        Nv12Frame blended = Black(32, 32);
        PointerDrawing.Draw(blended, new PointerShape(PointerKind.Colour, 4, 4, 16, half), 4, 4, 0);
        h.Equal(Y(blended, 4, 4), (byte)126, "a pointer half see-through is blended half with the screen");

        Nv12Frame halved = Black(32, 32);
        PointerDrawing.Draw(halved, square, 20, 20, 1);
        h.Expect(Y(halved, 10, 10) == 63 && Y(halved, 11, 11) == 63 && Y(halved, 12, 12) == 16, "on a picture made at a halving of the display, it is drawn at that halving, in place and in size");
        Nv12Frame leftOfEdge = Black(32, 32);
        PointerDrawing.Draw(leftOfEdge, square, -1, -1, 1);
        h.Expect(Y(leftOfEdge, 0, 0) == 63 && Y(leftOfEdge, 1, 1) == 16, "and one partly past the top and left edges is halved towards minus infinity, so it is not pushed a picture pixel in");
        var odd = new PointerShape(PointerKind.Colour, 3, 3, 12, red[..36]);
        Nv12Frame oddHalved = Black(32, 32);
        PointerDrawing.Draw(oddHalved, odd, 20, 20, 1);
        h.Expect(Y(oddHalved, 11, 11) == 63 && Y(oddHalved, 12, 12) == 16, "a shape of an odd size keeps its last column and row at a halving");

        Nv12Frame edge = Black(32, 32);
        PointerDrawing.Draw(edge, square, -2, -2, 0);
        PointerDrawing.Draw(edge, square, 30, 31, 0);
        PointerDrawing.Draw(edge, square, 400, 400, 0);
        bool threw = false;
        try
        {
            // Places so far out that the size of what the pointer touches would wrap, were it worked out before refusing them.
            PointerDrawing.Draw(edge, square, int.MaxValue, int.MinValue, 0);
            PointerDrawing.Draw(edge, square, int.MaxValue, 1, 0);
            PointerDrawing.Draw(edge, square, 1, int.MaxValue, 0);
        }
        catch (ArgumentException)
        {
            threw = true;
        }

        h.Expect(!threw && Y(edge, 0, 0) == 63 && Y(edge, 1, 1) == 63 && Y(edge, 31, 31) == 63 && Y(edge, 2, 2) == 16, "a pointer at the picture's edge is drawn as far as the edge and no further, and one past it, however far, not at all");

        // A monochrome pointer of one row, four pixels: AND 0 XOR 0 black, AND 0 XOR 1 white, AND 1 XOR 0 the screen, AND 1 XOR 1 inverted.
        byte[] masks = [0b0011_0000, 0b0101_0000];
        Nv12Frame grey = Black(8, 2);
        Array.Fill(grey.Bytes, (byte)100, 0, 16);
        PointerDrawing.Draw(grey, new PointerShape(PointerKind.Monochrome, 4, 1, 1, masks), 0, 0, 0);
        h.Expect(Y(grey, 0, 0) == 16 && Y(grey, 1, 0) == 235 && Y(grey, 2, 0) == 100 && Y(grey, 3, 0) == 151, "a monochrome pointer as Windows draws one: black, white, the screen and the screen's brightness inverted");

        byte[] masked = [10, 20, 30, 0, 255, 255, 255, 255, 0, 0, 0, 255, 0, 0, 0, 0];
        Nv12Frame mask = Black(8, 2);
        Array.Fill(mask.Bytes, (byte)100, 0, 16);
        PointerDrawing.Draw(mask, new PointerShape(PointerKind.MaskedColour, 4, 1, 16, masked), 0, 0, 0);
        h.Expect(Y(mask, 0, 0) == 34 && Y(mask, 1, 0) == 151 && Y(mask, 2, 0) == 100 && Y(mask, 3, 0) == 16, "a masked one: its colour where its mask is 0 (this one's brightness 34), the screen's brightness inverted where it is XORed with a colour, untouched where XORed with black");

        PointerShape[] refused = [square with { Bytes = red[..20] }, square with { Width = 300 }, square with { Pitch = 12 }, new PointerShape(PointerKind.Monochrome, 4, 1, 1, [0b0011_0000])];
        h.Expect(refused.All(shape => !shape.Whole), "a shape whose bytes do not hold what it says (too few, rows shorter than its width, a monochrome shape without its second mask), or larger than any pointer, is refused");
        Nv12Frame untouched = Black(32, 32);
        byte[] before = [.. untouched.Bytes];
        foreach (PointerShape shape in refused)
        {
            PointerDrawing.Draw(untouched, shape, 10, 10, 0);
        }

        h.Expect(untouched.Bytes.AsSpan().SequenceEqual(before), "and is not drawn");
        h.Expect(!new PointerShape(PointerKind.Colour, 4, 1, 5000, new byte[5000]).Whole, "nor one whose rows are longer than any pointer's");
        h.Expect(!new PointerShape(PointerKind.Colour, 1, 2, 1 << 30, new byte[8]).Whole && !new PointerShape(PointerKind.Monochrome, 1, 2, 1 << 29, new byte[8]).Whole, "nor one whose rows are so long that its size would overflow the arithmetic that checks it (the security review of the pointer)");
    }

    private static void Tracked(Harness h)
    {
        h.Section("the pointer as Windows tells it, once, to whichever acquires the frame: counted as it changes, a hidden one one value, a shape that cannot be used drawing none, and forgotten with the duplication (W35-S12-AC1)");

        byte[] red = [.. Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 0, 0, 255, 255 })];
        var asked = new List<byte[]>();
        (bool Ok, int Type, int Width, int Height, int Pitch) answer = (true, 2, 4, 4, 16);
        var pointer = new PointerTracker();
        bool overwrote = false;
        bool Read(byte[] buffer, out int type, out int width, out int height, out int pitch)
        {
            asked.Add(buffer);
            overwrote |= ReferenceEquals(buffer, pointer.Shape?.Bytes);
            red.CopyTo(buffer, 0);
            (type, width, height, pitch) = (answer.Type, answer.Width, answer.Height, answer.Pitch);
            return answer.Ok;
        }

        pointer.Take(0, 5, 6, true, 64, Read);
        h.Expect(pointer.Changes == 0 && pointer.Position == default && pointer.Shape is null && asked.Count == 0, "a frame that does not say the mouse was updated changes nothing, and no shape is asked for");
        pointer.Take(1, 5, 6, true, 0, Read);
        h.Expect(pointer.Position == (5, 6, true) && pointer.Changes == 1, "a frame that moved it: where its shape's corner now is, counted");
        pointer.Take(1, 5, 6, true, 0, Read);
        h.Equal(pointer.Changes, 1L, "the same place again is not a change");
        pointer.Take(1, 9, 9, false, 0, Read);
        pointer.Take(1, 40, 40, false, 0, Read);
        h.Expect(pointer.Position == (0, 0, false) && pointer.Changes == 2, "hidden, it is one value wherever Windows says it is, so moves while it is hidden make no new picture");

        pointer.Take(1, 5, 6, true, 64, Read);
        h.Expect(pointer.Shape is { Kind: PointerKind.Colour, Width: 4, Height: 4, Pitch: 16, Whole: true } && pointer.Changes == 4, "a frame with a new shape: the shape read before the frame is released, counted");
        answer = (true, 1, 4, 2, 1);
        pointer.Take(1, 5, 6, true, 8, Read);
        h.Expect(pointer.Shape is { Kind: PointerKind.Monochrome, Height: 1 }, "a monochrome shape's height is its own, half of both masks' as Windows gives it");

        answer = (true, 2, 4, 4, 16);
        pointer.Take(1, 5, 6, true, 64, Read);
        pointer.Take(1, 5, 6, true, 64, Read);
        h.Expect(asked.Count == 4 && ReferenceEquals(asked[2], asked[0]) && ReferenceEquals(asked[3], asked[1]) && !overwrote, "a pointer that keeps changing reuses its buffers: after its first two shapes nothing is allocated, and the shape being drawn is never the buffer read into (the security review of the pointer)");

        long changes = pointer.Changes;
        pointer.Take(1, 5, 6, true, PointerTracker.MostShapeBytes + 1, Read);
        h.Expect(pointer.Shape is null && pointer.Changes == changes + 1 && asked.Count == 4, "a shape larger than any pointer is not read, and draws no pointer rather than the last one (the reviews of the pointer)");
        pointer.Take(1, 5, 6, true, 64, Read);
        answer = (false, 2, 4, 4, 16);
        pointer.Take(1, 5, 6, true, 64, Read);
        h.Expect(pointer.Shape is null, "nor does one Windows could not give");
        answer = (true, 3, 4, 4, 16);
        pointer.Take(1, 5, 6, true, 64, Read);
        bool unknown = pointer.Shape is null;
        answer = (true, 2, 300, 4, 1200);
        pointer.Take(1, 5, 6, true, 64, Read);
        h.Expect(unknown && pointer.Shape is null, "nor one of a kind Windows does not define, or larger than any pointer");

        answer = (true, 2, 4, 4, 16);
        pointer.Take(1, 5, 6, true, 64, Read);
        changes = pointer.Changes;
        pointer.Clear();
        h.Expect(pointer.Shape is null && pointer.Position == default && pointer.Changes == changes + 1, "forgotten with the duplication that told it, so a new one's first frame tells it again and no pointer is drawn at its old place meanwhile");
    }

    private static void Converted(Harness h)
    {
        h.Section("the screen's pixels become NV12 in BT.709's video range, pixel for pixel, the vector paths giving the plain path's bytes (W35-S12-AC1)");

        // BT.709's video-range values for each colour, which BT.601's would miss: red's brightness would be 81, not 63.
        (string Name, byte R, byte G, byte B, int Y, int Cb, int Cr)[] colours =
        [
            ("black", 0, 0, 0, 16, 128, 128), ("white", 255, 255, 255, 235, 128, 128), ("red", 255, 0, 0, 63, 102, 240),
            ("green", 0, 255, 0, 173, 42, 26), ("blue", 0, 0, 255, 32, 240, 118), ("mid grey", 128, 128, 128, 126, 128, 128),
        ];
        string[] off = [.. colours.Where(c =>
        {
            Nv12Frame frame = Converted(Solid(4, 2, c.R, c.G, c.B), 4, 2, 16, 4, 2, Nv12Path.Plain);
            return Math.Abs(frame.Bytes[0] - c.Y) > 1 || Math.Abs(frame.Bytes[8] - c.Cb) > 1 || Math.Abs(frame.Bytes[9] - c.Cr) > 1;
        }).Select(c => c.Name)];
        h.Expect(off.Length == 0, off.Length == 0 ? "black, white, red, green, blue and grey are each within a level of BT.709's video-range values" : "off: " + string.Join(", ", off));
        Nv12Frame grey = Converted(Solid(2, 2, 77, 77, 77), 2, 2, 8, 2, 2, Nv12Path.Plain);
        h.Expect(grey.Bytes[4] == 128 && grey.Bytes[5] == 128, "a grey has no colour at all: both of its colour values are 128");

        byte[] corner = Solid(4, 4, 0, 0, 0);
        foreach ((int x, int y) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
        {
            corner.AsSpan((((y * 4) + x) * 4), 3).Fill(255);
        }

        Nv12Frame laid = Converted(corner, 4, 4, 16, 4, 4, Nv12Path.Plain);
        h.Expect(laid.Bytes.AsSpan(0, 16).SequenceEqual(new byte[] { 235, 235, 16, 16, 235, 235, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), "the brightness plane comes first, row by row, the picture's width each");
        h.Expect(laid.Bytes.Length == 24 && laid.Bytes.AsSpan(16).SequenceEqual(new byte[] { 128, 128, 128, 128, 128, 128, 128, 128 }), "then each two-by-two block's colour pair, blue's then red's, half the size each way");
        byte[] mixed = Solid(2, 2, 0, 0, 0);
        mixed.AsSpan(0, 3).Fill(255);
        Nv12Frame quarter = Converted(mixed, 2, 2, 8, 2, 2, Nv12Path.Plain);
        h.Expect(quarter.Bytes[4] == 128 && quarter.Bytes[5] == 128 && quarter.Bytes[0] == 235 && quarter.Bytes[1] == 16, "a block's colour pair is computed from all four of its pixels");

        byte[] odd = Solid(5, 3, 0, 0, 0);
        for (int y = 0; y < 3; y++)
        {
            odd.AsSpan(((y * 5) + 4) * 4, 3).Fill(255);
        }

        odd.AsSpan(2 * 5 * 4, 5 * 4).Fill(255);
        Nv12Frame cropped = Converted(odd, 5, 3, 20, 4, 2, Nv12Path.Plain);
        h.Expect(cropped.Bytes.AsSpan(0, 8).ToArray().All(v => v == 16), "an odd source's last column and row are left out, never squeezed in");
        h.Expect(Nv12.SizeFor(1365, 767) == (1364, 766) && Nv12.SizeFor(1920, 1080) == (1920, 1080), "and the size sent is the source's, each made even");

        var random = new Random(35);
        Nv12Path[] paths = Nv12.Fastest == Nv12Path.Sse41 ? [Nv12Path.Portable, Nv12Path.Sse41] : [Nv12Path.Portable];
        string[] differ = [];
        // Enough pixels that every rounding boundary of the colour arithmetic is met: two million and more across the widths.
        foreach (int width in new[] { 2, 6, 8, 10, 14, 16, 18, 22, 30, 64, 70, 1920 })
        {
            int stride = (width * 4) + 12, height = width == 1920 ? 1080 : 64;
            byte[] pixels = new byte[stride * height];
            random.NextBytes(pixels);
            byte[] plain = Converted(pixels, width, height, stride, width, height, Nv12Path.Plain).Bytes;
            differ = [.. differ, .. paths.Where(path => !Converted(pixels, width, height, stride, width, height, path).Bytes.AsSpan().SequenceEqual(plain)).Select(path => $"{path} at {width}")];
        }

        h.Expect(differ.Length == 0, differ.Length == 0 ? $"random pictures of twelve widths, with padded rows, give the plain way's bytes by every other way this processor can run ({string.Join(" and ", paths)})" : "differ: " + string.Join(", ", differ));
        h.Expect(Nv12.Fastest != Nv12Path.Plain, $"and the agent uses the quickest of them, here {Nv12.Fastest}");

        bool Refuses(Action convert)
        {
            try
            {
                convert();
                return false;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }

        byte[] small = new byte[8 * 4 * 4];
        h.Expect(Refuses(() => Nv12.Convert(small, 4, 4, 16, new Nv12Frame(8, 4))) && Refuses(() => Nv12.Convert(small, 8, 4, 32, new Nv12Frame(4, 4))), "a source smaller than the picture, or more than a pixel larger, is refused: nothing is scaled here");
        h.Expect(Refuses(() => Nv12.Convert(small, 8, 4, 16, new Nv12Frame(8, 4))) && Refuses(() => Nv12.Convert(small.AsSpan(0, 64), 8, 4, 32, new Nv12Frame(8, 4))), "and so is a stride shorter than a row, or too few bytes for the rows");
        h.Expect(Refuses(() => _ = new Nv12Frame(3, 4)) && Refuses(() => _ = new Nv12Frame(4, 0)), "an NV12 picture of an odd or empty size is never made");
        h.Expect(Nv12.Halving(1920, 3840) == 0 && Nv12.Halving(3840, 3840) == 0 && Nv12.Halving(5120, 3840) == 1 && Nv12.Halving(7680, 3840) == 1 && Nv12.Halving(1920, 1280) == 1, "a display is sent at its own size up to 3,840 pixels, and wider ones at the largest halving that fits");
    }

    private static Nv12Frame Converted(byte[] bgra, int width, int height, int stride, int toWidth, int toHeight, Nv12Path path)
    {
        var frame = new Nv12Frame(toWidth, toHeight);
        Nv12.Convert(bgra, width, height, stride, frame, path);
        return frame;
    }

    private static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (b, g, r, 255);
        }

        return pixels;
    }

    private static void Packed(Harness h)
    {
        h.Section("a hardware encoder's pictures are packed as the relay reads them (W35-S12-AC1)");

        VideoRules rules = ProtocolSchema.Embedded.Video;
        List<(bool Keyframe, byte[] Bytes)> pictures = Pictures("encoder-640x360.txt");
        var packer = new VideoPacker(rules);
        List<PackedPicture> packed = [.. pictures.Select(p => packer.Pack(p.Bytes))];
        h.Expect(pictures.Count == 8 && packed.All(p => p.Payload is not null && p.Problem is null), "all eight are packed, none refused");
        h.Expect(packed.Select(p => p.IsKeyframe).SequenceEqual(pictures.Select(p => p.Keyframe)), "each is a keyframe exactly when the encoder made it one: the first, and the sixth it was asked for");
        h.Expect(packed.All(p => VideoPayloadCheck.Problem(p.Payload, p.IsKeyframe, rules) is null), "and every payload passes the agent's copy of the relay's check");
        h.Expect(packed.All(p => (p.Payload![1] == 1) == p.IsKeyframe), "a keyframe carries its description and no other picture does, as the Mac sends them");
        h.Expect(packed.All(p => UnitTypes(p.Payload!).All(t => t is not (7 or 8))), "the parameter sets travel only in the description, never among the units");
        h.Expect(packed.Zip(pictures).All(pair => UnitTypes(pair.First.Payload!).SequenceEqual(AnnexB.Units(pair.Second.Bytes).Select(u => pair.Second.Bytes[u.Offset] & 0x1F).Where(t => t is not (7 or 8)))), "every other unit is kept, in the encoder's order");
        byte[] first = packed[0].Payload!;
        h.Expect(first[4] == 1 && first[5] == 100 && first[7] == 51 && first[8] == 0xFF && first[9] == 0xE1, "the description is avcC: version 1, High profile at level 5.1, four-byte lengths, one sequence parameter set");

        string payloads = Path.Combine(_fixtures, "payloads-640x360.txt");
        string written = string.Join('\n', packed.Select(p => $"{(p.IsKeyframe ? 1 : 0)} {Convert.ToHexStringLower(p.Payload!)}")) + "\n";
        if (Environment.GetEnvironmentVariable("TOESIG_WRITE_VIDEO_PAYLOADS") == "1")
        {
            File.WriteAllText(payloads, PayloadsHeader + written);
            h.Expect(false, "the payloads were written to the fixture: run again without TOESIG_WRITE_VIDEO_PAYLOADS");
        }
        else
        {
            h.Equal(string.Concat(File.ReadAllLines(payloads).Where(line => !line.StartsWith('#')).Select(line => line + "\n")), written, "and the payloads are those in the fixture the private repository holds to the relay's own check, byte for byte");
        }
    }

    private const string PayloadsHeader = """
        # The payloads the Windows agent packs from encoder-640x360.txt (W35-S12, ADR-0089), one a line: 1 for a keyframe or 0, then the bytes in
        # hex. The agent's tests hold its packer to these bytes, and the private repository's checks hold them to the relay's own parser.

        """;

    private static void Packer(Harness h)
    {
        h.Section("the packer leaves out what the relay refuses and refuses what it cannot describe (W35-S12-AC1)");

        VideoRules rules = ProtocolSchema.Embedded.Video;
        byte[] key = Pictures("encoder-640x360.txt")[0].Bytes;
        byte[] sps = Unit(key, 7), pps = Unit(key, 8), idr = Unit(key, 5), aud = Unit(key, 9);
        byte[] delta = Unit(Pictures("encoder-640x360.txt")[1].Bytes, 1);
        byte[] expected = new VideoPacker(rules).Pack(Stream(aud, sps, pps, idr)).Payload!;

        h.Expect(new VideoPacker(rules).Pack(Stream3(aud, sps, pps, idr)).Payload?.AsSpan().SequenceEqual(expected) == true, "three-byte start codes read as four-byte ones do");
        h.Expect(new VideoPacker(rules).Pack([.. Stream(aud, sps, pps, idr), 0, 0, 0]).Payload?.AsSpan().SequenceEqual(expected) == true, "and zero bytes after the last unit are padding, not part of it");
        byte[] filler = [0x0C, 0xFF, 0xFF, 0x80], endOfSequence = [0x0A];
        h.Expect(new VideoPacker(rules).Pack(Stream(aud, sps, pps, filler, idr, endOfSequence)).Payload?.AsSpan().SequenceEqual(expected) == true, "filler data and an end of sequence are left out: the relay allows neither, and neither is needed to decode");
        byte[] sei = Sei(rules.MaxSeiBytes), seiTooLong = Sei(rules.MaxSeiBytes + 1);
        PackedPicture withSei = new VideoPacker(rules).Pack(Stream(aud, sps, pps, sei, idr));
        h.Expect(withSei.Payload is not null && UnitTypes(withSei.Payload).Contains(6), "a supplemental message within the copy's limit is kept");
        h.Expect(new VideoPacker(rules).Pack(Stream(aud, sps, pps, seiTooLong, idr)).Payload?.AsSpan().SequenceEqual(expected) == true, "and one a byte longer is left out, rather than the picture refused");

        var packer = new VideoPacker(rules);
        _ = packer.Pack(Stream(aud, sps, pps, idr));
        PackedPicture later = packer.Pack(Stream(aud, idr));
        h.Expect(later.Payload?.AsSpan().SequenceEqual(expected) == true, "a keyframe the encoder gives without parameter sets is described with the last ones it gave");
        h.Expect(packer.Pack(Stream(aud, sps, pps, delta)) is { Payload: not null, IsKeyframe: false } same && same.Payload[1] == 0, "the same parameter sets again on a picture that is not a keyframe change nothing");
        byte[] otherPps = [.. pps];
        otherPps[^1] ^= 0x01;
        h.Expect(packer.Pack(Stream(aud, otherPps, delta)) is { Payload: null, NeedsKeyframe: true }, "new parameter sets between keyframes: not sent, and a keyframe is needed, since a decoder could not follow them");
        h.Expect(new VideoPacker(rules).Pack(Stream(aud, idr)) is { Payload: null, Problem: { } none } && none.Contains("no parameter sets", StringComparison.Ordinal), "a first keyframe with no parameter sets at all is refused: there is nothing to describe it with");
        h.Expect(new VideoPacker(rules).Pack(Stream(sps, pps)) is { Payload: null }, "parameter sets alone are no picture");
        h.Expect(new VideoPacker(rules).Pack([]) is { Payload: null } && new VideoPacker(rules).Pack([1, 2, 3, 4]) is { Payload: null }, "nor is nothing, or bytes with no start code");
        byte[] forbidden = [.. idr];
        forbidden[0] |= 0x80;
        h.Expect(new VideoPacker(rules).Pack(Stream(sps, pps, forbidden)) is { Payload: null }, "a unit with its forbidden bit set refuses the picture");

        byte[] level52 = [.. sps];
        level52[3] = 52;
        h.Expect(new VideoPacker(rules).Pack(Stream(level52, pps, idr)) is { Payload: null, Problem: { } high } && high.Contains("would refuse", StringComparison.Ordinal) && high.Contains("level 52", StringComparison.Ordinal), "a keyframe the relay would refuse (level 5.2) is not given back: the span ends as a failure rather than send it");
        h.Expect(Packs(rules, Built(100, 51, 543, 67)) && !Packs(rules, Built(100, 51, 544, 16)) && !Packs(rules, Built(100, 51, 16, 544)), "a picture 543 macroblocks wide is described; one a macroblock wider or taller than level 5.1 allows is refused");
        h.Expect(Packs(rules, Built(100, 51, 256, 144)) && !Packs(rules, Built(100, 51, 256, 145)), "36,864 macroblocks in all is described; 36,880 is refused");
        h.Expect(Packs(rules, Built(66, 30, 40, 23)) && Packs(rules, Built(77, 40, 120, 68)) && !Packs(rules, Built(88, 40, 120, 68)), "Baseline and Main are described as High is; a profile the copy does not list is refused");
        byte[]? baseline = new VideoPacker(rules).Pack(Stream(Built(66, 30, 40, 23), pps, idr)).Payload;
        h.Expect(baseline is not null && BinaryPrimitives.ReadUInt16BigEndian(baseline.AsSpan(2)) == 6 + 2 + Built(66, 30, 40, 23).Length + 1 + 2 + pps.Length, "and only a high profile's description carries the extension");
    }

    private static void Check(Harness h)
    {
        h.Section("the agent's copy of the relay's check refuses each break the relay refuses, for its reason (W35-S12-AC1)");

        VideoRules rules = ProtocolSchema.Embedded.Video;
        List<(bool Keyframe, byte[] Bytes)> pictures = Pictures("encoder-640x360.txt");
        var packer = new VideoPacker(rules);
        byte[] key = packer.Pack(pictures[0].Bytes).Payload!, delta = packer.Pack(pictures[1].Bytes).Payload!;
        int length = BinaryPrimitives.ReadUInt16BigEndian(key.AsSpan(2));
        h.Expect(VideoPayloadCheck.Problem(key, true, rules) is null && VideoPayloadCheck.Problem(delta, false, rules) is null, "a keyframe and a picture after it, as packed, pass");

        (string Break, byte[] Payload, bool Keyframe, string Reason)[] breaks =
        [
            ("too short", key[..3], true, "shorter than its own header"),
            ("another version", With(key, 0, (byte)(rules.PayloadVersion + 1)), true, "payload version"),
            ("an unknown flag", With(delta, 1, 2), false, "unknown flags"),
            ("a length with no description", With(With(delta, 2, 0), 3, 9), false, "a description length with no description"),
            ("a description too long", With(With(key, 2, (byte)((rules.MaxDescriptionBytes + 1) >> 8)), 3, (byte)((rules.MaxDescriptionBytes + 1) & 0xFF)), true, "a description of"),
            ("a keyframe with no description", [.. new byte[] { (byte)rules.PayloadVersion, 0, 0, 0 }, .. key[(4 + length)..]], true, "a keyframe without its description"),
            ("a description past the payload", With(key, 2, 0x01).AsSpan(0, 4 + 200).ToArray(), true, "the description runs past the payload"),
            ("not avcC", With(key, 4, 2), true, "not an avcC description"),
            ("a profile not listed", With(key, 5, 88), true, "H.264 profile 88"),
            ("a level above the copy's", With(key, 7, (byte)(rules.MaxLevelIdc + 1)), true, $"H.264 level {rules.MaxLevelIdc + 1}"),
            ("two-byte lengths", With(key, 8, 0xFD), true, "four-byte lengths"),
            ("two sequence parameter sets", With(key, 9, 0xE2), true, "not exactly one sequence parameter set"),
            ("no picture parameter set", With(key, PictureSetCount(key), 0), true, "not one to four picture parameter sets"),
            ("something after the sets", Inserted(key, 4 + length, [0xFC, 0xF8, 0xF8, 0x01], 4), true, "not the avcC's extension"),
            ("a record that disagrees with its set", With(key, 7, (byte)(rules.MaxLevelIdc - 1)), true, "disagrees with its description"),
            ("no picture at all", key[..(4 + length)], true, "no picture"),
            ("a unit length past the end", With(delta, 4, 0x7F), false, "runs past the payload"),
            ("an empty unit", [.. delta[..4], 0, 0, 0, 0, .. delta[4..]], false, "an empty unit"),
            ("a unit's forbidden bit", With(delta, 8, (byte)(delta[8] | 0x80)), false, "forbidden bit"),
            ("a parameter set among the units", With(delta, 8, (byte)((delta[8] & 0xE0) | 7)), false, "unit type 7"),
            ("a supplemental message too long", [.. delta[..4], .. Length(rules.MaxSeiBytes + 1), .. Sei(rules.MaxSeiBytes + 1), .. delta[4..]], false, "a supplemental message of"),
            ("an IDR picture not marked as a keyframe", key, false, "not marked as a keyframe"),
            ("a keyframe with no IDR picture", [.. key[..(4 + length)], .. delta[4..]], true, "a keyframe with no IDR picture"),
        ];
        string[] missed = [.. breaks.Where(b => VideoPayloadCheck.Problem(b.Payload, b.Keyframe, rules) is not { } why || !why.Contains(b.Reason, StringComparison.Ordinal)).Select(b => $"{b.Break} ({VideoPayloadCheck.Problem(b.Payload, b.Keyframe, rules) ?? "passed"})")];
        h.Expect(missed.Length == 0, missed.Length == 0 ? $"each of {breaks.Length} breaks is refused, each for its own reason" : "not refused for its reason: " + string.Join("; ", missed));
        h.Expect(VideoPayloadCheck.Problem([.. delta[..4], .. Length(rules.MaxSeiBytes), .. Sei(rules.MaxSeiBytes), .. delta[4..]], false, rules) is null, "while a supplemental message of exactly the copy's limit passes");
    }

    // The pictures in a fixture file: each line's keyframe flag and bytes, comment lines left out.
    private static List<(bool Keyframe, byte[] Bytes)> Pictures(string name) =>
        [.. File.ReadAllLines(Path.Combine(_fixtures, name)).Where(line => line.Length > 0 && !line.StartsWith('#')).Select(line => (line[0] == '1', Convert.FromHexString(line[2..])))];

    private static List<int> UnitTypes(byte[] payload)
    {
        int at = 4 + BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2));
        var types = new List<int>();
        while (at + 4 <= payload.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(at));
            types.Add(payload[at + 4] & 0x1F);
            at += 4 + length;
        }

        return types;
    }

    private static byte[] Unit(byte[] annexB, int type)
    {
        (int offset, int length) = AnnexB.Units(annexB).First(u => (annexB[u.Offset] & 0x1F) == type);
        return annexB.AsSpan(offset, length).ToArray();
    }

    private static byte[] Stream(params byte[][] units) => [.. units.SelectMany(unit => new byte[] { 0, 0, 0, 1 }.Concat(unit))];

    private static byte[] Stream3(params byte[][] units) => [.. units.SelectMany(unit => new byte[] { 0, 0, 1 }.Concat(unit))];

    // A supplemental message of exactly this many bytes, its header included.
    private static byte[] Sei(int length) => [0x06, .. Enumerable.Repeat((byte)0x55, length - 2), 0x80];

    private static byte[] Length(int length)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)length);
        return bytes;
    }

    private static byte[] With(byte[] bytes, int at, byte value)
    {
        byte[] copy = [.. bytes];
        copy[at] = value;
        return copy;
    }

    // The bytes with more inserted at a place, the description's length grown by as many.
    private static byte[] Inserted(byte[] payload, int at, byte[] more, int grow)
    {
        byte[] copy = [.. payload[..at], .. more, .. payload[at..]];
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(2), (ushort)(BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2)) + grow));
        return copy;
    }

    // Where a keyframe's description says how many picture parameter sets follow: after its one sequence parameter set.
    private static int PictureSetCount(byte[] payload) => 4 + 6 + 2 + BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(4 + 6));

    private static bool Packs(VideoRules rules, byte[] sps)
    {
        byte[] key = Pictures("encoder-640x360.txt")[0].Bytes;
        return new VideoPacker(rules).Pack(Stream(sps, Unit(key, 8), Unit(key, 5))).Payload is not null;
    }

    // A sequence parameter set written bit by bit: the profile and level given, a picture of so many macroblocks, nothing else set.
    private static byte[] Built(int profile, int level, int widthMacroblocks, int heightMacroblocks)
    {
        var bits = new List<int>();
        void Put(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                bits.Add((value >> i) & 1);
            }
        }

        void Exp(int value)
        {
            int code = value + 1, size = 0;
            while ((code >> size) > 1)
            {
                size++;
            }

            Put(0, size);
            Put(code, size + 1);
        }

        Put(profile, 8);
        Put(0, 8);
        Put(level, 8);
        Exp(0);
        if (profile == 100)
        {
            Exp(1);
            Exp(0);
            Exp(0);
            Put(0, 1);
            Put(0, 1);
        }

        Exp(0);
        Exp(2);
        Exp(1);
        Put(0, 1);
        Exp(widthMacroblocks - 1);
        Exp(heightMacroblocks - 1);
        Put(1, 1);
        Put(1, 1);
        Put(0, 1);
        Put(0, 1);
        Put(1, 1);
        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        var raw = new List<byte> { 0x67 };
        for (int i = 0; i < bits.Count; i += 8)
        {
            raw.Add((byte)bits.Skip(i).Take(8).Aggregate(0, (value, bit) => (value << 1) | bit));
        }

        // Emulation prevention: a 03 after two zeros wherever the next byte is 3 or less.
        var unit = new List<byte>();
        int zeros = 0;
        foreach (byte value in raw)
        {
            if (zeros >= 2 && value <= 3)
            {
                unit.Add(3);
                zeros = 0;
            }

            unit.Add(value);
            zeros = value == 0 ? zeros + 1 : 0;
        }

        return [.. unit];
    }

    private static void Rules(Harness h)
    {
        h.Section("live video's rules are the schema copy's, read whole or refused (W35-S12-AC1)");

        using JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Repository.Root(), "protocol", "schema.json")));
        JsonElement frame = file.RootElement.GetProperty("$frame");
        JsonElement video = frame.GetProperty("video");
        VideoRules rules = ProtocolSchema.Embedded.Video;
        static int[] List(JsonElement parent, string name) => [.. parent.GetProperty(name).EnumerateArray().Select(item => item.GetInt32())];
        h.Expect(
            rules.PayloadVersion == video.GetProperty("payloadVersion").GetInt32()
            && rules.MaxDescriptionBytes == video.GetProperty("maxDescriptionBytes").GetInt32()
            && rules.MaxLevelIdc == video.GetProperty("maxLevelIdc").GetInt32()
            && rules.MaxFrameMacroblocks == video.GetProperty("maxFrameMacroblocks").GetInt32()
            && rules.MaxSideMacroblocks == video.GetProperty("maxSideMacroblocks").GetInt32()
            && rules.MaxSeiBytes == video.GetProperty("maxSeiBytes").GetInt32()
            && rules.MaxWidthPx == video.GetProperty("maxWidthPx").GetInt32()
            && rules.MaxFps == video.GetProperty("maxFps").GetInt32()
            && rules.MaxBitsPerSecond == video.GetProperty("maxBitsPerSecond").GetInt32(),
            "every limit is the copy's, read apart from the agent's own reading");
        h.Expect(
            rules.UnitTypes.SequenceEqual(List(video, "unitTypes")) && rules.Profiles.SequenceEqual(List(video, "profiles")) && rules.AvccExtensionProfiles.SequenceEqual(List(video, "avccExtensionProfiles")),
            "and so is every list: the unit types a picture may carry, the profiles and those whose description has its extension");
        h.Expect(
            ProtocolSchema.Embedded.MaxVideoPayloadBytes == frame.GetProperty("maxVideoPayloadBytes").GetInt32()
            && ProtocolSchema.Embedded.StreamKinds.Count == frame.GetProperty("streamKinds").EnumerateObject().Count()
            && frame.GetProperty("streamKinds").EnumerateObject().All(kind => ProtocolSchema.Embedded.StreamKinds.TryGetValue(kind.Name, out byte value) && value == kind.Value.GetInt32()),
            "and the video limit and each stream's byte");
        h.Expect(
            rules.MaxWidthPx == Core.Video.LiveVideoController.WidestPixels && rules.MaxFps == Core.Video.LiveVideoController.MostFramesPerSecond && rules.MaxBitsPerSecond == Core.Video.LiveVideoController.MostBitsPerSecond,
            "the controller's own bounds are the copy's: 3,840 pixels, 15 frames and 2,000,000 bits a second");

        (string Change, string Because)[] breaks =
        [
            ("delete:video", "no payload rules"),
            ("delete:streamKinds", "no stream kinds"),
            ("delete:maxVideoPayloadBytes", "no video limit"),
            ("delete:video.unitTypes", "no unit types"),
            ("set:video.unitTypes=[1, 5, 32]", "a unit type past 31"),
            ("set:video.unitTypes=[1, 5, 5]", "a unit type twice"),
            ("set:video.unitTypes=[]", "no unit type at all"),
            ("set:video.profiles=[66, \"77\"]", "a profile written as text"),
            ("set:video.maxDescriptionBytes=65536", "a description longer than two bytes can say"),
            ("set:video.payloadVersion=256", "a version past a byte"),
            ("set:video.maxSeiBytes=0", "a supplemental message limit of nothing"),
            ("set:video.maxFps=1.5", "a frame rate that is not whole"),
            ("set:streamKinds={\"screen\": 0}", "no video stream"),
            ("set:streamKinds={\"screen\": 0, \"video\": 0}", "two streams with one byte"),
            ("set:streamKinds={\"screen\": 0, \"video\": 300}", "a stream byte past 255"),
        ];
        string[] loaded = [.. breaks.Where(b => !Refused(Planted(b.Change))).Select(b => b.Because)];
        h.Expect(loaded.Length == 0, loaded.Length == 0 ? $"a copy whose frame description lacks a rule or breaks one refuses to load, never half read ({breaks.Length} breaks)" : "loaded with: " + string.Join(", ", loaded));
        h.Expect(!Refused(Planted("set:video.extra=1")), "while a rule the agent does not use yet is left alone, as a newer relay's extra field is");
    }

    private static void Envelope(Harness h)
    {
        h.Section("a live video picture goes in the envelope as live video, under its larger limit (W35-S12-AC1)");

        var held = new HeldMembership(Guid.Parse("11223344-5566-4778-8899-aabbccddeeff"));
        var identity = new FrameIdentity(_tenant, _device, held);
        byte[] payload = Encoding.ASCII.GetBytes("picture");
        byte video = ProtocolSchema.Embedded.StreamKinds["video"], screen = ProtocolSchema.Embedded.StreamKinds["screen"];
        byte[] frame = FrameEnvelope.Encode(FrameKind.Video, identity, 0, 7, 1_700_000_000_000, true, 0, payload) ?? [];
        h.Expect(frame.Length == 76 + payload.Length && frame[73] == video && video == 3, "the stream's byte is the copy's for video, 3");
        h.Expect(frame[6] == 1 && frame[7] == 0 && frame[72] == 0 && BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(8)) == 7u, "with its keyframe flag, the main display, no change score and its own sequence, as the Mac sends it");
        h.Equal(FrameEnvelope.Encode(identity, 0, 7, 1_700_000_000_000, true, 0, payload)![73], screen, "while a still still says the screen");

        int limit = FrameEnvelope.MaximumPayloadBytesFor(FrameKind.Video);
        h.Equal(limit, 1_048_576, "live video's limit is the copy's 1 MiB");
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, false, 0, new byte[limit]) is not null, "a picture of exactly the limit goes");
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, false, 0, new byte[limit + 1]) is null, "one byte more is refused here, never sent to be refused by the relay");
        h.Expect(FrameEnvelope.Encode(FrameKind.Screen, identity, 0, 0, 0, false, 0, new byte[FrameEnvelope.MaximumPayloadBytes + 1]) is null, "and a still is held to its own limit, not live video's");
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, false, 0, []) is null, "an empty picture is never a frame");
        held.Release();
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, true, 0, payload) is null, "and once its membership is released, no picture is made under it");
    }

    // The copy with one change to its frame description: "delete:a.b" removes a rule, "set:a.b=json" gives it a value.
    private static byte[] Planted(string change)
    {
        JsonNode copy = JsonNode.Parse(ProtocolSchema.EmbeddedBytes())!;
        JsonObject frame = copy["$frame"]!.AsObject();
        string[] parts = change.Split(':', 2);
        string[] assignment = parts[1].Split('=', 2);
        string[] path = assignment[0].Split('.');
        JsonObject parent = path.Length == 1 ? frame : frame[path[0]]!.AsObject();
        if (parts[0] == "delete")
        {
            _ = parent.Remove(path[^1]);
        }
        else
        {
            parent[path[^1]] = JsonNode.Parse(assignment[1]);
        }

        return Encoding.UTF8.GetBytes(copy.ToJsonString());
    }

    private static bool Refused(byte[] schema)
    {
        try
        {
            _ = ProtocolSchema.Load(schema);
            return false;
        }
        catch (SchemaLoadException)
        {
            return true;
        }
    }
}
