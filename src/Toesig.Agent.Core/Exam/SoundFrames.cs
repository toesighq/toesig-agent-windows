namespace Toesig.Agent.Core.Exam;

/// <summary>
/// The sound this agent sends, read as the relay reads it (W57-S2-AC1, ADR-0088): AAC-LC, mono, 48 kHz, in ADTS frames that fill a chunk
/// exactly. The rules are the protocol package's own (parseAudioChunk), written again in C# since this repository carries nothing of the
/// protocol but its schema; a check beside that package reads this agent's own frames with the original. Framing alone is read, the
/// seven or nine bytes that say how long a frame is: nothing here looks at the sound (W9-S5-AC7).
/// </summary>
public static class SoundFrames
{
    /// <summary>The rate, the channels and the bytes a second of the protocol's format for Windows (WINDOWS_AUDIO_FORMAT).</summary>
    public const int SampleRate = 48_000;
    public const int Channels = 1;
    public const int BytesPerSecond = 12_000;

    /// <summary>The samples in one frame, 21.3 ms of sound.</summary>
    public const int SamplesPerFrame = 1_024;

    private const int ShortestHeader = 7;
    private const int LongestHeader = 9;
    private const int LowComplexity = 1;
    private const int RateIndex = 3;

    /// <summary>
    /// The length of the frame at the start of <paramref name="chunk"/>, its header included; 0, with why, when what is there is not a
    /// frame the relay would take from a Windows computer.
    /// </summary>
    public static int First(ReadOnlySpan<byte> chunk, out string? problem)
    {
        problem = null;
        if (chunk.Length < ShortestHeader)
        {
            problem = "a frame shorter than its header";
            return 0;
        }

        // The syncword's twelve bits and layer 0; the MPEG version's bit may be either.
        if (chunk[0] != 0xFF || (chunk[1] & 0xF6) != 0xF0)
        {
            problem = "no ADTS syncword";
            return 0;
        }

        int header = (chunk[1] & 0x01) == 1 ? ShortestHeader : LongestHeader;
        if (((chunk[2] >> 6) & 0x03) != LowComplexity)
        {
            problem = "not AAC-LC";
            return 0;
        }

        if (((chunk[2] >> 2) & 0x0F) != RateIndex)
        {
            problem = "not at 48 kHz";
            return 0;
        }

        if ((((chunk[2] & 0x01) << 2) | ((chunk[3] >> 6) & 0x03)) != Channels)
        {
            problem = "not mono";
            return 0;
        }

        int length = ((chunk[3] & 0x03) << 11) | (chunk[4] << 3) | ((chunk[5] >> 5) & 0x07);
        if (length <= header)
        {
            problem = "a frame no longer than its header";
            return 0;
        }

        if (length > chunk.Length)
        {
            problem = "a frame longer than the chunk";
            return 0;
        }

        return length;
    }

    /// <summary>How many whole frames fill <paramref name="chunk"/> exactly; 0, with why, when it is empty or anything else is in it.</summary>
    public static int Count(ReadOnlySpan<byte> chunk, out string? problem)
    {
        if (chunk.IsEmpty)
        {
            problem = "an empty chunk";
            return 0;
        }

        int frames = 0;
        while (!chunk.IsEmpty)
        {
            int length = First(chunk, out problem);
            if (length == 0)
            {
                return 0;
            }

            frames++;
            chunk = chunk[length..];
        }

        problem = null;
        return frames;
    }
}

/// <summary>
/// The sound waiting to be sent (W57-S2-AC1, as the Mac's ADTSBacklog since W42-S4): whole frames only, at most four seconds of them, the
/// oldest dropped first, since a listener wants what is being said now. The one place any sound waits, so a slow line never holds a
/// child's room in memory. One thread's: the microphone's own.
/// </summary>
public sealed class SoundBacklog(int most = SoundBacklog.MostBytes)
{
    /// <summary>Four seconds at the format's rate.</summary>
    public const int MostBytes = 4 * SoundFrames.BytesPerSecond;

    private readonly Queue<byte[]> _frames = new();

    /// <summary>The bytes waiting.</summary>
    public int Bytes { get; private set; }

    /// <summary>
    /// Adds what the encoder made, each frame read first as the relay will read it. Null when every frame was taken, else why not, and
    /// then nothing of it is kept: junk is never queued.
    /// </summary>
    public string? Add(ReadOnlySpan<byte> made)
    {
        if (SoundFrames.Count(made, out string? problem) == 0)
        {
            return problem;
        }

        while (!made.IsEmpty)
        {
            int length = SoundFrames.First(made, out _);
            _frames.Enqueue(made[..length].ToArray());
            Bytes += length;
            made = made[length..];
        }

        while (Bytes > most && _frames.TryDequeue(out byte[]? oldest))
        {
            Bytes -= oldest.Length;
        }

        return null;
    }

    /// <summary>Every frame waiting as one chunk, or null when none is; nothing waits afterwards.</summary>
    public byte[]? Take()
    {
        if (_frames.Count == 0)
        {
            return null;
        }

        byte[] chunk = new byte[Bytes];
        int at = 0;
        while (_frames.TryDequeue(out byte[]? frame))
        {
            frame.CopyTo(chunk, at);
            at += frame.Length;
        }

        Bytes = 0;
        return chunk;
    }

    /// <summary>Throws away what is waiting.</summary>
    public void Clear()
    {
        _frames.Clear();
        Bytes = 0;
    }
}
