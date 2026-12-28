using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Core.Video;

/// <summary>
/// An encoder opened for the recording at a width, a height, a rate and a ceiling, its pictures (Annex B, with their times) to the first
/// action and a failure to the second; on the main display's graphics card when asked, and null with why when it would not open.
/// </summary>
public delegate (IRecordingEncoding? Encoder, string? Why) RecordingEncoders(int width, int height, int fps, int ceiling, bool onCard, Action<byte[], long> pictures, Action<string> failed);

/// <summary>
/// The main display encoded for the recording (W59-S2, W59-S3, ADR-0120), on one thread of its own: a picture whenever the screen changed, at
/// most as often as was asked; a still screen's last picture again once a second, since five seconds without one are said to be a stretch
/// with nothing recorded; a keyframe as often as was asked and whenever one is wanted. While the lock says locked the screen is not taken and
/// nothing is encoded, asked before a picture is taken and again once it is. While Windows shows what cannot be captured nothing is encoded,
/// not even the last picture, which is no longer what is on the screen. A display that changes size gets a new encoder.
/// <para>
/// The pictures stay on the graphics card from the screen to the encoder, which costs the processor a quarter of what taking them through
/// memory does (ADR-0120's measurement); where the card will not have it, or has failed at it once, they go through memory. Opening an
/// encoder can hang in a driver: whoever asked never waits for it, one that comes late is closed, and no second one is opened until the
/// first has let go, so a driver that hangs costs one thread and no more.
/// </para>
/// </summary>
public sealed class ScreenRecorder(IRecordingScreen screen, RecordingEncoders encoders, IScreenLock? screenLock, RecordingGuard? guard, Action<string>? log = null) : IRecordingSource, IDisposable
{
    /// <summary>How long a still screen waits before its last picture is encoded again.</summary>
    public const long AgainMs = 1_000;

    /// <summary>How many failures in a row end it.</summary>
    public const int MostFailures = 3;

    /// <summary>How long a new one waits for the last to let go of the card.</summary>
    public static readonly TimeSpan LetGoPatience = TimeSpan.FromSeconds(8);

    private readonly Lock _gate = new();
    private Run? _run;
    private Task _ended = Task.CompletedTask;

    // The card failed at it once since the agent began, so the pictures go through memory from then on.
    private int _notOnCard;

    public string? Start(RecordingLimits limits, Action<byte[], bool> deliver, Action<string> failed)
    {
        ArgumentNullException.ThrowIfNull(limits);
        lock (_gate)
        {
            _run?.Stop.Set();
            var run = new Run(limits, deliver, failed);
            Task before = _ended;
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() => Work(run, before, ended)) { IsBackground = true, Name = "Toesig recording" };
            try
            {
                thread.Start();
            }
            catch (Exception problem) when (problem is OutOfMemoryException or ThreadStartException)
            {
                return "Windows gave no thread to record the screen on";
            }

            _run = run;
            _ended = Task.WhenAll(before, ended.Task);
            return null;
        }
    }

    public bool Close(TimeSpan patience)
    {
        Task ended;
        lock (_gate)
        {
            _run?.Stop.Set();
            _run = null;
            ended = _ended;
        }

        return ended.IsCompleted || (patience > TimeSpan.Zero && ended.Wait(patience));
    }

    public void Keyframe()
    {
        lock (_gate)
        {
            if (_run is { } run)
            {
                Volatile.Write(ref run.Keyframe, 1);
            }
        }
    }

    public void Dispose() => _ = Close(TimeSpan.FromSeconds(2));

    private void Work(Run run, Task before, TaskCompletionSource ended)
    {
        string? why = null;
        bool guarded = false;
        try
        {
            // The last one first: two encoders of ours are never open side by side.
            if (WaitHandle.WaitAny([run.Stop.WaitHandle, ((IAsyncResult)before).AsyncWaitHandle], LetGoPatience) == WaitHandle.WaitTimeout)
            {
                why = "the last recording has not let go of the graphics card";
                return;
            }

            // Asked to end while it waited: the one before it may still have the card, and nothing has been opened.
            if (run.Stop.IsSet || !before.IsCompleted)
            {
                return;
            }

            guard?.Began();
            guarded = true;
            why = Loop(run);
        }
#pragma warning disable CA1031 // Whatever a turn meets is a failure of the recording, said by its kind; never a crash of the agent.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            why = $"recording the screen stopped ({problem.GetType().Name})";
        }
        finally
        {
            if (guarded)
            {
                guard?.Ended();
            }

            ended.SetResult();
        }

        if (why is not null && !run.Stop.IsSet)
        {
            run.Failed(why);
        }
    }

    // Until it is asked to end, which is null, or it fails, which is why. A display that changes size is begun again with a new encoder.
    private string? Loop(Run run)
    {
        while (true)
        {
            if (screen.SizeFor(run.Limits.MaxWidth) is not { } size)
            {
                return "no display is attached to capture";
            }

            screen.RestartRecording();
            using IRecordingEncoding? encoder = Open(run, size, out string? why);
            if (encoder is null)
            {
                return why;
            }

            (bool resized, why) = Encode(run, encoder, size);
            if (!resized)
            {
                return why;
            }
        }
    }

    // One encoder's whole life: ended when it is asked to be, when it fails, with why, or when the display is another size.
    private (bool Resized, string? Why) Encode(Run run, IRecordingEncoding encoder, (int Width, int Height) size)
    {
        RecordingLimits limits = run.Limits;
        IVideoFrame? last = null;
        long started = Environment.TickCount64, encodedAt = 0, keyframeAt = 0, time = -1;
        long period = 1000 / Math.Max(1, limits.MaxFps), next = started;
        int failures = 0;
        bool heldForLock = false, first = true;
        try
        {
            while (true)
            {
                if (run.Stop.Wait((int)Math.Clamp(next - Environment.TickCount64, 0, period)))
                {
                    return (false, null);
                }

                next = Math.Max(next + period, Environment.TickCount64);
                if (Volatile.Read(ref run.Broken) is { } broken)
                {
                    NotOnCard(encoder.OnCard);
                    return (false, broken);
                }

                if (ScreenLock.Read(screenLock))
                {
                    heldForLock = true;
                    continue;
                }

                if (heldForLock)
                {
                    // What was last taken is forgotten, so a still screen gives a picture at once, and that picture is a keyframe.
                    heldForLock = false;
                    screen.RestartRecording();
                    Forget(ref last);
                    Volatile.Write(ref run.Keyframe, 1);
                }

                string what = "the screen could not be captured";
                try
                {
                    IVideoFrame? taken = screen.TakeRecording(limits.MaxWidth, encoder.OnCard);

                    // Taken as the screen locked: not encoded, and the unlock takes a fresh one in its place.
                    if (ScreenLock.Read(screenLock))
                    {
                        (taken as IDisposable)?.Dispose();
                        heldForLock = true;
                        continue;
                    }

                    long now = Environment.TickCount64;
                    if (taken is not null)
                    {
                        Forget(ref last);
                        last = taken;
                    }
                    else if (last is null || now - encodedAt < AgainMs)
                    {
                        failures = 0;
                        continue;
                    }

                    if ((last.Width, last.Height) != size)
                    {
                        return (true, null);
                    }

                    what = "the encoder refused a picture";
                    bool keyframe = Interlocked.Exchange(ref run.Keyframe, 0) == 1 || first || now - keyframeAt >= limits.KeyframeSeconds * 1000L;
                    time = Math.Max((now - started) * TimeSpan.TicksPerMillisecond, time + 1);
                    encoder.Encode(last, time, keyframe);
                    DevelopmentHooks.CrashAsADriver();
                    (first, encodedAt, failures) = (false, now, 0);
                    if (keyframe)
                    {
                        keyframeAt = now;
                    }
                }
                catch (Exception problem) when (problem is CaptureInterruptedException or NoPictureYetException)
                {
                    // Nothing is encoded while it lasts: the last picture is no longer what is on the screen.
                    Forget(ref last);
                }
                catch (ComFailedException problem)
                {
                    // What the encoder did not take, the next must not depend on.
                    Forget(ref last);
                    Volatile.Write(ref run.Keyframe, 1);
                    if (++failures >= MostFailures)
                    {
                        NotOnCard(encoder.OnCard);
                        return (false, $"{what} ({problem.Message})");
                    }
                }
            }
        }
        finally
        {
            Forget(ref last);
        }
    }

    // On the card where it will, else through memory.
    private IRecordingEncoding? Open(Run run, (int Width, int Height) size, out string? why)
    {
        // One packer for one encoder: it remembers the encoder's last parameter sets.
        var packer = new VideoPacker(ProtocolSchema.Embedded.Video);
        int unsent = 0;
        void Pictures(byte[] annexB, long _)
        {
            PackedPicture packed = packer.Pack(annexB);
            if (packed.Payload is { } payload)
            {
                run.Deliver(payload, packed.IsKeyframe);
                return;
            }

            // One the server would refuse is no picture, and what follows it cannot be decoded without it.
            Volatile.Write(ref run.Keyframe, 1);
            if (Interlocked.Increment(ref unsent) == 1)
            {
                log?.Invoke($"recording: a picture was not kept: {packed.Problem}");
            }
        }

        void Failed(string detail) => Interlocked.CompareExchange(ref run.Broken, detail, null);

        why = null;
        foreach (bool onCard in Volatile.Read(ref _notOnCard) == 0 ? [true, false] : new[] { false })
        {
            (IRecordingEncoding? encoder, why) = encoders(size.Width, size.Height, run.Limits.MaxFps, run.Limits.MaxBitsPerSecond, onCard, Pictures, Failed);
            if (encoder is not null)
            {
                return encoder;
            }
        }

        why ??= "the encoder would not start";
        return null;
    }

    private void NotOnCard(bool was)
    {
        if (was && Interlocked.Exchange(ref _notOnCard, 1) == 0)
        {
            log?.Invoke("recording: the graphics card failed at it, so its pictures go through memory from now on");
        }
    }

    private static void Forget(ref IVideoFrame? frame)
    {
        (frame as IDisposable)?.Dispose();
        frame = null;
    }

    private sealed class Run(RecordingLimits limits, Action<byte[], bool> deliver, Action<string> failed)
    {
        public int Keyframe;
        public string? Broken;

        public RecordingLimits Limits { get; } = limits;

        public Action<byte[], bool> Deliver { get; } = deliver;

        public Action<string> Failed { get; } = failed;

        public ManualResetEventSlim Stop { get; } = new();
    }
}
