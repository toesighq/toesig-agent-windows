using Toesig.Agent.Core.Capture;

namespace Toesig.Agent.Core.Exam;

/// <summary>Where the exam camera's pictures come from: the camera Windows lists first, or a test's stand-in.</summary>
public interface ICameraSource
{
    /// <summary>Whether the camera is open.</summary>
    bool IsOpen { get; }

    /// <summary>Opens the camera: null when it is open, else why not, in fixed words.</summary>
    string? Open();

    /// <summary>
    /// The newest frame since the camera opened, as a JPEG at most <paramref name="maxWidth"/> pixels wide at <paramref name="quality"/>,
    /// or null when none has come yet; throws when the camera has failed. Safe while another thread closes it.
    /// </summary>
    byte[]? Grab(int maxWidth, int quality);

    /// <summary>Closes it: safe from any thread and when it is closed.</summary>
    void Close();

    /// <summary>The camera's name as Windows gives it, for the agent's log.</summary>
    string Name { get; }
}

/// <summary>What the exam notice allows the camera (ADR-0092 decision 4, as amended after its reviews).</summary>
public enum NoticeSight
{
    /// <summary>Taken off the screen, or saying the camera is off: the camera stops.</summary>
    Gone,

    /// <summary>Drawn, but not seen now (the screen locked, a window or the Start menu over it, a full-screen game in front): no picture
    /// is sent, and the camera stays open until the notice is seen again or taken away.</summary>
    Unseen,

    /// <summary>On the screen and seen: the camera may open, and its pictures may go.</summary>
    Seen,
}

/// <summary>
/// Why the exam camera stopped itself, as the relay is told it (protocol 1.17, ADR-0093): a reason from the protocol's fixed list, so no
/// camera's own words reach the server. Their order is the copy's, which a test checks.
/// </summary>
public enum CameraStopReason
{
    /// <summary>The exam notice was taken off the screen, or says the camera is off.</summary>
    NoticeRemoved,

    /// <summary>The membership it opened under ended, or another became the one held.</summary>
    MembershipEnded,

    /// <summary>The camera failed, or was unplugged.</summary>
    CameraFailed,
}

/// <summary>The camera stopping itself: the reason the relay is told, and <paramref name="Why"/>, for the agent's log only.</summary>
public sealed record CameraStop(CameraStopReason Reason, string Why);

/// <summary>
/// Whether a camera picture is sent (ADR-0092 decision 3, as the Mac's camera change detector, held to ADR-0016's ceiling): the first
/// always; then one whose encoded size differs by 6% or more from the last picture sent, once two seconds have passed since it, and any
/// once 30 seconds have. A webcam's picture is never the same twice, so its size stands for how much changed. Compared with the last
/// picture sent rather than the last taken, so a change seen inside the ceiling is sent when the ceiling has passed rather than lost. The
/// score orders the proctor's tiles and is never an inference about the student (ADR-0027).
/// </summary>
public sealed class CameraChangeDetector
{
    /// <summary>Below this share of the encoded size, a difference is the sensor's noise on a still scene.</summary>
    public const double Threshold = 0.06;

    /// <summary>At most one picture this often (ADR-0016's ceiling for the camera).</summary>
    public static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(2);

    /// <summary>At least one picture this often, so a still face still refreshes.</summary>
    public static readonly TimeSpan Floor = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How far short of the ceiling or the floor a look may fall and still count: the camera is looked at each second by a timer that drifts
    /// by milliseconds, so a look two seconds on may come a little early, and is not made to wait a third (the senior review of the camera).
    /// </summary>
    public static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(500);

    private int _sentSize;
    private long? _sentAt;

    /// <summary>Whether a picture of <paramref name="size"/> bytes taken at <paramref name="nowMs"/> is sent, and its change score.</summary>
    public (bool Send, byte Score) Decide(int size, long nowMs)
    {
        if (_sentAt is not long sentAt || _sentSize <= 0)
        {
            Sent(size, nowMs);
            return (true, 255);
        }

        long elapsed = nowMs - sentAt;
        double delta = Math.Abs(size - _sentSize) / (double)_sentSize;
        byte score = (byte)Math.Min(255.0, delta * 255.0 / Threshold);
        bool changed = delta >= Threshold;
        if ((changed && elapsed >= (Ceiling - Slack).TotalMilliseconds) || elapsed >= (Floor - Slack).TotalMilliseconds)
        {
            Sent(size, nowMs);
            return (true, changed ? score : (byte)0);
        }

        return (false, score);
    }

    private void Sent(int size, long nowMs)
    {
        _sentSize = size;
        _sentAt = nowMs;
    }
}

/// <summary>
/// The exam's camera on Windows (W35-S11, ADR-0092, as the Mac's camera service). It is opened only from an applied CAMERA_START, and only
/// while the exam notice, which is its indicator, is on the screen, seen and saying the camera is on: checked here as well as by the exam's
/// controller, inside the door rather than in front of it, so no later caller can reach the camera without it (W9-S4-AC3). Once open, a
/// turn each second takes the newest frame, at most 480 pixels wide, and hands it to the connection as a camera frame under the membership
/// held when it opened, when the change detector says so and the notice is seen. While the notice is drawn but not seen, no picture goes
/// and the camera waits; it stops itself on the first turn that finds the notice taken away, that membership no longer held or the camera
/// failing, and says so, so the notice can be redrawn saying the camera is off. While the screen's lock says locked (W50-S7, D168), no
/// still is taken or sent, asked at every turn and again once a still is taken, and the camera stays open, as the child granted it for the
/// exam; the first still after the unlock goes at once, past the change detector, as the Mac's camera sends it. Nothing is kept.
/// </summary>
public sealed class ExamCamera : IExamDevice, IDisposable
{
    /// <summary>A picture beside a screen, not a portrait: at most this wide.</summary>
    public const int MaxWidth = 480;

    /// <summary>The JPEG's quality, as the Mac's 0.6.</summary>
    public const int Quality = 60;

    /// <summary>How often the camera is looked at, the shortest the stills' loop may be asked for.</summary>
    public static readonly TimeSpan Turn = TimeSpan.FromSeconds(1);

    /// <summary>The first look after opening, as the Mac's.</summary>
    public static readonly TimeSpan FirstTurn = TimeSpan.FromMilliseconds(400);

    private readonly ICameraSource _source;
    private readonly Func<NoticeSight> _notice;
    private readonly Func<HeldMembership?> _held;
    private readonly Func<IFrameSink?> _sink;
    private readonly Guid _tenant;
    private readonly Func<Guid?> _device;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly long _epoch;
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private FrameIdentity? _identity;
    private uint _sequence;
    private CameraChangeDetector _detector = new();
    private int _turning;

    // The screen's lock (W50-S7), and whether a turn found it locked, so the first still after the unlock goes past the change detector.
    // Under the gate.
    private readonly IScreenLock? _screenLock;
    private bool _heldForLock;

    /// <param name="source">The camera.</param>
    /// <param name="notice">What the exam notice allows, read at each use and never kept.</param>
    /// <param name="held">The membership this computer holds now, or none.</param>
    /// <param name="sink">Where its frames go, the session; none when there is none yet.</param>
    /// <param name="tenant">The school's tenant.</param>
    /// <param name="device">This computer's device, as the connection knows it; none before it is enrolled.</param>
    /// <param name="time">The clock its turns are timed by.</param>
    /// <param name="log">The agent's log.</param>
    /// <param name="screenLock">The screen's lock (W50-S7-AC1, D168): no still is taken or sent while it says locked. None in a test that has none.</param>
    public ExamCamera(ICameraSource source, Func<NoticeSight> notice, Func<HeldMembership?> held, Func<IFrameSink?> sink, Guid tenant, Func<Guid?> device, TimeProvider time, Action<string> log, IScreenLock? screenLock = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(log);
        (_source, _notice, _held, _sink, _tenant, _device, _time, _log, _screenLock) = (source, notice, held, sink, tenant, device, time, log, screenLock);
        _epoch = time.GetTimestamp();
    }

    /// <summary>Raised, on the turn's thread and holding nothing, when the camera stopped itself: the reason from the protocol's list, and
    /// why in the agent's own words, for its log.</summary>
    public event Action<CameraStop>? StoppedOnItsOwn;

    /// <summary>Whether the camera is on: opened for an exam, or a close that has not yet let the camera go (said, so a release that could not
    /// stop it stays owed rather than looking done).</summary>
    public bool IsOn
    {
        get
        {
            lock (_gate)
            {
                return _identity is not null || _source.IsOpen;
            }
        }
    }

    /// <summary>Opens the camera for the exam: null when it is on, else why not.</summary>
    public string? Open()
    {
        lock (_gate)
        {
            if (_identity is not null)
            {
                return null;
            }

            // The gate (W9-S4-AC3), read now and never kept: a camera that opens onto a screen with no notice is monitoring without
            // disclosure, and the lens light is the camera maker's, not ours.
            if (Sight() != NoticeSight.Seen)
            {
                return "refused: the exam notice is not on the student's screen";
            }

            if (_held() is not { IsActive: true } membership)
            {
                return "no membership is held, so the camera was not opened";
            }

            if (_device() is not Guid device)
            {
                return "this computer is not enrolled, so the camera was not opened";
            }

            if (_source.Open() is { } why)
            {
                _source.Close();
                return why;
            }

            _identity = new FrameIdentity(_tenant, device, membership);
            _sequence = 0;
            _detector = new CameraChangeDetector();
            _heldForLock = false;
            _timer = _time.CreateTimer(_ => TurnOnce(), null, FirstTurn, Turn);
        }

        _log($"the exam camera opened ({_source.Name})");
        return null;
    }

    /// <summary>Closes the camera: safe from any thread and when it is closed. Once it returns, nothing the camera took is handed on.</summary>
    public void Close()
    {
        ITimer? timer;
        bool was;
        lock (_gate)
        {
            timer = _timer;
            _timer = null;
            was = _identity is not null;
            _identity = null;

            // Under the gate, so an opening never meets the close of the last still under way and finds the camera shut under it.
            _source.Close();
        }

        timer?.Dispose();
        if (was)
        {
            _log("the exam camera closed");
        }
    }

    public void Dispose() => Close();

    /// <summary>One look at the camera: what the timer does each second, internal so a test can do it too.</summary>
    internal void TurnOnce()
    {
        // One look at a time: a slow camera never has two reading it at once.
        if (Interlocked.Exchange(ref _turning, 1) == 1)
        {
            return;
        }

        try
        {
            FrameIdentity? identity;
            lock (_gate)
            {
                identity = _identity;
            }

            if (identity is null)
            {
                return;
            }

            // The gate again, every turn and not only at the start: the notice can be taken away under a running camera. One drawn but not
            // seen now holds the picture back and waits.
            NoticeSight sight = Sight();
            CameraStop? stop = sight == NoticeSight.Gone ? new CameraStop(CameraStopReason.NoticeRemoved, "the exam notice was taken off the screen")
                : !identity.Membership.IsActive || !ReferenceEquals(_held(), identity.Membership) ? new CameraStop(CameraStopReason.MembershipEnded, "the membership it opened under is no longer held")
                : null;

            // Locked (W50-S7-AC1, D168): no still is taken and none is sent, whatever the notice says, and the camera stays open, as the
            // child granted it for the exam, so nothing is asked again at the unlock.
            if (stop is null && !Locked() && sight == NoticeSight.Seen)
            {
                try
                {
                    HandOver(identity, _source.Grab(MaxWidth, Quality));
                }
#pragma warning disable CA1031 // A camera failing in a way nobody foresaw stops the camera, said by its kind, and never ends the agent.
                catch (Exception failure)
#pragma warning restore CA1031
                {
                    // The camera's own words where they are the agent's (the source's failures and refusals), else its kind; in the log
                    // only, since the relay is told the reason alone.
                    stop = new CameraStop(CameraStopReason.CameraFailed, failure is InvalidOperationException or Toesig.Agent.Core.Capture.Windows.ComFailedException ? $"the camera failed: {failure.Message}" : $"the camera failed ({failure.GetType().Name})");
                }
            }

            if (stop is not null)
            {
                StopItself(identity, stop);
            }
        }
        finally
        {
            Volatile.Write(ref _turning, 0);
        }
    }

    // A picture handed to the connection when the change detector says so: only while the camera is still open under the same membership,
    // the membership still held and the notice still on the screen, all asked again now the camera has been read, and handed over under
    // the gate, so a close or a release that returns has nothing of the camera's still to come (the security review of the camera).
    private void HandOver(FrameIdentity identity, byte[]? jpeg)
    {
        if (jpeg is not { Length: > 0 })
        {
            return;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_identity, identity) || !identity.Membership.IsActive || !ReferenceEquals(_held(), identity.Membership) || Sight() != NoticeSight.Seen)
            {
                return;
            }

            // Taken as the screen locked, a still taking a moment to make: it goes nowhere, and the unlock sends a fresh one in its place.
            if (ScreenLock.Read(_screenLock))
            {
                _heldForLock = true;
                return;
            }

            if (_heldForLock)
            {
                // The first still after the unlock goes at once (W50-S7-AC2): a new detector sends the first picture it is given, where the
                // last would hold back a face that has not moved since the last still before the lock, as the Mac's camera does.
                _heldForLock = false;
                _detector = new CameraChangeDetector();
            }

            // Measured on the monotonic clock, so a wall clock set back never holds every picture until it catches up; stamped with the
            // wall clock's time, as every frame is.
            (bool send, byte score) = _detector.Decide(jpeg.Length, (long)_time.GetElapsedTime(_epoch).TotalMilliseconds);
            if (!send)
            {
                return;
            }

            _sequence++;
            byte[]? frame = FrameEnvelope.Encode(FrameKind.Camera, identity, 0, _sequence, _time.GetUtcNow().ToUnixTimeMilliseconds(), _sequence == 1, score, jpeg);
            if (frame is not null && _sink() is { } sink)
            {
                Send(sink, frame);
            }
        }
    }

    // Whether the screen is locked now; if so, held for the unlock, so the first still after it goes past the change detector.
    private bool Locked()
    {
        if (!ScreenLock.Read(_screenLock))
        {
            return false;
        }

        lock (_gate)
        {
            _heldForLock = true;
        }

        return true;
    }

    private void StopItself(FrameIdentity identity, CameraStop stop)
    {
        lock (_gate)
        {
            // Closed meanwhile, by a release or the exam's end: not stopped on its own.
            if (!ReferenceEquals(_identity, identity))
            {
                return;
            }
        }

        Close();
        _log($"the exam camera stopped itself: {stop.Why}");
        try
        {
            StoppedOnItsOwn?.Invoke(stop);
        }
#pragma warning disable CA1031 // Whatever the one told does with it never reaches the camera's timer.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            _log($"telling the exam that the camera stopped failed ({problem.GetType().Name})");
        }
    }

    // A frame handed to the connection; one that cannot go is dropped, as the Mac's is, and said only in the log.
    private void Send(IFrameSink sink, byte[] frame)
    {
        try
        {
            _ = sink.SendFrameAsync(frame).ContinueWith(
                sent =>
                {
                    if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                    {
                        _log("a camera frame could not be sent");
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception problem) when (problem is InvalidOperationException or ObjectDisposedException)
        {
            _log($"a camera frame could not be sent ({problem.GetType().Name})");
        }
    }

    private NoticeSight Sight()
    {
        try
        {
            return _notice();
        }
#pragma warning disable CA1031 // A notice that cannot say what it allows is taken as gone: the camera fails closed.
        catch (Exception)
#pragma warning restore CA1031
        {
            return NoticeSight.Gone;
        }
    }
}
