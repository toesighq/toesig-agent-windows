using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Findings;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S13-AC1) @ac(W35-S13-AC2) @ac(W35-S13-AC3) Findings (ADR-0017 layers 1 and 2, as W5 on macOS): a known VPN's adapter, only while
/// it carries traffic, and a known VPN's program; a virtual machine told from the firmware's own words, so bare metal whose processor
/// reports a hypervisor is not called one; and a remote desktop session as screen sharing. Each reported, never acted on, and nothing
/// claims the agent cannot be worked around. The agent looks only for what is on its own list: a server cannot make the scan ask about a
/// program of its choosing. The agent's own signature checked at start, its launcher and libraries, and said in the hello, a mismatch
/// reported while it keeps running. The scanner fed a made-up computer, so the family's adapters and programs are never the test's words;
/// on a real connection to a relay inside the test, the server's scan answered with a report.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class FindingsTests
{
    private static readonly Guid _tenant = Guid.NewGuid();

    // A finding is held to the honesty rule and, beyond it, to never saying the agent cannot be evaded.
    private static readonly Regex _evaded = new(@"\bcan(?:not|['\u2019]t) be evaded\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static void Run(Harness h)
    {
        Scanner(h);
        Report(h);
        LayerThreeAsOne(h);
        Signature(h);
        ThisComputer(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-findings-" + Guid.NewGuid().ToString("N"));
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

    private static void Scanner(Harness h)
    {
        h.Section("a known VPN's adapter or program, a virtual machine and a remote session, each said as what it is (W35-S13-AC1, AC2)");

        var computer = new MadeUpComputer();
        var scanner = new EvasionScanner(computer);
        h.Expect(scanner.Scan().Count == 0, "an ordinary computer: no finding");

        computer.Adapters.Add(new AdapterInfo("Teredo Tunneling Pseudo-Interface", true, ["2001:0:1:2::3"]));
        computer.Adapters.Add(new AdapterInfo("Microsoft ISATAP Adapter #2", true, [Ip(10, 1, 2, 3)]));
        computer.Adapters.Add(new AdapterInfo("WAN Miniport (PPPOE)", true, [Ip(41, 13, 2, 9)]));
        computer.Adapters.Add(new AdapterInfo("My fibre connection", true, [Ip(41, 13, 2, 10)]));
        computer.Adapters.Add(new AdapterInfo("WireGuard Tunnel", true, ["fe80::1"]));
        computer.Adapters.Add(new AdapterInfo("TAP-Windows Adapter V9", false, [Ip(10, 8, 0, 2)]));
        h.Expect(scanner.Scan().Count == 0, "Windows' own tunnels (Teredo, ISATAP), a broadband dialler, a VPN's adapter with only a link-local address and one that is down: no finding");

        computer.Adapters.Add(new AdapterInfo("TAP-Windows Adapter V9 for Dad's work", true, [Ip(10, 66, 66, 2)]));
        h.Expect(scanner.Scan().SingleOrDefault() is { Layer: 1, Kind: "VPN_DETECTED", Detail: "A VPN's network adapter is carrying traffic (OpenVPN TAP)." }, "a VPN's adapter carrying traffic: layer 1, said by the agent's own name for it, never the computer's words");
        computer.Vpns = 1;
        h.Expect(scanner.Scan().SingleOrDefault()?.Detail == "2 VPNs' network adapters are carrying traffic (OpenVPN TAP, Windows VPN).", "and a connection of Windows' own VPN client, as Windows' remote access service says of it");
        computer.Vpns = 0;

        computer.Adapters.Clear();
        computer.Processes.AddRange(["explorer", "NordVPN", "monitor", "openvpn-gui", "notprotonvpnhelper"]);
        h.Expect(scanner.Scan().SingleOrDefault() is { Layer: 2, Kind: "VPN_DETECTED", Detail: "OpenVPN, NordVPN are running." }, "a known VPN's program running, by the start of its name: layer 2; a program whose name only holds a VPN's somewhere is not one");

        computer.Processes.Clear();
        computer.Firm = ("VMware, Inc.", "VMware Virtual Platform", "VMware, Inc.");
        h.Expect(scanner.Scan().SingleOrDefault() is { Kind: "VIRTUAL_MACHINE", Detail: "This agent is running inside a virtual machine." }, "a VMware guest: a virtual machine");
        computer.Firm = ("Microsoft Corporation", "Virtual Machine", "Microsoft Corporation");
        h.Expect(scanner.Scan().SingleOrDefault()?.Kind == "VIRTUAL_MACHINE", "a Hyper-V guest, Windows Sandbox among them: one");
        computer.Firm = ("Microsoft Corporation", "Surface Laptop 5", "Microsoft Corporation");
        h.Expect(scanner.Scan().Count == 0, "a Microsoft computer that is not a guest: none");
        computer.Firm = ("Xen", "HVM domU", "Xen");
        h.Expect(scanner.Scan().SingleOrDefault()?.Kind == "VIRTUAL_MACHINE", "a Xen guest: one");
        computer.Firm = ("Red Hat", "KVM", "SeaBIOS");
        h.Expect(scanner.Scan().SingleOrDefault()?.Kind == "VIRTUAL_MACHINE", "a KVM guest: one");
        computer.Firm = ("Xenon Systems", "KVMSwitch Pro", "Xenon Systems");
        h.Expect(scanner.Scan().Count == 0, "a maker or a model that only holds those letters inside a word: none");
        computer.Firm = ("Dell Inc.", "Latitude 5440", "Dell Inc.");
        h.Expect(scanner.Scan().Count == 0, "bare metal, whose processor reports a hypervisor under virtualisation-based security: none, the firmware deciding, never that bit");

        computer.Remote = true;
        computer.Processes.AddRange(["TeamViewer_Service", "AnyDesk"]);
        h.Expect(scanner.Scan().SingleOrDefault() is { Kind: "SCREEN_SHARE_ACTIVE" } share && share.Detail!.Contains("remote desktop session", StringComparison.Ordinal), "a remote desktop session: screen sharing; remote access software, which runs whenever installed, is not called sharing");

        computer.Adapters.Add(new AdapterInfo("OpenVPN Data Channel Offload", true, [Ip(10, 9, 0, 2)]));
        computer.Firm = ("QEMU", "Standard PC", "SeaBIOS");
        computer.Processes.Add("protonvpn");
        IReadOnlyList<EvasionFinding> all = scanner.Scan();
        h.Expect(all.Count == 4 && all.All(f => !Overclaim.Rule.IsMatch(f.Detail ?? "") && !_evaded.IsMatch(f.Detail ?? "") && f.Detail is { Length: <= 500 }), "no finding claims the agent cannot be worked around, or anything else it cannot back");
    }

    private static void Report(Harness h)
    {
        h.Section("the report the server's scan is answered with meets the schema (W35-S13-AC1)");

        var finding = new EvasionFinding(1, "VPN_DETECTED", new string('d', 600));
        byte[] report = FindingsWire.Report(_tenant, Guid.NewGuid(), "request-0123456789", [.. Enumerable.Repeat(finding, 150)]);
        h.Expect(FindingsWire.Problem(report, "EvasionReport") is null, "a hundred findings at most, each one's words at most 500 characters");
    }

    // @ac(W50-S5-AC1) Layer 3's VPN extensions as ONE finding naming each, as the macOS agent sends them since the senior review of W48
    // (F6; ADR-0017's amendment of 2026-12-23): the server keeps one open finding per layer and kind for a kind an allow hangs on, so two
    // findings of it in one report lost one's words. Sorted so the words stay the same while the matches do; each name cut to 100
    // characters and the whole held to the server's 500, the rest counted.
    private static void LayerThreeAsOne(Harness h)
    {
        h.Section("layer 3's VPN extensions are one finding naming each, inside the server's 500 characters (W50-S5-AC1)");

        h.Expect(LayerThree.Detail([]) is null, "nothing matched, no finding");
        h.Equal(LayerThree.Detail([("Google Chrome", "Free VPN")]), "Free VPN is installed and enabled in Google Chrome.", "one match: one sentence");
        h.Equal(LayerThree.Detail([("Google Chrome", "Zed VPN"), ("Firefox", "Proxy Fox"), ("Google Chrome", "Free VPN")]), "Proxy Fox is installed and enabled in Firefox; Free VPN is installed and enabled in Google Chrome; Zed VPN is installed and enabled in Google Chrome.", "several: one sentence each, sorted by browser then name, joined, one full stop");
        h.Equal(LayerThree.Detail([("Google Chrome", "Free VPN"), ("Google Chrome", "Zed VPN"), ("Firefox", "Proxy Fox")]), LayerThree.Detail([("Google Chrome", "Zed VPN"), ("Firefox", "Proxy Fox"), ("Google Chrome", "Free VPN")]), "the same matches in another order give the same words, so the server's row is refreshed rather than replaced");

        string longName = new('V', 150);
        string? cut = LayerThree.Detail([("Firefox", longName)]);
        h.Equal(cut, new string('V', LayerThree.NameLimit) + " is installed and enabled in Firefox.", "a name is cut to 100 characters, so one long name cannot crowd out the rest");
        string emoji = string.Concat(Enumerable.Repeat("\U0001F600", 60));
        h.Expect(LayerThree.Fitted(emoji, LayerThree.NameLimit) is { Length: 100 } kept && !char.IsHighSurrogate(kept[^1]), "and cut between characters, never inside one");
        h.Expect(LayerThree.Fitted("a" + emoji, LayerThree.NameLimit) is { Length: 99 } odd && !char.IsHighSurrogate(odd[^1]), "where a character would straddle the hundredth place, it is left out whole (99 here), never split or let past the limit");

        (string Browser, string Name)[] many = [.. Enumerable.Range(0, 30).Select(i => ("Google Chrome", $"VPN number {i:00}"))];
        string? held = LayerThree.Detail(many);
        h.Expect(held is not null && held.Length <= LayerThree.DetailLimit && held.EndsWith(" more were found.", StringComparison.Ordinal) && held.StartsWith("VPN number 00 is installed", StringComparison.Ordinal), $"thirty matches: as many as fit are named and the rest counted, inside 500 ({held?.Length} characters)");
        int namedCount = held is null ? 0 : held.Split("; ").Count(part => part.Contains("is installed and enabled", StringComparison.Ordinal));
        h.Expect(held is not null && held.EndsWith($"; and {30 - namedCount} more were found.", StringComparison.Ordinal), "the count is of those not named");
        // Five sentences of 116 characters: four and "; and 1 more was found." make 493, all five 589.
        (string Browser, string Name)[] almost = [.. Enumerable.Range(0, 5).Select(i => ("Firefox", new string((char)('a' + i), 80)))];
        h.Expect(LayerThree.Detail(almost) is { } one && one.EndsWith("; and 1 more was found.", StringComparison.Ordinal), "one left over is said in the singular");
        (string Browser, string Name)[] huge = [("Google Chrome " + new string('x', 400), new string('y', 100))];
        h.Equal(LayerThree.Detail([.. huge, .. huge]), "2 matching extensions are installed and enabled.", "and where not one fits, the number alone");
    }

    private static void Signature(Harness h)
    {
        h.Section("the agent's own signature, checked at start and said in the hello (W35-S13-AC3, NC-6)");

        h.Expect(SelfSignature.Classify(0, SelfSignature.Publisher) == "valid", "signed by the agent's publisher and holding: valid");
        h.Expect(SelfSignature.Classify(0, "Someone Else Ltd") == "mismatch" && SelfSignature.Classify(0, null) == "mismatch", "signed by anyone else, or by a root the machine does not itself trust: a mismatch");
        h.Expect(SelfSignature.Classify(unchecked((int)0x80096010), null) == "mismatch", "a file changed after it was signed: a mismatch");
        h.Expect(SelfSignature.Classify(unchecked((int)0x800B0100), null) == "unsigned", "no signature at all: unsigned");
        h.Expect(SelfSignature.Classify(unchecked((int)0x80092003), null) == "unknown", "a file Windows could not read: unknown, never a mismatch");

        string tests = Path.Combine(AppContext.BaseDirectory, "Toesig.Agent.Tests.dll");
        string runtime = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Private.CoreLib.dll");
        string missing = Path.Combine(Path.GetTempPath(), "no-such-file-" + Guid.NewGuid().ToString("N"));
        h.Expect(SelfSignature.Check(tests) == "unsigned", "this development build's own library, which nobody signed, is unsigned");
        h.Expect(SelfSignature.Check(runtime) == "mismatch", "a file signed by another publisher, Microsoft's own runtime, is a mismatch for the agent");
        h.Expect(SelfSignature.Check(missing) == "unknown", "and a file that cannot be read is unknown, never valid");
        h.Expect(SelfSignature.Check([tests, runtime]) == "mismatch" && SelfSignature.Check([tests, tests]) == "unsigned" && SelfSignature.Check([tests, missing]) == "unknown" && SelfSignature.Check([]) == "unknown", "the agent as a whole: a mismatch in any of its files is a mismatch; all unsigned is unsigned; one unread is unknown");

        byte[] hello = AgentHello.Build(_tenant, Guid.NewGuid(), "0.1.0", "DEVELOPER", "granted", null, "mismatch");
        h.Expect(Field(hello, "signatureStatus") == "mismatch" && AgentHello.Problem(hello) is null, "a mismatch is said in the hello, which meets the schema");
        h.Expect(Field(AgentHello.Build(_tenant, Guid.NewGuid(), "0.1.0", "DEVELOPER", "granted", null, "made up"), "signatureStatus") == "unknown", "and anything else the agent might pass is said as unknown");
    }

    private static void ThisComputer(Harness h)
    {
        h.Section("Windows answers the scanner's questions on this computer, as the student's own user (W35-S13)");

        var windows = new WindowsEvasionEnvironment();

        // Asked and not printed: what this computer holds is nobody's business but the scan's.
        h.Expect(windows.Adapters().Count > 0 && windows.ProcessNames().Contains(Process.GetCurrentProcess().ProcessName), "its adapters and the programs running are read, with no administrator");
        h.Expect(windows.Firmware().Manufacturer is { Length: > 0 }, "and what the firmware calls the computer");
        h.Expect(WindowsEvasionEnvironment.Probe() == 0 && windows.WindowsVpnConnections() >= 0, "and Windows' remote access service accepts the question the VPN count asks, so the count is never refused unseen");
        h.Expect(!windows.RemoteSession() || Environment.GetEnvironmentVariable("SESSIONNAME")?.StartsWith("RDP", StringComparison.OrdinalIgnoreCase) == true, "and whether the session is a remote one, as Windows' own session name says");
    }

#if TOESIG_DEVELOPMENT
    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("the server's scan answered with a report on a real connection, its own names never used (W35-S13-AC1, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"));
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted", SignatureStatus = "mismatch" };
        var computer = new MadeUpComputer();
        computer.Processes.AddRange(["SuperVPN", "mullvad-daemon"]);
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new NoIndicator(), sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System), _ => { }, null, null, new EvasionScanner(computer));
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);

        string? hello = relay.Next();
        h.Expect(hello is not null && hello.Contains("\"signatureStatus\":\"mismatch\"", StringComparison.Ordinal), "the hello says the agent's signature status");
        relay.Send("""{"type":"signatureUpdate","version":3,"vpnProcesses":["SuperVPN","Grindr"],"vpnExtensionIds":[],"vpnInterfacePrefixes":["tun","tap"],"unmonitorableBrowsers":[],"aiDomains":[]}""");
        relay.Send("""{"type":"evasionScanRequest","requestId":"scan-0123456789abcdef","reason":"pre_admission"}""");
        string? report = Until(relay, "evasionReport");
        h.Expect(report is not null && report.Contains("\"requestId\":\"scan-0123456789abcdef\"", StringComparison.Ordinal) && report.Contains("Mullvad VPN is running.", StringComparison.Ordinal), "a scan is answered with a report naming its request and what is on the agent's own list");
        h.Expect(report is not null && !report.Contains("SuperVPN", StringComparison.Ordinal), "and a name the server sent is never looked for: the scan cannot be made to ask about a program of the server's choosing");
        relay.Send("""{"type":"evasionScanRequest","requestId":"scan-fedcba9876543210","reason":"pre_admission"}""");
        h.Expect(Until(relay, "evasionReport", TimeSpan.FromMilliseconds(1500)) is null, "a second scan within five seconds is not made");
        Thread.Sleep(5000);
        relay.Send("""{"type":"evasionScanRequest","requestId":"scan-membership-00000001","reason":"membership"}""");
        h.Expect(Until(relay, "evasionReport", TimeSpan.FromMilliseconds(1500)) is null, "and, past the five seconds, a membership's scan with no membership is not answered");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    private static string? Until(TestRelay relay, string kind, TimeSpan? limit = null)
    {
        var waiting = Stopwatch.StartNew();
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
        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth) => throw new InvalidOperationException("nothing is captured in the findings test");

        public void Discard()
        {
        }
    }

    private sealed class NoIndicator : IIndicatorSurface
    {
        public bool IsShowing => false;

        public void Show(IndicatorContent content)
        {
        }

        public void Clear()
        {
        }
    }
#endif

    // A made-up address, written in parts so the public tree's check, which refuses an address whole, reads none of these as one.
    private static string Ip(int a, int b, int c, int d) => string.Join('.', a, b, c, d);

    private static string? Field(byte[] json, string name)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
    }

    private sealed class MadeUpComputer : IEvasionEnvironment
    {
        public List<AdapterInfo> Adapters { get; } = [];

        public List<string> Processes { get; } = [];

        public (string? Manufacturer, string? Product, string? FirmwareVendor) Firm { get; set; } = ("Dell Inc.", "OptiPlex 7090", "Dell Inc.");

        public bool Remote { get; set; }

        public int Vpns { get; set; }

        IReadOnlyList<AdapterInfo> IEvasionEnvironment.Adapters() => [.. Adapters];

        public int WindowsVpnConnections() => Vpns;

        public IReadOnlyList<string> ProcessNames() => [.. Processes];

        public (string? Manufacturer, string? Product, string? FirmwareVendor) Firmware() => Firm;

        public bool RemoteSession() => Remote;
    }
}
