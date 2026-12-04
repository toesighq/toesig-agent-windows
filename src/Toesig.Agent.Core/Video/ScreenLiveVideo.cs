using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Video;

/// <summary>An encoder opened for live video: at a width, a height, a frame rate and a ceiling, its pictures to the first action, a failure to the second.</summary>
public delegate (ILiveVideoEncoding? Encoder, string? Why) LiveVideoEncoders(int width, int height, int fps, int ceiling, Action<byte[], long> pictures, Action<string> failed);

/// <summary>
/// Live video on this computer (W35-S12, ADR-0089): the main display's frames taken at the span's rate (<see cref="LiveVideoPump"/>), encoded
/// by the encoder the factory opens (Windows' hardware encoder, MediaFoundationH264), and each picture sent under the family's ceiling
/// (<see cref="LiveVideoSender"/>) under the membership the span was started for. The frames are taken on a timer, one turn after another,
/// never two at once; closing stops the timer, the pump and the encoder, and ends the sender first, so a picture the encoder still hands
/// over afterwards is never sent. A failure anywhere is said once.
/// </summary>
public sealed class ScreenLiveVideo(ILiveVideoScreen screen, LiveVideoEncoders encoders, IFrameSink sink, Guid tenant, Func<Guid?> device, TimeProvider time, string? unavailable) : ILiveVideoEncoder
{
    private readonly Lock _gate = new();
    private LiveVideoPump? _pump;
    private LiveVideoSender? _sender;
    private ITimer? _timer;
    private TimeSpan _period;

    public bool IsOn
    {
        get
        {
            lock (_gate)
            {
                return _pump is not null;
            }
        }
    }

    /// <summary>Why this computer cannot make live video, found once at the agent's start (ADR-0089 decision 7); null when an encoder started.</summary>
    public string? Unavailable => unavailable;

    /// <summary>Frames sent and dropped in the span running, for the agent's log.</summary>
    public (int Sent, int Dropped) Counts
    {
        get
        {
            lock (_gate)
            {
                return (_sender?.Sent ?? 0, _sender?.Dropped ?? 0);
            }
        }
    }

    public string? Open(HeldMembership membership, int maxWidth, int maxFps, int maxBitsPerSecond, Action<string> failed)
    {
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(failed);
        lock (_gate)
        {
            Stop();
            if (unavailable is not null)
            {
                return unavailable;
            }

            if (device() is not { } enrolled || enrolled == Guid.Empty)
            {
                return "this computer is not enrolled";
            }

            int said = 0;
            void Failed(string why)
            {
                if (Interlocked.Exchange(ref said, 1) == 0)
                {
                    failed(why);
                }
            }

            LiveVideoPump? pump = null;
            var sender = new LiveVideoSender(ProtocolSchema.Embedded.Video, new FrameIdentity(tenant, enrolled, membership), sink.SendFrameAsync, time, maxBitsPerSecond, () => pump?.Keyframe(), Failed);
            pump = LiveVideoPump.Start(
                screen,
                (width, height) => encoders(width, height, maxFps, maxBitsPerSecond, (picture, _) => sender.Picture(picture, time.GetUtcNow().ToUnixTimeMilliseconds()), Failed),
                maxWidth,
                Failed,
                time,
                out string? why);
            if (pump is null)
            {
                return why ?? "live video could not start";
            }

            _pump = pump;
            _sender = sender;
            _period = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / Math.Max(1, maxFps));
            _timer = time.CreateTimer(Turn, pump, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            return null;
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            Stop();
        }
    }

    public void Keyframe()
    {
        lock (_gate)
        {
            _pump?.Keyframe();
        }
    }

    // One turn of the pump that started it, then the next set: never two at once, and none after a close.
    private void Turn(object? state)
    {
        var pump = (LiveVideoPump)state!;
        pump.Tick();
        lock (_gate)
        {
            if (ReferenceEquals(_pump, pump))
            {
                _ = _timer?.Change(_period, Timeout.InfiniteTimeSpan);
            }
        }
    }

    // Under the gate: the sender ended first, so nothing the encoder still hands over is sent; then the timer, the pump and its encoder.
    private void Stop()
    {
        _sender?.End();
        _sender = null;
        _timer?.Dispose();
        _timer = null;
        LiveVideoPump? pump = _pump;
        _pump = null;
        pump?.Dispose();
    }
}
