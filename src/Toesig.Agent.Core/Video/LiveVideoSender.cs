using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Video;

/// <summary>
/// Sends live video's pictures to the relay (ADR-0070, ADR-0089 decision 4), as the macOS agent's service does: each packed and checked,
/// framed under the membership the span was started for (no frame is made once it is released), numbered from 1. The Mac's encoder keeps
/// the ceiling; no Windows encoder does, so this keeps it: every frame sent is counted against an allowance that refills at 90% of the
/// ceiling and holds three seconds of it, so no minute sends more than 14.25 MB at 2 Mbps. A picture that would overdraw it is not sent,
/// and nor is anything after it until a keyframe, asked for at most once a second; the same after a picture dropped because three are
/// already waiting to be written, or one the connection could not write. A picture the relay would refuse ends the span as a failure.
/// </summary>
public sealed class LiveVideoSender
{
    /// <summary>The share of the ceiling the allowance refills at, the rest left for the connection's own framing.</summary>
    public const double Refill = 0.9;

    /// <summary>How many seconds of the ceiling the allowance holds.</summary>
    public const int Seconds = 3;

    /// <summary>How many frames may wait to be written before the next is dropped.</summary>
    public const int MostInFlight = 3;

    /// <summary>How often a keyframe is asked for after a drop.</summary>
    public static readonly TimeSpan KeyframeEvery = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly VideoPacker _packer;
    private readonly FrameIdentity _identity;
    private readonly Func<byte[], Task<bool>> _send;
    private readonly TimeProvider _time;
    private readonly Action _askKeyframe;
    private readonly Action<string> _failed;
    private readonly double _rate, _depth;
    private double _allowance;
    private long _refilledAt;
    private long _askedAt = long.MinValue;
    private uint _sequence;
    private int _inFlight;
    private bool _awaitingKeyframe = true;
    private bool _ended;

    /// <param name="identity">The tenant, the device and the membership the span was started for.</param>
    /// <param name="send">Writes one frame; completes true once it is written.</param>
    /// <param name="ceiling">The span's ceiling in bits a second.</param>
    /// <param name="askKeyframe">Asks the encoder for a keyframe.</param>
    /// <param name="failed">Told, once, why the span cannot go on.</param>
    public LiveVideoSender(VideoRules rules, FrameIdentity identity, Func<byte[], Task<bool>> send, TimeProvider time, int ceiling, Action askKeyframe, Action<string> failed)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentOutOfRangeException.ThrowIfLessThan(ceiling, 1);
        _packer = new VideoPacker(rules);
        (_identity, _send, _time, _askKeyframe, _failed) = (identity, send, time, askKeyframe, failed);
        _rate = ceiling / 8.0 * Refill;
        _depth = ceiling / 8.0 * Seconds;
        _allowance = _depth;
        _refilledAt = time.GetTimestamp();
    }

    /// <summary>Frames sent, for the tests and the agent's log.</summary>
    public int Sent { get; private set; }

    /// <summary>Pictures not sent: over the allowance, behind three waiting, waiting for a keyframe or unwritten.</summary>
    public int Dropped { get; private set; }

    /// <summary>Bytes sent, envelopes included.</summary>
    public long Bytes { get; private set; }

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

    /// <summary>Ends it: nothing is sent after, whatever the encoder still hands over.</summary>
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
        PackedPicture packed = _packer.Pack(annexB);
        byte[]? frame;
        bool ask = false;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            if (packed.Payload is null)
            {
                if (packed.NeedsKeyframe)
                {
                    ask = Drop();
                    frame = [];
                }
                else
                {
                    _ended = true;
                    frame = null;
                }
            }
            else if (_awaitingKeyframe && !packed.IsKeyframe)
            {
                Dropped++;
                ask = Due();
                frame = [];
            }
            else if (_inFlight >= MostInFlight)
            {
                ask = Drop();
                frame = [];
            }
            else
            {
                frame = FrameEnvelope.Encode(FrameKind.Video, _identity, 0, _sequence + 1, capturedAtMs, packed.IsKeyframe, 0, packed.Payload);
                if (frame is null)
                {
                    // Released, or larger than the relay takes: nothing is made under a released membership, and the controller stops.
                    if (_identity.Membership.IsActive)
                    {
                        _ended = true;
                    }
                    else
                    {
                        return;
                    }
                }
                else
                {
                    Refresh();
                    if (_allowance < frame.Length)
                    {
                        ask = Drop();
                        frame = [];
                    }
                }
            }

            // An empty frame stands for a picture not sent.
            if (frame is { Length: > 0 })
            {
                _allowance -= frame.Length;
                _sequence++;
                _inFlight++;
                Sent++;
                Bytes += frame.Length;
                _awaitingKeyframe &= !packed.IsKeyframe;
            }
        }

        // The encoder is asked, and the controller told, outside the gate: neither waits on it.
        if (ask)
        {
            _askKeyframe();
        }

        if (frame is null)
        {
            _failed(packed.Problem ?? "the encoder made a picture larger than the relay takes");
            return;
        }

        if (frame.Length == 0)
        {
            return;
        }

        Task<bool> sending;
        try
        {
            sending = _send(frame) ?? Task.FromResult(false);
        }
#pragma warning disable CA1031 // A send that throws is one that failed: the stream waits for a keyframe, as after any lost picture.
        catch (Exception)
#pragma warning restore CA1031
        {
            sending = Task.FromResult(false);
        }

        _ = sending.ContinueWith(Written, TaskScheduler.Default);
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
        Dropped++;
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

    private void Refresh()
    {
        long now = _time.GetTimestamp();
        _allowance = Math.Min(_depth, _allowance + (_time.GetElapsedTime(_refilledAt, now).TotalSeconds * _rate));
        _refilledAt = now;
    }
}
