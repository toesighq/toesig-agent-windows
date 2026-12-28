using System.Buffers.Binary;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W60-S7-AC1) @ac(W60-S7-AC2) @ac(W60-S7-AC3) @ac(W60-S7-AC4) Every screen moves in enhanced screen view (ADR-0117): an encoder for each
/// display, up to four, behind one span; what one start allows shared equally; one that cannot be shown left in still pictures; and all of
/// them begun again in the same span when one is plugged in or out. With displays that are not there: this computer has one, and a real
/// second screen has not been seen (W60-S7-AC5).
/// </summary>
internal static class LiveVideoScreensTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");

    public static void Run(Harness h)
    {
        Shared(h);
        Refusing(h);
        Plugged(h);
        Allowances(h);
        Together(h);
    }

    private static void Shared(Harness h)
    {
        h.Section("one start moves every display, each by an encoder of its own within its equal part, its pictures named and numbered by themselves (W60-S7-AC1, AC2)");

        foreach ((int count, int fps, int bits) in new[] { (1, 15, 2_000_000), (2, 8, 1_000_000), (3, 5, 666_666), (4, 4, 500_000), (5, 4, 500_000) })
        {
            var situation = new Situation(count);
            string? why = situation.Open();
            int shown = Math.Min(count, 4);
            h.Expect(why is null && situation.Opened.Count == shown && situation.Opened.All(encoder => encoder.Fps == fps && encoder.Bits == bits), $"{count} attached: {shown} encoders, each at {fps} pictures and {bits:N0} bits a second at the most ({string.Join(", ", situation.Opened.Select(encoder => $"{encoder.Fps} and {encoder.Bits:N0}"))})");
            h.Expect(situation.Opened.Select(encoder => encoder.Width).SequenceEqual(Enumerable.Range(0, shown).Select(at => 640 + (16 * at))), "each at its own display's size");
            foreach (Encoder encoder in situation.Opened)
            {
                encoder.Picture(whole: true);
                encoder.Picture(whole: false);
            }

            h.Expect(situation.Sink.Named().SequenceEqual(Enumerable.Range(0, shown).SelectMany(at => new[] { (at, 1u), (at, 2u) })), "and every picture says which display it is of, numbered from 1 for each");
            situation.Video.Close();
        }

        var two = new Situation(2);
        _ = two.Open();
        two.Clock.Advance(TimeSpan.Zero);
        h.Expect(two.Opened.All(encoder => encoder.Frames == 1), "the first turn of each takes that display's frame at once");
        two.Clock.Advance(TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 8) - TimeSpan.FromTicks(1));
        bool waited = two.Opened.All(encoder => encoder.Frames == 1);
        two.Clock.Advance(TimeSpan.FromTicks(1));
        h.Expect(waited && two.Opened.All(encoder => encoder.Frames == 2), "and each then waits an eighth of a second, so the two together are never past sixteen a second");
        two.Video.Keyframe();
        two.Clock.Advance(TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 8));
        h.Expect(two.Opened.All(encoder => encoder.LastWasWhole), "a whole picture asked for is asked of both");
        two.Opened[0].WhenClosed = () => two.Opened[1].Picture(whole: true);
        two.Video.Close();
        h.Expect(two.Opened.All(encoder => encoder.Closed) && !two.Video.IsOn, "closed, both encoders are closed");
        two.Opened.ForEach(encoder => encoder.Picture(whole: true));
        two.Attached.Attach(("display A", two.Screens[0]));
        two.Clock.Advance(TimeSpan.FromSeconds(3));
        h.Expect(two.Sink.Count == 0 && two.Opened.Count == 2 && two.Failures.Count == 0, "and nothing either still hands over is sent, nor is anything begun again, though a display was unplugged since");
        h.Expect(two.Log[0].EndsWith(", shared by 2 displays", StringComparison.Ordinal) && two.Log.Count == 2, "the agent's log says how many shared it");
    }

    private static void Refusing(Harness h)
    {
        h.Section("a display that cannot be shown stays in still pictures and the rest go on; the span fails only when none is left, and says so once (W60-S7-AC1, AC3)");

        var refused = new Situation(3) { Refuse = at => at == 1 };
        h.Expect(refused.Open() is null && refused.Opened.Count == 2 && refused.Video.IsOn && refused.Failures.Count == 0, "the second of three encoders refuses: the other two begin, and nothing is said to have failed");
        refused.Opened.ForEach(encoder => encoder.Picture(whole: true));
        h.Expect(refused.Sink.Named().SequenceEqual([(0, 1u), (2, 1u)]) && refused.Opened.All(encoder => encoder.Bits == 666_666), "their pictures keep their own displays' numbers and their own parts: what the third leaves is lent to nobody");
        h.Expect(refused.Log.Contains("display 2 stays in still pictures: the test's encoder refuses"), "and the agent's log says which and why");

        refused.Opened[0].Fail("the encoder failed (0x80004005)");
        h.Expect(refused.Failures.Count == 0 && refused.Opened[0].Closed && !refused.Opened[1].Closed && refused.Video.IsOn, "one that fails later is closed, and the last one goes on");
        refused.Opened[0].Picture(whole: true);
        refused.Opened[1].Picture(whole: false);
        h.Expect(refused.Sink.Named().SequenceEqual([(0, 1u), (2, 1u), (2, 2u)]), "with nothing more sent of the one that failed");
        refused.Opened[1].Fail("the encoder failed (0x80004005)");
        refused.Opened[1].Fail("and again");
        h.Expect(refused.Failures.SequenceEqual(["the encoder failed (0x80004005)"]), "and when that one fails too the span has failed, said once");
        refused.Video.Close();
        h.Expect(refused.Log[^1] == "live video stopped: 3 frames sent, 0 not sent", "and the log counts what every display had sent");

        var none = new Situation(2) { Refuse = _ => true };
        h.Expect(none.Open() == "the test's encoder refuses" && !none.Video.IsOn && none.Failures.Count == 0, "with every encoder refusing nothing starts, and why is given");
        h.Expect(new Situation(0).Open() == "no display is attached to capture", "nor with no display attached");
        h.Expect(new Situation(1) { Silent = true }.Open() == "no display is attached to capture", "nor when Windows does not say which there are");

        // The encoders of one start share one wait, however many hang.
        var hanging = new Situation(4) { Hang = true };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? late = hanging.Open();
        h.Expect(late == "the encoder did not start in time" && clock.Elapsed < TimeSpan.FromSeconds(1.5), $"four encoders that never answer hold a start no longer than one would ({clock.Elapsed.TotalSeconds:0.0} s, one waits 0.4)");
        hanging.LetGo.Set();

        var broken = new Situation(2) { Break = at => at == 1 };
        bool threw = false;
        try
        {
            _ = broken.Open();
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        h.Expect(threw && broken.Opened[0].Closed && !broken.Video.IsOn, "and when something breaks at the second display, the first one's encoder is not left open");
    }

    private static void Plugged(Harness h)
    {
        h.Section("a display plugged in or out: within a second all are begun again with their new parts, in the same span, with the banner and the teacher's switch as they were (W60-S7-AC4, ADR-0117 decision 5)");

        var situation = new Situation(2);
        (string, ILiveVideoScreen) first = ("display A", situation.Screens[0]), second = ("display B", situation.Screens[1]);
        _ = situation.Open();
        situation.Opened.ForEach(encoder => encoder.Picture(whole: true));
        situation.Clock.Advance(TimeSpan.FromSeconds(3));
        h.Expect(situation.Opened.Count == 2, "with the displays as they were, nothing is begun again");

        situation.Attached.Attach(first);
        situation.Clock.Advance(ScreenLiveVideo.LookEvery);
        h.Expect(situation.Opened.Count == 3 && situation.Opened[0].Closed && situation.Opened[1].Closed && situation.Opened[2] is { Fps: 15, Bits: 2_000_000, Closed: false }, "the second unplugged: both encoders closed within a second, and the one that is left has the whole again");
        situation.Opened[1].Picture(whole: true);
        situation.Opened[2].Picture(whole: true);
        h.Expect(situation.Sink.Named().SequenceEqual([(0, 1u), (1, 1u), (0, 2u)]), "nothing more is sent of the one that went, and the other's numbers go on where they were, since the page times its pictures by them");

        situation.Attached.Attach(first, second);
        situation.Clock.Advance(ScreenLiveVideo.LookEvery);
        h.Expect(situation.Opened.Count == 5 && situation.Opened[2].Closed && situation.Opened.Skip(3).All(encoder => encoder is { Fps: 8, Bits: 1_000_000, Closed: false }), "plugged in again: two, each with half");

        // The other one is the main display now: each number is another display's.
        situation.Attached.Attach(second, first);
        situation.Clock.Advance(ScreenLiveVideo.LookEvery);
        h.Expect(situation.Running.Select(encoder => encoder.Width).SequenceEqual([656, 640]) && situation.Failures.Count == 0, "another main display: begun again too, each number at its own display's size");
        situation.Running[0].Picture(whole: true);
        h.Expect(situation.Sink.Named().Last().Display == 0, "and named by it");
        int before = situation.Opened.Count;

        // Windows does not say for a moment, or names none, as while the monitors wake.
        situation.Attached.Unnamed = true;
        situation.Clock.Advance(ScreenLiveVideo.LookEvery * 3);
        situation.Attached.Unnamed = false;
        situation.Attached.Silent = true;
        situation.Clock.Advance(ScreenLiveVideo.LookEvery * 3);
        situation.Attached.Silent = false;
        situation.Attached.Attach();
        situation.Clock.Advance(ScreenLiveVideo.LookEvery * 3);
        h.Expect(situation.Opened.Count == before && situation.Running.Length == 2 && situation.Failures.Count == 0 && situation.Video.IsOn, "a moment in which Windows names no display ends nothing");
        situation.Attached.Attach(second);
        situation.Clock.Advance(ScreenLiveVideo.LookEvery);
        h.Expect(situation.Running is [{ Bits: 2_000_000, Width: 656 }] && situation.Failures.Count == 0, "and the one that comes back is begun");

        situation.Refuse = _ => true;
        situation.Attached.Attach(second, first);
        situation.Clock.Advance(ScreenLiveVideo.LookEvery);
        h.Expect(situation.Failures.SequenceEqual(["the test's encoder refuses"]), "when no encoder opens again the span has failed, and is said so once");
        situation.Video.Close();
        situation.Refuse = null;
        before = situation.Opened.Count;
        situation.Attached.Attach(first);
        situation.Clock.Advance(ScreenLiveVideo.LookEvery * 3);
        h.Expect(situation.Opened.Count == before && situation.Running.Length == 0 && situation.Failures.Count == 1 && !situation.Video.IsOn, "and closed, nobody looks any more");
    }

    private static void Allowances(Harness h)
    {
        h.Section("all of them together stay within one display's limit, and what one leaves unused is lent to no other (W60-S7-AC2)");

        const int Ceiling = 2_000_000;
        double limit = (Ceiling / 8.0 * LiveVideoAllowance.Seconds) + (Ceiling / 8.0 * LiveVideoAllowance.Refill * 60);
        foreach (int busy in new[] { 4, 1 })
        {
            var clock = new TestClock();
            var all = new LiveVideoAllowance(clock);
            all.Configure(Ceiling);
            LiveVideoAllowance[] parts = [.. Enumerable.Range(0, 4).Select(_ => new LiveVideoAllowance(clock, all))];
            foreach (LiveVideoAllowance part in parts)
            {
                part.Configure(Ceiling, 4);
            }

            h.Expect(parts.All(part => part.Depth == all.Depth), "a whole picture of one of four may be as large as when it was alone");
            double[] sent = new double[4];
            for (int tenth = 0; tenth < 600; tenth++)
            {
                for (int at = 0; at < busy; at++)
                {
                    while (parts[at].Take(10_000))
                    {
                        sent[at] += 10_000;
                    }
                }

                clock.Advance(TimeSpan.FromMilliseconds(100));
            }

            double most = busy == 4 ? limit : (Ceiling / 8.0 * LiveVideoAllowance.Seconds) + (Ceiling / 8.0 * LiveVideoAllowance.Refill * 60 / 4);
            h.Expect(sent.Sum() <= most && sent.Sum() > most * 0.9, busy == 4 ? $"four busy displays send {sent.Sum():N0} bytes in a minute, never more than one alone may ({limit:N0})" : $"one busy display of four sends {sent.Sum():N0}, its own part and no more");
        }
    }

    private static void Together(Harness h)
    {
        h.Section("the same of live video as the agent builds it: what the displays send together, and across a start made again (W60-S7-AC2)");

        const int Ceiling = 2_000_000;
        double burst = Ceiling / 8.0 * LiveVideoAllowance.Seconds, minute = Ceiling / 8.0 * LiveVideoAllowance.Refill * 60;
        foreach ((int busy, bool again, double most) in new[] { (4, false, burst + minute), (4, true, burst + minute), (1, false, burst + (minute / 4)) })
        {
            var situation = new Situation(4);
            _ = situation.Open();
            for (int tenth = 0; tenth < 600; tenth++)
            {
                if (again && tenth % 100 == 99)
                {
                    situation.Video.Close();
                    _ = situation.Open();
                }

                foreach (Encoder encoder in situation.Running.Take(busy))
                {
                    encoder.Large(40_000);
                }

                situation.Clock.Advance(TimeSpan.FromMilliseconds(100));
            }

            h.Expect(situation.Failures.Count == 0 && situation.Sink.Bytes <= most && situation.Sink.Bytes > most * 0.8, $"{busy} busy of four{(again ? ", switched off and on again every ten seconds" : "")}: {situation.Sink.Bytes:N0} bytes in a minute, of {most:N0} at the most");
        }
    }

    // A computer with so many displays, each a little wider than the last, and what it does with them.
    private sealed class Situation
    {
        public Situation(int count)
        {
            Screens = [.. Enumerable.Range(0, count).Select(at => new Changing(640 + (16 * at)))];
            Attached = new MadeUpScreens([.. Screens]);
            Video = new ScreenLiveVideo(Attached, Encode, Sink, _tenant, () => _device, Clock, null, Log.Add) { Patience = TimeSpan.FromMilliseconds(400) };
        }

        public TestClock Clock { get; } = new();

        public Changing[] Screens { get; }

        public MadeUpScreens Attached { get; }

        public Sent Sink { get; } = new();

        public ScreenLiveVideo Video { get; }

        public List<Encoder> Opened { get; } = [];

        /// <summary>The encoders that are open now, in the order they were opened.</summary>
        public Encoder[] Running => [.. Opened.Where(encoder => !encoder.Closed)];

        public List<string> Failures { get; } = [];

        public List<string> Log { get; } = [];

        public Func<int, bool>? Refuse { get; set; }

        public Func<int, bool>? Break { get; init; }

        public bool Hang { get; init; }

        public ManualResetEventSlim LetGo { get; } = new();

        public bool Silent
        {
            init => Attached.Silent = value;
        }

        public string? Open()
        {
            for (int at = 0; at < Screens.Length; at++)
            {
                if (Break?.Invoke(at) == true)
                {
                    Screens[at].Breaks = true;
                }
            }

            return Video.Open(new HeldMembership(Guid.NewGuid()), 3840, 15, 2_000_000, Failures.Add);
        }

        private (ILiveVideoEncoding? Encoder, string? Why) Encode(int width, int height, int fps, int bits, Action<byte[], long> pictures, Action<string> failed)
        {
            if (Hang)
            {
                _ = LetGo.Wait(TimeSpan.FromSeconds(10));
            }

            if (Refuse?.Invoke((width - 640) / 16) == true)
            {
                return (null, "the test's encoder refuses");
            }

            var encoder = new Encoder(width, height, fps, bits, pictures, failed);
            Opened.Add(encoder);
            return (encoder, null);
        }
    }

    // A display on which something always moves.
    private sealed class Changing(int width) : ILiveVideoScreen
    {
        public bool Breaks { get; set; }

        public (int Width, int Height)? SizeFor(int maximumWidth) => Breaks ? throw new InvalidOperationException("the display broke") : (width, 360);

        public Nv12Frame? Take(int maximumWidth) => new(width, 360);

        public void Restart()
        {
        }
    }

    // The encoder of one display, whose pictures are the real encoder's as they were recorded.
    private sealed class Encoder(int width, int height, int fps, int bits, Action<byte[], long> pictures, Action<string> failed) : ILiveVideoEncoding
    {
        private static readonly byte[][] _made = [.. File.ReadAllLines(Path.Combine(Repository.Root(), "tests", "Toesig.Agent.Tests", "Fixtures", "LiveVideo", "encoder-640x360.txt")).Where(line => line.Length > 0 && !line.StartsWith('#')).Take(2).Select(line => Convert.FromHexString(line[2..]))];

        public int Width { get; } = width;

        public int Height { get; } = height;

        public int Fps { get; } = fps;

        public int Bits { get; } = bits;

        public int Frames { get; private set; }

        public bool LastWasWhole { get; private set; }

        public bool Closed { get; private set; }

        public void Picture(bool whole) => pictures(_made[whole ? 0 : 1], 0);

        /// <summary>A whole picture of about so many bytes.</summary>
        public void Large(int bytes)
        {
            // The recorded picture's own first units, which say its size, and a slice that is made up: nothing here decodes it.
            int slice = AnnexB.Units(_made[0]).First(unit => (_made[0][unit.Offset] & 0x1F) == 5).Offset;
            pictures([.. _made[0].AsSpan(0, slice), 0x65, .. Enumerable.Repeat((byte)0x5A, bytes)], 0);
        }

        public Action? WhenClosed { get; set; }

        public void Fail(string why) => failed(why);

        public void Encode(Nv12Frame frame, long time, bool keyframe)
        {
            if (Closed || (frame.Width, frame.Height) != (Width, Height))
            {
                throw new ComFailedException("ProcessInput failed with 0xC00D36B4");
            }

            Frames++;
            LastWasWhole = keyframe;
        }

        public void Dispose()
        {
            Closed = true;
            WhenClosed?.Invoke();
        }
    }

    private sealed class Sent : IFrameSink
    {
        private readonly List<byte[]> _frames = [];

        public int Count => _frames.Count;

        public long Bytes => _frames.Sum(frame => (long)frame.Length);

        /// <summary>Which display each picture says it is of, and its number.</summary>
        public IEnumerable<(int Display, uint Number)> Named() => _frames.Where(frame => frame[73] == ProtocolSchema.Embedded.StreamKinds["video"]).Select(frame => ((int)frame[7], BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(8))));

        public Task<bool> SendFrameAsync(byte[] frame)
        {
            _frames.Add(frame);
            return Task.FromResult(true);
        }

        public Task<bool> SendMessageAsync(byte[] message) => Task.FromResult(true);

        public void Report(string line)
        {
        }
    }
}
