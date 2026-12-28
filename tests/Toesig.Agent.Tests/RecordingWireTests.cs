using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W59-S2-AC1) @ac(W59-S2-AC3) A recording's messages and chunks as protocol 1.19 says them (ADR-0111), byte for byte as the protocol
/// package's own encoder wrote them and as the macOS agent's tests hold them: an order outside the contract's bounds refused by the schema
/// copy, and what is taken held to its ceilings once more.
/// </summary>
internal static class RecordingWireTests
{
    // Printed by the protocol package's encodeRecordingChunk on 2026-12-27 from the same three pictures.
    private const string Three = "010000030f3a7c559d1e4b2a8c461f2e3d4c5b6afffb6e140100001c0101001101640033ffe100042764003301000228ee00000003658884"
        + "fffb6e780000000b0100000000000003419a02000111700000000b0100000000000003419a02";

    public static void Run(Harness h)
    {
        Chunks(h);
        Orders(h);
        Told(h);
    }

    private static ChunkPicture Picture(int at, bool isKeyframe, byte[] payload) => new(at, isKeyframe, payload.Length, into => payload.CopyTo(into));

    private static void Chunks(Harness h)
    {
        h.Section("a chunk of a recording, byte for byte as the protocol package writes it (W59-S2-AC3)");

        ProtocolSchema schema = ProtocolSchema.Embedded;
        h.Equal(schema.ProtocolVersion, "1.20", "the schema copy is protocol 1.20's, which has everything 1.19 said of a recording");
        h.Equal(schema.StreamKinds["recordedVideo"], (byte)5, "a recording's stream is kind 5");
        h.Equal(schema.Recording, new RecordingRules("screenRecording", 1, 20, 8, 131_072, 600, 2), "its constants are the contract's: chunks of about 128 KB, two on their way");
        h.Equal(schema.MaxVideoPayloadBytes, 1_048_576, "with the screen video's cap of 1 MiB");

        byte[] keyframe = Convert.FromHexString("0101001101640033ffe100042764003301000228ee00000003658884"), delta = Convert.FromHexString("0100000000000003419a02");
        byte[]? three = RecordingChunk.Encode(RecordingOrders.Recording, last: false, [Picture(-299_500, true, keyframe), Picture(-299_400, false, delta), Picture(70_000, false, delta)]);
        h.Equal(Convert.ToHexStringLower(three ?? []), Three, "three pictures, two of them from before the flag, are the protocol's own bytes");
        h.Equal(Convert.ToHexStringLower(RecordingChunk.Encode(RecordingOrders.Recording, last: true, []) ?? []), "010100000f3a7c559d1e4b2a8c461f2e3d4c5b6a", "and so is a last one with nothing left to bring");
        h.Expect(RecordingChunk.Encode(RecordingOrders.Recording, last: false, []) is null, "one that says nothing is not made");
        h.Expect(RecordingChunk.Encode(RecordingOrders.Recording, last: false, [.. Enumerable.Range(0, 601).Select(i => Picture(i, false, delta))]) is null, "nor one of more than 600 pictures");
        h.Equal(RecordingChunk.Encode(RecordingOrders.Recording, last: false, [Picture(0, true, new byte[RecordingChunk.LargestPicture])])?.Length, 1_048_576, "the largest picture fills one message exactly");
        h.Expect(RecordingChunk.Encode(RecordingOrders.Recording, last: false, [Picture(0, true, new byte[RecordingChunk.LargestPicture + 1])]) is null, "and a byte more is not sent");
    }

    private static void Orders(Harness h)
    {
        h.Section("an order outside the contract's bounds is refused whole, and what is taken is held to its ceilings (W59-S2-AC1)");

        static bool Taken(string order) => InboundMessages.ForThisAgent().Accept(order) is AcceptedMessage;

        h.Expect(Taken(RecordingOrders.Keep()), "the order the server sends is read");
        foreach ((string what, string order) in new[]
        {
            ("longer than five minutes", RecordingOrders.Keep(keepSeconds: 301)), ("wider than 1920", RecordingOrders.Keep(maxWidth: 1921)),
            ("faster than 10 a second", RecordingOrders.Keep(maxFps: 11)), ("denser than 800 kbps", RecordingOrders.Keep(maxBits: 800_001)),
            ("more than 32 MB", RecordingOrders.Keep(maxKeptBytes: 33_554_433)), ("a keyframe every 0 seconds", RecordingOrders.Keep(keyframeSeconds: 0)),
            ("for a membership that is not a UUID", RecordingOrders.Keep("m1")),
        })
        {
            h.Expect(!Taken(order), $"an order to keep {what} is refused");
        }

        var limits = new RecordingLimits(7_680, 60, 50_000_000, 600);
        h.Equal(new RecordingKeep(RecordingOrders.Membership, 3_600, 1 << 30, limits).Held(), new RecordingKeep(RecordingOrders.Membership, 300, 33_554_432, new RecordingLimits(1920, 10, 800_000, 60)), "and whatever an order asked, no more is held, for longer, larger or faster than the contract allows");
        h.Equal(RecordingWire.Keep(RecorderRig.Read(RecordingOrders.Keep())), new RecordingKeep(RecordingOrders.Membership, 300, 33_554_432, new RecordingLimits(1920, 10, 800_000, 10)), "the order is read as it was written");

        h.Equal(RecordingWire.Start(RecorderRig.Read(RecordingOrders.Start(elapsedMs: 200, fromMs: -290_000, endMs: 4_000, firstSequence: 4_294_967_295))), new RecordingStart(RecordingOrders.Membership, RecordingOrders.Recording, 200, -290_000, 4_000, uint.MaxValue, 3600), "a start says how long ago the flag was, what is stored, where it ended and the first number");
        h.Expect(RecordingWire.Start(RecorderRig.Read(RecordingOrders.Start())) is { FromMs: null, EndMs: null, FirstSequence: 0 }, "and one without the first two leaves them out");
        foreach ((string what, string order) in new[]
        {
            ("null for fromMs", RecordingOrders.Start(extra: ",\"fromMs\":null")), ("a flag still to come", RecordingOrders.Start(elapsedMs: -1)),
            ("more than an hour", RecordingOrders.Start(maxSeconds: 3601)), ("a recording that is not a UUID", RecordingOrders.Start("r1")),
            ("no firstSequence", RecordingOrders.Start(firstSequence: null)), ("an end before the flag", RecordingOrders.Start(endMs: -1)),
            ("null for endMs", RecordingOrders.Start(extra: ",\"endMs\":null")), ("a number before 0", RecordingOrders.Start(firstSequence: -1)),
            ("a number the envelope cannot hold", RecordingOrders.Start(firstSequence: 4_294_967_296)),
        })
        {
            h.Expect(!Taken(order), $"a start with {what} is refused");
        }

        h.Equal(RecordingWire.Stop(RecorderRig.Read(RecordingOrders.Stop(endMs: 7, reason: "TIME_LIMIT"))), new RecordingStop(RecordingOrders.Membership, RecordingOrders.Recording, 7, "TIME_LIMIT"), "a stop is read");
        h.Expect(!Taken(RecordingOrders.Stop(reason: "BORED")) && !Taken(RecordingOrders.Stop(endMs: -1)), "one for a reason nobody named is refused, and one that ends before the flag");
        h.Equal(RecordingWire.Ack(RecorderRig.Read(RecordingOrders.Ack(null, 7))), new RecordingAck(RecordingOrders.Recording, 7, null), "an acknowledgement is read, and with nothing stored yet it names no keyframe");
        h.Equal(RecordingWire.Ack(RecorderRig.Read(RecordingOrders.Ack(null, 7, -290_000)))?.FromMs, -290_000L, "and one from before the flag otherwise");
        h.Expect(!Taken(RecordingOrders.Ack(null, -1)) && !Taken(RecordingOrders.Ack(null, 7, extra: ",\"fromMs\":null")), "one of nothing is refused, and one with null for it");
    }

    private static void Told(Harness h)
    {
        h.Section("what a teacher is told when the video cannot be made (W59-S2-AC6)");

        Guid tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455"), device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");
        string words = "the encoder" + (char)7 + " failed" + (char)0x202E + " here" + new string('x', 300);
        byte[] flagged = RecordingWire.Failed(tenant, device, RecordingOrders.Membership, RecordingOrders.Recording, words), bare = RecordingWire.Failed(tenant, device, RecordingOrders.Membership, null, words);
        h.Expect(RecordingWire.Problem(flagged) is null && RecordingWire.Problem(bare) is null, "recordingFailed meets the schema copy, with the recording and without one");
        using JsonDocument read = JsonDocument.Parse(bare);
        h.Expect(!read.RootElement.TryGetProperty("recordingId", out _), "which is left out, rather than null, where nothing was flagged");
        string detail = read.RootElement.GetProperty("detail").GetString()!;
        h.Expect(detail.StartsWith("the encoder failed here", StringComparison.Ordinal) && detail.Length == 200, "its words are without control characters, and at most 200");
        h.Equal(RecordingWire.Plain(new string('y', 199) + char.ConvertFromUtf32(0x1F600)).Length, 199, "with no character parted at the end");

        var membership = new HeldMembership(RecordingOrders.Membership);
        var identity = new FrameIdentity(tenant, device, membership);
        byte[] envelope = FrameEnvelope.Encode(FrameKind.Recording, identity, 0, 100_000, 0, isKeyframe: true, 0, new byte[300_000])!;
        h.Equal(envelope[73], (byte)5, "a chunk travels in the frame envelope as stream 5, under the video's larger limit");
    }
}
