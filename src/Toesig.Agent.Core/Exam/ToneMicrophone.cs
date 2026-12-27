#if TOESIG_DEVELOPMENT
namespace Toesig.Agent.Core.Exam;

/// <summary>
/// A tone made by the program in place of a microphone (W57, D298), in a development build alone: it goes through everything a real one's
/// sound goes through, the thread, the encoder, the backlog and the connection, so listening is shown with nobody's voice in it. 468.75 Hz,
/// ten whole waves in each frame of 1,024 samples. It gives sound as time passes, as a microphone does, and refuses what Windows refuses: a
/// second opening, another thread, a read or a close once it is closed.
/// </summary>
public sealed class ToneMicrophone(TimeProvider time) : IMicrophoneSource
{
    public const double Hertz = 468.75;

    // Windows' encoder gives a pure tone only what it needs: at this loudness that is the rate it is asked for, as speech takes, so a chunk of
    // the tone is as large as a chunk of a room.
    private const double Amplitude = 0.25;

    private Thread? _own;
    private bool _closed;
    private long _began;
    private long _given;

    /// <summary>The tone's sample at <paramref name="at"/>, counted from its beginning.</summary>
    public static short Sample(long at) => (short)Math.Round(Amplitude * short.MaxValue * Math.Sin(2 * Math.PI * Hertz * at / SoundFrames.SampleRate));

    public void Open()
    {
        if (_own is not null)
        {
            throw new InvalidOperationException("a microphone is opened once");
        }

        _own = Thread.CurrentThread;
        _began = time.GetTimestamp();
    }

    public int Read(SoundHeard heard)
    {
        ArgumentNullException.ThrowIfNull(heard);
        Own();
        const int Packet = SoundFrames.SampleRate / 100;
        long due = (long)(time.GetElapsedTime(_began).TotalSeconds * SoundFrames.SampleRate);
        short[] samples = new short[Packet];
        int packets = 0;
        for (; _given + Packet <= due; _given += Packet, packets++)
        {
            for (int i = 0; i < Packet; i++)
            {
                samples[i] = Sample(_given + i);
            }

            heard(samples);
        }

        return packets;
    }

    public void Close()
    {
        Own();
        _closed = true;
    }

    private void Own()
    {
        if (_closed || _own is null)
        {
            throw new InvalidOperationException("the microphone is not open");
        }

        if (_own != Thread.CurrentThread)
        {
            throw new InvalidOperationException("the microphone belongs to the thread that opened it");
        }
    }
}
#endif
