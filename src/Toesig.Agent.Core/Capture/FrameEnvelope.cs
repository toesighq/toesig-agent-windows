using System.Buffers.Binary;
using System.Globalization;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Capture;

/// <summary>
/// The binary envelope a frame travels in, as the schema copy's <c>$frame</c> describes it and the protocol package lays it out: 76
/// bytes, big-endian, then the payload: a still's JPEG, a live video picture (W35-S12), a chunk of sound (W57) or a chunk of a recording (W59). Every frame names its membership, so the relay
/// checks the boundary before it reads a byte of the picture (ADR-0006). A payload over the copy's limit for its stream is refused here,
/// never sent to be refused there.
/// </summary>
/// <remarks>
/// Offsets: 0 magic "TSG1"; 4 major; 5 minor; 6 flags (bit 0 a keyframe); 7 display index; 8 sequence (uint32); 12 captured at
/// (int64 milliseconds since the epoch); 20 tenant; 36 device; 52 membership (each a UUID's 16 bytes); 68 payload length (uint32);
/// 72 change score; 73 stream kind (the copy's byte for the screen or video); 74 two zero bytes.
/// </remarks>
public static class FrameEnvelope
{
    public const int MaximumDisplays = 4;

    private static readonly byte[] _magic = "TSG1"u8.ToArray();

    /// <summary>The header's length, from the schema copy.</summary>
    public static int HeaderBytes => ProtocolSchema.Embedded.HeaderBytes;

    /// <summary>The largest picture a still may carry, from the schema copy.</summary>
    public static int MaximumPayloadBytes => ProtocolSchema.Embedded.MaxPayloadBytes;

    /// <summary>The largest payload a frame of <paramref name="kind"/> may carry, from the schema copy: live video's and a recording's are larger.</summary>
    public static int MaximumPayloadBytesFor(FrameKind kind) =>
        kind is FrameKind.Video or FrameKind.Recording ? ProtocolSchema.Embedded.MaxVideoPayloadBytes : ProtocolSchema.Embedded.MaxPayloadBytes;

    /// <summary>
    /// A still's envelope and its picture, or null when the membership has been released, the picture is empty or larger than the limit
    /// or a field is out of range.
    /// </summary>
    public static byte[]? Encode(FrameIdentity identity, int displayIndex, uint sequence, long capturedAtMs, bool isKeyframe, byte changeScore, ReadOnlySpan<byte> payload) =>
        Encode(FrameKind.Screen, identity, displayIndex, sequence, capturedAtMs, isKeyframe, changeScore, payload);

    /// <summary>
    /// The envelope of a frame of <paramref name="kind"/> and its payload, or null when the membership has been released, the payload is
    /// empty or larger than that stream's limit, a field is out of range or the kind has no stream of its own.
    /// </summary>
    public static byte[]? Encode(FrameKind kind, FrameIdentity identity, int displayIndex, uint sequence, long capturedAtMs, bool isKeyframe, byte changeScore, ReadOnlySpan<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!identity.Membership.IsActive || payload.IsEmpty || payload.Length > MaximumPayloadBytesFor(kind) || displayIndex is < 0 or >= MaximumDisplays || capturedAtMs < 0
            || StreamOf(kind) is not { } name || !ProtocolSchema.Embedded.StreamKinds.TryGetValue(name, out byte stream))
        {
            return null;
        }

        (byte major, byte minor) = Version();
        int header = HeaderBytes;
        byte[] frame = new byte[header + payload.Length];
        Span<byte> span = frame;
        _magic.CopyTo(span);
        span[4] = major;
        span[5] = minor;
        span[6] = isKeyframe ? (byte)1 : (byte)0;
        span[7] = (byte)displayIndex;
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], sequence);
        BinaryPrimitives.WriteInt64BigEndian(span[12..], capturedAtMs);
        identity.Tenant.TryWriteBytes(span.Slice(20, 16), bigEndian: true, out _);
        identity.Device.TryWriteBytes(span.Slice(36, 16), bigEndian: true, out _);
        identity.Membership.Id.TryWriteBytes(span.Slice(52, 16), bigEndian: true, out _);
        BinaryPrimitives.WriteUInt32BigEndian(span[68..], (uint)payload.Length);
        span[72] = changeScore;
        span[73] = stream;
        payload.CopyTo(span[header..]);
        return frame;
    }

    // The copy's name for the stream of a kind, or none for a kind nobody gave one: that makes no frame, and is never sent as the screen,
    // which everybody who watches the room is given and a flag keeps (W57-S2-AC1).
    private static string? StreamOf(FrameKind kind) => kind switch
    {
        FrameKind.Screen => "screen",
        FrameKind.Video => "video",
        FrameKind.Camera => "camera",
        FrameKind.Audio => "audio",
        FrameKind.Recording => "recordedVideo",
        _ => null,
    };

    // The protocol version the copy was taken at, as the header's two bytes.
    private static (byte Major, byte Minor) Version()
    {
        string[] parts = ProtocolSchema.Embedded.ProtocolVersion.Split('.');
        return (byte.Parse(parts[0], CultureInfo.InvariantCulture), byte.Parse(parts[1], CultureInfo.InvariantCulture));
    }
}

/// <summary>The streams this agent sends: the screen's stills, live video (W35-S12), Exam Mode's camera (W35-S11) and microphone (W57), and the screen's recording for a flag (W59).</summary>
public enum FrameKind
{
    Screen,
    Video,
    Camera,
    Audio,
    Recording,
}

/// <summary>Who a frame belongs to: the tenant, the device and the membership that authorises it, which must still be held.</summary>
public sealed record FrameIdentity(Guid Tenant, Guid Device, HeldMembership Membership);
