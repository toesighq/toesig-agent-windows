using System.Globalization;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Video;

/// <summary>The main display being encoded for the recording: ScreenRecorder on Windows, a stand-in in the tests.</summary>
public interface IRecordingSource
{
    /// <summary>
    /// Begins, on a thread of its own, and never waits: null when it has begun, else why not. Each picture, as enhanced screen view's own
    /// payload, goes to <paramref name="deliver"/> with whether it is a keyframe; the first is one. <paramref name="failed"/> is told once
    /// if it stops working. One that is running gives way to the new one.
    /// </summary>
    string? Start(RecordingLimits limits, Action<byte[], bool> deliver, Action<string> failed);

    /// <summary>Asks it to end, and waits for that at most <paramref name="patience"/>: whether nothing of it runs any more.</summary>
    bool Close(TimeSpan patience);

    /// <summary>The next picture is to be a keyframe. Never waits.</summary>
    void Keyframe();
}

/// <summary>A chunk to send, and the connection it is for.</summary>
/// <param name="Sequence">From the number the server's start named, one more for each chunk.</param>
/// <param name="BeginsWithKeyframe">Whether its first picture is a keyframe.</param>
public sealed record RecordingChunkOut(long Connection, Guid Membership, Guid Recording, uint Sequence, bool BeginsWithKeyframe, byte[] Payload);

/// <summary>What the recording asks of the rest of the agent and tells it. Until these are given nothing is held and nothing is kept.</summary>
public sealed record RecordingSurroundings
{
    /// <summary>Whether this computer still holds a membership.</summary>
    public required Func<Guid, bool> StillHeld { get; init; }

    /// <summary>Whether the banner that says the screen is watched is on the student's screen now; its answer waits for nothing.</summary>
    public required Func<bool> BannerShows { get; init; }

    /// <summary>Sends one chunk on the connection it is for; false where it did not go.</summary>
    public required Func<RecordingChunkOut, bool> Send { get; init; }

    /// <summary>Told when the video cannot be made: the membership, the recording it is about where there is one, and why.</summary>
    public required Action<Guid, Guid?, string> Failed { get; init; }

    /// <summary>The agent's own log: what began, what ended and how much, never anything seen.</summary>
    public required Action<string> Note { get; init; }

    /// <summary>The screen's lock, as the agent reads it; none in a test that has none.</summary>
    public IScreenLock? ScreenLock { get; init; }

    /// <summary>Which display is the main one and at what size, in words that change when either does; empty when there is none.</summary>
    public Func<string> MainDisplay { get; init; } = () => "";

    /// <summary>Milliseconds on a clock that nobody sets and that goes on while the computer sleeps (GetTickCount64).</summary>
    public Func<long> Clock { get; init; } = () => Environment.TickCount64;
}

/// <summary>What is held now, for the tests and the measurements.</summary>
/// <param name="SpanMs">From the oldest picture held to the newest, in milliseconds.</param>
public sealed record RecordingHeld(Guid? Membership, int Pictures, int Bytes, long SpanMs, int Recordings);

/// <summary>
/// The last five minutes of the main display, held in this computer's memory and sent when a teacher flags (W59-S2, ADR-0111, ADR-0120), as
/// the macOS agent's ScreenRecordingService does it. The server's word decides, for the membership this computer holds: its order to keep
/// starts it, its start for a flag that a named person raised sends what is held, and nothing here begins by itself.
/// <para>
/// What ends it is a release, a withdrawal, a removal, an admission to another room and the end of the program, by <see cref="LetGo"/> or
/// <see cref="Admitted"/>: when they return nothing is held and nothing more is handed to the connection. And because something might be
/// missed, whether the membership is still held is asked before every picture is kept and before every chunk is sent. A link that drops ends
/// nothing: the server says at the next connection what it has, and this goes on from there.
/// </para>
/// <para>
/// No picture is kept that was taken while the screen was locked or the banner was not on it, and nothing is captured without the banner.
/// Everything that is remembered is under one lock, which is never held while anything waits: the source begins and ends on a thread of its
/// own, and what it brings is taken on that.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScreenRecording : IDisposable
{
    /// <summary>How long a quiet screen's few pictures wait before they are sent although they do not fill a chunk.</summary>
    public const long SendAtLeastEveryMs = 2_000;

    /// <summary>How long after a recording's end the encoder's last pictures from before it may still arrive.</summary>
    public const long EncoderSettlesMs = 500;

    /// <summary>How much earlier than the five minutes a recording may begin, to begin at a keyframe: half the time between two.</summary>
    public const long MayBeginEarlierMs = 5_000;

    /// <summary>How long without a picture that can be kept, on a screen that is unlocked, before the capture is taken for dead: a still screen makes one a second.</summary>
    public const long SilentForMs = 10_000;

    /// <summary>How long it has to work again before a failure is behind it, so one that fails every few seconds is not a new one each time.</summary>
    public const long WorksAgainAfterMs = 10_000;

    /// <summary>A teacher is told at the third failure in a row.</summary>
    public const int FailuresBeforeTelling = 3;

    /// <summary>The longest wait between two tries, which grows 1, 2, 4 and so on to it.</summary>
    public const long LongestWaitSeconds = 60;

    /// <summary>A second's look that comes this long after the last one found the computer waking, or starved for so long that it is no different.</summary>
    public const long WokeAfterMs = 15_000;

    /// <summary>How often the main display is looked at though Windows said nothing of a change.</summary>
    public const long LookAtDisplayEveryMs = 10_000;

    /// <summary>How many recordings are sent at the same time; others wait their turn, and what they need is held for them.</summary>
    public const int SentAtOnce = 2;

    /// <summary>The most recordings under way.</summary>
    public const int MostRecordings = 6;

    /// <summary>How many flags are remembered that could not be answered.</summary>
    public const int MostRefused = 32;

    /// <summary>After a recording's end, how long the server waits for what this computer has still to send.</summary>
    public const long FinishMs = 600_000;

    /// <summary>How long an end waits for the capture to close before it says that it did not.</summary>
    public static readonly TimeSpan StopPatience = TimeSpan.FromSeconds(2);

    /// <summary>Why nothing is kept, and no flag is answered, where the student is not told.</summary>
    public const string BannerGone = "the banner that tells the student is not showing";

    private readonly Lock _gate = new();
    private readonly IRecordingSource _source;
    private readonly RecordingSurroundings _around;
    private readonly string? _never;
    private readonly ITimer? _timer;
    private readonly RecordingRing _ring = new();
    private readonly List<Recording> _recordings = [];
    private readonly Dictionary<Guid, Refused> _refused = [];

    // Everything below is under the gate.
    private RecordingKeep? _keeping;

    // The recording whose next picture is larger than a chunk aims for and waits until nothing is on its way.
    private Guid? _largeWaits;

    // One more at every start and stop of the capture, so a picture or a failure of one that is over is known for what it is.
    private long _epoch;
    private long _timesLetGo;
    private Capturing _capture = Capturing.None;

    // Since when it runs, or until when it waits.
    private long _captureAt;
    private bool _awaitingKeyframe = true;
    private long? _keyframeAskedAt;
    private long? _lastPictureAt;
    private long? _firstPictureAt;
    private long? _lastLockedAt;
    private bool _wasWatchable = true;
    private string _display = "";
    private long _displayLookedAt;
    private long? _lastLookAt;
    private int _failures;
    private string _lastFailure = "";
    private bool _told;
    private bool _disposed;

    /// <param name="source">The main display being encoded.</param>
    /// <param name="around">The rest of the agent.</param>
    /// <param name="time">The clock its own look comes by, once a second; null in a test that looks by hand.</param>
    /// <param name="never">Why this version never records on this computer (it crashed the agent, <see cref="RecordingGuard"/>), or null.</param>
    public ScreenRecording(IRecordingSource source, RecordingSurroundings around, TimeProvider? time, string? never = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(around);
        (_source, _around, _never) = (source, around, never);
        _timer = time?.CreateTimer(_ => Look(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private enum Capturing
    {
        None,
        Running,
        Waiting,
    }

    private static RecordingRules Rules => ProtocolSchema.Embedded.Recording;

    /// <summary>
    /// How often everything held has been let go of. It counts under the same lock that a chunk is handed over under, so one handed over
    /// before a letting go is known for that when its turn on the connection comes after it.
    /// </summary>
    public long TimesLetGo => Interlocked.Read(ref _timesLetGo);

    /// <summary>What is held now.</summary>
    public RecordingHeld Holding
    {
        get
        {
            lock (_gate)
            {
                return new RecordingHeld(_keeping?.Membership, _ring.Pictures, _ring.Bytes, SpanMs, _recordings.Count);
            }
        }
    }

    /// <summary>The ring, for the tests that ask Windows about its memory.</summary>
    internal RecordingRing Ring => _ring;

    private long SpanMs => _ring.NewestAt is { } newest && _ring.OldestAt is { } oldest ? newest - oldest : 0;

    /// <summary>The server's order to keep the last minutes of the screen. Keeping already is not started again.</summary>
    public void Keep(RecordingKeep order)
    {
        ArgumentNullException.ThrowIfNull(order);
        order = order.Held();

        // Asked before the gate: Windows is asked for its displays, which takes a moment.
        string display = _around.MainDisplay();
        lock (_gate)
        {
            if (_disposed || !_around.StillHeld(order.Membership))
            {
                Note("the screen is not kept: the server named a membership this computer does not hold");
                return;
            }

            if (_never is not null)
            {
                Note($"the screen is not kept: {_never}");
                _around.Failed(order.Membership, null, _never);
                return;
            }

            if (_keeping is { } now && now.Membership == order.Membership)
            {
                // Every connection says it again. What is held stays, and so does the capture unless it is asked for another picture.
                _keeping = order;
                if (now.Limits != order.Limits)
                {
                    Restart("the server asked for another size or rate");
                }

                // The server may be a new one, or have missed it: a failure that is going on is said again, once for each connection.
                if (_told)
                {
                    Tell(_lastFailure);
                }

                return;
            }

            if (_keeping is not null)
            {
                Forget();
            }

            _keeping = order;
            _display = display;
            _displayLookedAt = _around.Clock();
            StartCapture();
            Note($"keeping the last {order.KeepSeconds} seconds of the screen in memory, at most {order.Limits.MaxWidth} wide and {order.Limits.MaxFps} a second");
        }
    }

    /// <summary>The server's order to send what is held, for a flag, on the connection it came by.</summary>
    public void Start(RecordingStart order, long connection)
    {
        ArgumentNullException.ThrowIfNull(order);
        lock (_gate)
        {
            if (_disposed || !_around.StillHeld(order.Membership))
            {
                Note($"recording {Name(order.Recording)} not sent: the start names a membership this computer does not hold");
                return;
            }

            _ = _refused.Remove(order.Recording);
            if (_never is not null)
            {
                Refuse(order, connection, _never);
                return;
            }

            // As enhanced screen view asks it: no banner, no start. One that was being sent and is asked for again ends here as well.
            if (!_around.BannerShows())
            {
                _ = _recordings.RemoveAll(r => r.Id == order.Recording);
                Refuse(order, connection, BannerGone);
                return;
            }

            if (_keeping is not { } keeping || keeping.Membership != order.Membership)
            {
                Refuse(order, connection, "this computer is not keeping its screen");
                return;
            }

            long now = _around.Clock();
            if (_recordings.Find(r => r.Id == order.Recording) is { } under)
            {
                // Another connection, or this one once more because the server lost its place in it: from what the server says it has, under
                // the numbers it names, with the times counted from the first start and the end it was given, if it has one.
                bool again = under.Connection == connection;
                Begin(under, order, connection, keeping);
                Note($"recording {Name(order.Recording)} goes on{(again ? ": the server asked for it again on this connection" : "")}");
            }
            else
            {
                if (_recordings.Count >= MostRecordings)
                {
                    Refuse(order, connection, "this computer is sending too many recordings already");
                    return;
                }

                var recording = new Recording(order.Recording, now - Math.Max(0, order.ElapsedMs), order.MaxSeconds * 1000L);
                _recordings.Add(recording);
                Begin(recording, order, connection, keeping);
                Note($"recording {Name(order.Recording)} began: {_ring.Pictures} pictures and {_ring.Bytes} bytes are held");
            }

            // A teacher who flags while the video cannot be made is told so for this recording, not left to find out at the end of it.
            if (_told)
            {
                _around.Failed(order.Membership, order.Recording, _lastFailure);
            }

            Send(now);
        }
    }

    /// <summary>The server's stop: nothing after its end belongs to the recording, and what came before it is still sent unless the server takes no more.</summary>
    public void Stop(RecordingStop order)
    {
        ArgumentNullException.ThrowIfNull(order);
        lock (_gate)
        {
            if (_refused.TryGetValue(order.Recording, out Refused? was) && was.Membership == order.Membership)
            {
                _ = _refused.Remove(order.Recording);

                // Told that no video would come, and now that no more will: an empty last chunk, which settles it at once.
                if (order.WaitsForTheRest && _around.StillHeld(was.Membership) && RecordingChunk.Encode(order.Recording, last: true, []) is { } nothing)
                {
                    _ = _around.Send(new RecordingChunkOut(was.Connection, was.Membership, order.Recording, was.Sequence, false, nothing));
                    Note($"recording {Name(order.Recording)} is over, with nothing of it sent");
                }

                return;
            }

            if (_recordings.Find(r => r.Id == order.Recording) is not { } recording || _keeping?.Membership != order.Membership)
            {
                // The server says it of every recording it has ended itself, those this computer never had among them.
                if (order.WaitsForTheRest)
                {
                    Note($"a stop for recording {Name(order.Recording)}, which this computer does not have");
                }

                return;
            }

            if (!order.WaitsForTheRest)
            {
                _ = _recordings.Remove(recording);
                Note($"recording {Name(order.Recording)} is over: the server takes no more of it ({order.Reason})");

                // The places it had are another's now.
                Send(_around.Clock());
                return;
            }

            recording.EndMs = Math.Min(recording.EndMs ?? long.MaxValue, Math.Max(0, order.EndMs));
            Note(string.Create(CultureInfo.InvariantCulture, $"recording {Name(order.Recording)} ends at {order.EndMs} ms ({order.Reason}); what came before it is still sent"));
            Send(_around.Clock());
        }
    }

    /// <summary>The server's word that it has taken chunks, on the connection it came by.</summary>
    public void Taken(RecordingAck ack, long connection)
    {
        ArgumentNullException.ThrowIfNull(ack);
        lock (_gate)
        {
            if (_recordings.Find(r => r.Id == ack.Recording) is not { } recording || recording.Connection != connection)
            {
                return;
            }

            // One under the numbers of an earlier start on this connection, or of a chunk that was never sent, says nothing.
            long waitedFor = recording.OnItsWay.Count > 0 ? recording.OnItsWay[0].Sequence : recording.FirstSequence;
            if (ack.Sequence < waitedFor || ack.Sequence >= recording.Sequence)
            {
                return;
            }

            _ = recording.OnItsWay.RemoveAll(sent => sent.Sequence <= ack.Sequence);
            if (ack.FromMs is { } safe)
            {
                recording.NotSafe = _ring.FirstKeyframe(recording.FlagAt + safe);
            }

            if (recording.LastSent && recording.OnItsWay.Count == 0)
            {
                _ = _recordings.Remove(recording);
                Note($"recording {Name(recording.Id)} is with the server: {recording.SentPictures} pictures, {recording.SentBytes} bytes");
            }

            Send(_around.Clock());
        }
    }

    /// <summary>The link dropped: what was on its way is to be sent again, and nothing is let go of.</summary>
    public void LinkDropped()
    {
        lock (_gate)
        {
            // Their numbers were that connection's.
            _refused.Clear();
            foreach (Recording recording in _recordings)
            {
                // Not looked for again by its place: a start says where to go on from, and until then what is not safe is held.
                recording.OnItsWay.Clear();
                recording.LastSent = false;
                recording.Connection = null;
            }
        }
    }

    /// <summary>A student was admitted: what was held for any other membership goes, before this returns.</summary>
    public void Admitted(Guid membership)
    {
        lock (_gate)
        {
            foreach (Guid other in _refused.Where(r => r.Value.Membership != membership).Select(r => r.Key).ToArray())
            {
                _ = _refused.Remove(other);
            }

            if (_keeping is not { } keeping || keeping.Membership == membership)
            {
                return;
            }

            Note(LetGoLine("the student was admitted to another room"));
            Forget();
        }

        _ = _source.Close(StopPatience);
    }

    /// <summary>
    /// Everything goes, now: when this returns nothing is held and nothing more is handed to the connection. True when the capture has closed
    /// too; false when it has not in <see cref="StopPatience"/>, and then nothing it still brings is kept.
    /// </summary>
    public bool LetGo(string reason)
    {
        lock (_gate)
        {
            if (_keeping is not null)
            {
                Note(LetGoLine(reason));
            }

            Forget();
        }

        return _source.Close(StopPatience);
    }

    /// <summary>Windows said that the displays changed: another main display, or another size of it, begins the capture again.</summary>
    public void DisplaysChanged()
    {
        string seen = _around.MainDisplay();
        lock (_gate)
        {
            LookAtDisplay(seen, _around.Clock());
        }
    }

    // A look that met anything is said and made again a second later: on a timer's thread nobody would catch it, and the agent would end.
    private void Look()
    {
        try
        {
            Tick();
        }
#pragma warning disable CA1031 // As above.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            Note($"recording: a look at what is held could not be made ({problem.GetType().Name})");
        }
    }

    /// <summary>What it does once a second.</summary>
    public void Tick()
    {
        // Windows is asked for its displays outside the gate, and only now and then.
        bool look;
        lock (_gate)
        {
            look = _keeping is not null && _around.Clock() - _displayLookedAt >= LookAtDisplayEveryMs;
        }

        string? seen = look ? _around.MainDisplay() : null;
        lock (_gate)
        {
            if (_keeping is not { } keeping)
            {
                return;
            }

            if (!_around.StillHeld(keeping.Membership))
            {
                ForgetUnheld();
                return;
            }

            long now = _around.Clock();
            bool woke = _lastLookAt is { } last && now - last >= WokeAfterMs;
            _lastLookAt = now;
            LookAtCapture(now, woke);
            if (seen is not null)
            {
                LookAtDisplay(seen, now);
            }

            // Nobody waits for these any more: the server gives up on what is owed ten minutes after a recording's end.
            _ = _recordings.RemoveAll(recording =>
            {
                bool over = now > recording.FlagAt + recording.End + FinishMs;
                if (over)
                {
                    Note($"recording {Name(recording.Id)} is given up: its end was more than ten minutes ago");
                }

                return over;
            });
            Trim(now);
            Send(now);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        _timer?.Dispose();
        _ = LetGo("the agent ends");
        _ring.Dispose();
    }

    private static string Name(Guid recording) => recording.ToString("D")[..8];

    private void Note(string line) => _around.Note(line);

    // The log's line for what is about to be let go of. The live run reads the counts, to know that the video was held while it measured:
    // whole numbers, in this shape, and nothing seen.
    private string LetGoLine(string why) =>
        string.Create(CultureInfo.InvariantCulture, $"let go of the screen that was held: {why} ({_ring.Pictures} pictures, {_ring.Bytes} bytes, {SpanMs / 1000} seconds)");

    // A flag that no video will come for. The teacher is told now; the server, which still counts on another try, has its last chunk when the
    // flag is stopped, or it would wait ten minutes for one.
    private void Refuse(RecordingStart order, long connection, string why)
    {
        Note($"recording {Name(order.Recording)} not sent: {why}");
        if (_refused.Count < MostRefused)
        {
            _refused[order.Recording] = new Refused(order.Membership, connection, order.FirstSequence);
        }

        _around.Failed(order.Membership, order.Recording, why);
    }

    private void Begin(Recording recording, RecordingStart order, long connection, RecordingKeep keeping)
    {
        long earliest = -(keeping.KeepSeconds * 1000L) - MayBeginEarlierMs;
        RecordingPlace from = _ring.FirstKeyframe(recording.FlagAt + Math.Max(order.FromMs ?? earliest, earliest));
        recording.Connection = connection;
        recording.FirstSequence = order.FirstSequence;
        recording.Sequence = order.FirstSequence;
        recording.OnItsWay.Clear();
        recording.LastSent = false;
        recording.Next = from;
        recording.NotSafe = from;

        // It was stopped while this computer was away. The stop follows, and by then what came after it would have been sent.
        if (order.EndMs is { } end)
        {
            recording.EndMs = Math.Min(recording.EndMs ?? long.MaxValue, Math.Max(0, end));
        }
    }

    // Everything that is remembered, and the capture's right to add to it. The capture itself is stopped by whoever asked.
    private void Forget()
    {
        _epoch++;
        _ = Interlocked.Increment(ref _timesLetGo);
        _keeping = null;
        _ring.Clear();
        _recordings.Clear();
        _refused.Clear();
        _largeWaits = null;
        _capture = Capturing.None;
        _awaitingKeyframe = true;
        _keyframeAskedAt = null;
        _lastPictureAt = null;
        _firstPictureAt = null;
        _lastLockedAt = null;
        _lastLookAt = null;
        _wasWatchable = true;
        _failures = 0;
        _lastFailure = "";
        _told = false;
    }

    // The membership has gone and nobody said so.
    private void ForgetUnheld()
    {
        Note(LetGoLine("this computer no longer holds the membership"));
        Forget();
        _ = _source.Close(TimeSpan.Zero);
    }

    private void StartCapture()
    {
        if (_keeping is not { } keeping)
        {
            return;
        }

        // Not opened at all without it, though nothing it brought would be kept. Tried again like any failure, and told of like one.
        if (!_around.BannerShows())
        {
            CaptureFailed(BannerGone);
            return;
        }

        long mine = ++_epoch;
        _awaitingKeyframe = true;
        _keyframeAskedAt = null;
        _firstPictureAt = null;
        string? why = _source.Start(
            keeping.Limits,
            (payload, isKeyframe) => Deliver(payload, isKeyframe, mine),
            detail =>
            {
                lock (_gate)
                {
                    if (_epoch == mine)
                    {
                        CaptureFailed(detail);
                    }
                }
            });
        if (why is not null)
        {
            CaptureFailed(why);
            return;
        }

        // Unless it has failed already, which its own call has said.
        if (_epoch == mine)
        {
            _capture = Capturing.Running;
            _captureAt = _around.Clock();
        }
    }

    // Begins the capture again because of something that is not a failure.
    private void Restart(string why)
    {
        if (_keeping is null)
        {
            return;
        }

        Note($"the screen's recording begins again: {why}");
        StartCapture();
    }

    private void CaptureFailed(string detail)
    {
        long now = _around.Clock();
        _failures++;
        _lastFailure = detail;

        // Nothing the failed one still delivers is taken, and what it left open is closed.
        _epoch++;
        _ = _source.Close(TimeSpan.Zero);
        long wait = Math.Min(LongestWaitSeconds, 1L << Math.Min(_failures - 1, 6));
        _capture = Capturing.Waiting;
        _captureAt = now + (wait * 1000);
        Note($"the screen could not be recorded: {RecordingWire.Plain(detail)}; tried again in {wait} s");

        // Behind a locked screen there is nothing to record and so nothing to tell a teacher.
        if (_failures >= FailuresBeforeTelling && !_told && IsWatchable())
        {
            _told = true;
            Tell(detail);
        }
    }

    // Once for each recording that is waiting for pictures, or once for the student where nothing is flagged.
    private void Tell(string detail)
    {
        if (_keeping is not { } keeping)
        {
            return;
        }

        Recording[] waiting = [.. _recordings.Where(r => r.EndMs is null)];
        if (waiting.Length == 0)
        {
            _around.Failed(keeping.Membership, null, detail);
        }

        foreach (Recording recording in waiting)
        {
            _around.Failed(keeping.Membership, recording.Id, detail);
        }
    }

    private bool IsWatchable() => !ScreenLock.Read(_around.ScreenLock);

    private void LookAtDisplay(string seen, long now)
    {
        _displayLookedAt = now;
        if (_keeping is null || seen.Length == 0 || seen == _display)
        {
            return;
        }

        _display = seen;
        Restart("the main display changed");
    }

    private void LookAtCapture(long now, bool woke)
    {
        bool watchable = IsWatchable();

        // The first look since the screen could be seen again: what failed behind the lock is tried now, not at the end of its wait.
        bool backInSight = watchable && !_wasWatchable;
        _wasWatchable = watchable;
        if (!watchable)
        {
            _lastLockedAt = now;
            return;
        }

        if (_capture == Capturing.Waiting)
        {
            if (backInSight || woke || now >= _captureAt)
            {
                StartCapture();
            }

            return;
        }

        if (_capture != Capturing.Running)
        {
            return;
        }

        // Its pictures have not been kept since the banner went; within a second there is no capture either.
        if (!_around.BannerShows())
        {
            CaptureFailed(BannerGone);
            return;
        }

        // A duplication or an encoder from before the computer slept may never bring a picture.
        if (woke)
        {
            Restart("the computer woke");
            return;
        }

        long looking = Math.Max(_captureAt, _lastLockedAt ?? 0);
        if (now - Math.Max(looking, _lastPictureAt ?? 0) >= SilentForMs)
        {
            CaptureFailed($"no picture of the screen that can be kept came for {SilentForMs / 1000} seconds");
            return;
        }

        // How long it has worked is counted to its last picture and not to now: one that died three seconds after it began, and is not known
        // for dead yet, has worked for three seconds. Else each such failure would be a first one, and nobody told.
        if (_failures > 0 && _firstPictureAt is { } first && _lastPictureAt is { } latest && latest - first >= WorksAgainAfterMs)
        {
            Note("pictures of the screen are held again");
            _failures = 0;
            _told = false;
        }
    }

    // On the encoder's own thread. When the picture was, whether the screen was locked and whether the banner was on it are asked here, and
    // not when its turn comes; neither answer waits for the interface thread.
    private void Deliver(byte[] payload, bool isKeyframe, long mine)
    {
        long at = _around.Clock();
        bool mayBeKept = IsWatchable() && _around.BannerShows();
        try
        {
            Take(payload, isKeyframe, mine, at, mayBeKept);
        }
        finally
        {
            // What is kept is in the locked memory: nothing of it stays in this one.
            Array.Clear(payload);
        }
    }

    private void Take(byte[] payload, bool isKeyframe, long mine, long at, bool mayBeKept)
    {
        lock (_gate)
        {
            if (_epoch != mine || _keeping is not { } keeping)
            {
                return;
            }

            if (!_around.StillHeld(keeping.Membership))
            {
                ForgetUnheld();
                return;
            }

            // Locked: this is the lock screen, and it is not kept (D156). Without the banner the student is not told, and it is not kept
            // either (CLAUDE.md section 8). What comes after it cannot be decoded without it, so the next that is kept is a keyframe; the
            // encoder is asked for one when a picture may be kept again and not before.
            if (!mayBeKept)
            {
                _awaitingKeyframe = true;
                return;
            }

            LetGoOfAnAge(at);
            if ((!isKeyframe && _awaitingKeyframe) || payload.Length > RecordingChunk.LargestPicture || !_ring.Add(at, isKeyframe, payload, keeping.MaxKeptBytes))
            {
                _awaitingKeyframe = true;
                AskForKeyframe(at);
                return;
            }

            _awaitingKeyframe = false;

            // Only now: a picture that cannot be kept is no picture, and an encoder that makes no other is one that has failed.
            _lastPictureAt = at;
            _firstPictureAt ??= at;
            Trim(at);
            Send(at);
        }
    }

    // At most once a second.
    private void AskForKeyframe(long now)
    {
        if (_keyframeAskedAt is { } asked && now - asked < 1_000)
        {
            return;
        }

        _keyframeAskedAt = now;
        _source.Keyframe();
    }

    // Lets go of what is older than was asked for and safe with the server where a recording needs it, and of the oldest past what may be
    // held, needed or not.
    private void Trim(long now)
    {
        if (_keeping is not { } keeping)
        {
            return;
        }

        LetGoOfAnAge(now);
        long? needed = _recordings.Count > 0 ? _recordings.Min(r => r.NeededFrom.Group) : null;
        if (_ring.LetGo(now - (keeping.KeepSeconds * 1000L), needed, keeping.MaxKeptBytes))
        {
            _awaitingKeyframe = true;
            AskForKeyframe(now);
        }
    }

    // Lets go of everything where even the newest of it is older than was asked for, as it is after an hour behind a lock or in sleep: a group
    // goes when another follows it, and none has. Not while a recording is open, whose pictures they are.
    private void LetGoOfAnAge(long now)
    {
        if (_recordings.Count == 0 && _keeping is { } keeping && _ring.NewestAt is { } newest && now - newest > keeping.KeepSeconds * 1000L)
        {
            _ring.Clear();
            _awaitingKeyframe = true;
        }
    }

    // Sends what is due, for the recordings whose turn it is. At most two chunks are on their way, for all recordings together, of about 128
    // KB: whatever is behind them on this connection, a heartbeat above all, waits for those and no more (W59-S2-AC4). Two recordings have one
    // each, and one larger picture goes alone: it waits until nothing is on its way, and nothing goes until it is taken. Nor does anything go
    // while it waits, or a recording with minutes of its own to send would keep another's waiting for all of them.
    private void Send(long now)
    {
        if (_keeping is not { } keeping)
        {
            return;
        }

        List<Recording> turn = [.. _recordings.Where(r => r.Connection is not null).Take(SentAtOnce)];
        if (turn.Find(r => r.Id == _largeWaits) is { } first)
        {
            _ = turn.Remove(first);
            turn.Insert(0, first);
        }

        _largeWaits = null;
        int window = turn.Count > 1 ? 1 : Rules.UnackedChunks;
        foreach (Recording recording in turn)
        {
            while (!recording.LastSent && recording.OnItsWay.Count < window && HasRoom() && Next(recording, now) is { } due)
            {
                if (due.IsLarge && _recordings.Any(r => r.OnItsWay.Count > 0))
                {
                    _largeWaits = recording.Id;
                    return;
                }

                if (!_around.StillHeld(keeping.Membership))
                {
                    ForgetUnheld();
                    return;
                }

                // Past the last number there is nothing is sent, until the server asks again. One that did not go is what goes next: the place
                // has not moved.
                if (recording.Connection is not { } connection || recording.Sequence > uint.MaxValue
                    || RecordingChunk.Encode(recording.Id, due.Last, due.Pictures) is not { } payload
                    || !_around.Send(new RecordingChunkOut(connection, keeping.Membership, recording.Id, (uint)recording.Sequence, due.Pictures.Count > 0 && due.Pictures[0].IsKeyframe, payload)))
                {
                    break;
                }

                recording.OnItsWay.Add(new Sent(recording.Sequence, due.From, due.IsLarge));
                recording.Sequence++;
                recording.Next = due.After;
                recording.LastSent = due.Last;
                recording.SentBytes += payload.Length;
                recording.SentPictures += due.Pictures.Count;
            }
        }
    }

    private bool HasRoom() => _recordings.Sum(r => r.OnItsWay.Count) < Rules.UnackedChunks && !_recordings.Any(r => r.OnItsWay.Exists(sent => sent.IsLarge));

    // The next chunk of a recording, or null while it is worth waiting for more.
    private Due? Next(Recording recording, long now)
    {
        RecordingPlace place = recording.Next;
        RecordingPlace? from = null;
        var pictures = new List<ChunkPicture>();
        int size = Rules.ChunkHeaderBytes;
        bool full = false;
        long oldest = now;
        while (_ring.At(ref place) is { } picture)
        {
            long at = picture.At - recording.FlagAt;
            if (at > recording.End)
            {
                break;
            }

            // One large picture goes alone, whatever its size: the contract's cap was held where it was kept.
            int more = Rules.PictureHeaderBytes + picture.Length;
            if (pictures.Count > 0 && (size + more > Rules.ChunkTargetBytes || pictures.Count == Rules.MaxPicturesPerChunk))
            {
                full = true;
                break;
            }

            if (from is null)
            {
                from = place;
                oldest = picture.At;
            }

            pictures.Add(new ChunkPicture((int)Math.Clamp(at, int.MinValue, int.MaxValue), picture.IsKeyframe, picture.Length, picture.CopyTo));
            size += more;
            place = place with { Picture = place.Picture + 1 };
        }

        // Its end is past, the encoder's last pictures from before it are in, and nothing more of it is held.
        bool last = !full && now >= recording.FlagAt + recording.End + EncoderSettlesMs;
        return full || last || (pictures.Count > 0 && now - oldest >= SendAtLeastEveryMs)
            ? new Due(pictures, last, size > Rules.ChunkTargetBytes, from ?? place, place)
            : null;
    }

    private sealed record Due(List<ChunkPicture> Pictures, bool Last, bool IsLarge, RecordingPlace From, RecordingPlace After);

    // A chunk that was sent and not acknowledged, with the place it began at; large when it is one picture larger than a chunk aims for.
    private sealed record Sent(long Sequence, RecordingPlace From, bool IsLarge);

    // A flag that this computer could not answer with video, and the number the server waits for from it.
    private sealed record Refused(Guid Membership, long Connection, uint Sequence);

    private sealed class Recording(Guid id, long flagAt, long limitMs)
    {
        public Guid Id { get; } = id;

        // When the flag was, on this computer's clock. Counted once, from the first start.
        public long FlagAt { get; } = flagAt;

        public long? EndMs { get; set; }

        // The connection it is being sent on, or null: the link dropped, or the server has not asked for it again yet.
        public long? Connection { get; set; }

        public RecordingPlace Next { get; set; }

        // From here on nothing says that it is in the server's store: where this start began, until an acknowledgement names a later keyframe.
        // What the server has only taken is lost if the server dies, and is asked for again.
        public RecordingPlace NotSafe { get; set; }

        // The first chunk's number since the last start, and the next one's: wider than the envelope's own field, so that counting past the
        // last number there is ends nothing but this.
        public long FirstSequence { get; set; }

        public long Sequence { get; set; }

        public List<Sent> OnItsWay { get; } = [];

        public bool LastSent { get; set; }

        public long SentBytes { get; set; }

        public int SentPictures { get; set; }

        // Nothing after this belongs to it: the stop's moment, or its own limit where nobody stops it.
        public long End => Math.Min(EndMs ?? limitMs, limitMs);

        // The first place that is still needed, should the link drop or the server die now.
        public RecordingPlace NeededFrom
        {
            get
            {
                RecordingPlace notTaken = OnItsWay.Count > 0 ? OnItsWay[0].From : Next;
                return NotSafe.Group <= notTaken.Group ? NotSafe : notTaken;
            }
        }
    }
}
