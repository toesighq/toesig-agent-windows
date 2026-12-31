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
        int said = Lists(gapSink).Count;
        gaps.DisplaysChanged();
        h.Expect(Lists(gapSink).Count == said + 1 && Lists(gapSink)[^1] == "0,1,2", "a display added: the topology is sent again, naming every screen");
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

        ScreensWithoutAWindow(h, tenant, device);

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

    // A screen with no study window shows no old picture (W62-S1, ADR-0124, reported by the owner on 2026-12-30): a browser moved to the
    // second screen and back left that screen's old picture on the teacher's page, since nothing was captured of it and "no study window" was
    // said only when every screen had none. The list of screens is what takes a screen's picture off the page (W60-S7-AC4), so the screen is
    // left out of it after three seconds and named again, before its picture, when its window comes back.
    private static void ScreensWithoutAWindow(Harness h, Guid tenant, Guid device)
    {
        // @ac(W62-S1-AC1)
        h.Section("a screen whose study window has gone is left out of the list of screens (W62-S1-AC1)");
        var clock = new TestClock();
        var source = new QuietSource { Unchanged = true };
        var sink = new RecordingSink();
        using var service = new CaptureService(source, () => _two, sink, tenant, () => device, clock);
        clock.WaitFor(_tick);
        service.StartCapture(new HeldMembership(Guid.NewGuid()), CaptureScope.StudyWindows);
        for (int i = 0; i < 8; i++)
        {
            Step(clock);
        }

        h.Expect(Lists(sink).SequenceEqual(["0,1"]) && Eventually.Reaches(() => sink.Frames.Select(f => f[7]).Distinct().Count(), 2), "both screens have a study window: both are sent, and the list is not said again while it stays as it is");
        sink.Order.Clear();
        sink.Messages.Clear();
        source.GapOn = [1];
        TimeSpan gone = clock.Now;
        for (int i = 0; i < 12 && Lists(sink).Count == 0; i++)
        {
            Step(clock);
        }

        h.Expect(Lists(sink).SequenceEqual(["0"]), "the list without that screen is said");
        h.Expect(clock.Now - gone is { TotalSeconds: >= 3 and <= 10 }, "after three seconds without a window there, and within ten");
        for (int i = 0; i < 30; i++)
        {
            Step(clock);
        }

        h.Expect(Lists(sink).SequenceEqual(["0"]) && !sink.Messages.Any(m => Type(m) == "captureScopeGap"), "once, not every second while it lasts, and one screen with a window is no gap of the computer's");
        service.SayTopology();
        h.Expect(Lists(sink)[^1] == "0", "a teacher who starts watching is told the same list, so their page draws no old picture either");
        h.Expect(sink.Messages.Where(m => Type(m) == "displayTopology").All(m => CaptureMessages.TopologyProblem(m) is null), "and each list meets its schema");

        // @ac(W62-S1-AC2)
        h.Section("its window comes back looking exactly as it did: the list first, then the picture (W62-S1-AC2)");
        sink.Order.Clear();
        sink.Messages.Clear();
        int before = sink.Frames.Count;
        source.GapOn = [];
        TimeSpan back = clock.Now;
        for (int i = 0; i < 8 && !sink.Order.Contains("picture 1"); i++)
        {
            Step(clock);
        }

        h.Expect(sink.Frames.Count > before && sink.Order.Contains("picture 1"), "its picture is sent, though nothing on it changed since the last one");
        h.Expect(clock.Now - back is { TotalSeconds: <= 3 }, "within a few seconds");
        h.Expect(sink.Order.Where(said => said != "picture 0").SequenceEqual(["list 0,1", "picture 1"]), "the list naming both is said first, so the page does not judge the picture by the list that left the screen out");

        h.Section("a window that is away for a moment takes no picture with it (W62-S1-AC1)");
        sink.Messages.Clear();
        source.GapOn = [1];
        Step(clock, TimeSpan.FromSeconds(2));
        source.GapOn = [];
        for (int i = 0; i < 8; i++)
        {
            Step(clock);
        }

        h.Expect(Lists(sink).Count == 0, "between two screens for two seconds: nothing the page is told changes");

        h.Section("with no study window anywhere the computer says the gap, never an empty list (W62-S1-AC1)");
        sink.Messages.Clear();
        source.GapOn = [1];
        for (int i = 0; i < 10; i++)
        {
            Step(clock);
        }

        source.GapOn = [0, 1];
        for (int i = 0; i < 10; i++)
        {
            Step(clock);
        }

        h.Expect(sink.Messages.Count(m => Type(m) == "captureScopeGap") == 1, "with none on any screen, the computer says there is no study window");
        h.Expect(Lists(sink).SequenceEqual(["0"]), "only the second screen was left out before that, and it never says it has no screens, which the server would refuse");
        sink.Order.Clear();
        sink.Messages.Clear();
        source.GapOn = [0];
        for (int i = 0; i < 6 && !sink.Order.Contains("picture 1"); i++)
        {
            Step(clock);
        }

        h.Expect(sink.Order.Where(said => said != "picture 0").SequenceEqual(["list 1", "picture 1"]), "then the screen with a window is named, and the one without is not");

        h.Section("a new stay, and a change of screens, start with every screen (W62-S1-AC1)");
        service.StopCapture();
        sink.Messages.Clear();
        source.GapOn = [];
        service.StartCapture(new HeldMembership(Guid.NewGuid()), CaptureScope.StudyWindows);
        h.Expect(Lists(sink).SequenceEqual(["0,1"]), "whatever the last stay had left out");
        source.GapOn = [1];
        for (int i = 0; i < 8; i++)
        {
            Step(clock);
        }

        h.Expect(Lists(sink)[^1] == "0", "left out in this stay too");
        sink.Messages.Clear();
        service.DisplaysChanged();
        h.Expect(Lists(sink).SequenceEqual(["0,1"]), "after Windows says the screens changed, their numbers may have moved, so every screen is named");
        for (int i = 0; i < 8; i++)
        {
            Step(clock);
        }

        h.Expect(Lists(sink)[^1] == "0", "and the one without a window is left out again three seconds later");

        h.Section("a screen whose capture fails, is interrupted or has drawn nothing yet keeps its place (W62-S1-AC1)");
        foreach (string fault in (string[])["failed", "was interrupted", "had drawn nothing yet"])
        {
            var brokenClock = new TestClock();
            var broken = new QuietSource();
            var brokenSink = new RecordingSink();
            using var failing = new CaptureService(broken, () => _two, brokenSink, tenant, () => device, brokenClock);
            brokenClock.WaitFor(_tick);
            failing.StartCapture(new HeldMembership(Guid.NewGuid()), CaptureScope.StudyWindows);
            for (int i = 0; i < 4; i++)
            {
                Step(brokenClock);
            }

            brokenSink.Messages.Clear();
            Fault(broken, fault);
            for (int i = 0; i < 20; i++)
            {
                Step(brokenClock);
            }

            h.Expect(Lists(brokenSink).Count == 0, $"a screen that {fault} stays in the list, so its old picture stays and ages in front of the teacher (ADR-0024)");

            // A window gone for a moment and then a fault: the run of no window is broken, so it is not left out for the fault.
            (broken.FailOn, broken.InterruptOn, broken.NothingOn) = ([], [], []);
            Step(brokenClock, TimeSpan.FromSeconds(2));
            broken.GapOn = [1];
            Step(brokenClock, TimeSpan.FromSeconds(2));
            broken.GapOn = [];
            Fault(broken, fault);
            for (int i = 0; i < 20; i++)
            {
                Step(brokenClock);
            }

            h.Expect(Lists(brokenSink).Count == 0, $"nor is one that had no window for a moment and then {fault}");

            (broken.FailOn, broken.InterruptOn, broken.NothingOn) = ([], [], []);
            broken.GapOn = [1];
            for (int i = 0; i < 8; i++)
            {
                Step(brokenClock);
            }

            h.Expect(Lists(brokenSink).SequenceEqual(["0"]), "left out for want of a window");
            broken.GapOn = [];
            Fault(broken, fault);
            for (int i = 0; i < 20; i++)
            {
                Step(brokenClock);
            }

            h.Expect(Lists(brokenSink).SequenceEqual(["0"]), $"and then it {fault}: it stays out, since no picture is coming from it, rather than being named empty");
        }
    }

    // The second screen's source stops giving pictures in one of the three ways it can.
    private static void Fault(QuietSource source, string fault)
    {
        if (fault == "failed")
        {
            source.FailOn = [1];
        }
        else if (fault == "was interrupted")
        {
            source.InterruptOn = [1];
        }
        else
        {
            source.NothingOn = [1];
        }
    }

    // The screens each topology the sink was sent names, such as "0,1".
    private static List<string> Lists(RecordingSink sink) => [.. sink.Messages.Where(m => Type(m) == "displayTopology").Select(Screens)];

    private static string Screens(byte[] message)
    {
        using JsonDocument document = JsonDocument.Parse(message);
        return string.Join(',', document.RootElement.GetProperty("displays").EnumerateArray().Select(d => d.GetProperty("displayIndex").GetInt32()));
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

        public int[] FailOn { get; set; } = [];

        public int[] InterruptOn { get; set; } = [];

        public int[] NothingOn { get; set; } = [];

        /// <summary>Whether Windows says nothing changed since the last picture, as it does of a display that is still.</summary>
        public bool Unchanged { get; set; }

        public bool Fail { get; set; }

        public bool Interrupt { get; set; }

        public bool NothingYet { get; set; }

        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth)
        {
            Interlocked.Increment(ref _captures);
            // As the real source: a study room's window that is not on this display is found before anything is captured.
            if (GapOn.Contains(displayIndex))
            {
                throw new NoStudyWindowException();
            }

            if (Fail || FailOn.Contains(displayIndex))
            {
                throw new InvalidOperationException("broken");
            }

            if (Interrupt || InterruptOn.Contains(displayIndex))
            {
                throw new CaptureInterruptedException();
            }

            if (NothingYet || NothingOn.Contains(displayIndex))
            {
                throw new NoPictureYetException();
            }

            return new Surface(Level, Unchanged);
        }

        public bool DiscardFails { get; set; }

        public void Discard()
        {
            if (DiscardFails)
            {
                throw new InvalidOperationException("the device was lost");
            }
        }

        private sealed class Surface(byte level, bool unchanged) : ICaptureSurface
        {
            public bool Unchanged => unchanged;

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

        /// <summary>Lists and pictures in the order they were handed over: "list 0,1", "picture 1".</summary>
        public ConcurrentQueue<string> Order { get; } = new();

        public Task<bool> SendFrameAsync(byte[] frame)
        {
            if (Throws)
            {
                throw new InvalidOperationException("the socket is closed");
            }

            Frames.Enqueue(frame);
            Order.Enqueue($"picture {frame[7]}");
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
            if (Type(message) == "displayTopology")
            {
                Order.Enqueue($"list {Screens(message)}");
            }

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
