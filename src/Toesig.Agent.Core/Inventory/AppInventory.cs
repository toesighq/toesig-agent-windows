using System.Text.Json;
using Toesig.Agent.Core.Connection;

namespace Toesig.Agent.Core.Inventory;

/// <summary>An application running on the student's screen, as the list reports it.</summary>
/// <param name="Title">The window's title, only in a room that collects titles (FULL_TITLE); null is "not collected here", never "unread".</param>
public sealed record RunningApp(string Name, int Pid, bool IsForeground, string? Title)
{
    /// <summary>
    /// Whether the name is a window's title, as a Store app's is when the app has left its frame and no program is there to name it by. Such a
    /// name is a title, so it goes only where titles are collected (the security review of the signing prerequisites, 2026-12-09: a frame's
    /// title such as "photo.jpg - Photos" was sent as the name in a room that collects no titles).
    /// </summary>
    public bool NamedByTitle { get; init; }
}

/// <summary>The applications on the student's screen now, each with its window's title where one is readable.</summary>
public interface IAppInventory
{
    IReadOnlyList<RunningApp> Running();

    /// <summary>
    /// The program file names (lower case) of the applications with a window the taskbar shows, read without any window's title: what the
    /// scan's browser list needs, before a membership as well as during one. None where an inventory cannot say.
    /// </summary>
    IReadOnlyList<string> Programs() => [];

    /// <summary>
    /// The full paths of the programs of those same applications, read without any window's title: what the browser check knows a browser
    /// by (W50-S2-AC2), since a file name alone never tells an edition from its browser. None where an inventory cannot say.
    /// </summary>
    IReadOnlyList<string> ProgramPaths() => [];
}

/// <summary>
/// The running applications reported during a membership (W35-S13-AC4, as W4-S4 and W33-S2 on macOS): the list read afresh each time,
/// so an application that quit is no longer listed; reduced to what the room collects before any message holds it, a window's title only
/// in a room whose profile says FULL_TITLE; and sent as the Mac's ActivitySampler sends it: the first of a membership at once, then a
/// changed list no sooner than thirty seconds after the last, and an unchanged one every five minutes, so a quiet computer is told from
/// a stopped agent.
/// </summary>
public sealed class AppSampler
{
    /// <summary>The soonest a changed list is sent after the last.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>The longest an unchanged list goes unsent.</summary>
    public static readonly TimeSpan UnchangedFloor = TimeSpan.FromMinutes(5);

    private string? _lastSignature;
    private TimeSpan? _lastSentAt;

    /// <summary>What an application named by its window's title is called in a room that collects no titles.</summary>
    public const string NamedOnlyWithTitles = "A Windows app, named only in a room that collects titles";

    /// <summary>
    /// The list as the room permits it: a title only where titles are collected, dropped here before anything else holds it, and so is a
    /// name that is a window's title.
    /// </summary>
    public static IReadOnlyList<RunningApp> Reduce(IReadOnlyList<RunningApp> apps, bool fullTitle)
    {
        ArgumentNullException.ThrowIfNull(apps);
        return [.. apps.Take(500).Select(app => app with
        {
            Name = app.NamedByTitle && !fullTitle ? NamedOnlyWithTitles : Bounded(app.Name, 200),
            Title = fullTitle && app.Title is { } title ? Bounded(title, 500) : null,
        })];
    }

    /// <summary>
    /// Whether this list goes now: the first always, a changed one after the interval, an unchanged one after the floor. <paramref name="now"/>
    /// is time on a clock that only goes forward, never the wall clock, so a clock set back never stops the lists.
    /// </summary>
    public bool ShouldSend(IReadOnlyList<RunningApp> apps, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(apps);
        string signature = string.Join('\n', apps.Select(app => $"{app.Name}|{(app.IsForeground ? 1 : 0)}|{app.Title}").Order(StringComparer.Ordinal));
        if (_lastSentAt is not { } last || now - last >= UnchangedFloor || (signature != _lastSignature && now - last >= Interval))
        {
            _lastSignature = signature;
            _lastSentAt = now;
            return true;
        }

        return false;
    }

    /// <summary>Forgets everything, so the next membership starts with a first list of its own.</summary>
    public void Reset()
    {
        _lastSignature = null;
        _lastSentAt = null;
    }

    /// <summary>The list as the protocol's appList: with titles in a FULL_TITLE room (AppListFull), without in any other (AppListReduced).</summary>
    public static byte[] Message(Guid tenant, Guid device, Guid membership, IReadOnlyList<RunningApp> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "appList");
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("membershipId", membership.ToString("D"));
            writer.WriteStartArray("apps");
            foreach (RunningApp app in apps)
            {
                writer.WriteStartObject();
                writer.WriteString("name", app.Name);
                writer.WriteNumber("pid", app.Pid);
                writer.WriteBoolean("isForeground", app.IsForeground);

                // Absent, never null, where titles are not collected: a field that should not exist is not sent as empty.
                if (app.Title is { } title)
                {
                    writer.WriteString("title", title);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    /// <summary>Why <paramref name="message"/> would be refused by both the full and the reduced schema, or null when it meets one.</summary>
    public static string? Problem(ReadOnlyMemory<byte> message, bool fullTitle) => Outbound.Problem(message, fullTitle ? "AppListFull" : "AppListReduced");

    private static string Bounded(string text, int limit)
    {
        string kept = new([.. text.Where(c => !char.IsControl(c))]);
        kept = kept.Trim();
        return kept.Length == 0 ? "?" : kept.Length > limit ? kept[..limit] : kept;
    }
}
