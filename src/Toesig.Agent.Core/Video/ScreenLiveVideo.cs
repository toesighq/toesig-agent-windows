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
/// over afterwards is never sent. A failure anywhere is said once. The family's allowance is one for the agent's run, shared by every span
/// (ADR-0089 decision 4), and an encoder is waited for at most five seconds: a graphics driver that hangs never holds a start, or the relay's
/// messages behind it, longer, and one that answers late has what it opened closed. The screen's lock (W50-S7, D156) is given to the pump
/// and the sender both, so while it says locked no frame is taken or encoded and no picture the encoder still hands over is sent.
/// </summary>
/// <remarks>The agent's log is told when a span starts, stops (with what was sent and dropped) and fails, as the Mac's is.</remarks>
public sealed class ScreenLiveVideo(ILiveVideoScreen screen, LiveVideoEncoders encoders, IFrameSink sink, Guid tenant, Func<Guid?> device, TimeProvider time, string? unavailable, Action<string>? log = null, IScreenLock? screenLock = null) : ILiveVideoEncoder
{
    /// <summary>How long an encoder is waited for as it opens.</summary>
    public static readonly TimeSpan OpenPatience = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly LiveVideoAllowance _allowance = new(time);

    /// <summary>How long this waits for an encoder to open: <see cref="OpenPatience"/>, shorter in the tests.</summary>
    internal TimeSpan Patience { get; init; } = OpenPatience;
    private LiveVideoPump? _pump;
    private LiveVideoSender? _sender;
    private Action<string>? _spanFailed;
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
                    log?.Invoke($"live video failed: {why}");
                    failed(why);
                }
            }

            LiveVideoPump? pump = null;
            _allowance.Configure(maxBitsPerSecond);
            var sender = new LiveVideoSender(ProtocolSchema.Embedded.Video, new FrameIdentity(tenant, enrolled, membership), sink.SendFrameAsync, time, _allowance, () => pump?.Keyframe(), Failed, screenLock);
            pump = LiveVideoPump.Start(
                screen,
                (width, height) => Bounded(() => encoders(width, height, maxFps, maxBitsPerSecond, (picture, _) => sender.Picture(picture, time.GetUtcNow().ToUnixTimeMilliseconds()), Failed)),
                maxWidth,
                Failed,
                time,
                out string? why,
                screenLock);
            if (pump is null)
            {
                return why ?? "live video could not start";
            }

            _pump = pump;
            _sender = sender;
            _spanFailed = Failed;
            _period = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / Math.Max(1, maxFps));
            log?.Invoke($"live video started, at most {maxWidth} pixels wide, {maxFps} frames and {maxBitsPerSecond} bits a second");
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

    // The encoder opened on the thread pool and waited for at most Patience; one that opens later is closed as soon as it has.
    private (ILiveVideoEncoding? Encoder, string? Why) Bounded(Func<(ILiveVideoEncoding? Encoder, string? Why)> open)
    {
        Task<(ILiveVideoEncoding? Encoder, string? Why)> opening = Task.Run(open);
        try
        {
            if (opening.Wait(Patience))
            {
                return opening.Result;
            }
        }
        catch (AggregateException problem)
        {
            return (null, $"the encoder failed to start: {problem.InnerException?.GetType().Name ?? "unknown"}");
        }

        _ = opening.ContinueWith(late => late.Result.Encoder?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        return (null, "the encoder did not start in time");
    }

    // One turn of the pump that started it, then the next set: never two at once, and none after a close. Nothing a turn throws may end
    // the timer's thread, and with it the process: it ends the span instead, said as its failure.
    private void Turn(object? state)
    {
        var pump = (LiveVideoPump)state!;
        try
        {
            pump.Tick();
        }
#pragma warning disable CA1031 // Whatever a turn throws is a failure of live video, said once; never a crash of the agent.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            Action<string>? failed;
            lock (_gate)
            {
                failed = ReferenceEquals(_pump, pump) ? _spanFailed : null;
            }

            failed?.Invoke($"live video stopped ({problem.GetType().Name})");
            return;
        }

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
        if (_sender is { } ending)
        {
            ending.End();
            log?.Invoke($"live video stopped: {ending.Sent} frames sent, {ending.Dropped} not sent");
        }

        _sender = null;
        _spanFailed = null;
        _timer?.Dispose();
        _timer = null;
        LiveVideoPump? pump = _pump;
        _pump = null;
        pump?.Dispose();
    }
}
