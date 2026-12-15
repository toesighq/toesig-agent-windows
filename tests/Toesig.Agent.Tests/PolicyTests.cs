using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Policy;
using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S14-AC1) The room's policy (ADR-0018, ADR-0037, ADR-0069, as W5-S2 on macOS): the relay's bundle held until the admission's
/// POLICY_APPLY names its membership, and refused for another; the extension given its web rules at once, again every ten seconds against
/// its thirty-second lease, at once to an extension that says hello, and cleared at the release with nothing after; the egress check passed
/// on only once its address is checked again; and the applications the room blocks closed as their own close button would, never forced,
/// one that stays said and never reported as closed, nothing else ever closed. Windows' own closing is shown on windows the test starts
/// itself, never on another program.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class PolicyTests
{
    private static readonly Guid _membership = Guid.Parse("88990011-2233-4445-8667-778899aabbcc");

    public static void Run(Harness h)
    {
        Holding(h);
        Extension(h);
        Egress(h);
        Closing(h);
        Rule(h);
        Refused(h);
        Effects(h);
        WindowsClosing(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-policy-" + Guid.NewGuid().ToString("N"));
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

#if TOESIG_DEVELOPMENT
    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("the relay's policy put in force by the admission, a closed application reported, and lifted by the release (W35-S14-AC1, development build)");

        Guid tenant = Guid.NewGuid();
        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"));
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        var sent = new Recorded();
        var screen = new MadeUpScreen();
        screen.Apps.Add(new ClosableApp(10, 1, "Steam"));
        var clock = new TestClock();
        using var policy = new PolicyController(sent.Send, screen, clock, _ => { });
        var inbox = new Inbox(relay);
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new ShownIndicator(), sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System), _ => { }, null, null, null, null, clock, null, policy);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(inbox.Find("hello") is not null && Eventually.Reaches(() => connection.Connected ? 1 : 0, 1), "connected");

        relay.Send($$"""{"type":"policyBundle","tenantId":"{{tenant:D}}","deviceId":"11223344-5566-4778-899a-bbccddeeff00","protocolVersion":"1","membershipId":"{{_membership:D}}","roomName":"Grade 9 Mathematics","webMode":"BLOCKLIST","blockedDomains":["games.example.org"],"allowedDomains":[],"notifyDomains":[],"blockedApps":["Steam"],"titleDetail":"APP_AND_DOMAIN"}""");
        relay.Send($$"""{"type":"admit","membershipId":"{{_membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"SUPERVISED_STUDY","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"APP_AND_DOMAIN","recordingEligible":false},"effects":["INDICATOR_SHOW","POLICY_APPLY"]}""");
        string? ack = inbox.Find("admitAck");
        h.Expect(ack is not null && ack.Contains("\"POLICY_APPLY\"", StringComparison.Ordinal) && !ack.Contains("not implemented", StringComparison.Ordinal) && Applied(ack).Contains("POLICY_APPLY"), "the admission's POLICY_APPLY, with its bundle come first, is acknowledged applied");
        h.Expect(Eventually.Reaches(() => sent.Count, 1) && sent.At(0).Contains("games.example.org", StringComparison.Ordinal), "and the extension is given the room's rules");
        string? blocked = inbox.Find("activityEvent");
        h.Expect(blocked is not null && blocked.Contains("\"kind\":\"APP_BLOCKED\"", StringComparison.Ordinal) && blocked.Contains("\"domain\":\"Steam\"", StringComparison.Ordinal) && blocked.Contains(_membership.ToString("D"), StringComparison.Ordinal), "the blocked application is closed and reported as the Mac reports it, under the membership");

        relay.Send($$"""{"type":"egressCheck","nonce":"0123456789abcdef","url":"{{"https" + "://" + "relay.example.org/egress"}}"}""");
        h.Expect(Eventually.Reaches(() => sent.Count, 2) && Field(sent.At(1), "type") == "egressCheck", "the relay's egress check is passed to the extension");

        relay.Send($$"""{"type":"release","membershipId":"{{_membership:D}}","releasedAt":"2026-12-03T05:10:00.000Z","reason":"proctor","effects":["INDICATOR_CLEAR","POLICY_LIFT"]}""");
        string? released = inbox.Find("releaseAck");
        h.Expect(released is not null && Applied(released).Contains("POLICY_LIFT"), "the release's POLICY_LIFT is acknowledged applied");
        h.Expect(Eventually.Reaches(() => sent.Count, 3) && Field(sent.At(2), "type") == "clear", "and the extension is cleared");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    private static string[] Applied(string ack)
    {
        using JsonDocument document = JsonDocument.Parse(ack);
        return document.RootElement.TryGetProperty("applied", out JsonElement applied) ? [.. applied.EnumerateArray().Select(e => e.GetString()!)] : [];
    }

    // Every message the agent sent, kept whatever its order, so a report that overtakes an acknowledgement is still found.
    private sealed class Inbox(TestRelay relay)
    {
        private readonly List<string> _seen = [];

        public string? Find(string kind)
        {
            var waiting = Stopwatch.StartNew();
            while (waiting.Elapsed < TimeSpan.FromSeconds(10))
            {
                int at = _seen.FindIndex(text => Field(text, "type") == kind);
                if (at >= 0)
                {
                    string found = _seen[at];
                    _seen.RemoveAt(at);
                    return found;
                }

                if (relay.Next(TimeSpan.FromSeconds(1)) is { } text)
                {
                    _seen.Add(text);
                }
            }

            return null;
        }
    }

    private sealed class NoSource : ICaptureSource
    {
        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth) => throw new InvalidOperationException("nothing is captured in the policy test");

        public void Discard()
        {
        }
    }
#endif

    private static RoomPolicy Policy(Guid? membership = null, params string[] apps) =>
        new(membership ?? _membership, "Grade 9 Mathematics", "BLOCKLIST", ["games.example.org"], [], ["chat.example.org"], apps, "APP_AND_DOMAIN");

    private static void Holding(Harness h)
    {
        h.Section("the bundle held until the admission names its membership (W35-S14-AC1)");

        var sent = new Recorded();
        using var policy = new PolicyController(sent.Send, null, new TestClock(), _ => { });
        h.Expect(policy.Apply(_membership) is { } none && none.Contains("no policy bundle", StringComparison.Ordinal) && sent.Count == 0, "an admission with no bundle: POLICY_APPLY fails with its reason, and the extension is given nothing");
        policy.Received(Policy(Guid.NewGuid()));
        h.Expect(policy.Apply(_membership) is { } other && other.Contains("another membership", StringComparison.Ordinal) && policy.Active is null, "a bundle for another membership is never applied to this one");
        h.Expect(sent.Count == 0, "and nothing is sent for it");
        policy.Received(Policy());
        h.Expect(sent.Count == 0 && policy.Active is null, "a bundle on its own puts nothing in force: the admission does");
        h.Expect(policy.Apply(_membership) is null && policy.Active?.Membership == _membership, "the admission naming its membership puts it in force");
    }

    private static void Extension(Harness h)
    {
        h.Section("the extension given the web rules, renewed against its lease, and cleared at the release (W35-S14-AC1, ADR-0037)");

        var sent = new Recorded();
        var clock = new TestClock();
        using (var policy = new PolicyController(sent.Send, null, clock, _ => { }))
        {
            policy.Received(Policy(null, "Steam"));
            _ = policy.Apply(_membership);
            h.Expect(Eventually.Reaches(() => sent.Count, 1), "applied, the extension is given the policy at once");
            string first = sent.At(0);
            h.Expect(Outbound.Problem(Encoding.UTF8.GetBytes(first), "PolicyDirective") is null && Field(first, "type") == "policy" && Field(first, "membershipId") == _membership.ToString("D"), "as a policy that meets the extension's schema, for its membership");
            h.Expect(first.Contains("\"blockedDomains\":[\"games.example.org\"]", StringComparison.Ordinal) && first.Contains("\"notifyDomains\":[\"chat.example.org\"]", StringComparison.Ordinal) && first.Contains("\"titleDetail\":\"APP_AND_DOMAIN\"", StringComparison.Ordinal), "with the room's rules and how much of a title it collects");
            h.Expect(first.Contains("\"vpnExtensionIds\":[]", StringComparison.Ordinal), "and no extension ids of the server's, which would let it ask whether any extension it chose were installed");
            h.Expect(DateTimeOffset.Parse(Field(first, "expiresAt")!, System.Globalization.CultureInfo.InvariantCulture) == clock.GetUtcNow() + PolicyController.Lease, "lasting thirty seconds unless given again");
            h.Expect(first.Contains("\"displayName\":\"Toesig\"", StringComparison.Ordinal), "with Toesig's name where the school's branding is not kept");

            clock.Advance(PolicyController.Renewal);
            h.Expect(Eventually.Reaches(() => sent.Count, 2) && Field(sent.At(1), "type") == "policy", "ten seconds on, it is given again, well inside the lease");
            policy.Hello();
            h.Expect(Eventually.Reaches(() => sent.Count, 3), "an extension that says hello is given it at once, not at the next renewal");
            policy.Received(Policy(null, []) with { BlockedDomains = ["games.example.org", "videos.example.org"] });
            h.Expect(Eventually.Reaches(() => sent.Count, 4) && sent.At(3).Contains("videos.example.org", StringComparison.Ordinal), "a new bundle for the membership in force is given at once");

            policy.Lift(_membership);
            h.Expect(Eventually.Reaches(() => sent.Count, 5) && Field(sent.At(4), "type") == "clear" && Field(sent.At(4), "reason") == "released", "the release clears it");
            h.Expect(Outbound.Problem(Encoding.UTF8.GetBytes(sent.At(4)), "ClearDirective") is null, "with a clear that meets the schema");
            clock.Advance(PolicyController.Renewal * 3);
            policy.Hello();
            Thread.Sleep(300);
            h.Expect(sent.Count == 5 && policy.Active is null, "and after it nothing more is sent, renewal or hello: nothing can put the policy back once released");
            policy.Received(Policy());
            h.Expect(policy.Apply(_membership) is { } gone && gone.Contains("released", StringComparison.Ordinal) && policy.Active is null, "nor can the released membership's bundle and admission, sent again, apply it again");
            Thread.Sleep(200);
            h.Expect(sent.Count == 5, "and nothing is sent for them");
        }

        var stopping = new Recorded();
        var later = new PolicyController(stopping.Send, null, new TestClock(), _ => { });
        later.Received(Policy());
        _ = later.Apply(_membership);
        later.Dispose();
        h.Expect(Eventually.Reaches(() => stopping.Count, 2) && Field(stopping.At(1), "type") == "clear" && Field(stopping.At(1), "reason") == "agent_shutdown", "an agent that stops clears the policy as it goes");
        h.Expect(stopping.InOrder, "and every frame reached the extension in the order it was decided");

        var big = new Recorded();
        using var crowded = new PolicyController(big.Send, null, new TestClock(), _ => { });
        string[] many = [.. Enumerable.Range(0, 5000).Select(i => $"d{i}{new string('a', 90)}.example.org")];
        crowded.Received(Policy() with { BlockedDomains = many, AllowedDomains = many, NotifyDomains = many });
        h.Expect(crowded.Apply(_membership) is { } large && large.Contains("too large", StringComparison.Ordinal) && crowded.Active is null, "web rules too large for the extension's channel fail POLICY_APPLY with that reason, never a success with nothing delivered");
    }

    private static void Egress(Harness h)
    {
        h.Section("the egress check passed on only once its address is checked again (ADR-0077 decision 6)");

        var sent = new Recorded();
        var said = new List<string>();
        using var policy = new PolicyController(sent.Send, null, new TestClock(), said.Add);
        string good = "https" + "://" + "relay.example.org/egress";
        policy.Egress("0123456789abcdef", good);
        Thread.Sleep(200);
        h.Expect(sent.Count == 0, "with no policy in force, nothing goes to the extension");
        policy.Received(Policy());
        _ = policy.Apply(_membership);
        policy.Egress("0123456789abcdef", good);
        h.Expect(Eventually.Reaches(() => sent.Count, 2) && Field(sent.At(1), "type") == "egressCheck" && Field(sent.At(1), "url") == good && Outbound.Problem(Encoding.UTF8.GetBytes(sent.At(1)), "EgressCheckDirective") is null, "during a membership a check with a usable address goes, as the schema has it");
        policy.Egress("0123456789abcdef", "https" + "://" + "someone" + "@" + "relay.example.org/egress");
        policy.Egress("0123456789abcdef", "ftp" + "://" + "relay.example.org/egress");
        policy.Egress("0123456789abcdef", "/egress");
        policy.Egress("0123456789abcdef", "http" + "://" + string.Join('.', 10, 0, 0, 7) + "/egress");
        policy.Egress("0123456789abcdef", "http" + "://" + "localhost:8080/egress");
        policy.Egress("0123456789abcdef", "http" + "://" + "printer/egress");
        policy.Egress("0123456789abcdef", "http" + "://" + "printer.local/egress");
        policy.Egress("0123456789abcdef", "http" + "://" + "nas.lan/egress");
        policy.Egress("0123456789abcdef", "http" + "://" + "router.home.arpa/egress");
        policy.Egress("short", good);
        Thread.Sleep(200);
        h.Expect(sent.Count == 2 && said.Count(line => line.Contains("egress check was refused", StringComparison.Ordinal)) == 10, "an address with a user part, another scheme, no host, a host written as numbers, this computer, a single name, a .local name, or a short nonce is refused and said, never passed on: a check is never turned into a probe of the student's own network");
    }

    private static void Closing(Harness h)
    {
        h.Section("the applications the room blocks closed, never forced; one that stays never reported as closed (W35-S14-AC1)");

        var closer = new MadeUpScreen();
        closer.Apps.AddRange([new ClosableApp(10, 1, "Steam"), new ClosableApp(20, 1, "Discord"), new ClosableApp(30, 1, "Calculator"), new ClosableApp(40, 1, "Spotify")]);
        closer.Stubborn.Add(20);
        closer.ToTray.Add(40);
        var said = new List<string>();
        var closed = new List<(string App, bool First)>();
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, line =>
        {
            lock (said)
            {
                said.Add(line);
            }
        });
        policy.Closed += (_, app, _, first) =>
        {
            lock (closed)
            {
                closed.Add((app, first));
            }
        };
        policy.Received(Policy(null, "steam", "Discord", "Spotify", "ca", " "));
        _ = policy.Apply(_membership);
        h.Expect(Eventually.Reaches(() => closer.Asked.Count, 3), "applied, the blocked applications are asked to close");
        h.Expect(closer.Asked.Order().SequenceEqual([10, 20, 40]) && closer.LastBlocked.SequenceEqual(["steam", "Discord", "Spotify"]), "only those the list names, matched as the Mac matches; nothing else is touched");
        h.Expect(Eventually.Reaches(() => Count(closed), 2) && closed.Contains(("Spotify", true)) && Count(said, "Spotify is blocked in this room: its windows left the screen") == 1, "one whose windows leave the screen while it runs on, in the notification area, counts as closed from the screen, and that is said");
        h.Expect(closed.Contains(("Steam", true)), "the one that ended is reported closed, the student told the first time");
        h.Expect(Eventually.Reaches(() => Count(said, "Discord is blocked in this room and stayed on the screen"), 1) && !closed.Any(c => c.App == "Discord"), "the one that stayed is said, and never reported as closed");
        h.Expect(Count(said, "2 of the room's block-list entries are not acted on") == 1, "an entry of one or two letters, or a space, is not acted on, and said: it would close nearly everything");

        closer.Apps.Add(new ClosableApp(11, 2, "Steam"));
        clock.Advance(PolicyController.Renewal);
        h.Expect(Eventually.Reaches(() => Count(closed), 3) && closed.Contains(("Steam", false)), "reopened, it is closed again at the next pass, and the student is not told twice");
        h.Expect(Count(said, "block-list entries are not acted on") == 1, "the entries left out are said once for the membership, not at every pass");
        closer.Apps.Add(new ClosableApp(13, 3, "Steam"));
        closer.Stubborn.Clear();
        _ = closer.Apps.RemoveAll(app => app.Pid == 20);
        closer.ReleaseFirst = () => policy.Lift(_membership);
        clock.Advance(PolicyController.Renewal);
        h.Expect(Eventually.Reaches(() => closer.NotAsked, 1) && !closer.Asked.Contains(13), "a release that lands while a pass is under way: the policy is asked again just before the close, and nothing is closed after it");
        int before = closer.Asked.Count;
        closer.Apps.Add(new ClosableApp(12, 4, "Steam"));
        clock.Advance(PolicyController.Renewal * 2);
        Thread.Sleep(300);
        h.Expect(closer.Asked.Count == before, "after the release nothing more is closed");

        var wide = new MadeUpScreen();
        wide.Apps.AddRange(Enumerable.Range(0, 12).Select(i => new ClosableApp(100 + i, 1, $"Microsoft App {i}")));
        var wideSaid = new List<string>();
        using var vendor = new PolicyController(new Recorded().Send, wide, new TestClock(), line =>
        {
            lock (wideSaid)
            {
                wideSaid.Add(line);
            }
        });
        vendor.Received(Policy(null, "Microsoft"));
        _ = vendor.Apply(_membership);
        h.Expect(Eventually.Reaches(() => Count(wideSaid, "names more than 10"), 1) && wide.Asked.Count == 0, "a list naming more than ten of the open applications (a vendor's name, say) closes none of them, and says so");
    }

    // @ac(W43-S7-AC1) ADR-0097 (D140): the cases the server's rule and the Mac agent's are tested with, so the three copies count alike.
    private static readonly (string Entry, bool Allowed)[] _ruleCases =
    [
        ("Discord", true),
        ("Minecraft", true),
        ("VS Code", true),
        ("Zoom", true),
        ("com.valvesoftware.steam", true),
        ("C++ IDE", true),
        ("abc", true),
        ("a1b", true),
        ("\u00dcn\u00efc\u00f6d\u00e9", true),
        ("", false),
        ("e", false),
        ("QQ", false),
        (" ", false),
        ("a b", false),
        ("...", false),
        ("C++", false),
        (" Discord", false),
        ("Discord ", false),
        ("\u0009Steam", false),
        ("Steam\u0085", false),
        ("\u0085Steam", false),
        ("\u00a0Steam", false),
        ("Steam\ufeff", false),
        ("Steam\u2028", false),
        ("\u001cSteam", true),
        ("\U0001D400\U0001D401\U0001D402", true),
        ("\U0001D400\U0001D401", false),
    ];

    private static void Rule(Harness h)
    {
        h.Section("which block-list entries the agent acts on: three letters or digits, no space at either end (W43-S7, ADR-0097)");
        foreach ((string entry, bool allowed) in _ruleCases)
        {
            h.Expect(BlockListRule.Allows(entry) == allowed, $"{Shown(entry)} is {(allowed ? "acted on" : "left out")}, as the server and the Mac decide");
        }

        h.Expect(BlockListRule.Allows("\u2167\u00b2\u02b0") && !BlockListRule.Allows("ab\ud800"), "every letter and number category counts (a Roman numeral, a superscript two, a modifier letter), and a lone surrogate does not");
    }

    private static string Shown(string entry) => '"' + string.Concat(entry.Select(c => c is < ' ' or > '~' ? $"\\u{(int)c:x4}" : c.ToString())) + '"';

    private static void Refused(Harness h)
    {
        // @ac(W43-S7-AC2) An entry the rule refuses closes nothing: it is never trimmed into one the rule allows, and is said once.
        h.Section("an entry the rule refuses closes nothing, even one a trim would have made usable (W43-S7, ADR-0097)");

        var closer = new MadeUpScreen();
        closer.Apps.AddRange([new ClosableApp(10, 1, "Discord"), new ClosableApp(20, 1, "C++ Builder"), new ClosableApp(30, 1, "Loading..."), new ClosableApp(40, 1, "Calculator")]);
        var said = new List<string>();
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, line =>
        {
            lock (said)
            {
                said.Add(line);
            }
        });
        policy.Received(Policy(null, " Discord", "Discord\u00a0", "C++", "...", "a b", "Calculator"));
        _ = policy.Apply(_membership);
        h.Expect(Eventually.Reaches(() => closer.Asked.Count, 1), "applied, the one entry the rule allows is acted on");
        clock.Advance(PolicyController.Renewal);
        Thread.Sleep(300);
        h.Expect(closer.Asked.SequenceEqual([40]) && closer.LastBlocked.SequenceEqual(["Calculator"]), "only Calculator is asked to close: \" Discord\" is not trimmed into Discord, and C++ and ... close nothing their letters do not name");
        h.Expect(Count(said, "5 of the room's block-list entries are not acted on") == 1, "the entries left out are counted and said once");

        Guid next = Guid.Parse("99887766-5544-4332-8221-100f0e0d0c0b");
        policy.Lift(_membership);
        policy.Received(Policy(next, " Discord", "Calculator"));
        _ = policy.Apply(next);
        h.Expect(Eventually.Reaches(() => Count(said, "1 of the room's block-list entries are not acted on"), 1), "the next admission says its own once more");
    }

    private static void Effects(Harness h)
    {
        h.Section("POLICY_APPLY and POLICY_LIFT as the admission and release apply them (W35-S14-AC1, ADR-0015)");

        var sent = new Recorded();
        using var policy = new PolicyController(sent.Send, null, new TestClock(), _ => { });
        var effects = new MembershipEffects(new ShownIndicator(), new NoCapture(), null, null, policy);
        var admission = new Admission(_membership, CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        EffectOutcome missing = effects.ApplyAdmission(admission, [MembershipEffects.IndicatorShow, MembershipEffects.PolicyApply]);
        h.Expect(missing.Failed.SingleOrDefault()?.Detail.Contains("no policy bundle", StringComparison.Ordinal) == true, "with no bundle, POLICY_APPLY is failed with its reason");
        policy.Received(Policy());
        EffectOutcome applied = effects.ApplyAdmission(admission, [MembershipEffects.PolicyApply]);
        h.Expect(applied.Applied.SequenceEqual([MembershipEffects.PolicyApply]) && applied.Failed.Count == 0, "with its bundle, it is applied and said so (sent again naming only what is still owed, the indicator naming the room)");
        EffectOutcome lifted = effects.ApplyRelease(_membership, [MembershipEffects.PolicyLift]);
        h.Expect(lifted.Applied.SequenceEqual([MembershipEffects.PolicyLift]) && policy.Active is null && Eventually.Reaches(() => sent.Count, 2) && Field(sent.At(1), "type") == "clear", "the release's POLICY_LIFT clears it, and is said applied");

        // @ac(W43-S2-AC5) The independent review before the first release to a family (W35-S18-AC6, R2-4): POLICY_APPLY asked nothing of the indicator, so an
        // admission for another membership while one was captured, its indicator refused, still put its block list in force, closing
        // applications under a banner that named another room. A room's rules are put in force only while the indicator names that room.
        var heldSent = new Recorded();
        using var heldPolicy = new PolicyController(heldSent.Send, null, new TestClock(), _ => { });
        var heldEffects = new MembershipEffects(new ShownIndicator(), new NoCapture(), null, null, heldPolicy);
        _ = heldEffects.ApplyAdmission(admission, [MembershipEffects.IndicatorShow, MembershipEffects.CaptureStart]);
        Guid other = Guid.NewGuid();
        heldPolicy.Received(Policy(other));
        EffectOutcome refused = heldEffects.ApplyAdmission(admission with { Membership = other, RoomName = "Grade 10" }, [MembershipEffects.IndicatorShow, MembershipEffects.PolicyApply]);
        h.Expect(heldEffects.Held?.Id == _membership && refused.Failed.Any(f => f.Effect == MembershipEffects.PolicyApply && f.Detail.Contains("does not name this room", StringComparison.Ordinal)) && heldPolicy.Active is null, "an admission for another membership while one is captured, its indicator refused: its rules are not put in force, so nothing of its list closes anything");
    }

    private static void WindowsClosing(Harness h)
    {
        h.Section("Windows closes a blocked application as its close button would, only those the test started (W35-S14-AC1)");

        using Process willing = Start(refuses: false);
        using Process stubborn = Start(refuses: true);
        using Process spared = Start(refuses: false);
        try
        {
            var closer = new WindowsAppCloser(pid => pid == willing.Id || pid == stubborn.Id || pid == spared.Id, Path.GetTempPath());
            IReadOnlyList<ClosableApp> found = [];
            h.Expect(Eventually.Reaches(() => (found = closer.Matching(["PowerShell"])).Count, 3, TimeSpan.FromSeconds(30)), "the test's windows are found by their program's description");
            h.Expect(closer.Matching(["powershell"]).Count == 3 && closer.Matching(["powers"]).Count == 3 && closer.Matching(["Notepad"]).Count == 0, "and by its name exactly, a part of the description, but never a name none of them holds");
            ClosableApp? kept = found.FirstOrDefault(app => app.Pid == spared.Id);
            h.Expect(kept is not null && closer.Close(kept, () => false) == CloseOutcome.NotAsked && !spared.HasExited, "asked once more just before the close, a policy that has ended closes nothing");
            h.Expect(kept is not null && closer.Close(kept with { Started = kept.Started + 1 }, () => true) == CloseOutcome.NotAsked && !spared.HasExited, "nor is a process asked whose start differs from the one matched: a number Windows gave to another process is never closed");
            h.Expect(found.FirstOrDefault(app => app.Pid == willing.Id) is { } open && closer.Close(open, () => true) == CloseOutcome.Ended && willing.HasExited, "asked to close, the one that accepts has ended: closed");
            var waiting = Stopwatch.StartNew();
            h.Expect(found.FirstOrDefault(app => app.Pid == stubborn.Id) is { } refusing && closer.Close(refusing, () => true) == CloseOutcome.Stayed && !stubborn.HasExited, "the one that refuses its close is still running, and is reported not closed: never forced");
            h.Expect(waiting.Elapsed >= WindowsAppCloser.Patience - TimeSpan.FromMilliseconds(200), "after the three seconds it was given");
            h.Expect(new WindowsAppCloser(pid => pid == spared.Id, Path.GetDirectoryName(spared.MainModule!.FileName)!).Matching(["PowerShell"]).Count == 0, "a program run from the agent's own folder is never among what a list can close");

            string folder = Path.Combine(Path.GetTempPath(), "toesig-agent-folder");
            string windows = Path.Combine(Path.GetTempPath(), "toesig-windows-folder") + Path.DirectorySeparatorChar;
            h.Expect(WindowsAppCloser.Spared(Path.Combine(folder, "Toesig.Agent.exe"), "toesig.agent.exe", folder + Path.DirectorySeparatorChar, windows), "the agent's programs are spared by the folder they run from");
            h.Expect(!WindowsAppCloser.Spared(Path.Combine(Path.GetTempPath(), "games", "toesig.game.exe"), "toesig.game.exe", folder + Path.DirectorySeparatorChar, windows), "so a game renamed to look like one of them is not");
            h.Expect(WindowsAppCloser.Spared(Path.Combine(windows, "explorer.exe"), "explorer.exe", folder + Path.DirectorySeparatorChar, windows) && WindowsAppCloser.Spared(null, "anything.exe", folder + Path.DirectorySeparatorChar, windows), "Windows' shell is spared where Windows keeps it, and so is a program Windows will not say the path of");
            h.Expect(!WindowsAppCloser.Spared(Path.Combine(Path.GetTempPath(), "games", "explorer.exe"), "explorer.exe", folder + Path.DirectorySeparatorChar, windows), "but a game renamed to a shell program's name, elsewhere, is not");
        }
        finally
        {
            // Only the test's own windows, started above, are ended here.
            foreach (Process mine in new[] { willing, stubborn, spared }.Where(process => !process.HasExited))
            {
                mine.Kill(entireProcessTree: true);
            }
        }
    }

    // A window of the test's own, in PowerShell: one that closes when asked, or one that refuses its close.
    private static Process Start(bool refuses)
    {
        string refusal = refuses ? "$f.add_FormClosing({ $_.Cancel = $true }); " : "";
        string script = "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object System.Windows.Forms.Form; $f.Text = 'Toesig block test'; $f.ShowInTaskbar = $true; " + refusal + "[void]$f.ShowDialog()";
        return Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script]) { UseShellExecute = false, CreateNoWindow = true })!;
    }

    private static string? Field(string json, string name)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
    }

    private static int Count<T>(List<T> list)
    {
        lock (list)
        {
            return list.Count;
        }
    }

    private static int Count(List<string> said, string text)
    {
        lock (said)
        {
            return said.Count(line => line.Contains(text, StringComparison.Ordinal));
        }
    }

    // What the controller gave the extension, in the order it arrived.
    private sealed class Recorded
    {
        private readonly List<string> _frames = [];
        private int _sending;

        public bool InOrder { get; private set; } = true;

        public int Count
        {
            get
            {
                lock (_frames)
                {
                    return _frames.Count;
                }
            }
        }

        public string At(int index)
        {
            lock (_frames)
            {
                return _frames[index];
            }
        }

        public async Task<bool> Send(byte[] frame)
        {
            // Two sends at once would mean the controller let a frame overtake another.
            if (Interlocked.Increment(ref _sending) > 1)
            {
                InOrder = false;
            }

            await Task.Yield();
            lock (_frames)
            {
                _frames.Add(Encoding.UTF8.GetString(frame));
            }

            Interlocked.Decrement(ref _sending);
            return true;
        }
    }

    private sealed class MadeUpScreen : IAppCloser
    {
        private readonly Lock _gate = new();

        public List<ClosableApp> Apps { get; } = [];

        public HashSet<int> Stubborn { get; } = [];

        public HashSet<int> ToTray { get; } = [];

        public List<int> Asked { get; } = [];

        public Action? ReleaseFirst { get; set; }

        public int NotAsked { get; private set; }

        public IReadOnlyList<string> LastBlocked { get; private set; } = [];

        public IReadOnlyList<ClosableApp> Matching(IReadOnlyList<string> blocked)
        {
            lock (_gate)
            {
                LastBlocked = [.. blocked];
                return [.. Apps.Where(app => blocked.Any(entry => app.Name.Contains(entry, StringComparison.OrdinalIgnoreCase)))];
            }
        }

        public CloseOutcome Close(ClosableApp app, Func<bool> stillWanted)
        {
            // A release that lands while the pass is under way, just before this close is asked.
            Action? release = ReleaseFirst;
            ReleaseFirst = null;
            release?.Invoke();
            lock (_gate)
            {
                if (!stillWanted())
                {
                    NotAsked++;
                    return CloseOutcome.NotAsked;
                }

                Asked.Add(app.Pid);
                if (Stubborn.Contains(app.Pid))
                {
                    return CloseOutcome.Stayed;
                }

                _ = Apps.Remove(app);
                return ToTray.Contains(app.Pid) ? CloseOutcome.Hidden : CloseOutcome.Ended;
            }
        }
    }

    private sealed class ShownIndicator : IIndicatorSurface
    {
        public bool IsShowing { get; private set; }

        public void Show(IndicatorContent content) => IsShowing = true;

        public void Clear() => IsShowing = false;
    }

    private sealed class NoCapture : ICaptureControl
    {
        public bool IsCapturing => false;

        public bool StartCapture(HeldMembership held, CaptureScope scope) => true;

        public void StopCapture()
        {
        }
    }
}
