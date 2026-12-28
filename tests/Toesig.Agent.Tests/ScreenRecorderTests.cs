using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W59-S1-AC1, W59-S2-AC1, W59-S2-AC5, W59-S2-AC6) The recording's own thread, between a screen and an encoder that are stand-ins and
/// refuse what Windows refuses (ADR-0120): a still screen once a second, nothing of a locked one, not even what was taken as it locked; a
/// display that changes size; a card that fails, once and for good; a driver that hangs while it opens or never lets go; and the crash
/// guard told of every turn's beginning and end. Its time is the computer's own, so what is checked is order and bounds, not moments.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ScreenRecorderTests
{
    private static readonly RecordingLimits _limits = new(1920, 20, 800_000, 60);

    // Real encoder pictures, so what is delivered has passed the packer: the first is a keyframe, the second is not.
    private static readonly byte[][] _pictures = [.. File.ReadAllLines(Path.Combine(Repository.Root(), "tests", "Toesig.Agent.Tests", "Fixtures", "LiveVideo", "encoder-640x360.txt"))
        .Where(line => line.Length > 0 && !line.StartsWith('#')).Take(2).Select(line => Convert.FromHexString(line[2..]))];

    public static void Run(Harness h)
    {
        Pictures(h);
        Locked(h);
        Sizes(h);
        Failures(h);
        Drivers(h);
    }

    private static void Pictures(Harness h)
    {
        h.Section("the screen as it changes, and a still one once a second (W59-S1-AC1, W59-S2-AC1)");
        using var rig = new Rig();
        rig.Start();
        rig.Screen.Give();
        h.Expect(rig.Encoded(1) && rig.Encoders[0].Taken[0].Keyframe && rig.Encoders[0].OnCard, "the first picture is a keyframe, and is made on the graphics card");
        h.Expect(Eventually.Reaches(() => rig.Delivered.Count, 1) && rig.Delivered[0].Keyframe, "and is delivered as one");
        rig.Screen.Give();
        h.Expect(rig.Encoded(2) && !rig.Encoders[0].Taken[1].Keyframe, "the next is not");
        long at = Environment.TickCount64;
        h.Expect(rig.Encoded(4) && Environment.TickCount64 - at is >= 1_500 and < 5_000, "a screen that does not change is encoded again once a second, so its quiet is never read as nothing recorded");
        h.Expect(ReferenceEquals(rig.Encoders[0].Taken[3].Frame, rig.Encoders[0].Taken[1].Frame), "with the picture it last had");
        rig.Recorder.Keyframe();
        h.Expect(rig.Encoded(5) && rig.Encoders[0].Taken[4].Keyframe, "a keyframe asked for is the next picture's");
        rig.Screen.Do(() => throw new CaptureInterruptedException());
        _ = Eventually.Reaches(() => rig.Screen.Waiting, 0);
        int had = rig.Encoders[0].Taken.Count;
        Thread.Sleep(1_300);
        h.Expect(rig.Encoders[0].Taken.Count == had && rig.Failures.Count == 0, "while Windows shows what cannot be captured nothing is encoded, not even the last picture, and it is no failure");
        rig.Screen.Give();
        h.Expect(rig.Encoded(had + 1) && rig.Encoders[0].Taken.Zip(rig.Encoders[0].Taken.Skip(1)).All(pair => pair.Second.Time > pair.First.Time), "it goes on when it can be, each picture later than the last");
        h.Expect(rig.Recorder.Close(TimeSpan.FromSeconds(5)) && rig.Encoders[0].Disposed && rig.Screen.Unreturned == 0, "closed, the encoder is, and every picture it was given on the card has been let go of");
        rig.Screen.Give();
        Thread.Sleep(150);
        h.Expect(rig.Encoders.Count == 1 && rig.Encoders[0].Taken.Count == had + 1 && rig.Failures.Count == 0, "and nothing is taken after that, or said to have failed");
    }

    private static void Locked(Harness h)
    {
        h.Section("nothing is taken of a locked screen (W59-S2-AC5)");
        using var rig = new Rig();
        rig.Start();
        rig.Screen.Give();
        _ = rig.Encoded(1);
        rig.Lock.Locked = true;
        Thread.Sleep(150);
        int takes = rig.Screen.Takes;
        rig.Screen.Give();
        Thread.Sleep(1_200);
        h.Expect(rig.Screen.Takes == takes && rig.Encoders[0].Taken.Count == 1, "while it is locked it is not looked at, and the last picture is not encoded again");
        int restarts = rig.Screen.Restarts;
        rig.Lock.Locked = false;
        h.Expect(rig.Encoded(2) && rig.Encoders[0].Taken[1].Keyframe && rig.Screen.Restarts == restarts + 1, "unlocked, a fresh picture is taken whatever changed, and is a keyframe");

        // Locked between the take and the look after it: what was taken may be the lock screen, or what was behind it.
        rig.Screen.Do(() =>
        {
            rig.Lock.Locked = true;
            return rig.Screen.Made();
        });
        _ = Eventually.Reaches(() => rig.Screen.Waiting, 0);
        Thread.Sleep(150);
        h.Expect(rig.Encoders[0].Taken.Count == 2 && rig.Screen.Unreturned == 1, "a picture taken as the screen locked is not encoded, and is let go of");
    }

    private static void Sizes(Harness h)
    {
        h.Section("a display that changes size (W59-S2-AC6)");
        using var rig = new Rig();
        rig.Start();
        rig.Screen.Give();
        _ = rig.Encoded(1);
        rig.Screen.Size = (1280, 720);
        rig.Screen.Give();
        h.Expect(Eventually.Reaches(() => rig.Encoders.Count, 2) && rig.Encoders[0].Disposed && rig.Encoders[1].Size == (1280, 720), "gets a new encoder at its new size, once the old one is closed");
        rig.Screen.Give();
        h.Expect(Eventually.Reaches(() => rig.Encoders[1].Taken.Count, 1) && rig.Encoders[1].Taken[0].Keyframe && rig.Failures.Count == 0 && rig.Encoders[0].Taken.Count == 1, "and goes on from a keyframe, with no picture of one size given to an encoder of another and nobody told of a failure");
        rig.Screen.Size = null;
        rig.Restart();
        h.Expect(Eventually.Reaches(() => rig.Failures.Count, 1) && rig.Failures[0].Contains("no display", StringComparison.Ordinal), "with no display attached it says so");
    }

    private static void Failures(Harness h)
    {
        h.Section("a graphics card that fails at it is not asked again, and memory takes its place (W59-S2-AC6)");
        using (var rig = new Rig { RefuseCard = true })
        {
            rig.Start();
            rig.Screen.Give();
            h.Expect(rig.Encoded(1) && !rig.Encoders[0].OnCard && rig.Failures.Count == 0, "where the card will not have it the pictures go through memory, and nobody is told of a failure");
            h.Expect(!rig.Screen.LastOnCard, "taken there too");
        }

        using (var rig = new Rig())
        {
            rig.Start();
            rig.Screen.Give();
            _ = rig.Encoded(1);
            rig.Encoders[0].Break("the encoder stopped (0x887A0005)");
            h.Expect(Eventually.Reaches(() => rig.Failures.Count, 1) && rig.Failures[0] == "the encoder stopped (0x887A0005)" && rig.Encoders[0].Disposed, "an encoder that stops of itself ends it, in its own words");
            rig.Restart();
            rig.Screen.Give();
            h.Expect(Eventually.Reaches(() => rig.Encoders.Count, 2) && !rig.Encoders[1].OnCard, "and the next goes through memory from then on");
        }

        using (var rig = new Rig())
        {
            rig.Start();
            rig.Screen.Give();
            _ = rig.Encoded(1);
            rig.Encoders[0].Refuses = true;
            rig.Screen.Give();
            _ = Eventually.Reaches(() => rig.Encoders[0].Refused, 1);
            rig.Encoders[0].Refuses = false;
            rig.Screen.Give();
            h.Expect(rig.Encoded(2) && rig.Encoders[0].Taken[1].Keyframe && rig.Failures.Count == 0, "one picture the encoder refused is no failure, and the next does not depend on it");
            for (int i = 0; i < ScreenRecorder.MostFailures; i++)
            {
                rig.Screen.Do(() => throw new ComFailedException("AcquireNextFrame failed with 0x80004005"));
            }

            h.Expect(Eventually.Reaches(() => rig.Failures.Count, 1) && rig.Failures[0].StartsWith("the screen could not be captured", StringComparison.Ordinal), "three in a row end it, said as the screen's");
        }

        using (var rig = new Rig())
        {
            rig.Start();
            rig.Screen.Do(() => throw new InvalidOperationException(@"C:\Users\someone"));
            h.Expect(Eventually.Reaches(() => rig.Failures.Count, 1) && rig.Failures[0] == "recording the screen stopped (InvalidOperationException)", "anything else is a failure said by its kind alone, and never a crash of the agent");
        }

        string folder = Path.Combine(Path.GetTempPath(), "toesig-guard-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            string marker = Path.Combine(folder, "screen-recording-running");
            const int Violation = unchecked((int)0xC0000005);
            string? Never() => new RecordingGuard(CopyOf(marker), "0.1.6", Violation).Never;
            using var rig = new Rig(new RecordingGuard(marker, "0.1.6", null));
            rig.Start();
            rig.Screen.Give();
            _ = rig.Encoded(1);
            h.Equal(Never(), RecordingGuard.NotAgain, "were the agent to crash now, with its encoder open, the next would not try it again");
            _ = rig.Recorder.Close(TimeSpan.FromSeconds(5));
            h.Equal(Never(), null, "and closed in order, it would");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Drivers(Harness h)
    {
        h.Section("a driver that hangs costs one thread and holds nobody up (W59-S2-AC6)");
        using var stuck = new ManualResetEventSlim();
        using var rig = new Rig { Opening = () => stuck.Wait(TimeSpan.FromSeconds(30)) };
        long at = Environment.TickCount64;
        rig.Start();
        _ = Eventually.Reaches(() => rig.Asked, 1);
        h.Expect(!rig.Recorder.Close(TimeSpan.FromMilliseconds(200)) && Environment.TickCount64 - at < 6_000, "one that hangs as it opens is waited for as long as was asked, and is said not to have closed");
        rig.Start();
        rig.Start();
        Thread.Sleep(200);
        h.Equal(rig.Asked, 1, "no second encoder is opened beside it, however often it is asked");
        stuck.Set();
        h.Expect(Eventually.Reaches(() => rig.Asked, 2) && rig.Encoders[0].Disposed && rig.Encoders[0].Taken.Count == 0, "let go of at last, it is closed with nothing given to it, and the last one asked for opens");
        rig.Screen.Give();
        h.Expect(Eventually.Reaches(() => rig.Encoders[1].Taken.Count, 1) && rig.Asked == 2 && rig.Failures.Count == 0, "and works, the ones between having opened none");
    }

    private static string CopyOf(string path)
    {
        string copy = path + "-copy";
        File.Delete(copy);
        if (File.Exists(path))
        {
            File.Copy(path, copy);
        }

        return copy;
    }

    private sealed class Rig(RecordingGuard? guard = null) : IDisposable
    {
        private int _asked;
        private ScreenRecorder? _recorder;

        public MadeUpScreen Screen { get; } = new();

        public TurnedLock Lock { get; } = new();

        public ScreenRecorder Recorder => _recorder ??= new ScreenRecorder(Screen, Open, Lock, guard);

        public Told<MadeUpEncoder> Encoders { get; } = new();

        public Told<(byte[] Payload, bool Keyframe)> Delivered { get; } = new();

        public Told<string> Failures { get; } = new();

        public bool RefuseCard { get; init; }

        public Action? Opening { get; init; }

        public int Asked => Volatile.Read(ref _asked);

        public void Start() => _ = Recorder.Start(_limits, (payload, keyframe) => Delivered.Add((payload, keyframe)), Failures.Add);

        public void Restart()
        {
            _ = Recorder.Close(TimeSpan.FromSeconds(5));
            Start();
        }

        public bool Encoded(int pictures) => Eventually.Reaches(() => Encoders.Count == 0 ? 0 : Encoders[^1].Taken.Count, pictures);

        public void Dispose() => _recorder?.Dispose();

        private (IRecordingEncoding?, string?) Open(int width, int height, int fps, int ceiling, bool onCard, Action<byte[], long> pictures, Action<string> failed)
        {
            if (onCard && RefuseCard)
            {
                return (null, "the test's card refuses");
            }

            _ = Interlocked.Increment(ref _asked);
            Opening?.Invoke();
            var encoder = new MadeUpEncoder((width, height), onCard, pictures, failed);
            Encoders.Add(encoder);
            return (encoder, null);
        }
    }

    /// <summary>A picture that must be let go of, as one on the card must.</summary>
    private sealed class MadeUpFrame((int Width, int Height) size, Action returned) : IVideoFrame, IDisposable
    {
        private int _disposed;

        public int Width => size.Width;

        public int Height => size.Height;

        public bool IsDisposed => Volatile.Read(ref _disposed) == 1;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                returned();
            }
        }
    }

    private sealed class MadeUpScreen : IRecordingScreen
    {
        private readonly Queue<Func<IVideoFrame?>> _next = new();
        private int _takes, _restarts, _unreturned;

        public (int Width, int Height)? Size { get; set; } = (640, 360);

        public int Takes => Volatile.Read(ref _takes);

        public int Restarts => Volatile.Read(ref _restarts);

        public int Unreturned => Volatile.Read(ref _unreturned);

        public bool LastOnCard { get; private set; }

        /// <summary>One while what was given has not been taken yet: never more than the bound a wait is given.</summary>
        public long Waiting
        {
            get
            {
                lock (_next)
                {
                    return -_next.Count;
                }
            }
        }

        public MadeUpFrame Made()
        {
            _ = Interlocked.Increment(ref _unreturned);
            return new MadeUpFrame(Size ?? (640, 360), () => Interlocked.Decrement(ref _unreturned));
        }

        public void Give() => Do(Made);

        public void Do(Func<IVideoFrame?> next)
        {
            lock (_next)
            {
                _next.Enqueue(next);
            }
        }

        public (int Width, int Height)? SizeFor(int maximumWidth) => Size;

        public IVideoFrame? TakeRecording(int maximumWidth, bool onCard)
        {
            _ = Interlocked.Increment(ref _takes);
            LastOnCard = onCard;
            Func<IVideoFrame?>? next;
            lock (_next)
            {
                _ = _next.TryDequeue(out next);
            }

            return next?.Invoke();
        }

        public void RestartRecording() => Interlocked.Increment(ref _restarts);

        public string MainDisplay() => "1";
    }

    private sealed class MadeUpEncoder((int Width, int Height) size, bool onCard, Action<byte[], long> pictures, Action<string> failed) : IRecordingEncoding
    {
        private int _refused;

        public (int Width, int Height) Size => size;

        public bool OnCard => onCard;

        public Told<(IVideoFrame Frame, long Time, bool Keyframe)> Taken { get; } = new();

        public bool Refuses { get; set; }

        public int Refused => Volatile.Read(ref _refused);

        public bool Disposed { get; private set; }

        public void Break(string detail) => failed(detail);

        // As Media Foundation does: nothing once it is closed, nothing of another size, nothing already let go of and nothing out of order.
        public void Encode(IVideoFrame frame, long time, bool keyframe)
        {
            if (Refuses)
            {
                _ = Interlocked.Increment(ref _refused);
                throw new ComFailedException("ProcessInput failed with 0x80004005");
            }

            if (Disposed || (frame.Width, frame.Height) != size || frame is MadeUpFrame { IsDisposed: true } || (Taken.Count > 0 && time <= Taken[^1].Time))
            {
                throw new ArgumentException("the encoder was given what it cannot take", nameof(frame));
            }

            Taken.Add((frame, time, keyframe));
            pictures(_pictures[keyframe ? 0 : 1], time);
        }

        public void Dispose() => Disposed = true;
    }
}
