using System.Text.Json;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The agent's beat (ADR-0080 decision 1): the tenant, the device id the store kept and the protocol version, with the state
/// <c>active</c> (no other state has a writer yet: <c>exam</c> comes with Exam Mode), the connection's sequence and the nonce of its
/// greeting (NC-3). It carries no screen permission, which W35-S4-AC8 decides. Like the hello, it is checked against the schema copy
/// before it is sent.
/// </summary>
public static class AgentHeartbeat
{
    public static byte[] Build(Guid tenant, Guid device, long sequence, string nonce)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "heartbeat");
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("state", "active");
            writer.WriteNumber("sequence", sequence);
            writer.WriteString("nonce", nonce);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why a beat does not meet the schema copy, or null when it does.</summary>
    public static string? Problem(ReadOnlyMemory<byte> beat) => Outbound.Problem(beat, "Heartbeat");
}

/// <summary>The check each message the agent builds passes before it is sent: the schema copy's, as the relay's messages pass it.</summary>
internal static class Outbound
{
    /// <summary>Why <paramref name="message"/> does not meet the schema copy's <paramref name="schema"/>, or null when it does.</summary>
    public static string? Problem(ReadOnlyMemory<byte> message, string schema)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(message);
            return ProtocolSchema.Embedded.Messages.TryGetValue(schema, out SchemaNode? node)
                ? node.Validate(document.RootElement)?.ToString()
                : $"the schema copy has no {schema}";
        }
        catch (JsonException)
        {
            return "it is not JSON";
        }
    }
}
