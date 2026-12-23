using System.Text.Json;

namespace Toesig.Agent.Core.Extension;

/// <summary>What a browser's extension said, as the agent carries it to the server, with the identity fields the extension has no business giving.</summary>
public static class ExtensionWire
{
    /// <summary>The extension's activity as the server's activityEvent; its address only where the room collects titles.</summary>
    public static byte[] Activity(Guid tenant, Guid device, Guid membership, ExtensionActivity activity, bool fullTitle)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return Build("activityEvent", tenant, device, membership, writer =>
        {
            writer.WriteString("kind", activity.Kind);
            writer.WriteString("domain", activity.Domain);
            writer.WriteString("at", activity.At);
            if (fullTitle && activity.Url is { } url)
            {
                writer.WriteString("url", url);
            }
        });
    }

    /// <summary>An application the room blocks, closed by the agent, as the server's activityEvent (as the macOS agent reports it): its name in the domain field.</summary>
    public static byte[] AppBlocked(Guid tenant, Guid device, Guid membership, string app, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Build("activityEvent", tenant, device, membership, writer =>
        {
            writer.WriteString("kind", "APP_BLOCKED");
            writer.WriteString("domain", app.Length > 253 ? app[..253] : app);
            writer.WriteString("at", at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
        });
    }

    /// <summary>
    /// The extension's tabs as the server's tabList. Where the room collects titles, each tab's address, title, whether it is the active one
    /// and its browser, as the extension gave them and nothing else; where it does not, the agent reduces each to its domain itself, whatever the extension
    /// sent, so a room's profile holds even against an extension that sent more than it should (no address or title is ever written). Each
    /// tab's browser is <paramref name="browser"/> where the agent named the connection (W50-S2-AC3, as the Mac's since W48), never the
    /// extension's label; only where it names none is the label kept.
    /// </summary>
    public static byte[] Tabs(Guid tenant, Guid device, Guid membership, ExtensionTabs tabs, bool fullTitle, string? browser = null)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        return Build("tabList", tenant, device, membership, writer =>
        {
            writer.WriteStartArray("tabs");
            foreach (JsonElement tab in tabs.Tabs.EnumerateArray())
            {
                // The protocol's fields alone, though the extension's frame was let carry others (a newer extension may). A tab with nothing
                // this room may hold (no address where titles are collected, no domain where they are not) is left out, never sent empty.
                string? url = Text(tab, "url");
                string? title = Text(tab, "title");
                string? domain = fullTitle ? null : DomainOf(tab);
                if (fullTitle ? url is null || title is null : domain is null)
                {
                    continue;
                }

                writer.WriteStartObject();
                if (fullTitle)
                {
                    writer.WriteString("url", url);
                    writer.WriteString("title", title);
                }
                else
                {
                    writer.WriteString("domain", domain);
                }

                if (tab.TryGetProperty("isActive", out JsonElement active) && active.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    writer.WriteBoolean("isActive", active.GetBoolean());
                }

                if (browser is not null)
                {
                    writer.WriteString("browser", browser);
                }
                else if (tab.TryGetProperty("browser", out JsonElement said) && said.ValueKind == JsonValueKind.String)
                {
                    writer.WriteString("browser", said.GetString());
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // A tab's domain: the host of its address where it has one (a domain sent beside an address is never trusted over it), else the one
    // the extension gave; none for an address with no such host.
    private static string? DomainOf(JsonElement tab)
    {
        if (Text(tab, "url") is { } url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out Uri? address) && address.IdnHost.Contains('.', StringComparison.Ordinal) ? address.IdnHost : null;
        }

        return Text(tab, "domain");
    }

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
