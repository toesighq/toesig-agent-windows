using System.Text.Json;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The agent's answer to the relay's greeting (ADR-0079 decision 8): what the schema requires (the tenant, the device id the store
/// kept, the protocol version, the agent's version and the platform), with the signature's status unknown and no membership or exam
/// held, since a start holds nothing. It is checked against the schema copy before it is sent. The screen permission, the signature's
/// own check, the distribution tier and any capability join it with the stories that own them.
/// </summary>
public static class AgentHello
{
    public static byte[] Build(Guid tenant, Guid device, string agentVersion)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "hello");
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("agentVersion", agentVersion);
            writer.WriteString("platform", "windows");
            writer.WriteString("signatureStatus", "unknown");
            writer.WriteNull("activeMembershipId");
            writer.WriteNull("activeExamSessionId");
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why a hello does not meet the schema copy, or null when it does.</summary>
    public static string? Problem(ReadOnlyMemory<byte> hello)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(hello);
            return ProtocolSchema.Embedded.Messages.TryGetValue("AgentHello", out SchemaNode? schema)
                ? schema.Validate(document.RootElement)?.ToString()
                : "the schema copy has no AgentHello";
        }
        catch (JsonException)
        {
            return "it is not JSON";
        }
    }
}
