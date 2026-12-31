using Toesig.Agent.Core.Membership;

namespace Toesig.Agent.Core.Capture;

/// <summary>
/// Where the capture service sends what it makes. Every member must only queue and return at once, never block, and never be written by
/// the thread that delivers the relay's messages: each is called with the service's lock held, so that nothing captured before a stop is
/// handed over after it. Every send it accepts must complete, true, false or faulted, when its connection ends, since capture counts as
/// running until its frames are written. A member that throws is treated as a send that failed.
/// </summary>
public interface IFrameSink
{
    /// <summary>Queues one frame in its envelope; completes true once it is written, false when it could not be.</summary>
    Task<bool> SendFrameAsync(byte[] frame);

    /// <summary>Queues one message the schema copy has passed; completes true once it is written.</summary>
    Task<bool> SendMessageAsync(byte[] message);

    /// <summary>Says something for the agent's log, once each time it changes: a display's failure or interruption, or a gap ending.</summary>
    void Report(string line);
}

/// <summary>
/// Capture in the running agent (W35-S5): the change-driven loop driven on its own thread once a second (the macOS agent's tick, D73),
/// under the membership the admission gave it. Each frame goes in its envelope, numbered from 1 for its display (a number is used even by
/// a frame the gate turns away), and is admitted to the frame gate and handed to the sink under the same lock a stop takes, so nothing
/// captured before a stop is handed over after it; a stop then waits up to two seconds for frames already handed over, and capture counts
/// as running until they are written. The topology is sent at the start, on a change of displays and when the connection asks again.
/// A scope gap is the membership's, as on macOS (W22-S3): said only when every display seen has no study window, again every five
/// minutes while it lasts so the server's copy does not lapse, and reported when it ends. A display that has had no study window for
/// three seconds, while another has one, is left out of the topology, which takes its old picture off the teacher's page, and is named
/// again, before its picture, when its window is back (W62-S1, ADR-0124); one whose capture fails, is interrupted or has drawn nothing yet
/// keeps its place. It starts with the macOS agent's configuration until the relay sends its own. While the screen's lock says locked
/// (W50-S7, D156), nothing is captured and nothing is sent, asked at
/// every tick and again once the tick's pictures are taken, and the first tick after the unlock sends a fresh picture of every display, as
/// the Mac's capture does. Calls are serialised by one lock; pictures are encoded only on the capture thread.
/// </summary>
public sealed class CaptureService : ICaptureControl, IDisposable
{
    public static readonly TimeSpan UsualTick = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan StopPatience = TimeSpan.FromSeconds(2);
    public const long GapRepeatMs = 300_000;
    public const long LeaveOutAfterMs = 3_000;

    private readonly CaptureLoop _loop;
    private readonly Func<IReadOnlyList<DisplayInfo>> _displays;
    private readonly IFrameSink _sink;
    private readonly Guid _tenant;
    private readonly Func<Guid?> _device;
    private readonly TimeProvider _time;
    private readonly TimeSpan _tick;
    private readonly FrameGate _gate = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<int, uint> _sequences = [];
    private readonly Dictionary<int, string> _displayGap = [];
    private readonly HashSet<int> _displaysSeen = [];
    private readonly Dictionary<int, string> _lastState = [];
    // Since when each display has had no study window, without a break, and which displays the last topology left out for it (W62-S1).
    private readonly Dictionary<int, long> _gapSince = [];
    private HashSet<int> _saidLeftOut = [];
    private readonly CancellationTokenSource _ending = new();
    private readonly Thread _thread;
    private HeldMembership? _held;
    private IReadOnlyList<DisplayInfo> _shown = [];
    private int _generation;
    private int _outstanding;
    private int _turnedAway;
    private volatile string? _reportedGap;
    private long _lastGapMs;
    private readonly long _origin;
    private int _disposed;
    private volatile bool _interrupted;

    // The screen's lock, the agent's own reading (W50-S7, D156); and whether a tick found it locked, so the first tick after the unlock
    // sends a fresh picture of every display. Under the capture lock.
    private readonly IScreenLock? _screenLock;
    private bool _heldForLock;

    /// <param name="screenLock">The screen's lock (W50-S7-AC1): nothing is captured or sent while it says locked. None in a test that has none.</param>
    public CaptureService(ICaptureSource source, Func<IReadOnlyList<DisplayInfo>> displays, IFrameSink sink, Guid tenant, Func<Guid?> device, TimeProvider time, TimeSpan? tick = null, IScreenLock? screenLock = null)
    {
        _screenLock = screenLock;
        _loop = new CaptureLoop(source);
        _displays = displays;
        _sink = sink;
        _tenant = tenant;
        _device = device;
        _time = time;
        _origin = time.GetTimestamp();
        _tick = tick ?? UsualTick;
        _thread = new Thread(Run) { IsBackground = true, Name = "Toesig capture" };
        _thread.Start();
    }

    // Milliseconds since this service was made, on the monotonic clock: what every interval is timed by, so a wall clock set back, by Windows
    // Time or by a student who may set it, never stops the pictures (the independent review, W35-S18-AC6, R3-2). The wall clock only dates a
    // frame, which the server does not trust either (ADR-0104).
    private long Elapsed() => (long)_time.GetElapsedTime(_origin).TotalMilliseconds;

    /// <summary>
    /// Whether capture is running or frames are still being written, read without the capture lock for the notification-area icon on
    /// the interface thread: a moment out of date at most, and never held up by a capture in progress.
    /// </summary>
    public bool IsRunning => _loop.IsCapturing || Volatile.Read(ref _outstanding) > 0;

    public bool IsCapturing
    {
        get
        {
            lock (_lock)
            {
                return _loop.IsCapturing || Volatile.Read(ref _outstanding) > 0;
            }
        }
    }

    /// <summary>
    /// Whether a display's last capture was interrupted, which the beat says as <c>locked</c> (W35-S5-AC8, <see cref="SaysLocked"/>); kept
    /// by each tick and read without the lock, so a beat never waits on a capture in progress.
    /// </summary>
    public bool IsInterrupted => _interrupted;

    /// <summary>
    /// Whether the beat says <c>locked</c>: while the agent's own reading says the screen is locked (W50-S7-AC1), in a room or not, as the
    /// Mac's beat says it, or while Windows interrupts capture (W35-S5-AC8). Read without the capture lock, so a beat never waits on a
    /// capture in progress.
    /// </summary>
    public bool SaysLocked => ScreenLock.Read(_screenLock) || _interrupted;

    /// <summary>How many frames the gate turned away: three already in flight, or captured before a stop.</summary>
    public int FramesTurnedAway => Volatile.Read(ref _turnedAway);

    /// <summary>
    /// The scope gap said for the membership now, or null when there is none: read without the capture lock, so the notification-area
    /// icon, on the interface thread, never waits on a capture in progress.
    /// </summary>
    public string? Gap => _reportedGap;

    public bool StartCapture(HeldMembership held, CaptureScope scope)
    {
        ArgumentNullException.ThrowIfNull(held);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        lock (_lock)
        {
            IReadOnlyList<DisplayInfo> displays = _displays();
            var modes = displays.Where(d => d.Index is >= 0 and < FrameEnvelope.MaximumDisplays).ToDictionary(d => d.Index, _ => DisplayMode.Normal);
            if (modes.Count == 0)
            {
                return false;
            }

            var configuration = new CaptureConfiguration(held.Id, scope, CaptureConfiguration.UnfocusedCeilingFloorMs, 30_000, modes, new Dictionary<int, int>());
            if (_loop.Start(held, configuration, displays) != StartOutcome.Started)
            {
                return false;
            }

            _held = held;
            _shown = displays;
            _generation = _gate.Clear();
            _sequences.Clear();
            _heldForLock = false;
            ForgetGaps();
            SayTopologyLocked();
            return true;
        }
    }

    public void StopCapture()
    {
        lock (_lock)
        {
            try
            {
                _loop.Stop();
            }
#pragma warning disable CA1031 // The loop has stopped before the source lets go; whatever letting go threw is said, and the stop is still a stop.
            catch (Exception error)
#pragma warning restore CA1031
            {
                // The loop lets the capture source go last, once it has stopped: a source that could not let go (a device lost) is said and
                // never makes the stop throw or look failed, which kept the membership held and every release owed (the independent review,
                // W35-S18-AC6, R3-5).
                Report($"capture stopped, and the capture source could not let go of what it held ({error.GetType().Name})");
            }
            finally
            {
                _held = null;
                _generation = _gate.Clear();
                ForgetGaps();
                _interrupted = false;
                _heldForLock = false;
            }
        }

        // Frames handed over before the stop are being written; wait a little for them, so a release is not acknowledged over them.
        // Measured in real time: the writes it waits for are real, whatever clock drives the ticks.
        long until = Environment.TickCount64 + (long)StopPatience.TotalMilliseconds;
        while (Volatile.Read(ref _outstanding) > 0 && Environment.TickCount64 < until && !_ending.IsCancellationRequested)
        {
            Thread.Sleep(10);
        }
    }

    /// <summary>A configuration from the relay for the membership being captured; refused, changing nothing, for any other.</summary>
    public ReconfigureOutcome Configure(CaptureConfiguration configuration)
    {
        lock (_lock)
        {
            return _loop.Reconfigure(configuration);
        }
    }

    /// <summary>
    /// A proctor's request for a picture now (ADR-0071), only for the membership being captured. While the screen is locked it gives
    /// nothing and is not counted against the five seconds such requests are held to (W50-S7): the unlock sends a fresh picture of its own,
    /// and the request the relay sends after a stretch it held is honoured.
    /// </summary>
    public bool StillKeyframe(Guid membership)
    {
        lock (_lock)
        {
            return !ScreenLock.Read(_screenLock) && _loop.ForceKeyframe(membership, Elapsed());
        }
    }

    /// <summary>The displays changed: the loop follows them and the topology is sent again.</summary>
    public void DisplaysChanged()
    {
        lock (_lock)
        {
            if (!_loop.IsCapturing || _held is null)
            {
                return;
            }

            _shown = _displays();
            _loop.DisplaysChanged(_shown);
            foreach (int gone in _displaysSeen.Where(d => !_shown.Any(s => s.Index == d)).ToArray())
            {
                _displaysSeen.Remove(gone);
                _displayGap.Remove(gone);
                _lastState.Remove(gone);
            }

            // Their numbers can move when a screen is plugged or unplugged, so every one is named until it is seen without a window again.
            _gapSince.Clear();
            SayTopologyLocked();
        }
    }

    /// <summary>Sends the topology again, as the connection asks after it reconnects (W35-S5-AC5).</summary>
    public void SayTopology()
    {
        lock (_lock)
        {
            SayTopologyLocked();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _ending.Cancel();
        _thread.Join(TimeSpan.FromSeconds(2));
        lock (_lock)
        {
            _loop.Stop();
            _held = null;
            _generation = _gate.Clear();
        }

        _ending.Dispose();
    }

    private void Run()
    {
        while (!_ending.IsCancellationRequested)
        {
            try
            {
                Task.Delay(_tick, _time, _ending.Token).Wait();
            }
            catch (AggregateException)
            {
                return;
            }

            try
            {
                Tick();
            }
#pragma warning disable CA1031 // A tick that fails in a way nobody foresaw is said, and capture goes on at the next tick.
            catch (Exception problem)
#pragma warning restore CA1031
            {
                Report($"a capture tick failed: {problem.GetType().Name}");
            }
        }
    }

    private void Tick()
    {
        lock (_lock)
        {
            if (!_loop.IsCapturing || _held is not { } held)
            {
                // Nothing captured is nothing interrupted, however capture ended.
                _interrupted = false;
                return;
            }

            // Locked (W50-S7-AC1, D156): nothing is captured and nothing is sent, whatever Windows would give, and the gap's state is left
            // as it was, as on the Mac.
            if (ScreenLock.Read(_screenLock))
            {
                HoldForLock();
                return;
            }

            if (_heldForLock)
            {
                // The first tick after the unlock: a fresh, whole picture of every display, never the change detector's verdict against the
                // last picture sent before the lock (W50-S7-AC2).
                _heldForLock = false;
                _loop.Afresh();
                Report("the screen was unlocked, so a fresh picture of each display is taken");
            }

            long now = Elapsed();
            long dated = _time.GetUtcNow().ToUnixTimeMilliseconds();
            int generation = _generation;
            IReadOnlyList<CaptureTick> ticks = _loop.Tick(now);

            // Taken as the screen locked, a capture taking a moment: none of it goes, and the unlock sends a fresh picture in its place.
            if (ScreenLock.Read(_screenLock))
            {
                HoldForLock();
                return;
            }

            foreach (CaptureTick tick in ticks)
            {
                Note(tick);
                switch (tick)
                {
                    case FrameReady ready:
                        _displaysSeen.Add(ready.DisplayIndex);
                        _displayGap.Remove(ready.DisplayIndex);
                        _gapSince.Remove(ready.DisplayIndex);

                        // A display that was left out is named again before its picture goes, so the page does not judge that picture by
                        // the list that left the display out (W62-S1-AC2).
                        if (_saidLeftOut.Contains(ready.DisplayIndex))
                        {
                            SayTopologyLocked();
                        }

                        Hand(ready.Frame, dated, generation);
                        break;
                    case ScopeGap gap:
                        _displaysSeen.Add(gap.DisplayIndex);
                        _displayGap[gap.DisplayIndex] = gap.Reason;
                        _gapSince.TryAdd(gap.DisplayIndex, now);
                        break;
                    case CaptureFailed or Interrupted or NoPictureYet:
                        // Not without a window: it keeps its place, and a run without one that this breaks begins again.
                        if (!_saidLeftOut.Contains(tick.DisplayIndex))
                        {
                            _gapSince.Remove(tick.DisplayIndex);
                        }

                        break;
                }
            }

            if (_held is { IsActive: true })
            {
                EvaluateGap(held, now);
                if (!LeftOut(now).SetEquals(_saidLeftOut))
                {
                    SayTopologyLocked();
                }
            }

            _interrupted = _loop.IsInterrupted;
        }
    }

    // Under the capture lock: held until the unlock, and said once each time the screen locks.
    private void HoldForLock()
    {
        if (!_heldForLock)
        {
            _heldForLock = true;
            Report("the screen is locked, so nothing is captured or sent until it is unlocked");
        }
    }

    // Admitted to the gate and handed to the sink under the lock, so a stop never sees a frame of its generation still to come.
    // <paramref name="dated"/> is the wall clock's time, which only dates the frame.
    private void Hand(OutgoingFrame frame, long dated, int generation)
    {
        // A membership released while this tick ran (the release does not wait for the lock): nothing more of it goes.
        // And none without the device it comes from: a run whose credential is not read has nothing to name.
        if (!frame.Membership.IsActive || _held is null || generation != _generation || Device() is not { } device)
        {
            Interlocked.Increment(ref _turnedAway);
            return;
        }

        uint sequence = _sequences.GetValueOrDefault(frame.DisplayIndex) + 1;
        _sequences[frame.DisplayIndex] = sequence;
        if (FrameEnvelope.Encode(new FrameIdentity(_tenant, device, frame.Membership), frame.DisplayIndex, sequence, dated, frame.IsKeyframe, frame.ChangeScore, frame.Picture) is not { } envelope)
        {
            return;
        }

        if (!_gate.Admit(generation))
        {
            Interlocked.Increment(ref _turnedAway);
            return;
        }

        Interlocked.Increment(ref _outstanding);
        Task<bool> sending;
        try
        {
            sending = _sink.SendFrameAsync(envelope) ?? Task.FromResult(false);
        }
#pragma warning disable CA1031 // A sink that throws is a send that failed: the frame is counted out, so capture is not held running for good.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            _gate.Done(generation);
            Interlocked.Decrement(ref _outstanding);
            Report($"a frame could not be handed over: {problem.GetType().Name}");
            return;
        }

        _ = sending.ContinueWith(
            _ =>
            {
                _gate.Done(generation);
                Interlocked.Decrement(ref _outstanding);
            },
            TaskScheduler.Default);
    }

    // The membership's gap, as on macOS: only when every display seen has none, said again every five minutes, and its end reported.
    private void EvaluateGap(HeldMembership held, long now)
    {
        string? gap = _displaysSeen.Count > 0 && _displayGap.Count == _displaysSeen.Count ? _displayGap[_displaysSeen.Min()] : null;
        if (gap is not null)
        {
            if (_reportedGap != gap || now - _lastGapMs >= GapRepeatMs)
            {
                _reportedGap = gap;
                _lastGapMs = now;
                if (Device() is { } device && CaptureMessages.ScopeGap(new FrameIdentity(_tenant, device, held), gap) is { } said && CaptureMessages.ScopeGapProblem(said) is null)
                {
                    Say(said);
                }
            }
        }
        else if (_reportedGap is not null)
        {
            _reportedGap = null;
            Report("the scope gap ended: a study window is captured again");
        }
    }

    // A display's failure or interruption said once each time it begins, never every tick.
    private void Note(CaptureTick tick)
    {
        string state = tick switch
        {
            CaptureFailed failed => $"capture failed on display {failed.DisplayIndex}: {failed.Reason}",
            Interrupted => $"capture is interrupted on display {tick.DisplayIndex}",
            NoPictureYet => $"no picture yet on display {tick.DisplayIndex}: Windows has drawn nothing on it since capture began",
            _ => "",
        };
        if (_lastState.GetValueOrDefault(tick.DisplayIndex, "") != state)
        {
            _lastState[tick.DisplayIndex] = state;
            if (state.Length > 0)
            {
                Report(state);
            }
        }
    }

    private void ForgetGaps()
    {
        _displayGap.Clear();
        _displaysSeen.Clear();
        _lastState.Clear();
        _gapSince.Clear();
        _saidLeftOut = [];
        _reportedGap = null;
        _lastGapMs = 0;
    }

    // The topology names the displays pictures come from: those without a study window long enough are left out, and when that is every
    // one, nothing is said here (the server refuses an empty list) and the scope gap says it (W62-S1). Every topology said, whatever asked
    // for it, is this one, as on the Mac.
    private void SayTopologyLocked()
    {
        if (_held is not { IsActive: true } held || Device() is not { } device)
        {
            return;
        }

        _saidLeftOut = LeftOut(Elapsed());
        if (CaptureMessages.Topology(new FrameIdentity(_tenant, device, held), _shown.Where(d => !_saidLeftOut.Contains(d.Index))) is { } topology && CaptureMessages.TopologyProblem(topology) is null)
        {
            Say(topology);
        }
    }

    // The displays that have had no study window long enough to be left out of the topology. Under the capture lock.
    private HashSet<int> LeftOut(long now) => [.. _gapSince.Where(gap => now - gap.Value >= LeaveOutAfterMs).Select(gap => gap.Key)];

    // The device the run's credential names, or null: nothing is sent naming no device.
    private Guid? Device() => _device() is { } device && device != Guid.Empty ? device : null;

    // A message that could not be handed over is said, never thrown into the start or the tick that sent it.
    private void Say(byte[] message)
    {
        try
        {
            _ = _sink.SendMessageAsync(message);
        }
#pragma warning disable CA1031 // A sink that throws is a send that failed, and capture goes on.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            Report($"a message could not be handed over: {problem.GetType().Name}");
        }
    }

    private void Report(string line)
    {
        try
        {
            _sink.Report(line);
        }
#pragma warning disable CA1031 // The log failing must not stop capture or a stop.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Nothing else to tell.
        }
    }
}
