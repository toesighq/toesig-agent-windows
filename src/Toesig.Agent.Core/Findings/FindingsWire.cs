using System.Text.Json;
using Toesig.Agent.Core.Connection;

namespace Toesig.Agent.Core.Findings;

/// <summary>The findings' message (W35-S13), built here and checked against the schema copy before it is sent.</summary>
public static class FindingsWire
{
    /// <summary>The answer to a scan the server asked for: every finding, and the browsers (none until the extension's channel, S14).</summary>
    public static byte[] Report(Guid tenant, Guid device, string requestId, IReadOnlyList<EvasionFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "evasionReport");
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("requestId", requestId);
            writer.WriteStartArray("findings");
            foreach (EvasionFinding finding in findings.Take(100))
            {
                writer.WriteStartObject();
                writer.WriteNumber("layer", finding.Layer);
                writer.WriteString("kind", finding.Kind);
                if (finding.Detail is { } detail)
                {
                    writer.WriteString("detail", Bounded(detail));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("browsers");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why <paramref name="message"/> would be refused, by the schema named, or null when it meets it.</summary>
    public static string? Problem(ReadOnlyMemory<byte> message, string schema) => Outbound.Problem(message, schema);

    private static string Bounded(string detail) => detail.Length > 500 ? detail[..500] : detail;
}
