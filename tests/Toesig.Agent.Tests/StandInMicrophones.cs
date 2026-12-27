using Toesig.Agent.Core.Exam;

namespace Toesig.Agent.Tests;

/// <summary>
/// The computer's microphone for the tests (D298): it refuses what Windows refuses, where the stand-in W35 had did none of that and every
/// rule passed against it. Opened twice, read or closed from another thread, read or closed once it is closed, or opened while another
/// opening has it, it throws and keeps what was done wrong; and it can be made slow to open, never to open, to fail as Windows fails, to give
/// nothing and not to let go. What it gives is one number over and over, so a test knows which sound came out.
/// </summary>
internal sealed class StandInMicrophones
{
    private readonly Lock _gate = new();
    private readonly List<string> _misuse = [];
    private int _open;

    /// <summary>How many times one was made and asked to open.</summary>
    public int Opens { get; private set; }

    /// <summary>How many are open now.</summary>
    public int Open => Volatile.Read(ref _open);

    /// <summary>What was done that Windows does not allow; nothing in a test that passes.</summary>
    public IReadOnlyList<string> Misuse
    {
        get
        {
            lock (_gate)
            {
                return [.. _misuse];
            }
        }
    }

    /// <summary>What every sample heard from now on is; 0 is a silent room, which gives packets all the same.</summary>
    public volatile short Sound = 1;

    /// <summary>How many samples a read gives, a quarter of a second's; none for a microphone that gives nothing at all.</summary>
    public volatile int Samples = SoundFrames.SampleRate / 4;

    /// <summary>Windows' answer to the opening, when it is not yes.</summary>
    public int? OpenFails { get; set; }

    /// <summary>Windows' answer to the next read, when it is not sound.</summary>
    public int? ReadFails { get; set; }

    /// <summary>An error no driver should give, thrown by the next read.</summary>
    public Exception? ReadThrows { get; set; }

    /// <summary>Done as each read ends, on the microphone's own thread: what happens elsewhere while the sound is being read.</summary>
    public Action? WhileRead { get; set; }

    /// <summary>Held until it is set: an opening that takes as long as the test wants, or for ever.</summary>
    public ManualResetEventSlim? HoldOpen { get; set; }

    /// <summary>Set once an opening is being held.</summary>
    public ManualResetEventSlim Opening { get; } = new();

    /// <summary>Held until it is set: a driver that does not let go.</summary>
    public ManualResetEventSlim? HoldClose { get; set; }

    /// <summary>Set once a close that is held has begun.</summary>
    public ManualResetEventSlim Closing { get; } = new();

    /// <summary>Run as the device is being let go, on the thread that lets it go: what else happens on the computer in that moment.</summary>
    public Action? WhileClosed { get; set; }

    public IMicrophoneSource Make() => new One(this);

    private InvalidOperationException Wrong(string what)
    {
        lock (_gate)
        {
            _misuse.Add(what);
        }

        return new InvalidOperationException(what);
    }

    private sealed class One(StandInMicrophones all) : IMicrophoneSource
    {
        private Thread? _own;
        private bool _closed;
        private bool _running;

        public void Open()
        {
            if (_own is not null)
            {
                throw all.Wrong("opened twice");
            }

            _own = Thread.CurrentThread;
            all.Opens++;
            all.Opening.Set();
            all.HoldOpen?.Wait();
            if (all.OpenFails is { } result)
            {
                throw new MicrophoneFailedException(MicrophoneCopy.For(result));
            }

            _running = true;
            if (Interlocked.Increment(ref all._open) != 1)
            {
                throw all.Wrong("opened while another opening had it");
            }
        }

        public int Read(SoundHeard heard)
        {
            Own("read");
            if (all.ReadThrows is { } thrown)
            {
                throw thrown;
            }

            if (all.ReadFails is { } result)
            {
                throw new MicrophoneFailedException(MicrophoneCopy.For(result));
            }

            int left = all.Samples, packets = 0;
            short[] packet = new short[SoundFrames.SampleRate / 100];
            Array.Fill(packet, all.Sound);
            for (; left > 0; left -= packet.Length, packets++)
            {
                heard(packet.AsSpan(0, Math.Min(left, packet.Length)));
            }

            all.WhileRead?.Invoke();
            return packets;
        }

        public void Close()
        {
            // One that never opened is let go all the same, as Windows' own is.
            if (_own is null)
            {
                _closed = true;
                return;
            }

            Own("closed");
            if (all.HoldClose is { } hold)
            {
                all.Closing.Set();
                hold.Wait();
            }

            _closed = true;
            if (_running)
            {
                _running = false;
                _ = Interlocked.Decrement(ref all._open);
            }

            all.WhileClosed?.Invoke();
        }

        private void Own(string what)
        {
            if (_closed)
            {
                throw all.Wrong($"{what} once it was closed");
            }

            if (_own is null)
            {
                throw all.Wrong($"{what} before it was opened");
            }

            if (_own != Thread.CurrentThread)
            {
                throw all.Wrong($"{what} from another thread");
            }
        }
    }
}

/// <summary>An encoder for the tests: a frame for every 1,024 samples, whose body is the sound's own number, so a test knows what came out.</summary>
internal sealed class StandInEncoder : ISoundEncoder
{
    private int _held;
    private bool _disposed;

    /// <summary>The bytes of each frame.</summary>
    public int FrameBytes { get; init; } = 264;

    /// <summary>What it makes in place of a frame that reads.</summary>
    public byte[]? Junk { get; set; }

    public void Encode(ReadOnlySpan<short> samples, SoundMade made)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Junk is { } junk)
        {
            made(junk);
            return;
        }

        foreach (short sample in samples)
        {
            if (++_held == SoundFrames.SamplesPerFrame)
            {
                _held = 0;
                made(SoundEncodingTests.Frame(FrameBytes, fill: (byte)sample));
            }
        }
    }

    /// <summary>Whether it was let go of.</summary>
    public bool Disposed => _disposed;

    public void Dispose() => _disposed = true;
}
