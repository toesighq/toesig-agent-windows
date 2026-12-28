using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Video;

/// <summary>A recording's constants as the protocol gives them, read from the schema copy's <c>$frame.recording</c>.</summary>
public sealed record RecordingRules(string Capability, int PayloadVersion, int ChunkHeaderBytes, int PictureHeaderBytes, int ChunkTargetBytes, int MaxPicturesPerChunk, int UnackedChunks);

/// <summary>What the capture and its encoder are held to.</summary>
public sealed record RecordingLimits(int MaxWidth, int MaxFps, int MaxBitsPerSecond, int KeyframeSeconds);

/// <summary>
/// The relay's order to keep the last minutes of this screen in memory (recordingKeep, protocol 1.19). It has passed the schema copy, which
/// bounds every number; <see cref="Held"/> holds it to the same ceilings once more, so nothing the server says can have this computer keep
/// more, for longer, larger or faster than the contract allows.
/// </summary>
public sealed record RecordingKeep(Guid Membership, int KeepSeconds, int MaxKeptBytes, RecordingLimits Limits)
{
    /// <summary>The order within the contract's own ceilings, whatever it asked.</summary>
    public RecordingKeep Held() => new(
        Membership,
        Math.Clamp(KeepSeconds, 10, 300),
        Math.Clamp(MaxKeptBytes, 1_048_576, 33_554_432),
        new RecordingLimits(Math.Clamp(Limits.MaxWidth, 320, 1920), Math.Clamp(Limits.MaxFps, 1, 10), Math.Clamp(Limits.MaxBitsPerSecond, 100_000, 800_000), Math.Clamp(Limits.KeyframeSeconds, 1, 60)));
}

/// <summary>The relay's order to send what is kept, oldest first, and go on (recordingStart).</summary>
/// <param name="ElapsedMs">How long ago the flag was, by the server's clock.</param>
/// <param name="FromMs">The time of the last keyframe the server has stored, or null where it has none.</param>
/// <param name="EndMs">Where it ended, when it was stopped while this computer was away.</param>
/// <param name="FirstSequence">The number of the first chunk; each start on one connection has a higher one than the start before it.</param>
public sealed record RecordingStart(Guid Membership, Guid Recording, long ElapsedMs, long? FromMs, long? EndMs, uint FirstSequence, int MaxSeconds);

/// <summary>The relay's word that nothing after <paramref name="EndMs"/> belongs to the recording (recordingStop).</summary>
public sealed record RecordingStop(Guid Membership, Guid Recording, long EndMs, string Reason)
{
    /// <summary>Whether the server waits for the rest of it and for a last chunk; with any other reason it has ended the video itself.</summary>
    public bool WaitsForTheRest => Reason is "STOPPED" or "EXAM_ENDED";
}

/// <summary>Chunks up to and including this one have been taken (recordingAck); taken is not stored, which <paramref name="FromMs"/> says.</summary>
public sealed record RecordingAck(Guid Recording, long Sequence, long? FromMs);

/// <summary>A recording's messages, read once the schema copy has passed them, and the one this computer sends (W59-S2, protocol 1.19).</summary>
public static class RecordingWire
{
    private const int DetailLength = 200;

    public static RecordingKeep? Keep(JsonElement body) =>
        Id(body, "membershipId") is { } membership && Number(body, "keepSeconds") is { } seconds && Number(body, "maxKeptBytes") is { } bytes
        && Number(body, "maxWidth") is { } width && Number(body, "maxFps") is { } fps && Number(body, "maxBitsPerSecond") is { } bits && Number(body, "keyframeSeconds") is { } every
            ? new RecordingKeep(membership, Small(seconds), Small(bytes), new RecordingLimits(Small(width), Small(fps), Small(bits), Small(every))).Held()
            : null;

    public static RecordingStart? Start(JsonElement body) =>
        Id(body, "membershipId") is { } membership && Id(body, "recordingId") is { } recording && Number(body, "elapsedMs") is { } elapsed
        && Number(body, "firstSequence") is { } first and >= 0 and <= uint.MaxValue && Number(body, "maxSeconds") is { } most
            ? new RecordingStart(membership, recording, elapsed, Number(body, "fromMs"), Number(body, "endMs"), (uint)first, Math.Clamp(Small(most), 1, 3600))
            : null;

    public static RecordingStop? Stop(JsonElement body) =>
        Id(body, "membershipId") is { } membership && Id(body, "recordingId") is { } recording && Number(body, "endMs") is { } end
        && body.TryGetProperty("reason", out JsonElement reason) && reason.ValueKind == JsonValueKind.String
            ? new RecordingStop(membership, recording, end, reason.GetString()!)
            : null;

    public static RecordingAck? Ack(JsonElement body) =>
        Id(body, "recordingId") is { } recording && Number(body, "sequence") is { } sequence ? new RecordingAck(recording, sequence, Number(body, "fromMs")) : null;

    /// <summary>
    /// recordingFailed: the video could not be made, in the agent's own words, never presented as the child's doing. The recording is left
    /// out where nothing had been flagged; the words are without control characters and marks that turn text about, and at most 200 long.
    /// </summary>
    public static byte[] Failed(Guid tenant, Guid device, Guid membership, Guid? recording, string detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "recordingFailed");
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("membershipId", membership.ToString("D"));
            if (recording is { } flagged)
            {
                writer.WriteString("recordingId", flagged.ToString("D"));
            }

            writer.WriteString("detail", Plain(detail));
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why a message of a recording's does not meet the schema copy, or null when it does.</summary>
    public static string? Problem(ReadOnlyMemory<byte> message) => Outbound.Problem(message, "RecordingFailed");

    /// <summary>Words fit for the wire: no control or format character, and at most 200 of them, no pair parted.</summary>
    internal static string Plain(string detail)
    {
        var plain = new StringBuilder(DetailLength);
        foreach (Rune rune in detail.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            if (plain.Length + rune.Utf16SequenceLength > DetailLength)
            {
                break;
            }

            _ = plain.Append(rune);
        }

        return plain.Length == 0 ? "no reason was given" : plain.ToString();
    }

    private static int Small(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private static Guid? Id(JsonElement body, string name) =>
        body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out Guid id) ? id : null;

    // A whole number, however it is written: the schema copy takes 1e3 and 1.0 for the whole numbers they are.
    private static long? Number(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return value.TryGetInt64(out long whole) ? whole
            : value.TryGetDouble(out double other) && Math.Abs(other) <= 9_007_199_254_740_991 && Math.Truncate(other) == other ? (long)other
            : null;
    }
}

/// <summary>A picture to go in a chunk: its time from the flag, whether it is a keyframe, its payload's length and how to copy it.</summary>
public readonly record struct ChunkPicture(int AtMs, bool IsKeyframe, int Length, Action<Span<byte>> CopyTo);

/// <summary>
/// Some of a recording, as the frame envelope's payload under the recordedVideo stream, laid out as packages/protocol says: a version, a
/// flag for the last chunk, how many pictures (two bytes), the recording's sixteen bytes; then for each picture, oldest first, its
/// milliseconds from the flag (four bytes, negative before it), a flag for a keyframe, its length (three bytes) and enhanced screen view's
/// own payload. Big-endian throughout.
/// </summary>
public static class RecordingChunk
{
    private static RecordingRules Rules => ProtocolSchema.Embedded.Recording;

    /// <summary>What one picture adds to a chunk beside its payload.</summary>
    public static int PictureHeaderBytes => Rules.PictureHeaderBytes;

    /// <summary>What every chunk begins with.</summary>
    public static int HeaderBytes => Rules.ChunkHeaderBytes;

    /// <summary>The largest one picture's payload may be and still travel, alone in its chunk.</summary>
    public static int LargestPicture => ProtocolSchema.Embedded.MaxVideoPayloadBytes - Rules.ChunkHeaderBytes - Rules.PictureHeaderBytes;

    /// <summary>The chunk's bytes, or null for one the server would refuse: too many pictures, too large, or empty and not the last.</summary>
    public static byte[]? Encode(Guid recording, bool last, IReadOnlyList<ChunkPicture> pictures)
    {
        ArgumentNullException.ThrowIfNull(pictures);
        long total = Rules.ChunkHeaderBytes + pictures.Sum(p => (long)Rules.PictureHeaderBytes + p.Length);
        if (pictures.Count > Rules.MaxPicturesPerChunk || (pictures.Count == 0 && !last) || total > ProtocolSchema.Embedded.MaxVideoPayloadBytes)
        {
            return null;
        }

        byte[] chunk = new byte[total];
        chunk[0] = (byte)Rules.PayloadVersion;
        chunk[1] = last ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(2), (ushort)pictures.Count);
        _ = recording.TryWriteBytes(chunk.AsSpan(4, 16), bigEndian: true, out _);
        int at = Rules.ChunkHeaderBytes;
        foreach (ChunkPicture picture in pictures)
        {
            BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(at), picture.AtMs);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(at + 4), (uint)picture.Length);
            chunk[at + 4] = picture.IsKeyframe ? (byte)1 : (byte)0;
            at += Rules.PictureHeaderBytes;
            picture.CopyTo(chunk.AsSpan(at, picture.Length));
            at += picture.Length;
        }

        return chunk;
    }
}
