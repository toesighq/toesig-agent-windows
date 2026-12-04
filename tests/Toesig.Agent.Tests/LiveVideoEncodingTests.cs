using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S12-AC1) What live video sends, as the relay checks it (ADR-0070, as the macOS agent's): its payload rules read from the schema
/// copy's frame description, which the protocol package exports from the constants of the relay's own check, and each picture in the
/// envelope as live video, under its larger limit. No display is captured here.
/// </summary>
internal static class LiveVideoEncodingTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");

    public static void Run(Harness h)
    {
        Rules(h);
        Envelope(h);
    }

    private static void Rules(Harness h)
    {
        h.Section("live video's rules are the schema copy's, read whole or refused (W35-S12-AC1)");

        using JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Repository.Root(), "protocol", "schema.json")));
        JsonElement frame = file.RootElement.GetProperty("$frame");
        JsonElement video = frame.GetProperty("video");
        VideoRules rules = ProtocolSchema.Embedded.Video;
        static int[] List(JsonElement parent, string name) => [.. parent.GetProperty(name).EnumerateArray().Select(item => item.GetInt32())];
        h.Expect(
            rules.PayloadVersion == video.GetProperty("payloadVersion").GetInt32()
            && rules.MaxDescriptionBytes == video.GetProperty("maxDescriptionBytes").GetInt32()
            && rules.MaxLevelIdc == video.GetProperty("maxLevelIdc").GetInt32()
            && rules.MaxFrameMacroblocks == video.GetProperty("maxFrameMacroblocks").GetInt32()
            && rules.MaxSideMacroblocks == video.GetProperty("maxSideMacroblocks").GetInt32()
            && rules.MaxSeiBytes == video.GetProperty("maxSeiBytes").GetInt32()
            && rules.MaxWidthPx == video.GetProperty("maxWidthPx").GetInt32()
            && rules.MaxFps == video.GetProperty("maxFps").GetInt32()
            && rules.MaxBitsPerSecond == video.GetProperty("maxBitsPerSecond").GetInt32(),
            "every limit is the copy's, read apart from the agent's own reading");
        h.Expect(
            rules.UnitTypes.SequenceEqual(List(video, "unitTypes")) && rules.Profiles.SequenceEqual(List(video, "profiles")) && rules.AvccExtensionProfiles.SequenceEqual(List(video, "avccExtensionProfiles")),
            "and so is every list: the unit types a picture may carry, the profiles and those whose description has its extension");
        h.Expect(
            ProtocolSchema.Embedded.MaxVideoPayloadBytes == frame.GetProperty("maxVideoPayloadBytes").GetInt32()
            && ProtocolSchema.Embedded.StreamKinds.Count == frame.GetProperty("streamKinds").EnumerateObject().Count()
            && frame.GetProperty("streamKinds").EnumerateObject().All(kind => ProtocolSchema.Embedded.StreamKinds.TryGetValue(kind.Name, out byte value) && value == kind.Value.GetInt32()),
            "and the video limit and each stream's byte");
        h.Expect(
            rules.MaxWidthPx == Core.Video.LiveVideoController.WidestPixels && rules.MaxFps == Core.Video.LiveVideoController.MostFramesPerSecond && rules.MaxBitsPerSecond == Core.Video.LiveVideoController.MostBitsPerSecond,
            "the controller's own bounds are the copy's: 3,840 pixels, 15 frames and 2,000,000 bits a second");

        (string Change, string Because)[] breaks =
        [
            ("delete:video", "no payload rules"),
            ("delete:streamKinds", "no stream kinds"),
            ("delete:maxVideoPayloadBytes", "no video limit"),
            ("delete:video.unitTypes", "no unit types"),
            ("set:video.unitTypes=[1, 5, 32]", "a unit type past 31"),
            ("set:video.unitTypes=[1, 5, 5]", "a unit type twice"),
            ("set:video.unitTypes=[]", "no unit type at all"),
            ("set:video.profiles=[66, \"77\"]", "a profile written as text"),
            ("set:video.maxDescriptionBytes=65536", "a description longer than two bytes can say"),
            ("set:video.payloadVersion=256", "a version past a byte"),
            ("set:video.maxSeiBytes=0", "a supplemental message limit of nothing"),
            ("set:video.maxFps=1.5", "a frame rate that is not whole"),
            ("set:streamKinds={\"screen\": 0}", "no video stream"),
            ("set:streamKinds={\"screen\": 0, \"video\": 0}", "two streams with one byte"),
            ("set:streamKinds={\"screen\": 0, \"video\": 300}", "a stream byte past 255"),
        ];
        string[] loaded = [.. breaks.Where(b => !Refused(Planted(b.Change))).Select(b => b.Because)];
        h.Expect(loaded.Length == 0, loaded.Length == 0 ? $"a copy whose frame description lacks a rule or breaks one refuses to load, never half read ({breaks.Length} breaks)" : "loaded with: " + string.Join(", ", loaded));
        h.Expect(!Refused(Planted("set:video.extra=1")), "while a rule the agent does not use yet is left alone, as a newer relay's extra field is");
    }

    private static void Envelope(Harness h)
    {
        h.Section("a live video picture goes in the envelope as live video, under its larger limit (W35-S12-AC1)");

        var held = new HeldMembership(Guid.Parse("11223344-5566-4778-8899-aabbccddeeff"));
        var identity = new FrameIdentity(_tenant, _device, held);
        byte[] payload = Encoding.ASCII.GetBytes("picture");
        byte video = ProtocolSchema.Embedded.StreamKinds["video"], screen = ProtocolSchema.Embedded.StreamKinds["screen"];
        byte[] frame = FrameEnvelope.Encode(FrameKind.Video, identity, 0, 7, 1_700_000_000_000, true, 0, payload) ?? [];
        h.Expect(frame.Length == 76 + payload.Length && frame[73] == video && video == 3, "the stream's byte is the copy's for video, 3");
        h.Expect(frame[6] == 1 && frame[7] == 0 && frame[72] == 0 && BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(8)) == 7u, "with its keyframe flag, the main display, no change score and its own sequence, as the Mac sends it");
        h.Equal(FrameEnvelope.Encode(identity, 0, 7, 1_700_000_000_000, true, 0, payload)![73], screen, "while a still still says the screen");

        int limit = FrameEnvelope.MaximumPayloadBytesFor(FrameKind.Video);
        h.Equal(limit, 1_048_576, "live video's limit is the copy's 1 MiB");
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, false, 0, new byte[limit]) is not null, "a picture of exactly the limit goes");
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, false, 0, new byte[limit + 1]) is null, "one byte more is refused here, never sent to be refused by the relay");
        h.Expect(FrameEnvelope.Encode(FrameKind.Screen, identity, 0, 0, 0, false, 0, new byte[FrameEnvelope.MaximumPayloadBytes + 1]) is null, "and a still is held to its own limit, not live video's");
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, false, 0, []) is null, "an empty picture is never a frame");
        held.Release();
        h.Expect(FrameEnvelope.Encode(FrameKind.Video, identity, 0, 0, 0, true, 0, payload) is null, "and once its membership is released, no picture is made under it");
    }

    // The copy with one change to its frame description: "delete:a.b" removes a rule, "set:a.b=json" gives it a value.
    private static byte[] Planted(string change)
    {
        JsonNode copy = JsonNode.Parse(ProtocolSchema.EmbeddedBytes())!;
        JsonObject frame = copy["$frame"]!.AsObject();
        string[] parts = change.Split(':', 2);
        string[] assignment = parts[1].Split('=', 2);
        string[] path = assignment[0].Split('.');
        JsonObject parent = path.Length == 1 ? frame : frame[path[0]]!.AsObject();
        if (parts[0] == "delete")
        {
            _ = parent.Remove(path[^1]);
        }
        else
        {
            parent[path[^1]] = JsonNode.Parse(assignment[1]);
        }

        return Encoding.UTF8.GetBytes(copy.ToJsonString());
    }

    private static bool Refused(byte[] schema)
    {
        try
        {
            _ = ProtocolSchema.Load(schema);
            return false;
        }
        catch (SchemaLoadException)
        {
            return true;
        }
    }
}
