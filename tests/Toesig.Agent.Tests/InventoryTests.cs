using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Forms;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Inventory;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S13-AC4) The running applications (as W4-S4 and W33-S2 on macOS): listed during a membership only, read afresh each time so an
/// application that quit is no longer listed; a window's title only in a room that collects titles, dropped before any message holds it;
/// sent as the Mac's sampler sends it, the first at once, a changed list no sooner than thirty seconds, an unchanged one every five
/// minutes; and never after a release. On a real connection to a relay inside the test (development build), with a made-up list; and
/// Windows' own list read for the test's own window only, never another program's.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class InventoryTests
{
    private static readonly Guid _tenant = Guid.NewGuid();
    private static readonly Guid _membership = Guid.Parse("33445566-7788-4990-8aab-ccddeeff0011");

    public static void Run(Harness h)
    {
        Rules(h);
        Windows(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-inventory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Rules(Harness h)
    {
        h.Section("the list reduced to what the room collects, and sent as the Mac's sampler sends it (W35-S13-AC4)");

        RunningApp[] apps = [new("Microsoft Edge", 10, true, "Grade 9 worksheet - Edge"), new("Notepad", 20, false, "notes.txt\u0007")];
        h.Expect(AppSampler.Reduce(apps, fullTitle: false).All(app => app.Title is null), "in a room that does not collect titles, none is kept, before any message holds it");
        h.Expect(AppSampler.Reduce(apps, fullTitle: true) is [{ Title: "Grade 9 worksheet - Edge" }, { Title: "notes.txt" }], "in one that does, each title, without control characters");
        h.Expect(AppSampler.Reduce([.. Enumerable.Range(0, 600).Select(i => new RunningApp(new string('n', 300), i, false, new string('t', 900)))], true) is { Count: 500 } many && many.All(app => app.Name.Length == 200 && app.Title!.Length == 500), "at most five hundred applications, each name 200 characters and each title 500");

        // A Store app that has left its frame has only the frame's title to be named by, and that title can be a document's or a photo's.
        RunningApp frame = WindowsAppInventory.LeftFrame(30, "photo.jpg - Photos");
        h.Expect(frame.NamedByTitle && AppSampler.Reduce([frame, apps[1]], fullTitle: false) is [{ Name: AppSampler.NamedOnlyWithTitles, Title: null }, { Name: "Notepad", Title: null }], "a Store app named by its frame's title is named for what it is in a room that collects no titles, so the title never leaves as its name; an app named by its program keeps its name");
        h.Expect(AppSampler.Reduce([frame], fullTitle: true) is [{ Name: "photo.jpg - Photos", Title: "photo.jpg - Photos" }], "and in a room that collects titles it keeps the frame's title as its name and its title");

        var sampler = new AppSampler();
        TimeSpan start = TimeSpan.FromHours(9);
        IReadOnlyList<RunningApp> one = AppSampler.Reduce(apps, false), two = AppSampler.Reduce([apps[0]], false);
        h.Expect(sampler.ShouldSend(one, start), "the first list of a membership goes at once");
        h.Expect(!sampler.ShouldSend(one, start + TimeSpan.FromSeconds(10)) && !sampler.ShouldSend(two, start + TimeSpan.FromSeconds(20)), "the same list, or a changed one, inside thirty seconds does not");
        h.Expect(sampler.ShouldSend(two, start + TimeSpan.FromSeconds(31)), "a changed list after thirty seconds does");
        h.Expect(!sampler.ShouldSend(two, start + TimeSpan.FromSeconds(200)) && sampler.ShouldSend(two, start + TimeSpan.FromSeconds(332)), "and an unchanged one goes again after five minutes, so a quiet computer is told from a stopped agent");
        sampler.Reset();
        h.Expect(sampler.ShouldSend(two, start + TimeSpan.FromSeconds(333)), "a new membership starts with a first list of its own");

        Guid device = Guid.NewGuid();
        h.Expect(AppSampler.Problem(AppSampler.Message(_tenant, device, _membership, AppSampler.Reduce(apps, true)), fullTitle: true) is null, "a list with titles meets the full schema");
        h.Expect(AppSampler.Problem(AppSampler.Message(_tenant, device, _membership, one), fullTitle: false) is null, "one without meets the reduced schema");
        h.Expect(AppSampler.Problem(AppSampler.Message(_tenant, device, _membership, AppSampler.Reduce(apps, true)), fullTitle: false) is not null, "and a list carrying titles would be refused as a reduced one: a title cannot slip into a room that does not collect it");
    }

    private static void Windows(Harness h)
    {
        h.Section("Windows' own list, read for the test's own window only (W35-S13-AC4)");

        using var ui = new InterfaceThread();
        int self = Environment.ProcessId;
        var inventory = new WindowsAppInventory(pid => pid == self, includeSelf: true);
        Form? window = null;
        ui.Run(() =>
        {
            window = new Form { Text = "Toesig inventory test window", ShowInTaskbar = true, StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(40, 40), Size = new System.Drawing.Size(320, 200) };
            window.Show();
        });
        h.Expect(Eventually.Reaches(() => inventory.Running().Any(app => app.Pid == self && app.Title == "Toesig inventory test window") ? 1 : 0, 1), "a window in the taskbar is listed, by its process, with its title");
        string own = Path.GetFileName(Environment.ProcessPath!).ToLowerInvariant();
        h.Expect(inventory.Programs().SequenceEqual([own]), "and its program is named by its file, with no window's title read, as the scan's browser list asks (W35-S14-AC4)");
        Form? hidden = null;
        ui.Run(() =>
        {
            window!.Hide();
            hidden = new Form { Text = "Toesig inventory test, not in the taskbar", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(60, 60), Size = new System.Drawing.Size(320, 200) };
            hidden.Show();
        });
        h.Expect(Eventually.Reaches(() => inventory.Running().Any(app => app.Pid == self) ? 0 : 1, 1), "a window kept out of the taskbar is not listed as an application");
        h.Expect(inventory.Programs().Count == 0, "nor is its program");
        ui.Run(() =>
        {
            hidden!.Close();
            window!.Show();
        });
        h.Expect(new WindowsAppInventory(pid => pid == self, includeSelf: false).Running().Count == 0, "the agent's own windows are never listed as the student's applications (asked of the test's own process only, so no other program is read)");
        ui.Run(() => window!.Close());
        h.Expect(Eventually.Reaches(() => inventory.Running().Any(app => app.Pid == self) ? 0 : 1, 1), "closed, it is no longer listed: the list is read afresh, never kept");
        h.Expect(ui.Faults == 0, "and nothing on the interface thread failed throughout");

        // A program built with no description of its own carries one space as its description (the C# compiler's default version
        // resource), which named it as a blank in the proctor's timeline and list (found by the live suite's block list, 2026-12-07).
        string program = Path.Combine(@"C:\Programs", "toesig-blocked-live-test.exe");
        h.Expect(WindowsAppInventory.NameOf("Notepad", program) == "Notepad", "an application is named by its file's description");
        h.Expect(WindowsAppInventory.NameOf("  Notepad  ", program) == "Notepad", "with the spaces around it taken off");
        h.Expect(WindowsAppInventory.NameOf(null, program) == "toesig-blocked-live-test" && WindowsAppInventory.NameOf(string.Empty, program) == "toesig-blocked-live-test", "and by its program's name where it has none");
        h.Expect(WindowsAppInventory.NameOf(" ", program) == "toesig-blocked-live-test", "a description of nothing but a space names it by its program, never as a blank");
        h.Expect(WindowsAppInventory.NameOf("\t\u00a0 ", program) == "toesig-blocked-live-test", "nor one of tabs and no-break spaces");
        h.Expect(WindowsAppInventory.NameOf("\u200b\u200d\ufeff", program) == "toesig-blocked-live-test", "nor one of nothing but invisible characters, which would read as a blank too (both reviews)");
        h.Expect(WindowsAppInventory.NameOf("Note\u200bpad", program) == "Note\u200bpad", "a description with visible letters is kept as it is written");
    }

#if TOESIG_DEVELOPMENT
    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("the list on a real connection, during a membership and never after (W35-S13-AC4, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) == "hello" ? Admit("FULL_TITLE") : null);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        var screen = new MadeUpScreen();
        screen.Apps.AddRange([new("Microsoft Edge", 10, true, "Grade 9 worksheet - Edge"), new("Calculator", 30, false, "Calculator")]);
        var clock = new TestClock();
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new ShownIndicator(), sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System), _ => { }, null, null, null, screen, clock);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);

        h.Expect(Until(relay, "admitAck") is not null, "admitted to a room that collects titles");
        clock.Advance(AgentSession.SampleEvery);
        string? first = Until(relay, "appList");
        h.Expect(first is not null && first.Contains("\"name\":\"Calculator\"", StringComparison.Ordinal) && first.Contains("\"title\":\"Grade 9 worksheet - Edge\"", StringComparison.Ordinal) && first.Contains("\"isForeground\":true", StringComparison.Ordinal), "the first list goes at once, each application with its title and the foreground one marked");

        screen.Apps.RemoveAll(app => app.Name == "Calculator");
        clock.Advance(AgentSession.SampleEvery);
        h.Expect(Until(relay, "appList", TimeSpan.FromMilliseconds(500)) is null, "the calculator quits: no list inside thirty seconds");
        clock.Advance(AppSampler.Interval);
        string? second = Until(relay, "appList");
        h.Expect(second is not null && !second.Contains("Calculator", StringComparison.Ordinal), "and the next lists the applications without it: one that quit is no longer listed");

        relay.Send($$"""{"type":"release","membershipId":"{{_membership:D}}","releasedAt":"2026-12-03T05:10:00.000Z","reason":"proctor","effects":["INDICATOR_CLEAR"]}""");
        h.Expect(Until(relay, "releaseAck") is not null, "released");
        clock.Advance(AppSampler.UnchangedFloor);
        h.Expect(Until(relay, "appList", TimeSpan.FromMilliseconds(800)) is null, "and after the release no list goes, however long passes");

        relay.Send(Admit("APP_AND_DOMAIN").Replace(_membership.ToString("D"), "44556677-8899-4aab-8bcc-ddeeff001122", StringComparison.Ordinal));
        h.Expect(Until(relay, "admitAck") is not null, "admitted again, to a room that does not collect titles");
        clock.Advance(AgentSession.SampleEvery);
        string? third = Until(relay, "appList");
        h.Expect(third is not null && third.Contains("Microsoft Edge", StringComparison.Ordinal) && !third.Contains("\"title\"", StringComparison.Ordinal) && third.Contains("44556677-8899-4aab-8bcc-ddeeff001122", StringComparison.Ordinal), "the new membership's first list goes at once, without any title");
        relay.Send(Admit("APP_AND_DOMAIN").Replace(_membership.ToString("D"), "55667788-99aa-4bbc-8cdd-eeff00112233", StringComparison.Ordinal));
        h.Expect(Until(relay, "admitAck") is not null, "and admitted straight to another room, with no release and no tick between");
        string? fourth = Until(relay, "appList");
        h.Expect(fourth is not null && fourth.Contains("55667788-99aa-4bbc-8cdd-eeff00112233", StringComparison.Ordinal), "that membership's first list goes at once too, its own, though nothing on the screen changed");

        // The race CI once found: the first list of one admission still reading the screen when the next admission's sample comes. The
        // second finds the screen being read and leaves its turn to the first, which samples again once done, for the membership held then.
        screen.Released.Reset();
        int readings = Volatile.Read(ref screen.Readings);
        relay.Send(Admit("APP_AND_DOMAIN").Replace(_membership.ToString("D"), "66778899-aabb-4ccd-8dee-ff0011223344", StringComparison.Ordinal));
        h.Expect(Until(relay, "admitAck") is not null && Eventually.Reaches(() => Volatile.Read(ref screen.Readings) - readings, 1), "admitted to a room while the screen is slow to read: its first list is being read");
        relay.Send(Admit("APP_AND_DOMAIN").Replace(_membership.ToString("D"), "778899aa-bbcc-4dde-8eff-001122334455", StringComparison.Ordinal));
        h.Expect(Until(relay, "admitAck") is not null && Eventually.Reaches(() => session.SamplesDeferred, 1), "and straight to another, whose first sample finds the screen still being read and leaves it its turn");
        screen.Released.Set();
        string? fifth = Until(relay, "appList");
        h.Expect(fifth is not null && fifth.Contains("778899aa-bbcc-4dde-8eff-001122334455", StringComparison.Ordinal), "the reading ends, and the membership held now has its first list at once, not at the next tick");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    private static string Admit(string titles) =>
        $$"""{"type":"admit","membershipId":"{{_membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"ASSESSMENT","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"{{titles}}","recordingEligible":false},"effects":["INDICATOR_SHOW"]}""";

    // A message read while looking for another kind is kept for the next look, never thrown away: the agent may send a membership's first
    // list before its admission's acknowledgement, and the look for the acknowledgement used to discard the list, which CI once caught
    // as a list that never came.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TestRelay, List<string>> _passedOver = new();

    private static string? Until(TestRelay relay, string kind, TimeSpan? limit = null)
    {
        List<string> passed = _passedOver.GetOrCreateValue(relay);
        int kept = passed.FindIndex(text => Kind(text) == kind);
        if (kept >= 0)
        {
            string found = passed[kept];
            passed.RemoveAt(kept);
            return found;
        }

        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (waiting.Elapsed < (limit ?? TimeSpan.FromSeconds(10)))
        {
            string? text = relay.Next(limit ?? TimeSpan.FromSeconds(5));
            if (text is null)
            {
                return null;
            }

            if (Kind(text) == kind)
            {
                return text;
            }

            passed.Add(text);
        }

        return null;
    }

    private static string? Kind(string? text)
    {
        if (text is null)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }

    private sealed class NoSource : ICaptureSource
    {
        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth) => throw new InvalidOperationException("nothing is captured in the inventory test");

        public void Discard()
        {
        }
    }

    private sealed class ShownIndicator : IIndicatorSurface
    {
        public bool IsShowing { get; private set; }

        public void Show(IndicatorContent content) => IsShowing = true;

        public void Clear() => IsShowing = false;
    }

    private sealed class MadeUpScreen : IAppInventory
    {
        private readonly Lock _gate = new();

        public List<RunningApp> Apps { get; } = [];

        /// <summary>While held, a reading of the screen waits, as a slow one does: for the race between two first samples.</summary>
        public ManualResetEventSlim Released { get; } = new(initialState: true);

        public int Readings;

        public IReadOnlyList<RunningApp> Running()
        {
            _ = Interlocked.Increment(ref Readings);
            Released.Wait(TimeSpan.FromSeconds(10));
            lock (_gate)
            {
                return [.. Apps];
            }
        }
    }
#endif
}
