using System.Buffers.Binary;
using System.Globalization;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Capture;

/// <summary>
/// The binary envelope a screen frame travels in, as the schema copy's <c>$frame</c> describes it and the protocol package lays it
/// out: 76 bytes, big-endian, then the JPEG. Every frame names its membership, so the relay checks the boundary before it reads a byte
/// of the picture (ADR-0006). A payload over the copy's limit is refused here, never sent to be refused there.
/// </summary>
/// <remarks>
/// Offsets: 0 magic "TSG1"; 4 major; 5 minor; 6 flags (bit 0 a keyframe); 7 display index; 8 sequence (uint32); 12 captured at
/// (int64 milliseconds since the epoch); 20 tenant; 36 device; 52 membership (each a UUID's 16 bytes); 68 payload length (uint32);
/// 72 change score; 73 stream kind (0, the screen); 74 two zero bytes.
/// </remarks>
public static class FrameEnvelope
{
    public const int MaximumDisplays = 4;

    private static readonly byte[] _magic = "TSG1"u8.ToArray();

    /// <summary>The header's length, from the schema copy.</summary>
    public static int HeaderBytes => ProtocolSchema.Embedded.HeaderBytes;

    /// <summary>The largest picture a frame may carry, from the schema copy.</summary>
    public static int MaximumPayloadBytes => ProtocolSchema.Embedded.MaxPayloadBytes;

    /// <summary>
    /// The envelope and its picture, or null when the membership has been released, the picture is empty or larger than the limit, or a
    /// field is out of range.
    /// </summary>
    public static byte[]? Encode(FrameIdentity identity, int displayIndex, uint sequence, long capturedAtMs, bool isKeyframe, byte changeScore, ReadOnlySpan<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!identity.Membership.IsActive || payload.IsEmpty || payload.Length > MaximumPayloadBytes || displayIndex is < 0 or >= MaximumDisplays || capturedAtMs < 0)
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
        span[73] = 0;
        payload.CopyTo(span[header..]);
        return frame;
    }

    // The protocol version the copy was taken at, as the header's two bytes.
    private static (byte Major, byte Minor) Version()
    {
        string[] parts = ProtocolSchema.Embedded.ProtocolVersion.Split('.');
        return (byte.Parse(parts[0], CultureInfo.InvariantCulture), byte.Parse(parts[1], CultureInfo.InvariantCulture));
    }
}

/// <summary>Who a frame belongs to: the tenant, the device and the membership that authorises it, which must still be held.</summary>
public sealed record FrameIdentity(Guid Tenant, Guid Device, HeldMembership Membership);
