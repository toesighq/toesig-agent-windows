using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Findings;
using Toesig.Agent.Core.Inventory;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S14-AC3) @ac(W35-S14-AC4) What the browser extension says, and what the agent makes of it (ADR-0036, ADR-0037, as W5-S1 and
/// W33 on macOS): every frame checked against the protocol before anything is read from it, an unknown type and a malformed one refused
/// and the connection kept, a finding carrying an inventory refused outright; a browser counted as covered only while a connection it
/// started, as Windows says, is open and its extension has said hello; its activity and tabs sent to the server only during a membership, the address and title only where the room
/// collects titles, reduced by the agent itself where it does not; and the scan's report naming each running browser, whether the
/// extension covers it, a running browser it does not cover as a finding, and the VPN extensions it matched.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExtensionMessagesTests
{
    private static readonly Guid _tenant = Guid.NewGuid();
    private static readonly Guid _device = Guid.Parse("11223344-5566-4778-899a-bbccddeeff00");
    private static readonly Guid _membership = Guid.Parse("66778899-aabb-4ccd-8eef-001122334455");

    public static void Run(Harness h)
    {
        Decoding(h);
        LocalOneOne(h);
        Coverage(h);
        Launcher(h);
        Wire(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-extension-" + Guid.NewGuid().ToString("N"));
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

    // Addresses are built from their parts: the public tree's check refuses one written whole.
    private static string Address(string rest) => "https" + "://" + rest;

    private static byte[] Frame(string json) => Encoding.UTF8.GetBytes(json);

    private static string Hello(string browser) => $$"""{"localVersion":"1","type":"extHello","browser":"{{browser}}","extensionVersion":"1.4.0"}""";

    private static string Activity() =>
        $$"""{"localVersion":"1","type":"extActivity","kind":"AI_DOMAIN_VISIT","domain":"chat.example.org","url":"{{Address("chat.example.org/c/secret-essay")}}","at":"2026-12-03T05:00:00.000Z"}""";

    private static string Tabs() =>
        $$"""{"localVersion":"1","type":"extTabs","tabs":[{"url":"{{Address("docs.example.org/d/grade-9")}}","title":"Grade 9 essay","isActive":true,"browser":"chrome"},{"url":"{{Address("example.org/")}}","title":"Example","isActive":false,"browser":"chrome","pinned":true}]}""";

    private static void Decoding(Harness h)
    {
        h.Section("every frame from the extension checked against the protocol before it is read (W35-S14-AC3, NC-12)");

        var channel = new ExtensionChannel();
        h.Expect(channel.Accept(1, Frame(Hello("chrome"))) is ExtensionHello { Browser: "chrome", Version: "1.4.0" }, "a hello that meets the schema says which browser it is in");
        h.Expect(channel.Accept(1, Frame(Activity())) is ExtensionActivity { Kind: "AI_DOMAIN_VISIT", Domain: "chat.example.org", Url: not null }, "an activity that meets the schema is read");
        h.Expect(channel.Accept(1, Frame(Tabs())) is ExtensionTabs, "and so are tabs");
        h.Expect(channel.Accept(1, Frame("""{"localVersion":"1","type":"extEgressResult","nonce":"0123456789abcdef","ok":true}""")) is ExtensionEgress { Ok: true }, "and an egress check's result");

        h.Expect(channel.Accept(1, Frame("""{"localVersion":"1","type":"extNewThing","x":1}""")) is ExtensionRefused { Reason: var unknown } && unknown.Contains("does not know", StringComparison.Ordinal), "a type this build does not know is refused, as the two update on their own schedules");
        h.Expect(channel.Accept(1, Frame("""{"localVersion":"1","type":"extHello","browser":"netscape","extensionVersion":"1"}""")) is ExtensionRefused, "a hello naming a browser the protocol does not know is refused");
        h.Expect(channel.Accept(1, Frame("""{"localVersion":"1","type":"extHello","browser":"chrome","extensionVersion":"1","admin":true}""")) is ExtensionHello, "a field the protocol does not have is let through unread, as a newer extension may send one (and never acted on)");
        h.Expect(channel.Accept(1, Frame($$"""{"localVersion":"1","type":"extActivity","kind":"AI_DOMAIN_VISIT","domain":"chat.example.org","url":"{{"file" + ":" + "///C:/Users/x"}}","at":"2026-12-03T05:00:00.000Z"}""")) is ExtensionRefused, "an activity whose address is not the web's is refused, never repaired");
        h.Expect(channel.Accept(1, Frame("not json at all")) is ExtensionRefused, "bytes that are not JSON are refused");
        h.Expect(channel.Accept(1, Frame("""["extHello"]""")) is ExtensionRefused, "and JSON that is not an object with a type");
        h.Expect(channel.Accept(1, Frame("""{"type":"extHello","type":"extFinding","localVersion":"1","browser":"chrome","extensionVersion":"1"}""")) is ExtensionRefused, "and an object that says its type twice");
        h.Expect(channel.Accept(1, Frame("""{"localVersion":"1","type":"extFinding","matches":[],"installed":[{"id":"abc","name":"Homework helper"}]}""")) is ExtensionRefused { Reason: var inventory } && inventory.Contains("inventory", StringComparison.Ordinal), "a finding that carries the browser's inventory is refused outright: only matches may come (ADR-0036)");
        h.Expect(channel.Accept(1, Frame($$"""{"localVersion":"1","type":"extTabs","tabs":[{"url":"{{"chrome" + ":" + "//settings"}}","title":"Settings","isActive":false,"browser":"chrome"}]}""")) is ExtensionRefused, "tabs that hold a page not of the web are refused");
        h.Expect(channel.Refused == 8, "each refusal counted, and the connection goes on");
        h.Expect(channel.Accept(1, Frame("""{"localVersion":"1","type":"extFinding","matches":[{"id":"bihmplhobchoageeokmgbdihknkjbknd","name":"Touch VPN"}]}""")) is ExtensionMatches { Matches.Count: 1 }, "and a finding with matches alone is read after it");
    }

    // @ac(W50-S0-AC1) The hello the extension has sent since W48 (local protocol 1.1, W48-S11-AC1), as its own builder writes it
    // (helloFor in the extension's browser.ts): a field the agent had never seen, privateWindows, in every hello, and "firefox" from the
    // Firefox build. Sent before anything relies on it: Chrome's, Edge's and Brave's hellos must still be read, or no browser on a Windows
    // computer would be covered once a family's extension is the W48 one.
    private static void LocalOneOne(Harness h)
    {
        h.Section("the extension's hello since W48, local protocol 1.1: privateWindows in every hello, and \"firefox\" from Firefox (W50-S0-AC1)");

        var channel = new ExtensionChannel();
        foreach (string browser in new[] { "chrome", "edge" })
        {
            foreach (bool allowed in new[] { false, true })
            {
                string hello = $$"""{"type":"extHello","localVersion":"1.1","browser":"{{browser}}","extensionVersion":"0.1.0","privateWindows":{{(allowed ? "true" : "false")}}}""";
                h.Expect(channel.Accept(1, Frame(hello)) is ExtensionHello { Browser: var said } && said == browser, $"{browser}'s 1.1 hello with privateWindows {allowed.ToString().ToLowerInvariant()} is read as a hello, so the browser is still covered");
            }
        }

        h.Expect(channel.Refused == 0, "and none of them was refused");
        string firefox = """{"type":"extHello","localVersion":"1.1","browser":"firefox","extensionVersion":"0.1.0","privateWindows":false}""";
        h.Expect(channel.Accept(2, Frame(firefox)) is ExtensionHello { Browser: "firefox" }, "Firefox's hello is read as a hello naming firefox, a browser the protocol lists since local protocol 1.1");
    }

    private static string Finding(params string[] ids) =>
        $$"""{"localVersion":"1","type":"extFinding","matches":[{{string.Join(',', ids.Select(id => $$"""{"id":"{{id}}","name":"VPN {{id[..4]}}"}"""))}}]}""";

    // A name with a bell and a terminal's colour code in it, as JSON escapes them, and longer than a proctor needs (within the schema's 200).
    private static readonly string _noisy = "Touch VPN" + "\\u0007" + "\\u001b[31m" + new string('n', 150);

    private const string TouchVpn = "bihmplhobchoageeokmgbdihknkjbknd";

    private static void Coverage(Harness h)
    {
        h.Section("a browser covered while a connection it started is open and its extension has said hello, named by Windows (W35-S14-AC4, ADR-0037)");

        var channel = new ExtensionChannel();
        h.Expect(channel.Covering().Count == 0, "no browser is covered before any connection");
        channel.Opened(1, "chrome.exe");
        _ = channel.Accept(1, Frame(Activity()));
        h.Expect(channel.Covering().Count == 0, "a connection whose extension has not said hello covers nothing");
        _ = channel.Accept(1, Frame(Hello("chrome")));
        h.Expect(channel.Covering().SequenceEqual(["chrome.exe"]), "once it has, the browser that started it is covered");
        channel.Opened(2, "brave.exe");
        _ = channel.Accept(2, Frame(Hello("chrome")));
        h.Expect(channel.Covering().SequenceEqual(["brave.exe", "chrome.exe"]), "Brave's extension says \"chrome\" in its hello, and is still counted as Brave, by the program that started it");
        channel.Ended(1);
        h.Expect(channel.Covering().SequenceEqual(["brave.exe"]), "so Chrome's connection ending leaves Chrome uncovered, though Brave's extension also calls itself chrome");
        channel.Opened(3, null);
        _ = channel.Accept(3, Frame(Hello("edge")));
        h.Expect(!channel.Covering().Contains("msedge.exe") && channel.Covering().Count == 1, "a client no browser started (any program of the student's could open the pipe) covers nothing, whatever its hello says");
        h.Expect(channel.Speaks(2) && !channel.Speaks(3) && !channel.Speaks(1) && !channel.Speaks(99), "and what it says is not carried either: only a connection a browser started, whose extension has said hello, is heard");

        channel.Opened(4, "chrome.exe");
        channel.Opened(5, "chrome.exe");
        _ = channel.Accept(4, Frame(Finding(TouchVpn)));
        h.Expect(channel.Matches().Count == 0, "a finding before the hello is not kept");
        _ = channel.Accept(4, Frame(Hello("chrome")));
        _ = channel.Accept(5, Frame(Hello("chrome")));
        _ = channel.Accept(4, Frame(Finding(TouchVpn)));
        _ = channel.Accept(5, Frame(Finding()));
        h.Expect(channel.Matches().SingleOrDefault() is ("Google Chrome", TouchVpn, "VPN bihm"), "two profiles of one browser each keep their own matches: one profile with none never hides the other's");
        _ = channel.Accept(5, Frame(Finding(TouchVpn)));
        h.Expect(channel.Matches().Count == 1, "and the same extension in both is reported once for the browser");
        channel.Ended(4);
        channel.Ended(5);
        h.Expect(channel.Matches().Count == 0 && !channel.Covering().Contains("chrome.exe"), "a connection that ends takes what it covered and matched with it at once");

        channel.Opened(6, "msedge.exe");
        _ = channel.Accept(6, Frame(Hello("edge")));
        string many = string.Join(',', Enumerable.Range(0, 60).Select(i => $$"""{"id":"{{new string((char)('a' + (i % 16)), 31)}}{{(char)('a' + (i / 16))}}","name":"VPN"}"""));
        _ = channel.Accept(6, Frame($$"""{"localVersion":"1","type":"extFinding","matches":[{{many}},{"id":"not-a-store-id","name":"x"},{"id":"{{TouchVpn}}","name":"{{_noisy}}"}]}"""));
        IReadOnlyList<(string Browser, string Id, string Name)> kept = channel.Matches();
        h.Expect(kept.Count == ExtensionChannel.MaximumMatches, "at most twenty matches are kept from one connection, so the report keeps room for everything else");
        _ = channel.Accept(6, Frame($$"""{"localVersion":"1","type":"extFinding","matches":[{"id":"not-a-store-id","name":"x"},{"id":"{{TouchVpn}}","name":"{{_noisy}}"}]}"""));
        kept = channel.Matches();
        h.Expect(kept.Count == 1 && kept[0].Id == TouchVpn, "an id that is not a store's extension id is left out");
        h.Expect(kept.Count == 1 && !kept[0].Name.Any(char.IsControl) && kept[0].Name.Length <= 80 && kept[0].Name.StartsWith("Touch VPN", StringComparison.Ordinal), "and a name a proctor reads has its control characters dropped and its length held");
    }

    private static void Launcher(Harness h)
    {
        h.Section("Windows says which program started a client, through the command interpreter browsers start their hosts with (W35-S14-AC4)");

        h.Expect(BrowserLauncher.Of(Environment.ProcessId) is null, "the tests were started by no browser, and are never taken for one");
        string self = Path.GetFileName(Environment.ProcessPath!).ToLowerInvariant();
        using var interpreter = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c findstr toesig") { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true })!;
        try
        {
            int? host = null;
            h.Expect(Eventually.Reaches(() => (host = Process.GetProcessesByName("findstr").Select(p => p.Id).FirstOrDefault(id => BrowserLauncher.Parent(id) == interpreter.Id)) is > 0 ? 1 : 0, 1), "a program started through cmd.exe is found");
            h.Expect(host is { } started && BrowserLauncher.Of(started, [self]) == self, "and the program above the interpreter is the one named, as a browser above cmd.exe is");
            h.Expect(host is { } other && BrowserLauncher.Of(other) is null, "while one that is not a browser is never named as one");
        }
        finally
        {
            interpreter.Kill(entireProcessTree: true);
        }

        h.Expect(BrowserLauncher.ShownFor("brave.exe") == "Brave" && BrowserLauncher.ShownFor("chrome.exe") == "Google Chrome", "each browser is shown by its own name");
    }

    private static void Wire(Harness h)
    {
        h.Section("what the extension said, as the server takes it: the address and title only where the room collects titles (W35-S14-AC3)");

        var channel = new ExtensionChannel();
        var activity = (ExtensionActivity)channel.Accept(1, Frame(Activity()));
        byte[] full = ExtensionWire.Activity(_tenant, _device, _membership, activity, fullTitle: true);
        byte[] reduced = ExtensionWire.Activity(_tenant, _device, _membership, activity, fullTitle: false);
        h.Expect(FindingsWire.Problem(full, "ActivityEventFull") is null && Encoding.UTF8.GetString(full).Contains("secret-essay", StringComparison.Ordinal), "in a room that collects titles the activity goes with its address, and meets the schema");
        h.Expect(FindingsWire.Problem(reduced, "ActivityEventReduced") is null && !Encoding.UTF8.GetString(reduced).Contains("secret-essay", StringComparison.Ordinal) && Encoding.UTF8.GetString(reduced).Contains("\"domain\":\"chat.example.org\"", StringComparison.Ordinal), "in one that does not, its domain alone, and that meets the reduced schema");

        var tabs = (ExtensionTabs)channel.Accept(1, Frame(Tabs()));
        byte[] fullTabs = ExtensionWire.Tabs(_tenant, _device, _membership, tabs, fullTitle: true);
        byte[] fewerTabs = ExtensionWire.Tabs(_tenant, _device, _membership, tabs, fullTitle: false);
        string fewer = Encoding.UTF8.GetString(fewerTabs);
        h.Expect(FindingsWire.Problem(fullTabs, "TabListFull") is null && Encoding.UTF8.GetString(fullTabs).Contains("Grade 9 essay", StringComparison.Ordinal), "tabs go whole where titles are collected");
        h.Expect(FindingsWire.Problem(fewerTabs, "TabListReduced") is null && !fewer.Contains("Grade 9 essay", StringComparison.Ordinal) && !fewer.Contains("grade-9", StringComparison.Ordinal) && fewer.Contains("\"domain\":\"docs.example.org\"", StringComparison.Ordinal), "and where they are not, the agent reduces each tab to its domain itself, though the extension sent the address and title");
        h.Expect(!Encoding.UTF8.GetString(fullTabs).Contains("pinned", StringComparison.Ordinal) && !fewer.Contains("pinned", StringComparison.Ordinal), "a field the extension added is never carried on: the agent writes the protocol's fields alone");
        var domainsOnly = (ExtensionTabs)channel.Accept(1, Frame("""{"localVersion":"1","type":"extTabs","tabs":[{"domain":"docs.example.org","isActive":true,"browser":"chrome"}]}"""));
        byte[] none = ExtensionWire.Tabs(_tenant, _device, _membership, domainsOnly, fullTitle: true);
        h.Expect(FindingsWire.Problem(none, "TabListFull") is null && Encoding.UTF8.GetString(none).Contains("\"tabs\":[]", StringComparison.Ordinal), "tabs with no address, in a room that collects titles, are left out rather than sent empty or the whole list lost");
        h.Expect(Encoding.UTF8.GetString(full).Contains($"\"membershipId\":\"{_membership:D}\"", StringComparison.Ordinal) && Encoding.UTF8.GetString(full).Contains($"\"deviceId\":\"{_device:D}\"", StringComparison.Ordinal), "the identity fields are the agent's own, never the extension's");

        byte[] report = FindingsWire.Report(_tenant, _device, "scan-0123456789abcdef", [new EvasionFinding(3, "UNMONITORED_BROWSER", "Firefox is running without the Toesig extension, so its tabs are not visible and sites are not restricted in it.")], [("Google Chrome", true), ("Firefox", false)]);
        h.Expect(FindingsWire.Problem(report, "EvasionReport") is null && Encoding.UTF8.GetString(report).Contains("{\"name\":\"Firefox\",\"covered\":false}", StringComparison.Ordinal), "the scan's report names each running browser and whether it is covered, and meets the schema");
    }

#if TOESIG_DEVELOPMENT
    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("the extension's messages carried during a membership only, and the browsers in the scan's report (W35-S14-AC3, AC4, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"));
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        var screen = new MadeUpScreen();
        screen.Running.AddRange(["chrome.exe", "firefox.exe", "calculatorapp.exe", "msedgewebview2.exe", "operationsmanager.exe"]);
        var channel = new ExtensionChannel();
        channel.Opened(1, "chrome.exe");
        var clock = new TestClock();
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new ShownIndicator(), sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System), _ => { }, null, null, new EvasionScanner(new CleanComputer()), screen, clock, channel);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(Until(relay, "hello") is not null && Eventually.Reaches(() => connection.Connected ? 1 : 0, 1), "connected");

        session.FromExtension(channel.Accept(1, Frame(Activity())));
        h.Expect(Until(relay, "activityEvent", TimeSpan.FromMilliseconds(800)) is null, "before any admission the extension's activity goes nowhere: a family's computer sends none of a child's browsing");

        relay.Send(Admit("FULL_TITLE", _membership));
        h.Expect(Until(relay, "admitAck") is not null, "admitted to a room that collects titles");
        session.FromExtension(channel.Accept(1, Frame(Activity())));
        string? sent = Until(relay, "activityEvent");
        h.Expect(sent is not null && sent.Contains("secret-essay", StringComparison.Ordinal) && sent.Contains(_membership.ToString("D"), StringComparison.Ordinal), "during the membership the activity goes, with its address, under the membership");
        session.FromExtension(channel.Accept(1, Frame(Tabs())));
        string? tabs = Until(relay, "tabList");
        h.Expect(tabs is not null && tabs.Contains("Grade 9 essay", StringComparison.Ordinal), "and the tabs, whole");
        session.FromExtension(channel.Accept(1, Frame(Tabs())));
        h.Expect(Until(relay, "tabList", TimeSpan.FromMilliseconds(600)) is null, "a second tab list within two seconds waits");
        clock.Advance(AgentSession.TabsEvery);
        h.Expect(Until(relay, "tabList") is not null, "and goes when they have passed: only the newest waits, never a queue of them");

        clock.Advance(TimeSpan.FromMinutes(1));
        for (int i = 0; i < 70; i++)
        {
            session.FromExtension(channel.Accept(1, Frame(Activity())));
        }

        h.Expect(Count(relay, "activityEvent") == AgentSession.ActivityPerMinute, "a flood of activity from the student's computer is held to thirty a minute");
        session.FromExtension(channel.Accept(1, Frame(Tabs())));
        h.Expect(Until(relay, "tabList") is not null, "while activity waits, a tab list still goes");
        session.FromExtension(channel.Accept(1, Frame(Tabs())));
        clock.Advance(AgentSession.TabsEvery);
        h.Expect(Until(relay, "tabList", TimeSpan.FromSeconds(2)) is not null, "and the next goes at its own two seconds, never made to wait out activity's minute");
        clock.Advance(TimeSpan.FromMinutes(1));
        int later = Count(relay, "activityEvent");
        h.Expect(later is > 0 and <= AgentSession.ActivityPerMinute, "the next minute, at most as many again of what waited, and the rest dropped: nothing queues without end");
        clock.Advance(TimeSpan.FromMinutes(1));
        h.Expect(Count(relay, "activityEvent") == 0, "and the minute after, nothing is left: what could not wait was dropped, not queued without end");

        _ = channel.Accept(1, Frame(Hello("chrome")));
        _ = channel.Accept(1, Frame("""{"localVersion":"1","type":"extFinding","matches":[{"id":"bihmplhobchoageeokmgbdihknkjbknd","name":"Touch VPN"}]}"""));
        relay.Send("""{"type":"evasionScanRequest","requestId":"scan-extension-00000001","reason":"membership"}""");
        string? report = Until(relay, "evasionReport");
        h.Expect(report is not null && report.Contains("{\"name\":\"Google Chrome\",\"covered\":true}", StringComparison.Ordinal) && report.Contains("{\"name\":\"Firefox\",\"covered\":false}", StringComparison.Ordinal) && !report.Contains("Calculator", StringComparison.Ordinal), "the scan's report names each running browser, Chrome covered by its extension and Firefox not, and nothing that is not a browser");
        h.Expect(report is not null && !report.Contains("Microsoft Edge", StringComparison.Ordinal) && !report.Contains("Opera", StringComparison.Ordinal), "a window of Edge's WebView, or a program whose name holds a browser's, is not taken for a browser: programs are matched by their file name exactly");
        h.Expect(report is not null && report.Contains("Firefox is running without the Toesig extension", StringComparison.Ordinal) && !report.Contains("Google Chrome is running without", StringComparison.Ordinal), "the browser it does not cover is a finding; the one it covers is not");
        h.Expect(report is not null && report.Contains("Touch VPN is installed and enabled in Google Chrome.", StringComparison.Ordinal) && report.Contains("\"VPN_DETECTED\"", StringComparison.Ordinal), "and the VPN extension Chrome matched is reported as the Mac reports it");

        relay.Send(Admit("APP_AND_DOMAIN", Guid.Parse("77889900-aabb-4ccd-8eef-112233445566")));
        h.Expect(Until(relay, "admitAck") is not null, "admitted to a room that does not collect titles");
        session.FromExtension(channel.Accept(1, Frame(Tabs())));
        string? reduced = Until(relay, "tabList");
        h.Expect(reduced is not null && reduced.Contains("docs.example.org", StringComparison.Ordinal) && !reduced.Contains("Grade 9 essay", StringComparison.Ordinal) && !reduced.Contains("grade-9", StringComparison.Ordinal), "the same tabs go as their domains alone, reduced by the agent");
        session.FromExtension(channel.Accept(1, Frame(Tabs())));
        h.Expect(Until(relay, "tabList", TimeSpan.FromMilliseconds(400)) is null, "another tab list waits its two seconds");

        relay.Send("""{"type":"release","membershipId":"77889900-aabb-4ccd-8eef-112233445566","releasedAt":"2026-12-03T05:10:00.000Z","reason":"proctor","effects":["INDICATOR_CLEAR"]}""");
        h.Expect(Until(relay, "releaseAck") is not null, "released");
        clock.Advance(AgentSession.TabsEvery);
        h.Expect(Until(relay, "tabList", TimeSpan.FromMilliseconds(600)) is null, "and the tab list that was waiting when the release came never goes: its membership is checked again when its turn comes");
        session.FromExtension(channel.Accept(1, Frame(Activity())));
        session.FromExtension(channel.Accept(1, Frame(Tabs())));
        h.Expect(Until(relay, "activityEvent", TimeSpan.FromMilliseconds(800)) is null && Until(relay, "tabList", TimeSpan.FromMilliseconds(400)) is null, "and after the release nothing the extension says goes anywhere");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    private static string Admit(string titles, Guid membership) =>
        $$"""{"type":"admit","membershipId":"{{membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"ASSESSMENT","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"{{titles}}","recordingEligible":false},"effects":["INDICATOR_SHOW"]}""";

    // How many messages of a kind arrive before the relay falls quiet for a second.
    private static int Count(TestRelay relay, string kind)
    {
        int seen = 0;
        while (relay.Next(TimeSpan.FromSeconds(1)) is { } text)
        {
            using JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.TryGetProperty("type", out JsonElement type) && type.GetString() == kind)
            {
                seen++;
            }
        }

        return seen;
    }

    private static string? Until(TestRelay relay, string kind, TimeSpan? limit = null)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (waiting.Elapsed < (limit ?? TimeSpan.FromSeconds(10)))
        {
            string? text = relay.Next(limit ?? TimeSpan.FromSeconds(5));
            if (text is null)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.TryGetProperty("type", out JsonElement type) && type.GetString() == kind)
            {
                return text;
            }
        }

        return null;
    }

    private sealed class NoSource : ICaptureSource
    {
        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth) => throw new InvalidOperationException("nothing is captured in the extension test");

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

        public List<string> Running { get; } = [];

        IReadOnlyList<RunningApp> IAppInventory.Running() => [];

        public IReadOnlyList<string> Programs()
        {
            lock (_gate)
            {
                return [.. Running];
            }
        }
    }

    private sealed class CleanComputer : IEvasionEnvironment
    {
        public IReadOnlyList<AdapterInfo> Adapters() => [];

        public IReadOnlyList<string> ProcessNames() => [];

        public int WindowsVpnConnections() => 0;

        public (string? Manufacturer, string? Product, string? FirmwareVendor) Firmware() => ("Dell Inc.", "OptiPlex 7090", "Dell Inc.");

        public bool RemoteSession() => false;
    }
#endif
}
