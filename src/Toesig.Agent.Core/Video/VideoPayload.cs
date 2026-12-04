using System.Buffers.Binary;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Video;

/// <summary>One picture as an encoder gave it: H.264 units, each after a start code (Annex B), and when the frame it encodes was captured.</summary>
public sealed record EncodedPicture(byte[] AnnexB, long CapturedAtMs);

/// <summary>A picture packed for the relay: the payload, whether it is a keyframe (it holds an IDR picture), or why it cannot be sent.</summary>
public sealed record PackedPicture(byte[]? Payload, bool IsKeyframe, string? Problem, bool NeedsKeyframe = false);

/// <summary>
/// Live video's payload as the relay reads it and the macOS agent sends it (ADR-0070), made from an encoder's Annex B output: a version
/// byte, a flags byte (bit 0: a decoder description follows), the description's length in two bytes, the avcC description on a keyframe,
/// then each unit with a four-byte length. The parameter sets travel only in the description; every keyframe carries one, so a decoder that
/// joins late needs nothing else. A unit of a type the copy does not allow in a picture is left out, as is a supplemental message longer than
/// the copy allows; neither is needed to decode it. Every payload is checked against the copy's rules before it is given back (ADR-0089
/// decision 5). One instance per span: it remembers the last parameter sets, for an encoder that gives them only when they change.
/// </summary>
public sealed class VideoPacker(VideoRules rules)
{
    private const int Sps = 7;
    private const int Pps = 8;
    private const int Idr = 5;
    private const int Sei = 6;

    private byte[]? _sps;
    private List<byte[]> _pps = [];

    /// <summary>The picture packed, or why not: <see cref="PackedPicture.NeedsKeyframe"/> when it cannot be decoded without one first.</summary>
    public PackedPicture Pack(ReadOnlySpan<byte> annexB)
    {
        List<(int Offset, int Length)> units = AnnexB.Units(annexB);
        byte[]? sps = null;
        var pps = new List<byte[]>();
        var kept = new List<(int Offset, int Length)>();
        bool idr = false;
        foreach ((int offset, int length) in units)
        {
            ReadOnlySpan<byte> unit = annexB.Slice(offset, length);
            int type = unit[0] & 0x1F;
            if ((unit[0] & 0x80) != 0)
            {
                return new PackedPicture(null, false, "the encoder made a unit with its forbidden bit set");
            }

            if (type == Sps)
            {
                sps = unit.ToArray();
            }
            else if (type == Pps)
            {
                pps.Add(unit.ToArray());
            }
            else if (rules.UnitTypes.Contains(type) && !(type == Sei && length > rules.MaxSeiBytes))
            {
                kept.Add((offset, length));
                idr |= type == Idr;
            }
        }

        if (kept.Count == 0)
        {
            return new PackedPicture(null, false, "the encoder made a picture with nothing to decode");
        }

        bool changed = (sps is not null && (_sps is null || !sps.AsSpan().SequenceEqual(_sps)))
            || (pps.Count > 0 && (pps.Count != _pps.Count || pps.Where((set, i) => !set.AsSpan().SequenceEqual(_pps[i])).Any()));
        if (!idr && changed)
        {
            // New parameter sets on a picture that is not a keyframe: a decoder could not follow them, since they travel only on keyframes.
            return new PackedPicture(null, false, "the encoder changed its parameter sets between keyframes", NeedsKeyframe: true);
        }

        if (sps is not null)
        {
            _sps = sps;
        }

        if (pps.Count > 0)
        {
            _pps = pps;
        }

        byte[]? description = null;
        if (idr)
        {
            if (_sps is null || _pps.Count == 0)
            {
                return new PackedPicture(null, true, "the encoder made a keyframe with no parameter sets to describe it");
            }

            description = Description(_sps, _pps, rules, out string? why);
            if (description is null)
            {
                return new PackedPicture(null, true, why);
            }
        }

        int unitBytes = kept.Sum(u => 4 + u.Length);
        int descriptionLength = description?.Length ?? 0;
        byte[] payload = new byte[4 + descriptionLength + unitBytes];
        payload[0] = (byte)rules.PayloadVersion;
        payload[1] = description is null ? (byte)0 : (byte)1;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2), (ushort)descriptionLength);
        description?.CopyTo(payload, 4);
        int at = 4 + descriptionLength;
        foreach ((int offset, int length) in kept)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(at), (uint)length);
            annexB.Slice(offset, length).CopyTo(payload.AsSpan(at + 4));
            at += 4 + length;
        }

        string? problem = VideoPayloadCheck.Problem(payload, idr, rules);
        return problem is null ? new PackedPicture(payload, idr, null) : new PackedPicture(null, idr, "the relay would refuse the picture: " + problem);
    }

    /// <summary>
    /// The avcC record (ISO/IEC 14496-15) for one sequence parameter set and its picture parameter sets: four-byte unit lengths, and the
    /// extension a high profile's record carries, read from the sequence parameter set; null with why when they cannot make one.
    /// </summary>
    internal static byte[]? Description(byte[] sps, List<byte[]> pps, VideoRules rules, out string? why)
    {
        why = null;
        if (sps.Length < 4 || sps.Length > ushort.MaxValue || pps.Count is < 1 or > 4 || pps.Any(set => set.Length is < 2 or > ushort.MaxValue))
        {
            why = "the encoder's parameter sets cannot be described";
            return null;
        }

        SequenceParameters? parameters = SequenceParameters.Read(sps);
        if (parameters is null || parameters.LumaDepthMinus8 > 7 || parameters.ChromaDepthMinus8 > 7)
        {
            why = "the encoder's sequence parameter set cannot be read";
            return null;
        }

        bool extension = rules.AvccExtensionProfiles.Contains(sps[1]);
        using var record = new MemoryStream();
        record.Write([1, sps[1], sps[2], sps[3], 0xFF, 0xE1]);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)sps.Length);
        record.Write(length);
        record.Write(sps);
        record.WriteByte((byte)pps.Count);
        foreach (byte[] set in pps)
        {
            BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)set.Length);
            record.Write(length);
            record.Write(set);
        }

        if (extension)
        {
            record.Write([(byte)(0xFC | parameters.ChromaFormat), (byte)(0xF8 | parameters.LumaDepthMinus8), (byte)(0xF8 | parameters.ChromaDepthMinus8), 0]);
        }

        return record.ToArray();
    }
}

/// <summary>H.264's byte stream format (Annex B): the units between start codes, with the zero bytes before each code taken off.</summary>
public static class AnnexB
{
    /// <summary>Where each unit starts and how long it is, its start code excluded; an empty unit is left out.</summary>
    public static List<(int Offset, int Length)> Units(ReadOnlySpan<byte> stream)
    {
        var starts = new List<int>();
        for (int i = 0; i + 2 < stream.Length; i++)
        {
            if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1)
            {
                starts.Add(i + 3);
                i += 2;
            }
        }

        var units = new List<(int, int)>();
        for (int k = 0; k < starts.Count; k++)
        {
            // A unit never ends in a zero byte (H.264 7.4.1), so zeros before the next code are that code's, or trailing padding.
            int end = k + 1 < starts.Count ? starts[k + 1] - 3 : stream.Length;
            while (end > starts[k] && stream[end - 1] == 0)
            {
                end--;
            }

            if (end > starts[k])
            {
                units.Add((starts[k], end - starts[k]));
            }
        }

        return units;
    }
}

/// <summary>What a sequence parameter set says, as far as the picture's size (H.264's seq_parameter_set_data): the part a decoder allocates for.</summary>
internal sealed record SequenceParameters(int Profile, int Level, int ChromaFormat, int LumaDepthMinus8, int ChromaDepthMinus8, int WidthMacroblocks, int HeightMacroblocks)
{
    // The profiles whose sequence parameter set carries the chroma format, the bit depths and the scaling matrices.
    private static readonly int[] _withChroma = [100, 110, 122, 244, 44, 83, 86, 118, 128, 138, 139, 134, 135];

    /// <summary>The set read from its unit (its one-byte header first), or null when it is malformed or ends early.</summary>
    public static SequenceParameters? Read(ReadOnlySpan<byte> unit)
    {
        if (unit.Length < 4)
        {
            return null;
        }

        var bits = new BitReader(Rbsp(unit[1..]));
        try
        {
            int profile = bits.Bits(8);
            _ = bits.Bits(8);
            int level = bits.Bits(8);
            _ = bits.Exp();
            int chroma = 1, luma = 0, chromaDepth = 0;
            if (_withChroma.Contains(profile))
            {
                chroma = bits.Exp();
                if (chroma > 3)
                {
                    return null;
                }

                if (chroma == 3)
                {
                    _ = bits.Bits(1);
                }

                luma = bits.Exp();
                chromaDepth = bits.Exp();
                _ = bits.Bits(1);
                if (bits.Bits(1) == 1)
                {
                    for (int list = 0; list < (chroma == 3 ? 12 : 8); list++)
                    {
                        if (bits.Bits(1) == 1)
                        {
                            SkipScalingList(bits, list < 6 ? 16 : 64);
                        }
                    }
                }
            }

            _ = bits.Exp();
            int orderType = bits.Exp();
            if (orderType == 0)
            {
                _ = bits.Exp();
            }
            else if (orderType == 1)
            {
                _ = bits.Bits(1);
                _ = bits.SignedExp();
                _ = bits.SignedExp();
                int cycle = bits.Exp();
                if (cycle > 255)
                {
                    return null;
                }

                for (int i = 0; i < cycle; i++)
                {
                    _ = bits.SignedExp();
                }
            }
            else if (orderType != 2)
            {
                return null;
            }

            _ = bits.Exp();
            _ = bits.Bits(1);
            long width = (long)bits.Exp() + 1, heightUnits = (long)bits.Exp() + 1;
            int framesOnly = bits.Bits(1);
            long height = heightUnits * (2 - framesOnly);
            return width > int.MaxValue || height > int.MaxValue ? null : new SequenceParameters(profile, level, chroma, luma, chromaDepth, (int)width, (int)height);
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    private static void SkipScalingList(BitReader bits, int size)
    {
        int last = 8, next = 8;
        for (int i = 0; i < size; i++)
        {
            if (next != 0)
            {
                next = (last + bits.SignedExp() + 256) % 256;
            }

            last = next == 0 ? last : next;
        }
    }

    // The payload with each emulation prevention byte taken out: 00 00 03 reads as 00 00.
    private static byte[] Rbsp(ReadOnlySpan<byte> unit)
    {
        var bytes = new List<byte>(unit.Length);
        int zeros = 0;
        foreach (byte value in unit)
        {
            if (zeros >= 2 && value == 3)
            {
                zeros = 0;
                continue;
            }

            bytes.Add(value);
            zeros = value == 0 ? zeros + 1 : 0;
        }

        return [.. bytes];
    }

    private sealed class BitReader(byte[] bytes)
    {
        private long _position;

        public int Bits(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                long index = _position >> 3;
                if (index >= bytes.Length)
                {
                    throw new EndOfStreamException();
                }

                value = (value << 1) | ((bytes[index] >> (7 - (int)(_position & 7))) & 1);
                _position++;
            }

            return value;
        }

        // An unsigned Exp-Golomb value; more than 31 leading zeros is no value an encoder writes.
        public int Exp()
        {
            int zeros = 0;
            while (Bits(1) == 0)
            {
                if (++zeros > 31)
                {
                    throw new EndOfStreamException();
                }
            }

            return zeros == 0 ? 0 : (int)Math.Min(int.MaxValue, (1L << zeros) - 1 + Bits(zeros));
        }

        public int SignedExp()
        {
            long code = Exp();
            return (int)(code % 2 == 1 ? (code + 1) / 2 : -(code / 2));
        }
    }
}

/// <summary>
/// The relay's own check of a live video payload, made here before a picture is sent (ADR-0089 decision 5), from the copy's rules: the
/// header, the avcC description walked to its last byte (four-byte lengths, one sequence parameter set agreeing with the record, one to
/// four picture parameter sets, nothing after them but a high profile's extension, a picture no larger than the copy's level allows), and
/// every unit (a type the copy allows, a supplemental message within its limit, an IDR picture exactly when it is a keyframe).
/// </summary>
public static class VideoPayloadCheck
{
    /// <summary>Why the relay would refuse <paramref name="payload"/>, or null when it would take it.</summary>
    public static string? Problem(ReadOnlySpan<byte> payload, bool isKeyframe, VideoRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (payload.Length < 4)
        {
            return "shorter than its own header";
        }

        if (payload[0] != rules.PayloadVersion)
        {
            return $"payload version {payload[0]}";
        }

        if ((payload[1] & ~1) != 0)
        {
            return "unknown flags";
        }

        bool described = (payload[1] & 1) == 1;
        int descriptionLength = BinaryPrimitives.ReadUInt16BigEndian(payload[2..]);
        if (!described && descriptionLength != 0)
        {
            return "a description length with no description";
        }

        if (descriptionLength > rules.MaxDescriptionBytes)
        {
            return $"a description of {descriptionLength} bytes";
        }

        if (isKeyframe && !described)
        {
            return "a keyframe without its description";
        }

        if (4 + descriptionLength > payload.Length)
        {
            return "the description runs past the payload";
        }

        if (described && DescriptionProblem(payload.Slice(4, descriptionLength), rules) is { } badDescription)
        {
            return badDescription;
        }

        ReadOnlySpan<byte> units = payload[(4 + descriptionLength)..];
        if (units.IsEmpty)
        {
            return "no picture";
        }

        bool idr = false;
        int at = 0;
        while (at < units.Length)
        {
            if (at + 4 > units.Length)
            {
                return "a unit length runs past the payload";
            }

            uint length = BinaryPrimitives.ReadUInt32BigEndian(units[at..]);
            if (length == 0)
            {
                return "an empty unit";
            }

            if (length > (uint)(units.Length - at - 4))
            {
                return "a unit runs past the payload";
            }

            byte header = units[at + 4];
            int type = header & 0x1F;
            if ((header & 0x80) != 0)
            {
                return "a unit with its forbidden bit set";
            }

            if (!rules.UnitTypes.Contains(type))
            {
                return $"unit type {type}";
            }

            if (type == 6 && length > rules.MaxSeiBytes)
            {
                return $"a supplemental message of {length} bytes";
            }

            idr |= type == 5;
            at += 4 + (int)length;
        }

        return isKeyframe == idr ? null : isKeyframe ? "a keyframe with no IDR picture" : "an IDR picture not marked as a keyframe";
    }

    private static string? DescriptionProblem(ReadOnlySpan<byte> record, VideoRules rules)
    {
        if (record.Length < 7 || record[0] != 1)
        {
            return "not an avcC description";
        }

        int profile = record[1], level = record[3];
        if (!rules.Profiles.Contains(profile))
        {
            return $"H.264 profile {profile}";
        }

        if (level > rules.MaxLevelIdc)
        {
            return $"H.264 level {level}";
        }

        if (record[4] != 0xFF)
        {
            return "units not framed with four-byte lengths";
        }

        if (record[5] != 0xE1)
        {
            return "not exactly one sequence parameter set";
        }

        int at = 6;
        if (ParameterSet(record, ref at, 7) is not { } sps)
        {
            return "a malformed sequence parameter set";
        }

        if (at >= record.Length)
        {
            return "the description ends early";
        }

        int pictureSets = record[at++];
        if (pictureSets is < 1 or > 4)
        {
            return "not one to four picture parameter sets";
        }

        for (int i = 0; i < pictureSets; i++)
        {
            if (ParameterSet(record, ref at, 8) is null)
            {
                return "a malformed picture parameter set";
            }
        }

        ReadOnlySpan<byte> rest = record[at..];
        bool extension = rest.Length == 4 && rules.AvccExtensionProfiles.Contains(profile) && (rest[0] & 0xFC) == 0xFC && (rest[1] & 0xF8) == 0xF8 && (rest[2] & 0xF8) == 0xF8 && rest[3] == 0;
        if (!rest.IsEmpty && !extension)
        {
            return "bytes after the parameter sets that are not the avcC's extension";
        }

        SequenceParameters? parameters = SequenceParameters.Read(sps);
        if (parameters is null)
        {
            return "a sequence parameter set that cannot be read";
        }

        if (parameters.Profile != profile || parameters.Level != level)
        {
            return "the sequence parameter set disagrees with its description";
        }

        return parameters.WidthMacroblocks > rules.MaxSideMacroblocks || parameters.HeightMacroblocks > rules.MaxSideMacroblocks
            || (long)parameters.WidthMacroblocks * parameters.HeightMacroblocks > rules.MaxFrameMacroblocks
            ? "a picture larger than the copy's level allows"
            : null;
    }

    // A parameter set of the type expected, its two-byte length first; null when it runs past the record or is of another type.
    private static byte[]? ParameterSet(ReadOnlySpan<byte> record, ref int at, int type)
    {
        if (at + 2 > record.Length)
        {
            return null;
        }

        int length = BinaryPrimitives.ReadUInt16BigEndian(record[at..]);
        at += 2;
        if (length < 2 || at + length > record.Length)
        {
            return null;
        }

        ReadOnlySpan<byte> unit = record.Slice(at, length);
        at += length;
        return (unit[0] & 0x80) != 0 || (unit[0] & 0x1F) != type ? null : unit.ToArray();
    }
}
