using System.Text.Json;
using Toesig.Agent.Core.Connection;

namespace Toesig.Agent.Core.Findings;

/// <summary>The findings' message (W35-S13), built here and checked against the schema copy before it is sent.</summary>
public static class FindingsWire
{
    /// <summary>The most findings one report carries, as the schema allows.</summary>
    public const int MaximumFindings = 100;

    /// <summary>The answer to a scan the server asked for: every finding, and no browsers.</summary>
    public static byte[] Report(Guid tenant, Guid device, string requestId, IReadOnlyList<EvasionFinding> findings) => Report(tenant, device, requestId, findings, []);

    /// <summary>The answer to a scan the server asked for: every finding, and each running browser and whether the extension covers it.</summary>
    public static byte[] Report(Guid tenant, Guid device, string requestId, IReadOnlyList<EvasionFinding> findings, IReadOnlyList<(string Name, bool Covered)> browsers)
    {
        ArgumentNullException.ThrowIfNull(browsers);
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
            foreach (EvasionFinding finding in findings.Take(MaximumFindings))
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
            foreach ((string name, bool covered) in browsers.Take(30))
            {
                writer.WriteStartObject();
                writer.WriteString("name", name.Length > 60 ? name[..60] : name);
                writer.WriteBoolean("covered", covered);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why <paramref name="message"/> would be refused, by the schema named, or null when it meets it.</summary>
    public static string? Problem(ReadOnlyMemory<byte> message, string schema) => Outbound.Problem(message, schema);

    private static string Bounded(string detail) => detail.Length > 500 ? detail[..500] : detail;
}
