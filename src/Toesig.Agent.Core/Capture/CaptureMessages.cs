using System.Text.Json;
using Toesig.Agent.Core.Connection;

namespace Toesig.Agent.Core.Capture;

/// <summary>One display as the topology names it: its index (0 to 3), Windows' name for it, its size in pixels and whether it is primary.</summary>
public sealed record DisplayInfo(int Index, string PlatformId, int WidthPx, int HeightPx, bool IsPrimary);

/// <summary>
/// The capture messages the agent sends: the display topology, at connect and on every change (ADR-0024), and a scope gap, when a
/// study room's windows are not there to capture (ADR-0020). Each is checked against the schema copy before it is sent, as the hello
/// and the beat are, so a message the relay would refuse is never put on the wire.
/// </summary>
public static class CaptureMessages
{
    private const int PlatformIdLength = 128;

    /// <summary>
    /// The topology of the displays numbered 0 to 3, the four the agent captures (the source numbers the primary 0), each once; null when
    /// there is none to report or the membership has been released.
    /// </summary>
    public static byte[]? Topology(FrameIdentity identity, IEnumerable<DisplayInfo> displays)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(displays);
        DisplayInfo[] shown = [.. displays.Where(d => d.Index is >= 0 and < FrameEnvelope.MaximumDisplays).GroupBy(d => d.Index).Select(g => g.First()).OrderBy(d => d.Index)];
        if (shown.Length == 0 || !identity.Membership.IsActive)
        {
            return null;
        }

        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            Identity(writer, identity, "displayTopology");
            writer.WriteStartArray("displays");
            foreach (DisplayInfo display in shown)
            {
                writer.WriteStartObject();
                writer.WriteNumber("displayIndex", display.Index);
                string id = string.IsNullOrEmpty(display.PlatformId) ? $"display-{display.Index}" : display.PlatformId;
                writer.WriteString("platformId", id.Length > PlatformIdLength ? id[..PlatformIdLength] : id);
                writer.WriteNumber("widthPx", display.WidthPx);
                writer.WriteNumber("heightPx", display.HeightPx);
                writer.WriteBoolean("isPrimary", display.IsPrimary);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>A scope gap for the membership being captured, for one of the schema's reasons; null once it is released.</summary>
    public static byte[]? ScopeGap(FrameIdentity identity, string reason)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!identity.Membership.IsActive)
        {
            return null;
        }

        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            Identity(writer, identity, "captureScopeGap");
            writer.WriteString("reason", reason);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why a topology does not meet the schema copy, or null when it does.</summary>
    public static string? TopologyProblem(ReadOnlyMemory<byte> message) => Outbound.Problem(message, "DisplayTopology");

    /// <summary>Why a scope gap does not meet the schema copy, or null when it does.</summary>
    public static string? ScopeGapProblem(ReadOnlyMemory<byte> message) => Outbound.Problem(message, "CaptureScopeGap");

    private static void Identity(Utf8JsonWriter writer, FrameIdentity identity, string type)
    {
        writer.WriteString("type", type);
        writer.WriteString("tenantId", identity.Tenant.ToString("D"));
        writer.WriteString("deviceId", identity.Device.ToString("D"));
        writer.WriteString("membershipId", identity.Membership.Id.ToString("D"));
        writer.WriteString("protocolVersion", ProtocolVersion.Current);
    }
}
