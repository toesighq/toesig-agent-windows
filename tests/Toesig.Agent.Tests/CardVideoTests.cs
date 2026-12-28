using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;
using Toesig.Agent.Core.Video.Windows;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W59-S1-AC1, W59-S2-AC6) The recording's pictures made on the graphics card (ADR-0120), from pictures these tests draw and put there
/// themselves: nothing is captured. The card's own conversion is held to the processor's, which the live video tests hold to BT.709, the
/// pointer is drawn as it is there, and the hardware encoder takes the pictures where they are and makes what the server accepts. A computer
/// whose card or encoder will not do it says so and skips off CI, as the recording itself goes through memory there.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class CardVideoTests
{
    private const int Width = 640, Height = 360, Fps = 10;

    // No picture of the screen is taken here: a device is made on the card that drives the main display, and that is all.
    private static void Devices(Harness h)
    {
        h.Section("a device that was made again is known for another one (W59-S2-AC6)");
        using var first = new DesktopDuplicationSource(new StudyBrowsers(_ => false));
        h.Equal(first.Card, 0L, "none has been made before one is asked for");
        using (CardDevice? opened = first.OpenCard(out string? cannot))
        {
            if (opened is null)
            {
                h.Expect(cannot is { Length: > 0 }, $"this computer's main display has no card that makes video, and says why: {cannot}");
                return;
            }
        }

        using var second = new DesktopDuplicationSource(new StudyBrowsers(_ => false));
        using (second.OpenCard(out _))
        {
        }

        h.Expect(first.Card > 0 && second.Card > first.Card, "each that is made has a number of its own, higher than the last one's");
        first.Dispose();
        h.Equal(first.Card, 0L, "and once it is let go of there is none");
    }

    public static void Run(Harness h)
    {
        Devices(h);
        h.Section("the graphics card makes the picture the processor would (W59-S1-AC1)");
        IntPtr device = IntPtr.Zero, context = IntPtr.Zero, texture = IntPtr.Zero;
        CardConverter? converter = null;
        try
        {
            int made = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x820, IntPtr.Zero, 0, 7, &device, null, &context);
            string? cannot = made < 0 ? $"D3D11CreateDevice answered 0x{made:X8}" : null;
            try
            {
                converter = cannot is null ? new CardConverter(device, context) : null;
            }
            catch (ComFailedException problem)
            {
                cannot = problem.Message;
            }

            if (converter is null)
            {
                if (Ci())
                {
                    h.Expect(cannot is not null, $"this runner's card makes no video, and says why in words: {cannot} (the card's own checks need a computer whose card does)");
                    return;
                }

                h.Skip($"this computer's graphics card makes no video ({cannot}): the card's own checks need one that does");
                return;
            }

            byte[] whole = Drawn(Width * 2, Height * 2, 0), half = Drawn(Width, Height, 3);
            texture = Texture(device, context, Width * 2, Height * 2, whole, half);
            Colours(h, converter, texture, whole, half);
            Pointer(h, converter, texture, half);
            Encoded(h, device, context, converter, texture);
        }
        finally
        {
            converter?.Dispose();
            Com.Release(ref texture);
            Com.Release(ref context);
            Com.Release(ref device);
        }
    }

    private static void Colours(Harness h, CardConverter converter, IntPtr texture, byte[] whole, byte[] half)
    {
        using (CardFrame card = converter.Convert(texture, 0, Width * 2, Height * 2, null, 0, 0))
        {
            (int brightness, int colour, double average) = Apart(converter.Read(card), Made(whole, Width * 2, Height * 2));
            h.Expect(brightness <= 2 && colour <= 3 && average < 1, $"at the display's own size: no brightness more than {brightness} from the processor's, no colour inside one patch more than {colour}, and {average:0.00} apart on average");
        }

        using (CardFrame card = converter.Convert(texture, 1, Width, Height, null, 0, 0))
        {
            (int brightness, int colour, double average) = Apart(converter.Read(card), Made(half, Width, Height));
            h.Expect(brightness <= 2 && colour <= 3 && average < 1, $"and at a halving of it, which is another level of the same texture: {brightness}, {colour} and {average:0.00}");
        }
    }

    private static void Pointer(Harness h, CardConverter converter, IntPtr texture, byte[] half)
    {
        // A 32 by 32 red square with a see-through half, at places inside, across each edge and far outside.
        byte[] bytes = [.. Enumerable.Range(0, 32 * 32).SelectMany(i => new byte[] { 0, 0, 255, (byte)(i % 32 < 16 ? 255 : 128) })];
        var shape = new PointerShape(PointerKind.Colour, 32, 32, 128, bytes);
        var worst = new List<string>();
        foreach ((int x, int y) in new[] { (101, 77), (0, 0), (-9, -7), ((Width * 2) - 11, 41), (300, (Height * 2) - 5), (5_000, 5_000), (-400, 10), (int.MaxValue, 3), (3, int.MinValue) })
        {
            using CardFrame plain = converter.Convert(texture, 1, Width, Height, null, 0, 0);
            Nv12Frame expected = converter.Read(plain);
            PointerDrawing.Draw(expected, shape, x, y, 1);
            using CardFrame pointed = converter.Convert(texture, 1, Width, Height, shape, x, y);
            int apart = Most(converter.Read(pointed), expected);
            if (apart > 0)
            {
                worst.Add($"at {x}, {y}: {apart} apart");
            }
        }

        h.Expect(worst.Count == 0, worst.Count == 0 ? "the pointer is on it exactly as the processor draws it, at an edge and past one as well" : string.Join("; ", worst));
        using CardFrame none = converter.Convert(texture, 1, Width, Height, null, 0, 0);
        h.Expect(Apart(converter.Read(none), Made(half, Width, Height)).Brightness <= 2, "and is on that picture alone, never left on the next");
    }

    private static void Encoded(Harness h, IntPtr device, IntPtr context, CardConverter converter, IntPtr texture)
    {
        h.Section("the hardware encoder takes the pictures where they are (W59-S1-AC1, W59-S2-AC6)");
        var pictures = new Told<byte[]>();
        var failures = new Told<string>();
        MediaFoundationH264? encoder;
        string? why;
        using (CardDevice card = CardDevice.Of(device))
        {
            encoder = MediaFoundationH264.Open(Width, Height, Fps, 800_000, (bytes, _) => pictures.Add(bytes), failures.Add, out why, card);
        }

        if (encoder is null)
        {
            if (Ci())
            {
                h.Expect(why is not null, $"this runner has no hardware encoder, and says why: {why}");
                return;
            }

            h.Skip($"no hardware encoder here takes pictures on the card ({why}): its own checks need one");
            return;
        }

        using (encoder)
        {
            h.Expect(encoder.OnCard, $"opened on the card, which it keeps after whoever opened it has let go: {encoder.Name}");
            const int frames = 12, asked = 6;
            for (int i = 0; i < frames; i++)
            {
                byte[] step = Drawn(Width, Height, i);
                Upload(context, texture, 1, Width, step);
                using (CardFrame frame = converter.Convert(texture, 1, Width, Height, null, 0, 0))
                {
                    encoder.Encode(frame, i * 10_000_000L / Fps, keyframe: i == asked);
                }

                _ = Eventually.Reaches(() => pictures.Count, i + 1);
            }

            h.Expect(pictures.Count == frames && failures.Count == 0, $"it makes a picture of each, though each was let go of as soon as it was given ({pictures.Count} of {frames})");
            VideoRules rules = ProtocolSchema.Embedded.Video;
            var packer = new VideoPacker(rules);
            PackedPicture[] packed = [.. pictures.Select(bytes => packer.Pack(bytes))];
            h.Expect(packed.All(p => p.Payload is not null && VideoPayloadCheck.Problem(p.Payload, p.IsKeyframe, rules) is null), "every one is what the server's own check passes");
            h.Expect(packed.Select((p, i) => p.IsKeyframe ? i : -1).Where(i => i >= 0).SequenceEqual([0, asked]), "a keyframe first and where one was asked for, and nowhere else");
            bool refused = false;
            try
            {
                encoder.Encode(new Nv12Frame(Width, Height), 99_000_000, keyframe: false);
            }
            catch (ArgumentException)
            {
                refused = true;
            }

            h.Expect(refused, "a picture in memory is refused by an encoder that reads the card");
        }
    }

    private static bool Ci() => Environment.GetEnvironmentVariable("CI") is { Length: > 0 } ci && ci != "false" && ci != "0";

    private static Nv12Frame Made(byte[] bgra, int width, int height)
    {
        var frame = new Nv12Frame(width, height);
        Nv12.Convert(bgra, width, height, width * 4, frame);
        return frame;
    }

    private static int Most(Nv12Frame a, Nv12Frame b) => a.Bytes.Zip(b.Bytes, (one, other) => Math.Abs(one - other)).Max();

    // The most any brightness differs, the most any colour does away from a patch's edge (where a colour pair may be read from either
    // side of it), and the average of all of them.
    private static (int Brightness, int Colour, double Average) Apart(Nv12Frame a, Nv12Frame b)
    {
        int brightness = 0, colour = 0, luma = a.Width * a.Height;
        long sum = 0;
        for (int i = 0; i < a.Bytes.Length; i++)
        {
            int apart = Math.Abs(a.Bytes[i] - b.Bytes[i]);
            sum += apart;
            if (i < luma)
            {
                brightness = Math.Max(brightness, apart);
            }
            else if (i % a.Width % 32 is >= 4 and < 28 && (i - luma) / a.Width * 2 % 32 is >= 4 and < 28)
            {
                colour = Math.Max(colour, apart);
            }
        }

        return (brightness, colour, (double)sum / a.Bytes.Length);
    }

    // Patches of 32 by 32 pixels in many colours, black, white and the full ones among them; each step moves them along.
    private static byte[] Drawn(int width, int height, int step)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int patch = (x / 32) + (y / 32 * 7) + step, at = ((y * width) + x) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(patch * 85 % 256), (byte)(patch / 4 * 85 % 256), (byte)(patch / 16 * 51 % 256), (byte)255);
            }
        }

        return pixels;
    }

    // As the agent's own copy of the screen on the card is: BGRA with its halvings, to be drawn on and read from.
    private static IntPtr Texture(IntPtr device, IntPtr context, int width, int height, byte[] whole, byte[] half)
    {
        IntPtr texture;
        uint* desc = stackalloc uint[11] { (uint)width, (uint)height, 2, 1, 87, 1, 0, 0, 0x8 | 0x20, 0, 0x1 };
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr, IntPtr*, int>)Com.Slot(device, 5))(device, desc, IntPtr.Zero, &texture), "CreateTexture2D");
        Upload(context, texture, 0, width, whole);
        Upload(context, texture, 1, width / 2, half);
        return texture;
    }

    // ID3D11DeviceContext::UpdateSubresource is slot 48.
    private static void Upload(IntPtr context, IntPtr texture, uint level, int width, byte[] bgra)
    {
        fixed (byte* pixels = bgra)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, byte*, uint, uint, void>)Com.Slot(context, 48))(context, texture, level, IntPtr.Zero, pixels, (uint)width * 4, 0);
        }
    }

    [DllImport("d3d11.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, IntPtr* device, int* level, IntPtr* context);
}
