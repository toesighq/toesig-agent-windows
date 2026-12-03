using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Core.Policy;

/// <summary>What the student is told when the room's block list closes an application, in the macOS agent's words.</summary>
public static class PolicyCopy
{
    /// <summary>The notice for <paramref name="app"/>, closed in <paramref name="room"/>.</summary>
    public static string Closed(string app, string room)
    {
        string name = IndicatorContent.Clean(app) ?? "An application";
        string where = IndicatorContent.Clean(room) is { Length: > 0 } cleaned ? cleaned : "this room";
        return $"{name} was closed. Your school does not allow {name} during {where}.";
    }
}
