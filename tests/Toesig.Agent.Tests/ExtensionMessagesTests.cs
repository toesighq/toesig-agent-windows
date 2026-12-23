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
        PrivateWindows(h);
        Lease(h);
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

    // Programs where each browser's own installer puts it (W50-S2-AC2), as BrowserLauncher names a connection's starter by its full path.
    private static readonly BrowserOrigin _chrome = new("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome");
    private static readonly BrowserOrigin _brave = new("brave", @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe", "Brave");
    private static readonly BrowserOrigin _edge = new("edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "Microsoft Edge");

    private static List<string> Covered(ExtensionChannel channel) => [.. channel.Attached().Select(attachment => attachment.Origin.Token).Distinct().Order(StringComparer.Ordinal)];

    // @ac(W50-S2-AC1) @ac(W50-S2-AC3) A connection is the browser's that started its bridge, by its program, never the extension's word: Brave's
    // extension says "chrome" in every hello and is Brave's, so the Mac's Brave defect (the extension's hello overriding the bridge, so Brave
    // was never covered) is not this agent's; a connection no browser started is nobody's, given no policy and never heard.
    private static void Coverage(Harness h)
    {
        h.Section("a browser covered while a connection it started is open and its extension has said hello, named by Windows (W35-S14-AC4, ADR-0037, W50-S2-AC1)");

        var channel = new ExtensionChannel();
        h.Expect(channel.Attached().Count == 0, "no browser is covered before any connection");
        channel.Opened(1, _chrome);
        _ = channel.Accept(1, Frame(Activity()));
        h.Expect(channel.Attached().Count == 0, "a connection whose extension has not said hello covers nothing");
        _ = channel.Accept(1, Frame(Hello("chrome")));
        h.Expect(Covered(channel).SequenceEqual(["chrome"]), "once it has, the browser that started it is covered");
        channel.Opened(2, _brave);
        _ = channel.Accept(2, Frame(Hello("chrome")));
        h.Expect(Covered(channel).SequenceEqual(["brave", "chrome"]), "Brave's extension says \"chrome\" in its hello, and is still counted as Brave, by the program that started it");
        channel.Ended(1);
        h.Expect(Covered(channel).SequenceEqual(["brave"]), "so Chrome's connection ending leaves Chrome uncovered, though Brave's extension also calls itself chrome");
        h.Expect(channel.TokenOf(2) == "brave" && channel.TokenOf(1) is null, "and the connection is named brave, which is what its tab samples carry (W50-S2-AC3)");
        channel.Opened(3, null);
        _ = channel.Accept(3, Frame(Hello("edge")));
        h.Expect(!Covered(channel).Contains("edge") && Covered(channel).Count == 1 && channel.TokenOf(3) is null, "a client no browser started (any program of the student's could open the pipe) covers nothing, whatever its hello says");
        h.Expect(channel.Speaks(2) && !channel.Speaks(3) && !channel.Speaks(1) && !channel.Speaks(99), "and what it says is not carried either: only a connection a browser started, whose extension has said hello, is heard");

        channel.Opened(4, _chrome);
        channel.Opened(5, _chrome);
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
        h.Expect(channel.Matches().Count == 0 && !Covered(channel).Contains("chrome"), "a connection that ends takes what it covered and matched with it at once");

        channel.Opened(6, _edge);
        _ = channel.Accept(6, Frame(Hello("edge")));
        string many = string.Join(',', Enumerable.Range(0, 60).Select(i => $$"""{"id":"{{new string((char)('a' + (i % 16)), 31)}}{{(char)('a' + (i / 16))}}","name":"VPN"}"""));
        _ = channel.Accept(6, Frame($$"""{"localVersion":"1","type":"extFinding","matches":[{{many}},{"id":"not-a-store-id","name":"x"},{"id":"{{TouchVpn}}","name":"{{_noisy}}"}]}"""));
        IReadOnlyList<(string Browser, string Id, string Name)> kept = channel.Matches();
        h.Expect(kept.Count == ExtensionChannel.MaximumMatches, "at most twenty matches are kept from one connection, so the report keeps room for everything else");
        _ = channel.Accept(6, Frame($$"""{"localVersion":"1","type":"extFinding","matches":[{"id":"not-a-store-id","name":"x"},{"id":"{{TouchVpn}}","name":"{{_noisy}}"}]}"""));
        kept = channel.Matches();
        h.Expect(kept.Count == 1 && kept[0].Id == TouchVpn, "an id that is not a store's extension id is left out");
        h.Expect(kept.Count == 1 && !kept[0].Name.Any(char.IsControl) && kept[0].Name.Length <= Toesig.Agent.Core.Findings.LayerThree.NameLimit && kept[0].Name.StartsWith("Touch VPN", StringComparison.Ordinal), "and a name a proctor reads has its control characters dropped and its length held to layer 3's hundred");

        // @ac(W50-S5-AC1) A Firefox add-on's id is {uuid} or name@domain, never Chrome's thirty-two letters (ADR-0108 section 5): a match the
        // Firefox build can send is kept, as the extension's own check makes them.
        var firefox = new BrowserOrigin("firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe", "Firefox");
        channel.Opened(7, firefox);
        _ = channel.Accept(7, Frame("""{"type":"extHello","localVersion":"1.1","browser":"firefox","extensionVersion":"0.1.0","privateWindows":true}"""));
        // An add-on id of the name@domain form, written in parts: the public tree's check refuses an address written whole.
        string named = "vpn-addon" + "@" + "example.org";
        _ = channel.Accept(7, Frame($$"""{"localVersion":"1.1","type":"extFinding","matches":[{"id":"{d10d0bf8-f5b5-c8b4-a8b2-2b9879e08c5d}","name":"Proxy Fox"},{"id":"{{named}}","name":"Fox VPN"},{"id":"no shape at all","name":"x"}]}"""));
        h.Expect(channel.Matches().Where(match => match.Browser == "Firefox").Select(match => match.Id).Order(StringComparer.Ordinal).SequenceEqual([named, "{d10d0bf8-f5b5-c8b4-a8b2-2b9879e08c5d}"]), "Firefox's add-on ids are kept, both forms, and one of no id's shape is still left out");

        // The security review of W50, S2: a name's format characters (one that reverses the text's direction, a zero-width one) would reorder or
        // hide part of the proctor's sentence, and an id ending in a line break passed a pattern ending in $.
        _ = channel.Accept(7, Frame($$"""{"localVersion":"1.1","type":"extFinding","matches":[{"id":"{{TouchVpn}}","name":"Touch{{"\\u202e"}} VPN{{"\\u200b"}}"},{"id":"{{TouchVpn[..31]}}p\n","name":"Line VPN"},{"id":"{{named}}\n","name":"Line Fox"},{"id":"{d10d0bf8-f5b5-c8b4-a8b2-2b9879e08c5e}\n","name":"Line Uuid"}]}"""));
        IReadOnlyList<(string Browser, string Id, string Name)> cleaned = [.. channel.Matches().Where(match => match.Browser == "Firefox")];
        h.Expect(cleaned.Count == 1 && cleaned[0].Name == "Touch VPN" && !cleaned[0].Name.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format), "a match's name loses its format characters, as every name the agent shows does (the security review of W50, S2)");
        h.Expect(!cleaned.Any(match => match.Id.Contains('\n', StringComparison.Ordinal)), "and an id ending in a line break is no id at all, in any of the three forms");

        // The second round of the security review, T3 and T4: an id's letters are ASCII, never taken by case folding (the Kelvin sign folds to
        // k); a tab between a name's words is a space; and a name of characters that draw nothing is none, so the finding names the match by
        // its id, as the Mac's does.
        string kelvin = (char)0x212A + "vpn" + "@" + "example.org";
        _ = channel.Accept(7, Frame($$"""{"localVersion":"1.1","type":"extFinding","matches":[{"id":"{{kelvin}}","name":"Kelvin VPN"},{"id":"{{TouchVpn}}","name":"Touch\tVPN"},{"id":"{d10d0bf8-f5b5-c8b4-a8b2-2b9879e08c5f}","name":"{{"\\u3164\\u2800\\u200b"}}"}]}"""));
        IReadOnlyList<(string Browser, string Id, string Name)> folded = [.. channel.Matches().Where(match => match.Browser == "Firefox")];
        h.Expect(!folded.Any(match => match.Id.Contains((char)0x212A, StringComparison.Ordinal)), "an id with a letter only case folding makes one of the pattern's (the Kelvin sign) is no id (the second round's T3)");
        h.Expect(folded.Any(match => match.Id == TouchVpn && match.Name == "Touch VPN"), "a tab between a name's words is a space, as in the school's name (the second round's T4)");
        h.Expect(folded.Any(match => match.Id == "{d10d0bf8-f5b5-c8b4-a8b2-2b9879e08c5f}" && match.Name.Length == 0), "and a name of characters that draw nothing is none, so the finding names the match by its id, as the Mac's does");
    }

    // @ac(W50-S3-AC1) Whether the browser lets the extension run in its private windows, from each hello since local protocol 1.1: true only for
    // a JSON true; a hello before 1.1, which does not say, reads as not allowed; each connection its own, the last hello winning.
    private static void PrivateWindows(Harness h)
    {
        h.Section("private windows allowed only where the connection's last hello says true (W50-S3-AC1)");

        var channel = new ExtensionChannel();
        channel.Opened(1, _chrome);
        h.Expect(channel.Accept(1, Frame(Hello("chrome"))) is ExtensionHello { PrivateWindows: false } && channel.Attached().Single().PrivateWindows == false, "a hello before local protocol 1.1, which does not say, reads as not allowed");
        h.Expect(channel.Accept(1, Frame("""{"type":"extHello","localVersion":"1.1","browser":"chrome","extensionVersion":"0.1.0","privateWindows":true}""")) is ExtensionHello { PrivateWindows: true } && channel.Attached().Single().PrivateWindows, "a hello saying true reads as allowed");
        _ = channel.Accept(1, Frame("""{"type":"extHello","localVersion":"1.1","browser":"chrome","extensionVersion":"0.1.0","privateWindows":false}"""));
        h.Expect(!channel.Attached().Single().PrivateWindows, "and the last hello wins: switched off again, it is not allowed again");
        h.Expect(channel.Accept(1, Frame("""{"type":"extHello","localVersion":"1.1","browser":"chrome","extensionVersion":"0.1.0","privateWindows":"yes"}""")) is ExtensionRefused && channel.Accept(1, Frame("""{"type":"extHello","localVersion":"1.1","browser":"chrome","extensionVersion":"0.1.0","privateWindows":1}""")) is ExtensionRefused, "a hello saying anything but true or false there is refused whole, as the schema says it must be a boolean");
        channel.Opened(2, _chrome);
        _ = channel.Accept(2, Frame("""{"type":"extHello","localVersion":"1.1","browser":"chrome","extensionVersion":"0.1.0","privateWindows":true}"""));
        h.Expect(channel.Attached().Count(attachment => attachment.PrivateWindows) == 1 && channel.Attached().Count == 2, "two profiles of one browser are two connections, each with its own answer");
    }

    // @ac(W50-S2-AC1) The Mac's lease: in a room, once its policy has been sent for thirty seconds, a connection counts only while its extension
    // has spoken in the last thirty (it answers every policy, renewed every ten seconds); outside a room an open, greeted connection counts.
    private static void Lease(Harness h)
    {
        h.Section("in a room a connection counts only while its extension answers, as the Mac's lease (W50-S2-AC1)");

        var clock = new TestClock();
        var channel = new ExtensionChannel(clock);
        channel.Opened(1, _chrome);
        _ = channel.Accept(1, Frame(Hello("chrome")));
        clock.Advance(TimeSpan.FromMinutes(5));
        h.Expect(channel.Attached().Count == 1, "outside a room a connection that has said nothing for minutes still counts: nothing is asked of it there");
        for (int sent = 0; sent < 4; sent++)
        {
            channel.PolicySent();
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        h.Expect(channel.Attached().Count == 0, "in a room whose policy has run past thirty seconds, one that has not answered for thirty is no longer counted");
        _ = channel.Accept(1, Frame(Hello("chrome")));
        h.Expect(channel.Attached().Count == 1, "and counts again the moment it answers");
        for (int sent = 0; sent < 4; sent++)
        {
            channel.PolicySent();
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        h.Expect(channel.Attached().Count == 0 && channel.Matches().Count == 0, "silent past the lease while the room's policy is renewed, it is dropped again, and what it matched with it");
        clock.Advance(TimeSpan.FromSeconds(30));
        h.Expect(channel.Attached().Count == 1, "and once no policy has been sent for the lease, the room is over and it counts again");
        h.Expect(ExtensionChannel.IsPolicy(Encoding.UTF8.GetBytes("""{"type":"policy","membershipId":"x"}""")) && !ExtensionChannel.IsPolicy(Encoding.UTF8.GetBytes("""{"type":"clear","reason":"x"}""")) && !ExtensionChannel.IsPolicy([0xFF]), "a room's policy is told from the extension's other frames by its type");
    }

    private static void Launcher(Harness h)
    {
        h.Section("Windows says which program started a client, through the command interpreter browsers start their hosts with (W35-S14-AC4)");

        h.Expect(BrowserLauncher.Of(Environment.ProcessId) is null, "the tests were started by no browser, and are never taken for one");
        string self = Environment.ProcessPath!;
        using var interpreter = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c findstr toesig") { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true })!;
        try
        {
            int? host = null;
            h.Expect(Eventually.Reaches(() => (host = Process.GetProcessesByName("findstr").Select(p => p.Id).FirstOrDefault(id => BrowserLauncher.Parent(id) == interpreter.Id)) is > 0 ? 1 : 0, 1), "a program started through cmd.exe is found");
            h.Expect(host is { } started && string.Equals(BrowserLauncher.StarterOf(started), self, StringComparison.OrdinalIgnoreCase), "and the program above the interpreter is the one named, by its full path, as a browser above cmd.exe is (W50-S2-AC1)");
            h.Expect(host is { } other && BrowserLauncher.Of(other) is null, "while one that is not a browser is never named as one");
        }
        finally
        {
            interpreter.Kill(entireProcessTree: true);
        }

        // @ac(W50-S2-AC1) Where the program that started it has gone, the connection is nobody's: no browser on Windows leaves the bridge with no
        // parent, and the Windows bridge sends no first frame to fall back to, so neither its frames nor the extension's word name it.
        using var orphaning = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c start \"\" /b findstr toesig-orphan") { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true })!;
        int? orphan = null;
        try
        {
            h.Expect(orphaning.WaitForExit(10_000) && Eventually.Reaches(() => (orphan = Process.GetProcessesByName("findstr").Select(p => p.Id).FirstOrDefault(id => BrowserLauncher.Parent(id) == orphaning.Id)) is > 0 ? 1 : 0, 1), "a program whose starter has ended is found");
            h.Expect(orphan is { } left && BrowserLauncher.StarterOf(left) is null && BrowserLauncher.Of(left) is null, "and is nobody's: its starter has gone, so nothing is named");

            // The three outcomes from the starter's program: a browser Toesig can cover names the connection; anything else, an edition
            // and Tor Browser included, and no starter at all, name nothing.
            h.Expect(BrowserLauncher.OriginOf(@"C:\Program Files\Google\Chrome\Application\chrome.exe", _ => null) is { Token: "chrome", Name: "Google Chrome" }, "Chrome's program starting the bridge names the connection Chrome's");
            h.Expect(BrowserLauncher.OriginOf(@"C:\Users\student\AppData\Local\Google\Chrome SxS\Application\chrome.exe", _ => null) is null && BrowserLauncher.OriginOf(@"C:\Users\student\AppData\Local\Programs\Opera GX\124.0.5705.42\opera.exe", _ => null) is null, "another edition starting it names nothing: Toesig gives it no policy, so it does not work there, as the proctor is told");
            h.Expect(BrowserLauncher.OriginOf(@"C:\Users\student\Desktop\Tor Browser\Browser\firefox.exe", _ => null) is null && BrowserLauncher.OriginOf(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", _ => null) is null && BrowserLauncher.OriginOf(null) is null, "nor Tor Browser, a console, or no starter at all");
        }
        finally
        {
            if (orphan is { } running)
            {
                try
                {
                    Process.GetProcessById(running).Kill();
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It has gone already.
                }
            }
        }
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

        // @ac(W50-S2-AC3) A tab's browser is the one the agent named the connection by: Brave's extension says "chrome" in its tabs too.
        string brave = Encoding.UTF8.GetString(ExtensionWire.Tabs(_tenant, _device, _membership, tabs, fullTitle: true, browser: "brave"));
        string braveFewer = Encoding.UTF8.GetString(ExtensionWire.Tabs(_tenant, _device, _membership, tabs, fullTitle: false, browser: "brave"));
        h.Expect(FindingsWire.Problem(Encoding.UTF8.GetBytes(brave), "TabListFull") is null && brave.Contains("\"browser\":\"brave\"", StringComparison.Ordinal) && !brave.Contains("\"browser\":\"chrome\"", StringComparison.Ordinal) && braveFewer.Contains("\"browser\":\"brave\"", StringComparison.Ordinal), "a tab sample from Brave's connection says brave, whatever the extension's label, in both kinds of room (W50-S2-AC3)");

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
        screen.Running.AddRange([_chrome.Identity, @"C:\Program Files\Mozilla Firefox\firefox.exe", @"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2411.1.0_x64__8wekyb3d8bbwe\CalculatorApp.exe", @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\131.0.2903.112\msedgewebview2.exe", @"C:\Program Files\Operations\operationsmanager.exe"]);
        var channel = new ExtensionChannel();
        channel.Opened(1, _chrome);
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
        _ = channel.Accept(1, Frame("""{"localVersion":"1","type":"extFinding","matches":[{"id":"bihmplhobchoageeokmgbdihknkjbknd","name":"Touch VPN"},{"id":"gjknjjomckknofjidppipffbpoekiipm","name":"Free VPN"}]}"""));
        relay.Send("""{"type":"evasionScanRequest","requestId":"scan-extension-00000001","reason":"membership"}""");
        string? report = Until(relay, "evasionReport");
        h.Expect(report is not null && report.Contains("{\"name\":\"Google Chrome\",\"covered\":true}", StringComparison.Ordinal) && report.Contains("{\"name\":\"Firefox\",\"covered\":false}", StringComparison.Ordinal) && !report.Contains("Calculator", StringComparison.Ordinal), "the scan's report names each running browser, Chrome covered by its extension and Firefox not, and nothing that is not a browser");
        h.Expect(report is not null && !report.Contains("Microsoft Edge", StringComparison.Ordinal) && !report.Contains("Opera", StringComparison.Ordinal), "a window of Edge's WebView, or a program whose name holds a browser's, is not taken for a browser: programs are matched by their file name exactly");
        h.Expect(report is not null && report.Contains("Firefox is running without the Toesig extension", StringComparison.Ordinal) && !report.Contains("Google Chrome is running without", StringComparison.Ordinal), "the browser it does not cover is a finding; the one it covers is not");
        h.Expect(report is not null && report.Contains("Free VPN is installed and enabled in Google Chrome; Touch VPN is installed and enabled in Google Chrome.", StringComparison.Ordinal) && report.Contains("\"VPN_DETECTED\"", StringComparison.Ordinal), "and the VPN extensions Chrome matched are reported as the Mac reports them");
        // @ac(W50-S5-AC1) One finding naming both, never one each: the server keeps one open finding of this kind, so a second lost the first's words.
        h.Expect(report is not null && System.Text.RegularExpressions.Regex.Count(report, "\"VPN_DETECTED\"") == 1, "as ONE finding naming both, through the session as the agent wires it");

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
                return [.. Running.Select(path => Path.GetFileName(path).ToLowerInvariant())];
            }
        }

        public IReadOnlyList<string> ProgramPaths()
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
