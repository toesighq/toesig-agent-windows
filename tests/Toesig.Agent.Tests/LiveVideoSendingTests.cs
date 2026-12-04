using System.Buffers.Binary;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S12-AC1) @ac(W35-S12-AC2) Live video's sending and its frames (ADR-0089 decisions 4 and 6, as the macOS agent's service and
/// source): a stream that starts at a keyframe and, after any picture not sent, waits for the next; at most three frames waiting to be
/// written; the family's ceiling kept by the agent, so no minute sends more than the 15 MB a family is told; no frame once the membership
/// is released; a picture the relay would refuse ending the span; and the frames taken from the screen at the span's rate, a still screen's
/// last picture again once a second, nothing while the screen cannot be captured. Stand-ins for the screen and the encoder: nothing is
/// captured or encoded here.
/// </summary>
internal static class LiveVideoSendingTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");
    private static readonly string _fixtures = Path.Combine(Repository.Root(), "tests", "Toesig.Agent.Tests", "Fixtures", "LiveVideo");

    public static void Run(Harness h)
    {
        Sending(h);
        Ceiling(h);
        Pumping(h);
        Composed(h);
    }

    private static void Composed(Harness h)
    {
        h.Section("live video on this computer: the screen's frames encoded at the span's rate, sent under its membership, nothing after a close (W35-S12-AC1, AC2)");

        var clock = new TestClock();
        var screen = new MadeUpScreen();
        var sink = new MadeUpSink();
        var opened = new List<(MadeUpEncoding Encoding, Action<byte[], long> Pictures, Action<string> Failed, int Fps, int Ceiling)>();
        LiveVideoEncoders open = (width, height, fps, ceiling, pictures, failed) =>
        {
            var encoding = new MadeUpEncoding(width, height);
            opened.Add((encoding, pictures, failed, fps, ceiling));
            return (encoding, null);
        };
        Guid? device = null;
        var held = new HeldMembership(Guid.NewGuid());
        var failures = new List<string>();
        var video = new ScreenLiveVideo(screen, open, sink, _tenant, () => device, clock, null);
        h.Expect(video.Open(held, 3840, 15, 2_000_000, failures.Add) == "this computer is not enrolled" && opened.Count == 0 && !video.IsOn, "a computer not yet enrolled starts nothing");
        device = _device;
        var off = new ScreenLiveVideo(screen, open, sink, _tenant, () => device, clock, "this computer has no hardware H.264 encoder");
        h.Expect(off.Unavailable == "this computer has no hardware H.264 encoder" && off.Open(held, 3840, 15, 2_000_000, failures.Add) == off.Unavailable && opened.Count == 0, "one whose check at the start found no encoder says so, and opens none");

        h.Expect(video.Open(held, 3840, 15, 2_000_000, failures.Add) is null && video.IsOn && opened.Count == 1 && opened[0].Fps == 15 && opened[0].Ceiling == 2_000_000, "it starts an encoder at the span's frame rate and ceiling");
        screen.Give(new Nv12Frame(640, 360));
        clock.Advance(TimeSpan.Zero);
        h.Expect(opened[0].Encoding.Frames.Count == 1, "its first turn takes the screen's frame to the encoder at once");
        TimeSpan period = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 15);
        screen.Give(new Nv12Frame(640, 360));
        clock.Advance(period - TimeSpan.FromTicks(1));
        h.Expect(opened[0].Encoding.Frames.Count == 1, "the next waits a fifteenth of a second");
        clock.Advance(TimeSpan.FromTicks(1));
        h.Expect(opened[0].Encoding.Frames.Count == 2, "and comes then: never faster than the span's frame rate");

        List<(bool Keyframe, byte[] Bytes)> pictures = Pictures();
        opened[0].Pictures(pictures[0].Bytes, 0);
        opened[0].Pictures(pictures[1].Bytes, 0);
        h.Expect(sink.Frames.Count == 2 && sink.Frames.All(f => f[73] == ProtocolSchema.Embedded.StreamKinds["video"] && f.AsSpan(52, 16).SequenceEqual(held.Id.ToByteArray(bigEndian: true))), "the encoder's pictures are sent as live video under the membership the span was started for");
        h.Expect(BinaryPrimitives.ReadInt64BigEndian(sink.Frames[0].AsSpan(12)) == clock.GetUtcNow().ToUnixTimeMilliseconds(), "each stamped with the moment it was made");

        video.Keyframe();
        screen.Give(new Nv12Frame(640, 360));
        clock.Advance(period);
        h.Expect(opened[0].Encoding.Frames[^1].Keyframe, "a keyframe the relay asks for is the next frame's");

        video.Close();
        h.Expect(!video.IsOn && opened[0].Encoding.Disposed, "closed, its encoder is closed");
        opened[0].Pictures(pictures[2].Bytes, 0);
        h.Expect(sink.Frames.Count == 2, "and a picture the encoder still hands over after the close is never sent");
        int encoded = opened[0].Encoding.Frames.Count;
        screen.Give(new Nv12Frame(640, 360));
        clock.Advance(TimeSpan.FromSeconds(2));
        h.Expect(opened[0].Encoding.Frames.Count == encoded && opened.Count == 1, "nor is the screen taken again");

        h.Expect(video.Open(held, 3840, 15, 2_000_000, failures.Add) is null && opened.Count == 2, "started again, it has a new encoder");
        h.Expect(video.Open(held, 3840, 15, 2_000_000, failures.Add) is null && opened.Count == 3 && opened[1].Encoding.Disposed, "and a start while one runs closes the one before");
        opened[2].Failed("the encoder failed (0x80004005)");
        opened[2].Failed("and again");
        h.Expect(failures.SequenceEqual(["the encoder failed (0x80004005)"]), "a failure is said once, however often it is reported");
        video.Close();
        h.Expect(video.Open(held, 3840, 15, 2_000_000, failures.Add) is null, "started again after a failure");
        for (int i = 0; i < LiveVideoPump.MostFailures; i++)
        {
            screen.Fail();
            clock.Advance(i == 0 ? TimeSpan.Zero : period);
        }

        h.Expect(failures.Count == 2 && failures[1].Contains("could not be captured", StringComparison.Ordinal), "and a screen that cannot be taken three times running is said as its failure");
        held.Release();
        opened[^1].Pictures(pictures[0].Bytes, 0);
        h.Expect(sink.Frames.Count == 2, "once the membership is released, no frame is made under it");
        video.Close();
    }

    private static void Sending(Harness h)
    {
        h.Section("live video's stream starts at a keyframe, and after any picture not sent waits for the next (W35-S12-AC1)");

        VideoRules rules = ProtocolSchema.Embedded.Video;
        List<(bool Keyframe, byte[] Bytes)> pictures = Pictures();
        byte[] key = pictures[0].Bytes, delta = pictures[1].Bytes, delta2 = pictures[2].Bytes, key2 = pictures[5].Bytes;
        var clock = new TestClock();
        var held = new HeldMembership(Guid.NewGuid());
        var sent = new List<byte[]>();
        var writes = new List<TaskCompletionSource<bool>>();
        int asks = 0;
        var failures = new List<string>();
        var sender = new LiveVideoSender(rules, new FrameIdentity(_tenant, _device, held), frame =>
        {
            sent.Add(frame);
            var write = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            writes.Add(write);
            return write.Task;
        }, clock, 2_000_000, () => asks++, failures.Add);

        sender.Picture(delta, 1);
        h.Expect(sent.Count == 0 && asks == 1, "a picture before any keyframe is not sent, since it could not be decoded, and a keyframe is asked for");
        clock.Advance(TimeSpan.FromSeconds(1));
        sender.Picture(key, 2);
        h.Expect(sent.Count == 1 && sent[0][73] == ProtocolSchema.Embedded.StreamKinds["video"] && sent[0][6] == 1, "the keyframe goes, framed as live video and marked a keyframe");
        h.Expect(BinaryPrimitives.ReadUInt32BigEndian(sent[0].AsSpan(8)) == 1 && sent[0][7] == 0 && sent[0][72] == 0, "numbered 1, the main display, no change score, as the Mac sends it");
        h.Expect(VideoPayloadCheck.Problem(sent[0].AsSpan(76), true, rules) is null && sent[0].AsSpan(52, 16).SequenceEqual(held.Id.ToByteArray(bigEndian: true)), "its payload passes the agent's copy of the relay's check, under the membership the span was started for");
        sender.Picture(delta, 3);
        sender.Picture(delta2, 4);
        h.Expect(sent.Count == 3 && BinaryPrimitives.ReadUInt32BigEndian(sent[2].AsSpan(8)) == 3 && sent[2][6] == 0, "the pictures after it follow, numbered on, not keyframes");
        sender.Picture(delta, 5);
        h.Expect(sent.Count == 3 && sender.Dropped == 2 && asks == 2, "with three waiting to be written, the next is dropped and a keyframe asked for");
        writes.ForEach(w => w.SetResult(true));
        h.Expect(Eventually.Reaches(() => 3 - sender.InFlight, 3), "the three are written");
        sender.Picture(delta2, 6);
        h.Expect(sent.Count == 3, "and the stream still waits for a keyframe, since the picture dropped is missing from it");
        clock.Advance(TimeSpan.FromMilliseconds(400));
        sender.Picture(delta, 7);
        h.Expect(asks == 2, "a keyframe is asked for at most once a second, however many pictures are dropped");
        clock.Advance(TimeSpan.FromSeconds(1));
        sender.Picture(delta, 8);
        h.Expect(asks == 3, "and asked again after a second");
        sender.Picture(key2, 9);
        h.Expect(sent.Count == 4 && sent[3][6] == 1 && BinaryPrimitives.ReadUInt32BigEndian(sent[3].AsSpan(8)) == 4, "the keyframe resumes the stream, numbered on from the last frame sent");
        writes[3].SetResult(false);
        h.Expect(Eventually.Reaches(() => sender.Dropped, 6), "a frame the connection could not write counts as dropped");
        sender.Picture(delta, 10);
        h.Expect(sent.Count == 4, "and the stream waits for a keyframe again");

        byte[] otherSets = Stream(Unit(key, 9), Unit(key, 7), [.. Unit(key, 8)[..^1], (byte)(Unit(key, 8)[^1] ^ 1)], Unit(delta, 1));
        sender.Picture(key2, 11);
        int before = sent.Count;
        sender.Picture(otherSets, 12);
        h.Expect(sent.Count == before && failures.Count == 0, "new parameter sets between keyframes are not sent, and are no failure: a keyframe is asked for");

        held.Release();
        sender.Picture(key2, 13);
        h.Expect(sent.Count == before && failures.Count == 0, "once the membership is released, no frame is made under it, whoever asks");

        var refusing = new LiveVideoSender(rules, new FrameIdentity(_tenant, _device, new HeldMembership(Guid.NewGuid())), frame =>
        {
            sent.Add(frame);
            return Task.FromResult(true);
        }, clock, 2_000_000, () => { }, failures.Add);
        byte[] level52 = Unit(key, 7);
        level52[3] = 52;
        int count = sent.Count;
        refusing.Picture(Stream(level52, Unit(key, 8), Unit(key, 5)), 14);
        refusing.Picture(key, 15);
        h.Expect(sent.Count == count && failures.Count == 1 && failures[0].Contains("would refuse", StringComparison.Ordinal), "a picture the relay would refuse ends the span as a failure, said once, and nothing is sent after it");
    }

    private static void Ceiling(Harness h)
    {
        h.Section("the agent keeps the family's ceiling itself: no minute sends more than 15 MB, whatever the encoder makes (W35-S12-AC1)");

        VideoRules rules = ProtocolSchema.Embedded.Video;
        byte[] key = Pictures()[0].Bytes;
        var clock = new TestClock();
        long[] perSecond = new long[60];
        var sender = new LiveVideoSender(rules, new FrameIdentity(_tenant, _device, new HeldMembership(Guid.NewGuid())), frame =>
        {
            perSecond[Math.Min(59, (int)clock.Now.TotalSeconds)] += frame.Length;
            return Task.FromResult(true);
        }, clock, 2_000_000, () => { }, _ => { });

        // What no encoder setting held: noise, here a keyframe of 120 KB fifteen times a second, eight times the ceiling.
        byte[] heavy = Stream(Unit(key, 7), Unit(key, 8), [0x65, .. Enumerable.Repeat((byte)0x5A, 120_000)]);
        for (int i = 0; i < 60 * 15; i++)
        {
            sender.Picture(heavy, i);
            clock.Advance(TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 15));
        }

        long minute = perSecond.Sum();
        long limit = (long)((2_000_000 / 8.0 * LiveVideoSender.Seconds) + (2_000_000 / 8.0 * LiveVideoSender.Refill * 60));
        h.Expect(minute <= limit && limit == 14_250_000, $"a minute of it sends {minute:N0} bytes, envelopes included: never more than {limit:N0}, which leaves the connection's framing inside 15 MB");
        h.Expect(minute > limit * 9 / 10, "and most of what the ceiling allows is used, not thrown away");
        h.Expect(perSecond.All(second => second <= (2_000_000 / 8 * LiveVideoSender.Seconds) + (2_000_000 / 8 * LiveVideoSender.Refill)), "no single second sends more than the allowance holds and a second refills");
        h.Expect(sender.Dropped > 0 && sender.Sent > 100, $"what would overdraw it is dropped ({sender.Dropped} pictures), and the rest sent ({sender.Sent})");
    }

    private static void Pumping(Harness h)
    {
        h.Section("frames taken from the screen at the span's rate, a still screen's last picture again each second, nothing while it cannot be captured (W35-S12-AC1, AC2)");

        var clock = new TestClock();
        var screen = new MadeUpScreen();
        var opened = new List<MadeUpEncoding>();
        (ILiveVideoEncoding?, string?) Open(int width, int height)
        {
            if (screen.RefuseOpen)
            {
                return (null, "the test's encoder refuses");
            }

            var encoding = new MadeUpEncoding(width, height);
            opened.Add(encoding);
            return (encoding, null);
        }

        var failures = new List<string>();
        screen.Attached = null;
        h.Expect(LiveVideoPump.Start(screen, Open, 3840, failures.Add, clock, out string? none) is null && none is not null && opened.Count == 0, $"with no display attached nothing starts: {none}");
        screen.Attached = (640, 360);
        screen.RefuseOpen = true;
        h.Expect(LiveVideoPump.Start(screen, Open, 3840, failures.Add, clock, out string? refused) is null && refused == "the test's encoder refuses", "an encoder that will not start: nothing starts, and why is said");
        screen.RefuseOpen = false;
        using LiveVideoPump pump = LiveVideoPump.Start(screen, Open, 3840, failures.Add, clock, out string? why)!;
        h.Expect(pump is not null && why is null && opened.Count == 1 && opened[0].Size == (640, 360) && screen.Restarts == 1, "it starts with an encoder at the display's size, and the screen's account of what live video last took forgotten");

        var first = new Nv12Frame(640, 360);
        screen.Give(first);
        pump!.Tick();
        h.Expect(opened[0].Frames.Count == 1 && ReferenceEquals(opened[0].Frames[0].Frame, first), "a frame the screen gives is encoded");
        clock.Advance(TimeSpan.FromMilliseconds(500));
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 1, "a screen that has not changed sends nothing for a second");
        clock.Advance(TimeSpan.FromMilliseconds(500));
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 2 && ReferenceEquals(opened[0].Frames[1].Frame, first), "then its last picture again, so a quiet screen is never read as a dead stream");
        clock.Advance(TimeSpan.FromSeconds(1));
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 3, "and again each second while it stays still");

        screen.Interrupt();
        pump.Tick();
        clock.Advance(TimeSpan.FromSeconds(3));
        pump.Tick();
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 3 && failures.Count == 0, "while Windows shows what cannot be captured, nothing is sent, not even the last picture, and it is no failure");
        screen.Give(new Nv12Frame(640, 360));
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 4, "and a picture goes again once the screen does");
        screen.NothingYet();
        clock.Advance(TimeSpan.FromSeconds(2));
        pump.Tick();
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 4, "nor is anything sent before Windows has drawn the screen");

        pump.Keyframe();
        screen.Give(new Nv12Frame(640, 360));
        pump.Tick();
        screen.Give(new Nv12Frame(640, 360));
        pump.Tick();
        h.Expect(opened[0].Frames[^2].Keyframe && !opened[0].Frames[^1].Keyframe, "a keyframe asked for is the next frame's, and only that one's");
        h.Expect(opened[0].Frames.Zip(opened[0].Frames.Skip(1)).All(pair => pair.Second.Time > pair.First.Time), "every frame's time is later than the last, as the encoder requires, even when the clock has not moved");

        screen.Give(new Nv12Frame(1280, 720));
        pump.Tick();
        h.Expect(opened[0].Disposed && opened.Count == 2 && opened[1].Size == (1280, 720) && opened[1].Frames.Count == 1, "a display that changes size is encoded from then on by a new encoder at its new size, the old one closed");

        screen.Fail();
        pump.Tick();
        screen.Fail();
        pump.Tick();
        screen.Give(new Nv12Frame(1280, 720));
        pump.Tick();
        h.Expect(failures.Count == 0 && pump.IsOn, "two failures, then a picture, is no failure");
        for (int i = 0; i < LiveVideoPump.MostFailures; i++)
        {
            screen.Fail();
            pump.Tick();
        }

        h.Expect(failures.Count == 1 && !pump.IsOn && opened[1].Disposed, $"three in a row end it: the encoder is closed and the failure said once ({(failures.Count > 0 ? failures[0] : "none")})");
        screen.Give(new Nv12Frame(1280, 720));
        pump.Tick();
        h.Expect(opened[1].Frames.Count == 2 && opened.Count == 2, "and nothing is encoded after it");

        using LiveVideoPump second = LiveVideoPump.Start(screen, Open, 3840, failures.Add, clock, out _)!;
        screen.Give(new Nv12Frame(640, 360));
        screen.Attached = (640, 360);
        second.Dispose();
        second.Tick();
        h.Expect(opened[^1].Disposed && opened[^1].Frames.Count == 0 && !second.IsOn, "closed, its encoder is closed and nothing is encoded after");
        int before = opened.Count;
        screen.RefuseOpen = true;
        LiveVideoPump? third = LiveVideoPump.Start(screen, Open, 3840, failures.Add, clock, out _);
        screen.RefuseOpen = false;
        h.Expect(third is null && opened.Count == before, "and a start refused by the encoder leaves nothing running");
    }

    private static List<(bool Keyframe, byte[] Bytes)> Pictures() =>
        [.. File.ReadAllLines(Path.Combine(_fixtures, "encoder-640x360.txt")).Where(line => line.Length > 0 && !line.StartsWith('#')).Select(line => (line[0] == '1', Convert.FromHexString(line[2..])))];

    private static byte[] Unit(byte[] annexB, int type)
    {
        (int offset, int length) = AnnexB.Units(annexB).First(u => (annexB[u.Offset] & 0x1F) == type);
        return annexB.AsSpan(offset, length).ToArray();
    }

    private static byte[] Stream(params byte[][] units) => [.. units.SelectMany(unit => new byte[] { 0, 0, 0, 1 }.Concat(unit))];

    private sealed class MadeUpSink : IFrameSink
    {
        public List<byte[]> Frames { get; } = [];

        public Task<bool> SendFrameAsync(byte[] frame)
        {
            Frames.Add(frame);
            return Task.FromResult(true);
        }

        public Task<bool> SendMessageAsync(byte[] message) => Task.FromResult(true);

        public void Report(string line)
        {
        }
    }

    private sealed class MadeUpScreen : ILiveVideoScreen
    {
        private Func<Nv12Frame?> _next = () => null;

        public (int Width, int Height)? Attached { get; set; } = (640, 360);

        public bool RefuseOpen { get; set; }

        public int Restarts { get; private set; }

        public (int Width, int Height)? SizeFor(int maximumWidth) => Attached;

        public Nv12Frame? Take(int maximumWidth)
        {
            Nv12Frame? frame = _next();
            _next = () => null;
            return frame;
        }

        public void Restart() => Restarts++;

        public void Give(Nv12Frame frame) => _next = () => frame;

        public void Interrupt() => _next = () => throw new CaptureInterruptedException();

        public void NothingYet() => _next = () => throw new NoPictureYetException();

        public void Fail() => _next = () => throw new ComFailedException("AcquireNextFrame failed with 0x80004005");
    }

    private sealed class MadeUpEncoding(int width, int height) : ILiveVideoEncoding
    {
        public (int Width, int Height) Size { get; } = (width, height);

        public List<(Nv12Frame Frame, long Time, bool Keyframe)> Frames { get; } = [];

        public bool Disposed { get; private set; }

        public void Encode(Nv12Frame frame, long time, bool keyframe)
        {
            if (!Disposed)
            {
                Frames.Add((frame, time, keyframe));
            }
        }

        public void Dispose() => Disposed = true;
    }
}
