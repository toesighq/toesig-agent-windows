using System.Text.Json;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Chat;

/// <summary>The messages the chat sends (W35-S9), each built here and checked against the schema copy before it is sent.</summary>
public static class ChatWire
{
    /// <summary>At most this many message ids in one delivery acknowledgement, as the schema allows.</summary>
    public const int MaximumDelivered = 100;

    /// <summary>The student's line.</summary>
    public static byte[] StudentMessage(Guid tenant, Guid device, Guid membership, string reference, string body) =>
        Build("studentMessage", tenant, device, membership, writer =>
        {
            writer.WriteString("clientRef", reference);
            writer.WriteString("body", body);
        });

    /// <summary>These teacher's messages are on the student's screen.</summary>
    public static byte[] Delivered(Guid tenant, Guid device, Guid membership, IEnumerable<string> messageIds) =>
        Build("chatDelivered", tenant, device, membership, writer =>
        {
            writer.WriteStartArray("messageIds");
            foreach (string id in messageIds)
            {
                writer.WriteStringValue(id);
            }

            writer.WriteEndArray();
        });

    /// <summary>The student is stepping away, or back; capture goes on either way (D48).</summary>
    public static byte[] Away(Guid tenant, Guid device, Guid membership, bool away) =>
        Build("awayStatus", tenant, device, membership, writer => writer.WriteBoolean("away", away));

    /// <summary>The student asks to be released: a request to a person, never a release.</summary>
    public static byte[] ReleaseRequest(Guid tenant, Guid device, Guid membership) =>
        Build("releaseRequest", tenant, device, membership, _ => { });

    /// <summary>Why <paramref name="message"/> would be refused, by the schema named, or null when it meets it.</summary>
    public static string? Problem(ReadOnlyMemory<byte> message, string schema) => Outbound.Problem(message, schema);

    private static byte[] Build(string type, Guid tenant, Guid device, Guid membership, Action<Utf8JsonWriter> fields)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("membershipId", membership.ToString("D"));
            fields(writer);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }
}
