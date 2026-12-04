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
    public static byte[] Build(Guid tenant, Guid device, string agentVersion, string distributionTier, string screenPermission) =>
        Build(tenant, device, agentVersion, distributionTier, screenPermission, null);

    /// <summary>
    /// The hello naming the membership the agent holds, as the macOS agent's does, so the relay tells a reconnect from a restart and
    /// stands down a membership the server no longer knows (W35-S7-AC3); null when it holds none.
    /// </summary>
    public static byte[] Build(Guid tenant, Guid device, string agentVersion, string distributionTier, string screenPermission, Guid? activeMembership) =>
        Build(tenant, device, agentVersion, distributionTier, screenPermission, activeMembership, "unknown");

    /// <summary>The hello with the agent's own signature status, from its check at start (W35-S13-AC3): valid, mismatch, unsigned or unknown.</summary>
    public static byte[] Build(Guid tenant, Guid device, string agentVersion, string distributionTier, string screenPermission, Guid? activeMembership, string signatureStatus) =>
        Build(tenant, device, agentVersion, distributionTier, screenPermission, activeMembership, signatureStatus, liveVideo: false);

    /// <summary>
    /// The hello offering live video when <paramref name="liveVideo"/> (W35-S12-AC1), as the macOS agent's does: the capability the relay
    /// reads, and nothing at all when this computer cannot send it.
    /// </summary>
    public static byte[] Build(Guid tenant, Guid device, string agentVersion, string distributionTier, string screenPermission, Guid? activeMembership, string signatureStatus, bool liveVideo)
    {
        signatureStatus = signatureStatus is "valid" or "mismatch" or "unsigned" ? signatureStatus : "unknown";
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
            writer.WriteString("signatureStatus", signatureStatus);
            if (activeMembership is { } held)
            {
                writer.WriteString("activeMembershipId", held.ToString("D"));
            }
            else
            {
                writer.WriteNull("activeMembershipId");
            }
            writer.WriteNull("activeExamSessionId");
            writer.WriteString("screenPermission", screenPermission);
            writer.WriteString("distributionTier", distributionTier);
            if (liveVideo)
            {
                writer.WriteStartArray("capabilities");
                writer.WriteStringValue("liveVideo");
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why a hello does not meet the schema copy, or null when it does.</summary>
    public static string? Problem(ReadOnlyMemory<byte> hello) => Outbound.Problem(hello, "AgentHello");
}
