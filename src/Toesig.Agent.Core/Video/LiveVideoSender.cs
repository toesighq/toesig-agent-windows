using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Video;

/// <summary>
/// The family's ceiling, kept by the agent (ADR-0089 decision 4): an allowance in bytes that refills at 90% of the ceiling and holds three
/// seconds of it. One for the agent's whole run, shared by every span, so switching live video off and on again within a minute starts
/// from what is left, never from full: at 2 Mbps no minute can send more than 14.25 MB however often it is started, which leaves the
/// connection's own framing inside the project's own 15 MB. Where several displays share a span each has an allowance of its own, within the
/// run's: it refills at the display's equal part, so what one that stands still leaves is not lent to another, and holds as much as one
/// alone, so a display's whole picture may be as large as when it was the only one (W60-S7-AC2, ADR-0117, as the Mac's).
/// </summary>
public sealed class LiveVideoAllowance(TimeProvider time, LiveVideoAllowance? within = null)
{
    /// <summary>The share of the ceiling the allowance refills at, the rest left for the connection's own framing.</summary>
    public const double Refill = 0.9;

    /// <summary>How many seconds of the ceiling the allowance holds.</summary>
    public const int Seconds = 3;

    private readonly Lock _gate = new();
    private double _rate, _depth, _bytes;
    private long _refilledAt;
    private bool _set;

    /// <summary>The most the allowance ever holds, in bytes: a frame larger than this can never be sent.</summary>
    public double Depth
    {
        get
        {
            lock (_gate)
            {
                return _depth;
            }
        }
    }

    /// <summary>
    /// Sets the ceiling a span was started with, in bits a second, of which this is one of <paramref name="parts"/>; what is left of the
    /// allowance is kept, within the new depth.
    /// </summary>
    public void Configure(int ceiling, int parts = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ceiling, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(parts, 1);
        lock (_gate)
        {
            Refresh();
            _rate = ceiling / 8.0 * Refill / parts;
            _depth = ceiling / 8.0 * Seconds;
            _bytes = _set ? Math.Min(_bytes, _depth) : _depth;
            _set = true;
        }
    }

    /// <summary>Takes <paramref name="bytes"/> from the allowance, and the one it is within, if both hold them: true when the frame may be sent.</summary>
    public bool Take(int bytes)
    {
        lock (_gate)
        {
            Refresh();
            if (!_set || _bytes < bytes || within?.Take(bytes) == false)
            {
                return false;
            }

            _bytes -= bytes;
            return true;
        }
    }

    private void Refresh()
    {
        long now = time.GetTimestamp();
        if (_set)
        {
            _bytes = Math.Min(_depth, _bytes + (time.GetElapsedTime(_refilledAt, now).TotalSeconds * _rate));
        }

        _refilledAt = now;
    }
}

/// <summary>
/// Sends live video's pictures to the relay (ADR-0070, ADR-0089 decision 4), as the macOS agent's service does: each packed and checked,
/// framed under the membership the span was started for (no frame is made once it is released), numbered from 1. Every frame sent is taken
/// from the family's allowance (<see cref="LiveVideoAllowance"/>); a picture it does not cover is not sent, and nor is anything after it
/// until a keyframe, asked for at most once a second; the same after a picture dropped because three are already waiting to be written,
/// or one the connection could not write. A picture handed over while the screen's lock says locked (W50-S7, D156) is not sent either, a
/// keyframe included, and the stream waits for the keyframe the pump makes at the unlock, without asking the encoder for one of a lock
/// screen, as the Mac's live video does. A keyframe larger than the whole allowance, or a picture the relay would refuse, ends the span as
/// a failure. A frame is handed to the connection under the same lock as <see cref="End"/>, so none is handed over after it.
/// </summary>
public sealed class LiveVideoSender
{
    /// <summary>How many frames may wait to be written before the next is dropped.</summary>
    public const int MostInFlight = 3;

    /// <summary>How often a keyframe is asked for after a drop.</summary>
    public static readonly TimeSpan KeyframeEvery = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly VideoPacker _packer;
    private readonly FrameIdentity _identity;
    private readonly Func<byte[], Task<bool>> _send;
    private readonly TimeProvider _time;
    private readonly LiveVideoAllowance _allowance;
    private readonly Action _askKeyframe;
    private readonly Action<string> _failed;
    private long _askedAt = long.MinValue;
    private uint _sequence;
    private int _inFlight;
    private bool _awaitingKeyframe = true;
    private bool _ended;
    private readonly IScreenLock? _screenLock;
    private readonly int _display;

    /// <param name="identity">The tenant, the device and the membership the span was started for.</param>
    /// <param name="send">Hands one frame to the connection, never waiting; completes true once it is written.</param>
    /// <param name="allowance">The family's allowance, already set to the span's ceiling.</param>
    /// <param name="askKeyframe">Asks the encoder for a keyframe; never waits.</param>
    /// <param name="failed">Told, once and from the thread pool, why the span cannot go on.</param>
    /// <param name="screenLock">The screen's lock (W50-S7-AC1): no picture is sent while it says locked. None in a test that has none.</param>
    /// <param name="display">Which display its pictures are of. Each display has a sender, and so a numbering, of its own (W60-S7-AC1).</param>
    /// <param name="after">The number its first picture comes after: the last of that display's in the same span, or none.</param>
    public LiveVideoSender(VideoRules rules, FrameIdentity identity, Func<byte[], Task<bool>> send, TimeProvider time, LiveVideoAllowance allowance, Action askKeyframe, Action<string> failed, IScreenLock? screenLock = null, int display = 0, uint after = 0)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _packer = new VideoPacker(rules);
        (_identity, _send, _time, _allowance, _askKeyframe, _failed, _screenLock, _display, _sequence) = (identity, send, time, allowance, askKeyframe, failed, screenLock, display, after);
    }

    private int _sent, _dropped;
    private long _bytes;

    /// <summary>Frames sent, for the tests and the agent's log.</summary>
    public int Sent
    {
        get
        {
            lock (_gate)
            {
                return _sent;
            }
        }
    }

    /// <summary>Pictures not sent: over the allowance, behind three waiting, waiting for a keyframe or unwritten.</summary>
    public int Dropped
    {
        get
        {
            lock (_gate)
            {
                return _dropped;
            }
        }
    }

    /// <summary>The number of the last picture sent.</summary>
    public uint Sequence
    {
        get
        {
            lock (_gate)
            {
                return _sequence;
            }
        }
    }

    /// <summary>Bytes sent, envelopes included.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>Frames handed to the connection and not yet written.</summary>
    public int InFlight
    {
        get
        {
            lock (_gate)
            {
                return _inFlight;
            }
        }
    }

    /// <summary>Ends it: no frame is handed to the connection after this returns, whatever the encoder still hands over.</summary>
    public void End()
    {
        lock (_gate)
        {
            _ended = true;
        }
    }

    /// <summary>One picture from the encoder, as Annex B, and when its frame was captured; from any one thread at a time.</summary>
    public void Picture(byte[] annexB, long capturedAtMs)
    {
        ArgumentNullException.ThrowIfNull(annexB);

        // Packed whatever happens to it, so the packer keeps the encoder's parameter sets in step; the lock read before the gate.
        PackedPicture packed = _packer.Pack(annexB);
        bool locked = ScreenLock.Read(_screenLock);
        string? failure = null;
        bool ask = false;
        Task<bool>? sending = null;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            if (locked)
            {
                // Handed over while the screen is locked, from a frame taken before it (W50-S7-AC1): it goes nowhere, and the stream waits for
                // the keyframe the pump takes at the unlock. None is asked for here: no keyframe of a lock screen nobody may see.
                _dropped++;
                _awaitingKeyframe = true;
                return;
            }

            if (packed.Payload is null)
            {
                if (packed.NeedsKeyframe)
                {
                    ask = Drop();
                }
                else
                {
                    failure = packed.Problem ?? "the encoder made a picture that cannot be sent";
                }
            }
            else if (_awaitingKeyframe && !packed.IsKeyframe)
            {
                _dropped++;
                ask = Due();
            }
            else if (_inFlight >= MostInFlight)
            {
                ask = Drop();
            }
            else if (FrameEnvelope.Encode(FrameKind.Video, _identity, _display, _sequence + 1, capturedAtMs, packed.IsKeyframe, 0, packed.Payload) is not { } frame)
            {
                // Released, or larger than the relay takes: nothing is made under a released membership, and the controller stops.
                if (!_identity.Membership.IsActive)
                {
                    return;
                }

                failure = "the encoder made a picture larger than the relay takes";
            }
            else if (packed.IsKeyframe && frame.Length > _allowance.Depth)
            {
                // Never sent at any rate the family's ceiling allows: said, rather than asked for again every second for ten minutes.
                failure = "the encoder made a keyframe larger than the family's allowance";
            }
            else if (!_allowance.Take(frame.Length))
            {
                ask = Drop();
            }
            else
            {
                _sequence++;
                _inFlight++;
                _sent++;
                _bytes += frame.Length;
                _awaitingKeyframe &= !packed.IsKeyframe;
                sending = Hand(frame);
            }

            _ended |= failure is not null;
        }

        // The encoder is asked, and the controller told, outside the gate and from the thread pool: neither waits on it.
        if (ask)
        {
            _askKeyframe();
        }

        if (failure is not null)
        {
            _ = ThreadPool.QueueUserWorkItem(_ => _failed(failure));
        }

        _ = sending?.ContinueWith(Written, TaskScheduler.Default);
    }

    // Under the gate: the frame handed to the connection, which only queues it.
    private Task<bool> Hand(byte[] frame)
    {
        try
        {
            return _send(frame) ?? Task.FromResult(false);
        }
#pragma warning disable CA1031 // A send that throws is one that failed: the stream waits for a keyframe, as after any lost picture.
        catch (Exception)
#pragma warning restore CA1031
        {
            return Task.FromResult(false);
        }
    }

    private void Written(Task<bool> sending)
    {
        bool ask = false;
        lock (_gate)
        {
            _inFlight--;
            if (!sending.IsCompletedSuccessfully || !sending.Result)
            {
                ask = Drop();
            }
        }

        if (ask)
        {
            _askKeyframe();
        }
    }

    // Under the gate: the stream waits for a keyframe; true when one is to be asked for.
    private bool Drop()
    {
        _dropped++;
        _awaitingKeyframe = true;
        return Due();
    }

    // Under the gate: whether a keyframe may be asked for now, at most once a second.
    private bool Due()
    {
        long now = _time.GetTimestamp();
        if (_askedAt != long.MinValue && _time.GetElapsedTime(_askedAt, now) < KeyframeEvery)
        {
            return false;
        }

        _askedAt = now;
        return true;
    }
}
