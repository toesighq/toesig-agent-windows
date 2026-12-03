using System.Text.Json;

namespace Toesig.Agent.Core.Policy;

/// <summary>
/// A room's policy as the relay's policyBundle gives it (W35-S14-AC1, as the macOS agent's PolicyBundle): the web rules the extension
/// enforces, the applications the agent closes, and how much of a title the room collects. Read from a message the schema copy has
/// already accepted, so every field is there and of its type.
/// </summary>
public sealed record RoomPolicy(
    Guid Membership,
    string RoomName,
    string WebMode,
    IReadOnlyList<string> BlockedDomains,
    IReadOnlyList<string> AllowedDomains,
    IReadOnlyList<string> NotifyDomains,
    IReadOnlyList<string> BlockedApps,
    string TitleDetail)
{
    /// <summary>The policy a policyBundle carries, or null when it names no membership the agent can read.</summary>
    public static RoomPolicy? Read(JsonElement body)
    {
        if (!body.TryGetProperty("membershipId", out JsonElement id) || id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out Guid membership))
        {
            return null;
        }

        return new RoomPolicy(
            membership,
            Text(body, "roomName") ?? "",
            Text(body, "webMode") ?? "BLOCKLIST",
            List(body, "blockedDomains"),
            List(body, "allowedDomains"),
            List(body, "notifyDomains"),
            List(body, "blockedApps"),
            Text(body, "titleDetail") == "FULL_TITLE" ? "FULL_TITLE" : "APP_AND_DOMAIN");
    }

    private static string? Text(JsonElement body, string name) =>
        body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string[] List(JsonElement body, string name) =>
        body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
            : [];
}
