using System.Text.Json;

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

    private ProtocolSchema(Dictionary<string, SchemaNode> messages, string protocolVersion, int headerBytes, int maxPayloadBytes)
    {
        Messages = messages;
        ProtocolVersion = protocolVersion;
        HeaderBytes = headerBytes;
        MaxPayloadBytes = maxPayloadBytes;
    }

    /// <summary>The copy this build carries.</summary>
    public static ProtocolSchema Embedded => _embedded.Value;

    /// <summary>Each message's schema, by the name the protocol package gives it (AgentHello, AdmitDirective and so on).</summary>
    public IReadOnlyDictionary<string, SchemaNode> Messages { get; }

    public string ProtocolVersion { get; }

    public int HeaderBytes { get; }

    public int MaxPayloadBytes { get; }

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

            return new ProtocolSchema(messages, version.GetString()!, headerBytes, maxPayloadBytes);
        }
    }
}
