using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Video;

/// <summary>An encoder opened for live video: at a width, a height, a frame rate and a ceiling, its pictures to the first action, a failure to the second.</summary>
public delegate (ILiveVideoEncoding? Encoder, string? Why) LiveVideoEncoders(int width, int height, int fps, int ceiling, Action<byte[], long> pictures, Action<string> failed);

/// <summary>
/// Live video on this computer (W35-S12, W60-S7, ADR-0089, ADR-0117): every display's frames taken at its part of the span's rate, by a pump
/// of its own (<see cref="LiveVideoPump"/>), encoded by an encoder of its own (the factory's: Windows' hardware encoder, MediaFoundationH264),
/// and each picture sent under the family's ceiling by a sender of its own (<see cref="LiveVideoSender"/>), which numbers it and names its
/// display, under the membership the span was started for. What one start allows is shared equally: with two, three or four displays each has
/// that part of the bits, and 8, 5 or 4 pictures a second where one alone has 15. A display that cannot be shown, at the start or later, stays
/// in still pictures and the rest go on, and the span fails only when none is left. Once a second it asks whether the displays are still the
/// same ones, and starts all of them again in the same span when one was plugged in or out, since their parts have changed.
/// </summary>
/// <remarks>
/// Each display's frames are taken on a timer, one turn after another, never two at once; closing ends the senders first, so a picture an
/// encoder still hands over afterwards is never sent, then the timers, the pumps and the encoders. A failure of the span is said once. The
/// family's allowance is one for the agent's run, shared by every span (ADR-0089 decision 4). A start waits for its encoders at most five
/// seconds in all: a graphics driver that hangs never holds a start, or the relay's messages behind it, longer, and one that answers late has
/// what it opened closed. The screen's lock (W50-S7, D156) is given to the pumps and the senders both, so while it says locked no frame is
/// taken or encoded and no picture an encoder still hands over is sent. The agent's log is told when a span starts, stops (with what was sent
/// and dropped) and fails, as the Mac's is.
/// </remarks>
public sealed class ScreenLiveVideo(ILiveVideoScreens screens, LiveVideoEncoders encoders, IFrameSink sink, Guid tenant, Func<Guid?> device, TimeProvider time, string? unavailable, Action<string>? log = null, IScreenLock? screenLock = null) : ILiveVideoEncoder
{
    /// <summary>The longest a start waits for its encoders to open.</summary>
    public static readonly TimeSpan OpenPatience = TimeSpan.FromSeconds(5);

    /// <summary>How often it asks whether the displays are still the same ones.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly LiveVideoAllowance _allowance = new(time);
    private Showing? _showing;

    /// <summary>How long this waits for an encoder to open: <see cref="OpenPatience"/>, shorter in the tests.</summary>
    internal TimeSpan Patience { get; init; } = OpenPatience;

    // One display being shown.
    private sealed class Moving(int display, LiveVideoSender sender)
    {
        public int Display { get; } = display;

        public LiveVideoSender Sender { get; } = sender;

        public LiveVideoPump? Pump { get; set; }

        public ITimer? Timer { get; set; }
    }

    // A span: what it was started with, the displays it shows now and what those it no longer shows had sent.
    private sealed class Showing(FrameIdentity identity, int maxWidth, int maxFps, int maxBitsPerSecond, Action<string> failed)
    {
        public FrameIdentity Identity { get; } = identity;

        public int MaxWidth { get; } = maxWidth;

        public int MaxFps { get; } = maxFps;

        public int MaxBitsPerSecond { get; } = maxBitsPerSecond;

        public Action<string> Failed { get; } = failed;

        public List<Moving> Displays { get; } = [];

        public string Arrangement { get; set; } = "";

        public TimeSpan Period { get; set; }

        public ITimer? Look { get; set; }

        /// <summary>The number of each display's last picture, which goes on when the displays are begun again: the page times pictures by it.</summary>
        public uint[] Numbers { get; } = new uint[FrameEnvelope.MaximumDisplays];

        public int Sent { get; set; }

        public int Dropped { get; set; }

        public bool Said { get; set; }
    }

    public bool IsOn
    {
        get
        {
            lock (_gate)
            {
                return _showing is not null;
            }
        }
    }

    /// <summary>Why this computer cannot make live video, found once at the agent's start (ADR-0089 decision 7); null when an encoder started.</summary>
    public string? Unavailable => unavailable;

    /// <summary>Frames sent and dropped in the span running, of every display, for the agent's log.</summary>
    public (int Sent, int Dropped) Counts
    {
        get
        {
            lock (_gate)
            {
                return _showing is { } showing ? Counted(showing) : (0, 0);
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

            _allowance.Configure(maxBitsPerSecond);

            // Asked before the displays are listed: one plugged in between the two is found at the first look.
            var showing = new Showing(new FrameIdentity(tenant, enrolled, membership), maxWidth, maxFps, maxBitsPerSecond, failed) { Arrangement = Arranged() };
            int count = Listed();
            string? why;
            try
            {
                why = Begin(showing, count);
            }
            catch
            {
                // Whatever had begun is closed: nobody else knows of it yet.
                EndAll(showing);
                throw;
            }

            if (why is not null)
            {
                return why;
            }

            _showing = showing;
            log?.Invoke($"live video started, at most {maxWidth} pixels wide, {maxFps} frames and {maxBitsPerSecond} bits a second{(count > 1 ? $", shared by {count} displays" : "")}");
            showing.Look = time.CreateTimer(Look, showing, LookEvery, Timeout.InfiniteTimeSpan);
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
            foreach (Moving moving in _showing?.Displays ?? [])
            {
                moving.Pump?.Keyframe();
            }
        }
    }

    // Under the gate: every display listed begun, each within its equal part of what the span allows; null when at least one is shown, else
    // why the first was not. One that would not begin stays in still pictures.
    private string? Begin(Showing showing, int count)
    {
        string? first = count > 0 ? null : "no display is attached to capture";
        int fps = Math.Max(1, (showing.MaxFps + Math.Max(1, count) - 1) / Math.Max(1, count)), bits = Math.Max(1, showing.MaxBitsPerSecond / Math.Max(1, count));
        showing.Period = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / fps);
        long began = Environment.TickCount64;
        for (int display = 0; display < count; display++)
        {
            var allowance = new LiveVideoAllowance(time, _allowance);
            allowance.Configure(showing.MaxBitsPerSecond, count);
            Moving? moving = null;
            void Failed(string why) => DisplayFailed(showing, moving!, why);
            moving = new Moving(display, new LiveVideoSender(ProtocolSchema.Embedded.Video, showing.Identity, sink.SendFrameAsync, time, allowance, () => moving!.Pump?.Keyframe(), Failed, screenLock, display, showing.Numbers[display]));

            // The displays' encoders share one wait at the start; a display that changes size later has the whole of it again.
            TimeSpan left = Patience - TimeSpan.FromMilliseconds(Environment.TickCount64 - began);
            bool starting = true;
            moving.Pump = LiveVideoPump.Start(
                screens.Display(display),
                (width, height) => Bounded(() => encoders(width, height, fps, bits, (picture, _) => moving.Sender.Picture(picture, time.GetUtcNow().ToUnixTimeMilliseconds()), Failed), starting ? left : Patience),
                showing.MaxWidth,
                Failed,
                time,
                out string? why,
                screenLock);
            starting = false;
            if (moving.Pump is null)
            {
                why ??= "live video could not start";
                first ??= why;
                if (count > 1)
                {
                    log?.Invoke($"display {display + 1} stays in still pictures: {why}");
                }

                continue;
            }

            showing.Displays.Add(moving);
        }

        foreach (Moving moving in showing.Displays)
        {
            moving.Timer = time.CreateTimer(_ => Turn(showing, moving), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }

        return showing.Displays.Count > 0 ? null : first;
    }

    // The encoder opened on the thread pool and waited for at most as long as it is given; one that opens later is closed as soon as it has.
    private static (ILiveVideoEncoding? Encoder, string? Why) Bounded(Func<(ILiveVideoEncoding? Encoder, string? Why)> open, TimeSpan patience)
    {
        Task<(ILiveVideoEncoding? Encoder, string? Why)> opening = Task.Run(open);
        try
        {
            if (opening.Wait(patience > TimeSpan.Zero ? patience : TimeSpan.Zero))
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

    // One turn of a display's pump, then the next set: never two at once, and none after a close. Nothing a turn throws may end the timer's
    // thread, and with it the process: it ends that display's video instead.
    private void Turn(Showing showing, Moving moving)
    {
        try
        {
            moving.Pump!.Tick();
        }
#pragma warning disable CA1031 // Whatever a turn throws is a failure of live video, said once; never a crash of the agent.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            DisplayFailed(showing, moving, $"live video stopped ({problem.GetType().Name})");
            return;
        }

        lock (_gate)
        {
            if (ReferenceEquals(_showing, showing) && showing.Displays.Contains(moving))
            {
                _ = moving.Timer?.Change(showing.Period, Timeout.InfiniteTimeSpan);
            }
        }
    }

    // A display that cannot be shown any longer, on whatever thread said so: it goes back to still pictures and the rest go on with the parts
    // they have. The last one is the span's failure, and is left for the controller to close.
    private void DisplayFailed(Showing showing, Moving moving, string why)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_showing, showing) || !showing.Displays.Contains(moving))
            {
                return;
            }

            if (showing.Displays.Count > 1)
            {
                _ = showing.Displays.Remove(moving);
                End(showing, moving);
                log?.Invoke($"display {moving.Display + 1} stays in still pictures: {why}");
                return;
            }
        }

        SpanFailed(showing, why);
    }

    // Said once, holding nothing: the controller closes this from there.
    private void SpanFailed(Showing showing, string why)
    {
        lock (_gate)
        {
            if (showing.Said)
            {
                return;
            }

            showing.Said = true;
        }

        log?.Invoke($"live video failed: {why}");
        showing.Failed(why);
    }

    // Whether the displays are still the ones it began with, once a second: when not, all are begun again in the same span (ADR-0117
    // decision 5). A moment in which Windows names none changes nothing: each display's own pump says there is no picture.
    private void Look(object? state)
    {
        var showing = (Showing)state!;
        string? none = null;
        try
        {
            string now = Arranged();
            lock (_gate)
            {
                if (!ReferenceEquals(_showing, showing))
                {
                    return;
                }

                if (now.Length > 0 && now != showing.Arrangement && Listed() is > 0 and int count)
                {
                    showing.Arrangement = now;
                    EndAll(showing);
                    log?.Invoke($"the displays changed: live video starts again on {count}");
                    none = Begin(showing, count);
                }

                if (none is null)
                {
                    _ = showing.Look?.Change(LookEvery, Timeout.InfiniteTimeSpan);
                }
            }
        }
#pragma warning disable CA1031 // Nothing thrown here may end the timer's thread, and with it the process: it is the span's failure.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            none = $"live video stopped ({problem.GetType().Name})";
        }

        if (none is not null)
        {
            SpanFailed(showing, none);
        }
    }

    // Which displays there are, or nothing where Windows does not say.
    private string Arranged()
    {
        try
        {
            return screens.Arrangement();
        }
        catch (ComFailedException)
        {
            return "";
        }
    }

    // How many displays there are to show; none where Windows does not say, which the next look asks again.
    private int Listed()
    {
        try
        {
            return Math.Min(screens.Count(), FrameEnvelope.MaximumDisplays);
        }
        catch (ComFailedException)
        {
            return 0;
        }
    }

    private static (int Sent, int Dropped) Counted(Showing showing) =>
        (showing.Sent + showing.Displays.Sum(moving => moving.Sender.Sent), showing.Dropped + showing.Displays.Sum(moving => moving.Sender.Dropped));

    // Under the gate: the senders ended first, so nothing an encoder still hands over is sent; then the timers, the pumps and their encoders.
    private void Stop()
    {
        if (_showing is not { } showing)
        {
            return;
        }

        _showing = null;
        showing.Look?.Dispose();
        EndAll(showing);
        log?.Invoke($"live video stopped: {showing.Sent} frames sent, {showing.Dropped} not sent");
    }

    private static void EndAll(Showing showing)
    {
        foreach (Moving moving in showing.Displays)
        {
            moving.Sender.End();
        }

        foreach (Moving moving in showing.Displays)
        {
            End(showing, moving);
        }

        showing.Displays.Clear();
    }

    private static void End(Showing showing, Moving moving)
    {
        moving.Sender.End();
        showing.Numbers[moving.Display] = moving.Sender.Sequence;
        showing.Sent += moving.Sender.Sent;
        showing.Dropped += moving.Sender.Dropped;
        moving.Timer?.Dispose();
        moving.Pump?.Dispose();
    }
}
