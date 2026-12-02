using System.Text.Json;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The agent's answer to the relay's greeting (ADR-0079 decision 8): what the schema requires (the tenant, the device id the store
/// kept, the protocol version, the agent's version and the platform), with the signature's status unknown and no membership or exam
/// held, since a start holds nothing; the screen permission and the distribution tier of ADR-0081 on every hello. It is checked against the
/// schema copy before it is sent. The signature's
/// own check and any capability join it with the stories that own them.
/// </summary>
public static class AgentHello
{
    public static byte[] Build(Guid tenant, Guid device, string agentVersion, string distributionTier = "DEVELOPER", string screenPermission = "unknown")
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
            writer.WriteString("screenPermission", screenPermission);
            writer.WriteString("distributionTier", distributionTier);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why a hello does not meet the schema copy, or null when it does.</summary>
    public static string? Problem(ReadOnlyMemory<byte> hello) => Outbound.Problem(hello, "AgentHello");
}
