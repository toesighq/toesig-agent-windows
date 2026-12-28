using System.Collections.Concurrent;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S5-AC5) @ac(W35-S5-AC7) @ac(W35-S5-AC2) The capture service: the loop driven at its tick under the membership it was started
/// for, each frame in its envelope numbered for its display, the topology at the start, on a change and on request, the membership's
/// scope gap as macOS says it, at most three frames in flight, capture counting as running until its frames are written, and nothing
/// handed over after a stop or a release. With a source that captures nothing and a test clock, stepped one tick at a time.
/// </summary>
internal static class CaptureServiceTests
{
    private static readonly TimeSpan _tick = CaptureService.UsualTick;
    private static readonly DisplayInfo[] _two = [new(0, "a", 1920, 1080, true), new(1, "b", 1280, 1024, false)];
    private static readonly DisplayInfo[] _one = [new(0, "a", 1920, 1080, true)];

    public static void Run(Harness h)
    {
        Guid tenant = Guid.NewGuid(), device = Guid.NewGuid();

        h.Section("started under a membership, it sends the topology and then frames at its tick (W35-S5-AC5, AC7)");

        var clock = new TestClock();
        var source = new QuietSource();
        var sink = new RecordingSink();
        using var service = new CaptureService(source, () => _two, sink, tenant, () => device, clock);
        h.Expect(clock.WaitFor(_tick), "its tick is waiting before anything starts");
        h.Expect(Step(clock) && source.Captures == 0 && sink.Frames.IsEmpty, "a tick with nothing started captures nothing");

        var held = new HeldMembership(Guid.NewGuid());
        h.Expect(service.StartCapture(held, CaptureScope.FullDesktop) && service.IsCapturing, "a start under a held membership captures");
        h.Expect(sink.Messages.Count == 1 && Type(sink.Messages.First()) == "displayTopology", "the topology is sent at the start, before any frame");
        h.Expect(Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 2), "at the next tick a frame for each display goes");
        byte[][] first = [.. sink.Frames];
        h.Expect(first.All(f => string.Equals(Convert.ToHexString(f, 52, 16), held.Id.ToString("N"), StringComparison.OrdinalIgnoreCase)), "each frame names the membership it was captured under");
        h.Expect(first.Select(f => f[7]).Order().SequenceEqual(new byte[] { 0, 1 }) && first.All(f => f[6] == 1 && f[11] == 1), "one keyframe for each display, each numbered 1");
        source.Level = 200;
        h.Expect(Step(clock) && Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 4), "two seconds on, the changed displays go again");
        byte[][] second = [.. sink.Frames.Skip(2)];
        h.Expect(second.All(f => f[6] == 0) && second.Select(f => (f[7], f[11])).Order().SequenceEqual(new (byte, byte)[] { (0, 2), (1, 2) }), "not as keyframes, and numbered 2 for each display");
        service.SayTopology();
        h.Expect(sink.Messages.Count(m => Type(m) == "displayTopology") == 2, "the topology is sent again when the connection asks, as after a reconnect");

        h.Section("nothing is handed over after a stop or a release (W35-S5-AC7, AC2)");

        service.StopCapture();
        int sent = sink.Frames.Count;
        source.Level = 50;
        h.Expect(Step(clock) && Step(clock) && Step(clock) && sink.Frames.Count == sent && !service.IsCapturing, "stopped, no frame is sent however many ticks go by");
        var again = new HeldMembership(Guid.NewGuid());
        service.StartCapture(again, CaptureScope.FullDesktop);
        again.Release();
        source.Level = 90;
        h.Expect(Step(clock) && Step(clock) && sink.Frames.Count == sent && !service.IsCapturing, "released, nothing more is captured or sent, though nobody stopped the service");

        h.Section("at most three frames in flight, and capture counts as running until its frames are written (W35-S5-AC7, ADR-0015)");

        var slowClock = new TestClock();
        var slow = new RecordingSink { Hold = true };
        using var slowService = new CaptureService(new QuietSource(), () => _one, slow, tenant, () => device, slowClock);
        var member = new HeldMembership(Guid.NewGuid());
        slowService.StartCapture(member, CaptureScope.FullDesktop);
        for (int i = 0; i < 5; i++)
        {
            slowService.StillKeyframe(member.Id);
            Step(slowClock, TimeSpan.FromSeconds(6));
        }

        h.Expect(Eventually.Reaches(() => slowService.FramesTurnedAway, 1) && slow.Frames.Count == 3, "with the relay not writing, three frames are in flight and the rest are turned away");
        slowService.StopCapture();
        h.Expect(slowService.IsCapturing, "stopped while three frames are still being written: capture still counts as running, so no release is acknowledged over them");
        slow.Finish();
        h.Expect(Eventually.Reaches(() => slowService.IsCapturing ? 0 : 1, 1), "and once they are written, it no longer does");

        var throwingClock = new TestClock();
        var throwing = new RecordingSink { Throws = true };
        using var thrown = new CaptureService(new QuietSource(), () => _one, throwing, tenant, () => device, throwingClock);
        h.Expect(thrown.StartCapture(new HeldMembership(Guid.NewGuid()), CaptureScope.FullDesktop), "a sink that throws on every send: the start still captures, and is said true");
        h.Expect(Step(throwingClock) && Eventually.Reaches(() => throwing.Reports.Count(r => r.Contains("could not be handed over", StringComparison.Ordinal)), 2), "each send that threw is said");
        thrown.StopCapture();
        h.Expect(!thrown.IsCapturing, "and once stopped, capture no longer counts as running: a send that threw is not a frame still being written");

        h.Section("the scope gap is the membership's, as on macOS: said when no display has a study window, again every five minutes, and its end said (W22-S3)");

        var gapClock = new TestClock();
        var gapSink = new RecordingSink();
        var gapSource = new QuietSource { GapOn = [0, 1] };
        var displays = new List<DisplayInfo>(_two);
        using var gaps = new CaptureService(gapSource, () => displays, gapSink, tenant, () => device, gapClock);
        gaps.StartCapture(new HeldMembership(Guid.NewGuid()), CaptureScope.StudyWindows);
        for (int i = 0; i < 4; i++)
        {
            Step(gapClock, TimeSpan.FromSeconds(2));
        }

        h.Expect(gapSink.Messages.Count(m => Type(m) == "captureScopeGap") == 1 && gapSink.Frames.IsEmpty && gaps.Gap == "no_study_window", "no study window on either display: one gap said, and no frame");
        Step(gapClock, TimeSpan.FromMilliseconds(CaptureService.GapRepeatMs));
        h.Expect(gapSink.Messages.Count(m => Type(m) == "captureScopeGap") == 2, "five minutes on and still no window: said again, so the server's copy does not lapse");
        gapSource.GapOn = [1];
        Step(gapClock, TimeSpan.FromSeconds(2));
        h.Expect(gaps.Gap is null && gapSink.Reports.Any(r => r.Contains("gap ended", StringComparison.Ordinal)), "a study window back on one display: the gap ends, and that is said");
        h.Expect(Step(gapClock, TimeSpan.FromSeconds(2)) && gapSink.Messages.Count(m => Type(m) == "captureScopeGap") == 2, "and a window on one display of two is no gap at all");
        displays.Add(new DisplayInfo(2, "c", 1280, 1024, false));
        gaps.DisplaysChanged();
        h.Expect(gapSink.Messages.Count(m => Type(m) == "displayTopology") == 2, "a display added: the topology is sent again");
        h.Expect(gapSink.Messages.All(m => Type(m) switch { "displayTopology" => CaptureMessages.TopologyProblem(m) is null, "captureScopeGap" => CaptureMessages.ScopeGapProblem(m) is null, _ => false }), "and every message sent meets its own schema");

        h.Section("a display's failure or interruption is said once when it begins, never every tick");

        var failClock = new TestClock();
        var failSink = new RecordingSink();
        var failSource = new QuietSource { Fail = true };
        using var failures = new CaptureService(failSource, () => _one, failSink, tenant, () => device, failClock);
        var failing = new HeldMembership(Guid.NewGuid());
        failures.StartCapture(failing, CaptureScope.FullDesktop);
        for (int i = 0; i < 3; i++)
        {
            Step(failClock, TimeSpan.FromSeconds(2));
        }

        h.Expect(failSink.Reports.Count(r => r.StartsWith("capture failed on display 0", StringComparison.Ordinal)) == 1, "three failing ticks: said once");
        failSource.Fail = false;
        failSource.Interrupt = true;
        Step(failClock, TimeSpan.FromSeconds(2));
        h.Expect(failSink.Reports.Count(r => r.Contains("interrupted", StringComparison.Ordinal)) == 1 && failures.IsInterrupted, "an interruption after it: said once, and the beat can say locked");
        (failSource.Interrupt, failSource.NothingYet) = (false, true);
        Step(failClock, TimeSpan.FromSeconds(2));
        Step(failClock, TimeSpan.FromSeconds(2));
        h.Expect(failSink.Reports.Count(r => r == "no picture yet on display 0: Windows has drawn nothing on it since capture began") == 1 && failSink.Reports.Count(r => r.StartsWith("capture failed", StringComparison.Ordinal)) == 1, "a display Windows has drawn nothing on yet: said once, and as that rather than as a failure (W60-S5-AC4, O25)");
        failSource.Interrupt = true;
        Step(failClock, TimeSpan.FromSeconds(2));
        failing.Release();
        Step(failClock, TimeSpan.FromSeconds(2));
        h.Expect(!failures.IsInterrupted, "and once the membership is released, though nobody stopped capture, the beat no longer says locked");

        // @ac(W44-S2-AC9) The independent review before the first release to a family (W35-S18-AC6, R3-2): the cadence was timed on the wall clock, so a
        // clock set back (by Windows Time, or by a student with the rights to set it) made every interval negative, and no picture went for
        // as long as it was set back while the beat stayed healthy. The intervals are timed on the monotonic clock; the wall clock only dates
        // a frame, which the server does not trust either (ADR-0104).
        h.Section("the cadence is timed on the monotonic clock: a wall clock set back an hour never stops the pictures (W35-S18-AC6's review, R3-2)");

        var steady = new TestClock();
        var stepped = new SteppedClock(steady);
        var stepSource = new QuietSource();
        var stepSink = new RecordingSink();
        using var steppedService = new CaptureService(stepSource, () => _one, stepSink, tenant, () => device, stepped);
        var stepHeld = new HeldMembership(Guid.NewGuid());
        h.Expect(steady.WaitFor(_tick) && steppedService.StartCapture(stepHeld, CaptureScope.FullDesktop) && Step(steady) && Eventually.Reaches(() => stepSink.Frames.Count, 1), "a first frame at the first tick");
        h.Expect(steppedService.StillKeyframe(stepHeld.Id) && Step(steady) && Eventually.Reaches(() => stepSink.Frames.Count, 2), "a proctor's picture now, honoured");
        stepped.Back = TimeSpan.FromHours(1);
        stepSource.Level = 120;
        h.Expect(Step(steady) && Step(steady) && Eventually.Reaches(() => stepSink.Frames.Count, 3), "with the wall clock then set back an hour, a changed screen still goes two seconds on");
        h.Expect(Step(steady, TimeSpan.FromSeconds(4)) && steppedService.StillKeyframe(stepHeld.Id) && Step(steady) && Eventually.Reaches(() => stepSink.Frames.Count, 4), "and a proctor's next picture now, more than five seconds after the last, is honoured too");

        // The review again (R3-5): the loop lets the capture source go last, and a source that could not let go threw out of the stop, so the
        // service kept the membership it no longer captured, never cleared its gate and said capture was not stopped on every release sent
        // again, a release owed for ever over a capture that had stopped.
        h.Section("a capture source that cannot let go of what it held never makes a stop throw or look failed, and capture starts again afterwards (W35-S18-AC6's review, R3-5)");

        var lostClock = new TestClock();
        var lostSource = new QuietSource();
        var lostSink = new RecordingSink();
        using var lost = new CaptureService(lostSource, () => _one, lostSink, tenant, () => device, lostClock);
        var before = new HeldMembership(Guid.NewGuid());
        h.Expect(lostClock.WaitFor(_tick) && lost.StartCapture(before, CaptureScope.FullDesktop) && Step(lostClock) && Eventually.Reaches(() => lostSink.Frames.Count, 1), "capturing");
        lostSource.DiscardFails = true;
        Exception? stopThrew = null;
        try
        {
            lost.StopCapture();
        }
#pragma warning disable CA1031 // What the stop throws is what is checked.
        catch (Exception error)
#pragma warning restore CA1031
        {
            stopThrew = error;
        }

        h.Expect(stopThrew is null && !lost.IsCapturing, "the stop does not throw, and capture has stopped");
        h.Expect(lostSink.Reports.Any(r => r.Contains("could not let go", StringComparison.Ordinal)), "and what the source could not do is said");
        lostSource.DiscardFails = false;
        int stoppedAt = lostSink.Frames.Count;
        lostSource.Level = 77;
        h.Expect(Step(lostClock) && Step(lostClock) && lostSink.Frames.Count == stoppedAt, "nothing is captured or sent after the stop");
        var after = new HeldMembership(Guid.NewGuid());
        h.Expect(lost.StartCapture(after, CaptureScope.FullDesktop) && Step(lostClock) && Eventually.Reaches(() => lostSink.Frames.Count, stoppedAt + 1), "and a later membership's capture starts and sends as before");
    }

    // The test clock with a wall clock that can be set back, as Windows Time or a student can: timers and the monotonic clock go on as before.
    private sealed class SteppedClock(TestClock inner) : TimeProvider
    {
        public TimeSpan Back { get; set; }

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow() - Back;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => inner.CreateTimer(callback, state, dueTime, period);
    }

    // Ticks one at a time over <paramref name="by"/> (one tick when not given): each waits for the capture thread's timer before the
    // clock moves to it, so a tick never reads the clock while it moves.
    private static bool Step(TestClock clock, TimeSpan? by = null)
    {
        long ticks = Math.Max(1, (long)((by ?? _tick) / _tick));
        for (long i = 0; i < ticks; i++)
        {
            TimeSpan next = clock.Now + _tick;
            if (!clock.WaitFor(next))
            {
                return false;
            }

            clock.AdvanceTo(next);
        }

        return clock.WaitFor(clock.Now + _tick);
    }

    private static string? Type(byte[] message)
    {
        using JsonDocument document = JsonDocument.Parse(message);
        return document.RootElement.GetProperty("type").GetString();
    }

    private sealed class QuietSource : ICaptureSource
    {
        private int _captures;

        public int Captures => Volatile.Read(ref _captures);

        public byte Level { get; set; }

        public int[] GapOn { get; set; } = [];

        public bool Fail { get; set; }

        public bool Interrupt { get; set; }

        public bool NothingYet { get; set; }

        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth)
        {
            Interlocked.Increment(ref _captures);
            if (Fail)
            {
                throw new InvalidOperationException("broken");
            }

            if (Interrupt)
            {
                throw new CaptureInterruptedException();
            }

            if (NothingYet)
            {
                throw new NoPictureYetException();
            }

            return GapOn.Contains(displayIndex) ? throw new NoStudyWindowException() : new Surface(Level);
        }

        public bool DiscardFails { get; set; }

        public void Discard()
        {
            if (DiscardFails)
            {
                throw new InvalidOperationException("the device was lost");
            }
        }

        private sealed class Surface(byte level) : ICaptureSurface
        {
            public bool Unchanged => false;

            public byte[] Greyscale(int width, int height) => Enumerable.Repeat(level, width * height).ToArray();

            public byte[] Jpeg(int maximumWidth, int quality) => [0xFF, 0xD8, level, 0xFF, 0xD9];

            public void Dispose()
            {
            }
        }
    }

    private sealed class RecordingSink : IFrameSink
    {
        private readonly ConcurrentQueue<TaskCompletionSource<bool>> _held = new();

        public bool Hold { get; init; }

        public bool Throws { get; init; }

        public ConcurrentQueue<byte[]> Frames { get; } = new();

        public ConcurrentQueue<byte[]> Messages { get; } = new();

        public ConcurrentQueue<string> Reports { get; } = new();

        public Task<bool> SendFrameAsync(byte[] frame)
        {
            if (Throws)
            {
                throw new InvalidOperationException("the socket is closed");
            }

            Frames.Enqueue(frame);
            if (!Hold)
            {
                return Task.FromResult(true);
            }

            var pending = new TaskCompletionSource<bool>();
            _held.Enqueue(pending);
            return pending.Task;
        }

        public Task<bool> SendMessageAsync(byte[] message)
        {
            if (Throws)
            {
                throw new InvalidOperationException("the socket is closed");
            }

            Messages.Enqueue(message);
            return Task.FromResult(true);
        }

        public void Report(string line) => Reports.Enqueue(line);

        public void Finish()
        {
            while (_held.TryDequeue(out TaskCompletionSource<bool>? pending))
            {
                pending.SetResult(true);
            }
        }
    }
}
