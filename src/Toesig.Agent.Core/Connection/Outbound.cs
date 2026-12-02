using System.Text.Json;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The check each message the agent builds passes before it is sent, the hello and the beat among them: the schema copy's, as the
/// relay's messages pass it (ADR-0077), so a message of the agent's own that the relay would refuse is never put on the wire.
/// </summary>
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
