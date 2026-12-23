using System.Text.Json;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The agent's beat (ADR-0080 decision 1): the tenant, the device id the store kept and the protocol version, with the state
/// <c>active</c>, or <c>locked</c> while the screen is locked or capture is interrupted (<c>exam</c> comes with Exam Mode), the connection's sequence and the nonce of its
/// greeting (NC-3). It carries no screen permission, which W35-S4-AC8 decides. Like the hello, it is checked against the schema copy
/// before it is sent.
/// </summary>
public static class AgentHeartbeat
{
    public static byte[] Build(Guid tenant, Guid device, long sequence, string nonce) => Build(tenant, device, sequence, nonce, "active");

    /// <summary>A beat with the state given: <c>active</c>, or <c>locked</c> while the screen is locked (W50-S7-AC1) or capture is interrupted (W35-S5-AC8).</summary>
    public static byte[] Build(Guid tenant, Guid device, long sequence, string nonce, string state)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "heartbeat");
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("state", state);
            writer.WriteNumber("sequence", sequence);
            writer.WriteString("nonce", nonce);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why a beat does not meet the schema copy, or null when it does.</summary>
    public static string? Problem(ReadOnlyMemory<byte> beat) => Outbound.Problem(beat, "Heartbeat");
}
