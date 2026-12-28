using System.Text.Json;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Core.Protocol;

/// <summary>
/// The protocol schema the agent validates against (ADR-0077): <c>protocol/schema.json</c>, the copy the refresh wrote, embedded in
/// this assembly byte for byte. Every message's schema is compiled at load, and a schema this validator does not fully understand
/// refuses to load rather than being half understood.
/// </summary>
public sealed class ProtocolSchema
{
    private const string ResourceName = "Toesig.Agent.Core.Protocol.schema.json";

    private static readonly Lazy<ProtocolSchema> _embedded = new(() => Load(EmbeddedBytes()));

    private ProtocolSchema(Dictionary<string, SchemaNode> messages, string protocolVersion, int headerBytes, int maxPayloadBytes, Dictionary<string, byte> streamKinds, int maxVideoPayloadBytes, VideoRules video, RecordingRules recording)
    {
        Messages = messages;
        ProtocolVersion = protocolVersion;
        HeaderBytes = headerBytes;
        MaxPayloadBytes = maxPayloadBytes;
        StreamKinds = streamKinds;
        MaxVideoPayloadBytes = maxVideoPayloadBytes;
        Video = video;
        Recording = recording;
    }

    /// <summary>The copy this build carries.</summary>
    public static ProtocolSchema Embedded => _embedded.Value;

    /// <summary>Each message's schema, by the name the protocol package gives it (AgentHello, AdmitDirective and so on).</summary>
    public IReadOnlyDictionary<string, SchemaNode> Messages { get; }

    public string ProtocolVersion { get; }

    public int HeaderBytes { get; }

    public int MaxPayloadBytes { get; }

    /// <summary>The byte at the header's offset 73 for each stream a frame may carry (screen, camera, audio, video), from the copy.</summary>
    public IReadOnlyDictionary<string, byte> StreamKinds { get; }

    /// <summary>The largest payload a live video frame may carry, larger than a picture's.</summary>
    public int MaxVideoPayloadBytes { get; }

    /// <summary>Live video's payload, as the relay checks it before any decoder sees it (W35-S12).</summary>
    public VideoRules Video { get; }

    /// <summary>A recording's constants (W59-S2): its capability's word and the shape of its chunks.</summary>
    public RecordingRules Recording { get; }

    /// <summary>The embedded copy's bytes, exactly as the refresh wrote them.</summary>
    public static byte[] EmbeddedBytes()
    {
        using Stream stream = typeof(ProtocolSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new SchemaLoadException($"the protocol schema is not embedded as {ResourceName}");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Compiles a schema document: every message, and the frame constants beside them.</summary>
    public static ProtocolSchema Load(ReadOnlyMemory<byte> utf8)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException error)
        {
            throw new SchemaLoadException("the protocol schema is not JSON, or repeats a property", error);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new SchemaLoadException("the protocol schema is not an object of messages");
            }

            var messages = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
            JsonElement? frame = null;
            foreach (JsonProperty message in root.EnumerateObject())
            {
                if (message.Name == "$frame")
                {
                    frame = message.Value;
                }
                else
                {
                    messages[message.Name] = SchemaNode.Compile(message.Value, $"/{message.Name}");
                }
            }

            if (frame is not { ValueKind: JsonValueKind.Object } f
                || !f.TryGetProperty("protocolVersion", out JsonElement version) || version.ValueKind != JsonValueKind.String
                || !f.TryGetProperty("headerBytes", out JsonElement header) || !header.TryGetInt32(out int headerBytes)
                || !f.TryGetProperty("maxPayloadBytes", out JsonElement payload) || !payload.TryGetInt32(out int maxPayloadBytes))
            {
                throw new SchemaLoadException("the protocol schema's $frame does not give the protocol version, header size and payload limit");
            }

            return new ProtocolSchema(messages, version.GetString()!, headerBytes, maxPayloadBytes, StreamKindsOf(f), Whole(f, "maxVideoPayloadBytes", 1, int.MaxValue), VideoOf(f), RecordingOf(f));
        }
    }

    // Each stream's byte: a name and a value from 0 to 255, no value twice, and the screen and video among them, which this agent sends.
    private static Dictionary<string, byte> StreamKindsOf(JsonElement frame)
    {
        if (!frame.TryGetProperty("streamKinds", out JsonElement kinds) || kinds.ValueKind != JsonValueKind.Object)
        {
            throw new SchemaLoadException("the protocol schema's $frame does not give the stream kinds");
        }

        var named = new Dictionary<string, byte>(StringComparer.Ordinal);
        foreach (JsonProperty kind in kinds.EnumerateObject())
        {
            if (!WholeNumber(kind.Value, out int value) || value is < 0 or > 255 || named.ContainsValue((byte)value))
            {
                throw new SchemaLoadException($"the protocol schema's stream kind {kind.Name} is not a byte of its own");
            }

            named[kind.Name] = (byte)value;
        }

        if (!named.ContainsKey("screen") || !named.ContainsKey("video"))
        {
            throw new SchemaLoadException("the protocol schema's stream kinds do not name the screen and video");
        }

        return named;
    }

    // Live video's payload rules, every one present and in range, or the schema does not load.
    private static VideoRules VideoOf(JsonElement frame)
    {
        if (!frame.TryGetProperty("video", out JsonElement video) || video.ValueKind != JsonValueKind.Object)
        {
            throw new SchemaLoadException("the protocol schema's $frame does not give live video's payload rules");
        }

        return new VideoRules(
            Whole(video, "payloadVersion", 0, 255),
            Whole(video, "maxDescriptionBytes", 1, ushort.MaxValue),
            Wholes(video, "unitTypes", 0, 31),
            Wholes(video, "profiles", 1, 255),
            Wholes(video, "avccExtensionProfiles", 1, 255),
            Whole(video, "maxLevelIdc", 1, 255),
            Whole(video, "maxFrameMacroblocks", 1, int.MaxValue),
            Whole(video, "maxSideMacroblocks", 1, int.MaxValue),
            Whole(video, "maxSeiBytes", 1, int.MaxValue),
            Whole(video, "maxWidthPx", 1, int.MaxValue),
            Whole(video, "maxFps", 1, int.MaxValue),
            Whole(video, "maxBitsPerSecond", 1, int.MaxValue));
    }

    // A recording's constants, every one present and in range, or the schema does not load.
    private static RecordingRules RecordingOf(JsonElement frame)
    {
        if (!frame.TryGetProperty("recording", out JsonElement recording) || recording.ValueKind != JsonValueKind.Object
            || !recording.TryGetProperty("capability", out JsonElement capability) || capability.ValueKind != JsonValueKind.String)
        {
            throw new SchemaLoadException("the protocol schema's $frame does not give a recording's constants");
        }

        return new RecordingRules(
            capability.GetString()!,
            Whole(recording, "payloadVersion", 0, 255),
            Whole(recording, "chunkHeaderBytes", 20, 20),
            Whole(recording, "recordedFrameHeaderBytes", 8, 8),
            Whole(recording, "chunkTargetBytes", 1, int.MaxValue),
            Whole(recording, "maxFramesPerChunk", 1, ushort.MaxValue),
            Whole(recording, "unackedChunks", 1, 16));
    }

    private static int Whole(JsonElement parent, string name, int least, int most) =>
        parent.TryGetProperty(name, out JsonElement value) && WholeNumber(value, out int number) && number >= least && number <= most
            ? number
            : throw new SchemaLoadException($"the protocol schema's {name} is not a whole number from {least} to {most}");

    private static int[] Wholes(JsonElement parent, string name, int least, int most)
    {
        if (!parent.TryGetProperty(name, out JsonElement list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            throw new SchemaLoadException($"the protocol schema's {name} is not a list");
        }

        var numbers = new List<int>();
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (!WholeNumber(item, out int number) || number < least || number > most || numbers.Contains(number))
            {
                throw new SchemaLoadException($"the protocol schema's {name} holds something other than whole numbers from {least} to {most}, each once");
            }

            numbers.Add(number);
        }

        return [.. numbers];
    }

    // A number with no fraction that fits an int; anything else (text, a fraction, a list) is not, rather than an exception of the wrong kind.
    private static bool WholeNumber(JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }
}

/// <summary>
/// Live video's payload rules, from the schema copy's frame description: the protocol package exports them from the very constants the
/// relay's check reads (packages/protocol/src/video.ts, parseVideoPayload), and its tests hold the two together. This repository may
/// carry nothing else of the protocol (D115), so these are the only statement of the layout the agent has.
/// </summary>
public sealed record VideoRules(
    int PayloadVersion,
    int MaxDescriptionBytes,
    IReadOnlyList<int> UnitTypes,
    IReadOnlyList<int> Profiles,
    IReadOnlyList<int> AvccExtensionProfiles,
    int MaxLevelIdc,
    int MaxFrameMacroblocks,
    int MaxSideMacroblocks,
    int MaxSeiBytes,
    int MaxWidthPx,
    int MaxFps,
    int MaxBitsPerSecond);
