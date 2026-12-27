namespace Toesig.Agent.Core.Exam;

/// <summary>
/// The computer's microphone, or a test's stand-in (W57-S3). Everything between opening and closing is one thread's, since Windows wants a
/// packet given back on the thread that took it: opened, read and closed on the same one, once each, and never opened again after a close.
/// </summary>
public interface IMicrophoneSource
{
    /// <summary>Opens the microphone and starts it; throws <see cref="MicrophoneFailedException"/> when Windows will not.</summary>
    void Open();

    /// <summary>
    /// Every sample heard since the last read, 48 kHz, mono, 16 bits, handed to <paramref name="heard"/> in order; how many packets there
    /// were, none being an answer too. Never waits. Throws <see cref="MicrophoneFailedException"/> when the microphone has failed.
    /// </summary>
    int Read(SoundHeard heard);

    /// <summary>Stops the microphone and lets it go: once it returns, Windows no longer holds it open for this agent.</summary>
    void Close();
}

/// <summary>Samples heard, given back to Windows as soon as this returns.</summary>
public delegate void SoundHeard(ReadOnlySpan<short> samples);

/// <summary>Frames made, in memory that is used again as soon as this returns.</summary>
public delegate void SoundMade(ReadOnlySpan<byte> frames);

/// <summary>Turns sound into the protocol's frames (ADR-0088). One is made for each opening of the microphone, so nothing of one listening is in the next.</summary>
public interface ISoundEncoder : IDisposable
{
    /// <summary>
    /// Encodes <paramref name="samples"/>, handing each piece the encoder gives to <paramref name="made"/>; the encoder may keep the last
    /// few milliseconds until more come. Throws <see cref="MicrophoneFailedException"/> when it fails.
    /// </summary>
    void Encode(ReadOnlySpan<short> samples, SoundMade made);
}

/// <summary>
/// The microphone or its encoder failed, in one of a fixed list of sentences (W57, D296): never a device's name or a driver's own words, on
/// the wire or in the log, since a headset can be named after a person.
/// </summary>
public sealed class MicrophoneFailedException : Exception
{
    public MicrophoneFailedException()
    {
    }

    public MicrophoneFailedException(string message)
        : base(message)
    {
    }

    public MicrophoneFailedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Everything said when a room cannot be heard (W57, D296): for the audit trail and the logs, since the teacher's page has its own sentence.</summary>
public static class MicrophoneCopy
{
    /// <summary>The exam's grant: nothing to open.</summary>
    public const string None = "this computer has no microphone";

    /// <summary>The exam's grant: this Windows has no encoder for the sound, as an N edition without Microsoft's media features has none.</summary>
    public const string NoEncoder = "this Windows cannot make the sound (it has no AAC encoder)";

    /// <summary>The exam's grant: this Windows cannot make the sound, and why, in the encoder's own words or its check's.</summary>
    public static string NoSound(string why) => $"this Windows cannot make the sound ({why})";

    /// <summary>The exam's grant: Windows refuses the camera, so nothing was asked, the microphone included.</summary>
    public const string NotAsked = "the student was not asked about the microphone, because Windows refuses the camera";

    /// <summary>The exam's grant after the agent started again: there was none to ask about, by its own record of that exam.</summary>
    public const string NoneThen = "this computer had no microphone it could use when the student was asked";

    /// <summary>The exam's grant after the agent started again with no record of the child's answer (W57-S1-AC4).</summary>
    public const string NoRecord = "this computer kept no record of the student being asked about the microphone";

    public const string Gone = "this computer has no microphone now";
    public const string Refused = "Windows' privacy settings refuse the microphone to this agent";
    public const string InUse = "another program is using the microphone and will not share it";
    public const string NoService = "Windows' sound service is not running";
    public const string Unplugged = "the microphone was unplugged or switched off in Windows";
    public const string Silent = "the microphone stopped giving sound";
    public const string TooSlow = "the microphone did not open in time";
    public const string Locked = "the screen is locked, so the microphone is not opened";
    public const string NoticeUnseen = "the exam notice cannot be seen, so the microphone is not opened";
    public const string NoticeGone = "the exam notice was taken off the screen, so the microphone was closed";
    public const string NotHeld = "this computer holds no membership for it, so the microphone is not open";
    public const string NotEnrolled = "this computer is not enrolled, so the microphone was not opened";
    public const string Stopped = "the listening span had already been stopped";
    public const string Unreadable = "this Windows made sound that cannot be read";

    /// <summary>The exam's grant: the list of microphones could not be read.</summary>
    public static string NotListed(string? why) => $"this computer's microphones could not be listed: {why ?? "no reason was given"}";

    /// <summary>A failure nobody foresaw, by the kind of error it was.</summary>
    public static string Failed(string kind) => $"the microphone failed ({kind})";

    /// <summary>What Windows' answer <paramref name="result"/> means, from the list, and the number alone when it is none of them.</summary>
    public static string For(int result) => unchecked((uint)result) switch
    {
        0x80070490 => Gone,
        0x80070005 => Refused,
        0x8889000A or 0x8889000E => InUse,
        0x88890010 => NoService,
        0x88890004 or 0x88890026 => Unplugged,
        uint other => $"the microphone failed (0x{other:X8})",
    };
}
