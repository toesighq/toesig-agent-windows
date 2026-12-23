using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Core.Policy;

/// <summary>
/// What the student is told about an application the room's block list names, in the macOS agent's words (its PolicyController's
/// closedNotice and notAllowedNotice): a title and a text, as the Mac's notice has. A room with no name reads as this room, as the Windows
/// agent has said since W35, and an application with none as an application.
/// </summary>
public static class PolicyCopy
{
    /// <summary>The notice for <paramref name="app"/>, which closed in <paramref name="room"/> (W5-S2-AC3 on the Mac).</summary>
    public static (string Title, string Text) Closed(string app, string room)
    {
        (string subject, string named, string where) = Words(app, room);
        return ($"{subject} was closed", $"Your school does not allow {named} during {where}.");
    }

    /// <summary>The notice for <paramref name="app"/>, asked to close in <paramref name="room"/> and still open (D155, W46-S2-AC2 on the Mac).</summary>
    public static (string Title, string Text) NotAllowed(string app, string room)
    {
        (string subject, string named, string where) = Words(app, room);
        return ($"{subject} is not allowed in {where}", $"Your school does not allow {named} during {where}. Save your work, then close it.");
    }

    // The application's name as the title begins with it and as the text names it, and the room's: each one plain line.
    private static (string Subject, string Named, string Where) Words(string app, string room)
    {
        string? name = IndicatorContent.Clean(app);
        return (name ?? "An application", name ?? "this application", IndicatorContent.Clean(room) ?? "this room");
    }
}
