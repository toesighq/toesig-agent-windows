using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Exam.Windows;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W57-S2-AC1) @ac(W35-S11-AC6) The sound this agent sends (ADR-0088): whole AAC-LC frames, mono, at 48 kHz, read by the agent's copy of
/// the relay's rules, waiting nowhere but in one bounded place, in an envelope that says sound; and Windows' own encoder making it from a
/// tone, whose pitch comes back through Windows' own decoder. Nothing here opens a microphone. GitHub's Windows has no Media Foundation, so
/// there the encoder's part checks that a computer with none says so in words.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SoundEncodingTests
{
    public static void Run(Harness h)
    {
        Rules(h);
        Fixture(h);
        Waiting(h);
        Envelope(h);
        WindowsEncoder(h);
    }

    private static void Rules(Harness h)
    {
        h.Section("a chunk is whole ADTS frames of the protocol's one format for Windows, or it is refused with why (W57-S2-AC1)");

        byte[] frame = Frame(200);
        h.Expect(SoundFrames.Count(frame, out string? none) == 1 && none is null, "one whole frame is read as one");
        h.Expect(SoundFrames.Count([.. frame, .. Frame(64), .. Frame(511)], out none) == 3 && none is null, "three of different sizes, one after the other, as three");
        h.Expect(SoundFrames.Count(Frame(200, crc: true), out _) == 1, "one whose header carries a checksum, two bytes longer, is read too");
        h.Expect(SoundFrames.Count(Frame(200, mpeg2: true), out _) == 1, "and one marked MPEG-2, as Windows marks its own");

        foreach ((string what, byte[] chunk, string why) in new (string, byte[], string)[]
        {
            ("nothing at all", [], "an empty chunk"),
            ("a frame cut short", frame[..^1], "a frame longer than the chunk"),
            ("a frame and part of the next one's header", [.. frame, .. frame[..5]], "a frame shorter than its header"),
            ("a frame and one byte more", [.. frame, 0xFF], "a frame shorter than its header"),
            ("bytes that are not a frame", new byte[64], "no ADTS syncword"),
            ("a header whose layer is not 0", Frame(200, layer: 1), "no ADTS syncword"),
            ("44.1 kHz, as a Mac sends", Frame(200, rate: 4), "not at 48 kHz"),
            ("32 kHz", Frame(200, rate: 5), "not at 48 kHz"),
            ("stereo", Frame(200, channels: 2), "not mono"),
            ("no channel said", Frame(200, channels: 0), "not mono"),
            ("another AAC profile", Frame(200, profile: 0), "not AAC-LC"),
            ("a frame that is its header alone", Frame(7), "a frame no longer than its header"),
            ("one with a checksum that is its header alone", Frame(9, crc: true), "a frame no longer than its header"),
            ("a good frame, then stereo", [.. frame, .. Frame(200, channels: 2)], "not mono"),
        })
        {
            h.Expect(SoundFrames.Count(chunk, out string? said) == 0 && said == why, $"{what} is refused: {said ?? "nothing said"}");
        }
    }

    private static void Fixture(Harness h)
    {
        h.Section("the tone kept with these tests, this encoder's own, is what the page's test plays: whole frames, twelve to a chunk (W57-S2-AC2)");

        using JsonDocument kept = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Repository.Root(), "tests", "Toesig.Agent.Tests", "Fixtures", "Sound", "tone-adts-aac-48k.json")));
        int perChunk = kept.RootElement.GetProperty("framesPerChunk").GetInt32();
        byte[][] chunks = [.. kept.RootElement.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetBytesFromBase64())];
        h.Expect(chunks.Length == 4 && perChunk == 12 && chunks.All(chunk => SoundFrames.Count(chunk, out _) == perChunk), "four chunks of twelve whole frames");
        h.Expect(kept.RootElement.GetProperty("sampleRateHz").GetInt32() == SoundFrames.SampleRate && kept.RootElement.GetProperty("toneHz").GetDouble() == TestSound.Hertz, "at 48 kHz, of the tone these tests make");
    }

    private static void Waiting(Harness h)
    {
        h.Section("sound waits in one place, four seconds of it at the most: whole frames, the oldest dropped first (W57-S2-AC1, W42-S4)");

        h.Equal(SoundBacklog.MostBytes, 48_000, "four seconds at 96 kbps");
        var waiting = new SoundBacklog(1_000);
        h.Expect(waiting.Take() is null && waiting.Bytes == 0, "nothing waits to begin with");
        byte[] a = Frame(300, fill: 0xA1), b = Frame(410, fill: 0xB2), c = Frame(275, fill: 0xC3), d = Frame(420, fill: 0xD4);
        h.Expect(waiting.Add([.. a, .. b]) is null && waiting.Add(c) is null && waiting.Bytes == 985, "frames of three sizes wait");
        h.Expect(waiting.Add(d) is null && waiting.Bytes == 695, "a fourth that takes them past the most drops the two oldest, whole");
        byte[] sent = waiting.Take() ?? [];
        h.Expect(sent.SequenceEqual(c.Concat(d)) && SoundFrames.Count(sent, out _) == 2, "and what is sent is the newest two, in order, each whole");
        h.Expect(waiting.Take() is null && waiting.Bytes == 0, "once taken, nothing of it waits");

        _ = waiting.Add(a);
        h.Equal(waiting.Add([.. b, .. c[..^3]]), "a frame longer than the chunk", "a piece with a frame that does not read is refused, with why");
        h.Expect(waiting.Take() is { } kept && kept.SequenceEqual(a), "and nothing of that piece waits, not even the frame in it that did read");
        _ = waiting.Add(a);
        waiting.Clear();
        h.Expect(waiting.Take() is null && waiting.Bytes == 0, "thrown away, nothing waits");
    }

    private static void Envelope(Harness h)
    {
        h.Section("sound goes in the envelope as sound, and a kind nobody gave a stream of its own goes nowhere (W57-S2-AC1)");

        var held = new HeldMembership(Guid.Parse("11223344-5566-4778-8899-aabbccddeeff"));
        var identity = new FrameIdentity(Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455"), Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3"), held);
        byte[] sound = Frame(120);
        byte[] frame = FrameEnvelope.Encode(FrameKind.Audio, identity, 0, 9, 1_700_000_000_000, true, 0, sound) ?? [];
        h.Expect(frame.Length == FrameEnvelope.HeaderBytes + sound.Length && frame[73] == ProtocolSchema.Embedded.StreamKinds["audio"] && frame[73] == 2, "the stream's byte is the copy's for sound, 2");
        h.Expect(frame.Length > 76 && BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(8)) == 9u && frame.AsSpan(76).SequenceEqual(sound), "with its own sequence and the frames as they were made");
        h.Expect(Enum.GetValues<FrameKind>().Select(kind => FrameEnvelope.Encode(kind, identity, 0, 1, 0, true, 0, sound)![73]).Distinct().Count() == Enum.GetValues<FrameKind>().Length, "every kind there is has a stream of its own: no two share one");
        h.Expect(FrameEnvelope.Encode((FrameKind)99, identity, 0, 1, 0, true, 0, sound) is null, "a kind that has none makes no frame: it is never sent as the screen, which the whole room's watchers would be given and a flag would keep");
        held.Release();
        h.Expect(FrameEnvelope.Encode(FrameKind.Audio, identity, 0, 10, 0, true, 0, sound) is null, "and once its membership is released, no sound is framed under it");
    }

    private static void WindowsEncoder(Harness h)
    {
        h.Section("Windows' own encoder makes that format from a tone, and Windows' own decoder gives the tone back (W57-S2-AC1, W35-S11-AC6)");

        string? unavailable = MediaFoundationAac.Check();
        bool none = unavailable is "Media Foundation is not on this computer" or "this Windows has no AAC encoder";
        if (none && Ci())
        {
            h.Expect(true, $"this runner cannot make the sound, and says why in words, without failing: {unavailable} (the encoder's own checks need a Windows with one)");
            return;
        }

        if (none)
        {
            h.Skip($"this Windows cannot make the sound ({unavailable}): the encoder's own checks need one that can");
            return;
        }

        h.Expect(unavailable is null, $"the encoder takes the format and its frames read: {unavailable ?? "they do"}");
        if (unavailable is not null)
        {
            return;
        }

        const int Second = SoundFrames.SampleRate;
        byte[] once = Encoded(h, Second), twice = Encoded(h, 2 * Second);
        int first = SoundFrames.Count(once, out string? problem), both = SoundFrames.Count(twice, out string? later);
        h.Expect(both - first is 46 or 47 && problem is null && later is null, $"each second of tone makes the 46 or 47 whole frames there are in it ({first}, then {both - first} more)");
        h.Expect(first is >= 43 and <= 47, $"and the encoder holds back no more than three of them, 64 ms, for the sound to come ({first})");
        h.Expect(twice.Length - once.Length is > 9_000 and < 13_000, $"at about the 12,000 bytes a second of the format ({twice.Length - once.Length})");
        h.Expect(once.SequenceEqual(Encoded(h, Second)), "a new opening starts from nothing: the same sound after another opening's makes the same bytes, so nothing of one listening is in the next");

        (short[] samples, int rate, int channels) = TestSound.Decode(twice);
        h.Expect(rate == SoundFrames.SampleRate && channels == 1, $"Windows' own decoder reads it as 48 kHz, mono ({rate}, {channels})");
        double pitch = samples.Length < Second ? 0 : TestSound.Pitch(samples.AsSpan(Second / 4, Second), rate);
        h.Expect(Math.Abs(pitch - TestSound.Hertz) < 2, $"and the tone comes back at its own pitch ({pitch:F1} Hz of {TestSound.Hertz})");

        using MediaFoundationAac? closed = MediaFoundationAac.Open(out _);
        closed!.Dispose();
        bool refused;
        try
        {
            closed.Encode(new short[1_024], (_) => { });
            refused = false;
        }
        catch (ObjectDisposedException)
        {
            refused = true;
        }

        h.Expect(refused, "an encoder let go takes no more sound, and letting it go twice is harmless");
    }

    // The tone through a new encoder, a quarter of a second at a time as the microphone's thread gives it.
    private static byte[] Encoded(Harness h, int samples)
    {
        using MediaFoundationAac? encoder = MediaFoundationAac.Open(out string? why);
        if (encoder is null)
        {
            h.Expect(false, $"the encoder opens again: {why}");
            return [];
        }

        using var made = new MemoryStream();
        for (int at = 0; at < samples; at += SoundFrames.SampleRate / 4)
        {
            encoder.Encode(TestSound.Tone(SoundFrames.SampleRate / 4, at), frames => made.Write(frames));
        }

        return made.ToArray();
    }

    // An ADTS frame of a whole length given, its body a byte given: what its header says is all that is read.
    internal static byte[] Frame(int length, int rate = 3, int channels = 1, int profile = 1, int layer = 0, bool crc = false, bool mpeg2 = false, byte fill = 0x5A)
    {
        byte[] frame = new byte[length];
        Array.Fill(frame, fill);
        frame[0] = 0xFF;
        frame[1] = (byte)(0xF0 | (mpeg2 ? 8 : 0) | (layer << 1) | (crc ? 0 : 1));
        frame[2] = (byte)((profile << 6) | (rate << 2) | (channels >> 2));
        frame[3] = (byte)(((channels & 3) << 6) | (length >> 11));
        frame[4] = (byte)(length >> 3);
        frame[5] = (byte)(((length & 7) << 5) | 0x1F);
        frame[6] = 0xFC;
        return frame;
    }

    private static bool Ci() => Environment.GetEnvironmentVariable("CI") is { Length: > 0 } ci && ci != "0" && !ci.Equals("false", StringComparison.OrdinalIgnoreCase);
}
