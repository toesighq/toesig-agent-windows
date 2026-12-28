using System.Diagnostics;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;
using Toesig.Agent.Core.Video.Windows;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S12-AC1) @ac(W60-S7-AC6) Windows' hardware H.264 encoder as live video uses it (ADR-0089 decision 3), fed frames these tests draw: nothing is
/// captured. On a computer with a hardware encoder, every picture it makes packs into a payload the agent's copy of the relay's check
/// passes, the first is a keyframe and so is the one asked for and no other, a still screen costs little and closing it stops it. GitHub's
/// runners have no Media Foundation (ADR-0089), so in CI the tests check that a computer without an encoder says so in words and nothing
/// fails; the encoder's own checks need a computer with one. Off CI, an encoder that is listed and will not start fails here: it is how a
/// setting the encoder refuses would show, and a computer with no encoder at all skips.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class LiveVideoEncoderTests
{
    private const int Width = 640, Height = 360, Fps = 15;

    public static void Run(Harness h)
    {
        h.Section("Windows' hardware H.264 encoder, fed drawn frames: what it makes the relay accepts, keyframes only when asked (W35-S12-AC1)");

        string? unavailable = MediaFoundationH264.Check(Width, Height);
        bool none = unavailable is "Media Foundation is not on this computer" or "this computer has no hardware H.264 encoder";
        if (unavailable is not null && Ci())
        {
            h.Expect(none, $"this runner has no hardware encoder, and says why in words, without failing: {unavailable} (the encoder's own checks need a computer with one)");
            return;
        }

        if (none)
        {
            h.Skip($"this computer has no hardware H.264 encoder ({unavailable}): the encoder's own checks need one");
            return;
        }

        h.Expect(unavailable is null, $"the hardware encoder starts with live video's settings: {unavailable ?? "it does"}");
        if (unavailable is not null)
        {
            return;
        }

        VideoRules rules = ProtocolSchema.Embedded.Video;
        var pictures = new List<(byte[] Bytes, long Time)>();
        var failures = new List<string>();
        MediaFoundationH264? encoder = MediaFoundationH264.Open(Width, Height, Fps, LiveVideoController.MostBitsPerSecond, (bytes, time) => { lock (pictures) { pictures.Add((bytes, time)); } }, failures.Add, out string? why);
        h.Expect(encoder is not null && why is null, $"a hardware encoder starts at {Width} by {Height}: {encoder?.Name ?? why}");
        if (encoder is null)
        {
            return;
        }

        var frame = new Nv12Frame(Width, Height);
        const int frames = 20, asked = 10;
        for (int i = 0; i < frames; i++)
        {
            Nv12.Convert(Drawn(i), Width, Height, Width * 4, frame);
            encoder.Encode(frame, Time(i), keyframe: i == asked);

            // As capture gives frames: a fifteenth of a second apart, so the encoder takes each before the next.
            int had = Count(pictures);
            _ = Eventually.Reaches(() => Count(pictures), had + 1);
        }

        h.Expect(Eventually.Reaches(() => Count(pictures), frames), $"it makes a picture of every frame it is given ({Count(pictures)} of {frames})");
        List<(byte[] Bytes, long Time)> made;
        lock (pictures)
        {
            made = [.. pictures];
        }

        var packer = new VideoPacker(rules);
        List<PackedPicture> packed = [.. made.Select(p => packer.Pack(p.Bytes))];
        h.Expect(packed.Count > 0 && packed.All(p => p.Payload is not null && VideoPayloadCheck.Problem(p.Payload, p.IsKeyframe, rules) is null), "every picture packs into a payload the agent's copy of the relay's check passes");
        h.Expect(packed.Count > 0 && packed[0].IsKeyframe && packed[0].Payload![5] == 100 && packed[0].Payload![7] <= rules.MaxLevelIdc, "the first is a keyframe, High profile, at a level the copy allows");
        List<long> keyframes = [.. made.Zip(packed).Where(pair => pair.Second.IsKeyframe).Select(pair => pair.First.Time)];
        h.Expect(keyframes.SequenceEqual([Time(0), Time(asked)]), $"and the only other keyframe is the frame it was asked for: none every second, as an encoder left alone makes ({keyframes.Count} keyframes)");
        h.Expect(made.Select(p => p.Time).SequenceEqual(Enumerable.Range(0, made.Count).Select(Time)), "each picture keeps its frame's time, in order: nothing is reordered");
        h.Expect(failures.Count == 0, "and nothing failed");

        // A still screen: the same frame again and again, as the agent sends a quiet screen's last picture once a second.
        Nv12.Convert(Drawn(frames - 1), Width, Height, Width * 4, frame);
        int before = Count(pictures);
        for (int i = 0; i < 10; i++)
        {
            encoder.Encode(frame, Time(frames + i), keyframe: false);
            int had = Count(pictures);
            _ = Eventually.Reaches(() => Count(pictures), had + 1);
        }

        long still;
        lock (pictures)
        {
            still = pictures.Skip(before + 1).Sum(p => p.Bytes.Length);
        }

        h.Expect(still < 9 * 1024, $"a screen that has not changed costs little: {still} bytes for nine of its pictures");

        // Three seconds more of a moving screen, with no keyframe asked: an encoder left alone puts one in, this one must not.
        for (int i = 0; i < 45; i++)
        {
            Nv12.Convert(Drawn(frames + 10 + i), Width, Height, Width * 4, frame);
            encoder.Encode(frame, Time(frames + 10 + i), keyframe: false);
            int had = Count(pictures);
            _ = Eventually.Reaches(() => Count(pictures), had + 1);
        }

        int keyframesInAll;
        lock (pictures)
        {
            var again = new VideoPacker(rules);
            keyframesInAll = pictures.Count(p => again.Pack(p.Bytes).IsKeyframe);
        }

        h.Expect(keyframesInAll == 2, $"and in all {Count(pictures)} pictures, three seconds more of them moving, there are still only the two keyframes: an encoder left alone puts more in ({keyframesInAll})");

        encoder.Dispose();
        int closed = Count(pictures);
        encoder.Encode(frame, Time(100), keyframe: true);
        Thread.Sleep(200);
        h.Expect(Count(pictures) == closed && failures.Count == 0, "closed, it takes no frame and makes no picture, and says no failure for its own close");
        encoder.Dispose();
        h.Expect(Count(pictures) == closed && failures.Count == 0, "closing it twice is harmless");

        using (MediaFoundationH264? again = MediaFoundationH264.Open(Width, Height, Fps, LiveVideoController.MostBitsPerSecond, (_, _) => { }, _ => { }, out string? whyAgain))
        {
            h.Expect(again is not null, $"and an encoder opens again after one closed: {again?.Name ?? whyAgain}");
            bool refused;
            try
            {
                again?.Encode(new Nv12Frame(320, 180), 0, keyframe: false);
                refused = again is null;
            }
            catch (ArgumentException)
            {
                refused = true;
            }

            h.Expect(refused, "a frame of another size than it was opened at is refused, never encoded as something else");
        }

        h.Expect(MediaFoundationH264.Open(641, 360, Fps, 2_000_000, (_, _) => { }, _ => { }, out string? odd) is null && odd is not null, $"an odd size is refused before any encoder is asked: {odd}");
        Several(h);
    }

    // Four displays at once through this computer's own encoders, with a fifth open beside them as the recording's is in an assessment room:
    // drawn pictures, since this computer has one display.
    private static void Several(Harness h)
    {
        h.Section("this computer's encoders for four displays at once, beside the one the recording has open (W60-S7-AC1, AC6)");

        const int Seconds = 4;
        using MediaFoundationH264? recording = MediaFoundationH264.Open(Width, Height, 2, 500_000, (_, _) => { }, _ => { }, out _);
        var frames = new List<byte[]>();
        var failures = new List<string>();
        var log = new List<string>();
        var held = new HeldMembership(Guid.NewGuid());
        var screens = new MadeUpScreens([.. Enumerable.Range(0, 4).Select(_ => new DrawnScreen())]);
        var video = new ScreenLiveVideo(
            screens,
            (width, height, fps, ceiling, pictures, failed) =>
            {
                MediaFoundationH264? encoder = MediaFoundationH264.Open(width, height, fps, ceiling, pictures, failed, out string? why);
                return (encoder, why);
            },
            new Kept(frames),
            Guid.NewGuid(),
            () => held.Id,
            TimeProvider.System,
            null,
            line => { lock (log) { log.Add(line); } });
        var clock = Stopwatch.StartNew();
        string? refused = video.Open(held, LiveVideoController.WidestPixels, LiveVideoController.MostFramesPerSecond, LiveVideoController.MostBitsPerSecond, why => { lock (failures) { failures.Add(why); } });
        TimeSpan opening = clock.Elapsed;
        TimeSpan before = Process.GetCurrentProcess().TotalProcessorTime;
        Thread.Sleep(TimeSpan.FromSeconds(Seconds));
        double cores = (Process.GetCurrentProcess().TotalProcessorTime - before).TotalSeconds / Seconds;
        video.Close();
        int[] each;
        long bytes;
        lock (frames)
        {
            each = [.. Enumerable.Range(0, 4).Select(display => frames.Count(frame => frame[7] == display))];
            bytes = frames.Sum(frame => (long)frame.Length);
        }

        lock (log)
        {
            h.Expect(refused is null && failures.Count == 0 && !log.Exists(line => line.Contains("stays in still pictures", StringComparison.Ordinal)), $"all four open, in {opening.TotalSeconds:0.0} s, and none fails ({refused ?? string.Join("; ", log)})");
        }

        h.Expect(each.All(count => count is >= 2 * Seconds and <= (4 * Seconds) + 2), $"each sends its own pictures, four a second at the most ({string.Join(", ", each)} in {Seconds} seconds)");
        h.Expect(bytes <= (LiveVideoController.MostBitsPerSecond / 8.0 * LiveVideoAllowance.Seconds) + (LiveVideoController.MostBitsPerSecond / 8.0 * LiveVideoAllowance.Refill * Seconds), $"within one display's limit, all together: {bytes:N0} bytes, on {cores:P0} of one core with the drawing of them");
    }

    private sealed class DrawnScreen : ILiveVideoScreen
    {
        private readonly Nv12Frame _frame = new(Width, Height);
        private int _step;

        public (int Width, int Height)? SizeFor(int maximumWidth) => (Width, Height);

        public Nv12Frame? Take(int maximumWidth)
        {
            Nv12.Convert(Drawn(_step++), Width, Height, Width * 4, _frame);
            return _frame;
        }

        public void Restart()
        {
        }
    }

    private sealed class Kept(List<byte[]> frames) : IFrameSink
    {
        public Task<bool> SendFrameAsync(byte[] frame)
        {
            lock (frames)
            {
                frames.Add(frame);
            }

            return Task.FromResult(true);
        }

        public Task<bool> SendMessageAsync(byte[] message) => Task.FromResult(true);

        public void Report(string line)
        {
        }
    }

    // Where the harness also counts a skip as a failure: CI set to anything but "false" or "0".
    private static bool Ci() => Environment.GetEnvironmentVariable("CI") is { Length: > 0 } ci && ci != "false" && ci != "0";

    private static int Count(List<(byte[] Bytes, long Time)> pictures)
    {
        lock (pictures)
        {
            return pictures.Count;
        }
    }

    private static long Time(int frame) => frame * 10_000_000L / Fps;

    // A drawn frame: a grey gradient, lines that scroll and a box that moves, BGRA.
    private static byte[] Drawn(int step)
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            bool line = ((y + (step * 4)) / 12) % 3 == 0;
            for (int x = 0; x < Width; x++)
            {
                byte value = (byte)(220 - (y * 60 / Height));
                if (line && (x / 6) % 5 != 0 && x > 20 && x < Width - 20)
                {
                    value = 40;
                }

                bool box = x >= (step * 7) % (Width - 120) && x < ((step * 7) % (Width - 120)) + 120 && y >= Height / 3 && y < (Height / 3) + 90;
                int at = ((y * Width) + x) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = box ? ((byte)200, (byte)90, (byte)30, (byte)255) : (value, value, value, (byte)255);
            }
        }

        return pixels;
    }
}
