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
        AskedOnce(h);
        Told(h);
        EveryTime(h);
        Unshown(h);
        StillOpen(h);
        Rule(h);
        Refused(h);
        Effects(h);
        WindowsClosing(h);
        WindowsAskedOnce(h);
        Wiring(h);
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
        screen.Apps.AddRange([new ClosableApp(10, 1, "Steam"), new ClosableApp(20, 1, "Chess"), new ClosableApp(30, 1, "Discord")]);
        screen.Stubborn.Add(20);
        screen.ToTray.Add(30);
        var clock = new TestClock();
        using var policy = new PolicyController(sent.Send, screen, clock, _ => { }, theme: null, tell: null);
        var inbox = new Inbox(relay);
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new ShownIndicator(), sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System), _ => { }, null, null, null, null, clock, null, policy);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(inbox.Find("hello") is not null && Eventually.Reaches(() => connection.Connected ? 1 : 0, 1), "connected");

        relay.Send($$"""{"type":"policyBundle","tenantId":"{{tenant:D}}","deviceId":"11223344-5566-4778-899a-bbccddeeff00","protocolVersion":"1","membershipId":"{{_membership:D}}","roomName":"Grade 9 Mathematics","webMode":"BLOCKLIST","blockedDomains":["games.example.org"],"allowedDomains":[],"notifyDomains":[],"blockedApps":["Steam","Chess","Discord"],"titleDetail":"APP_AND_DOMAIN"}""");
        relay.Send($$"""{"type":"admit","membershipId":"{{_membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"SUPERVISED_STUDY","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"APP_AND_DOMAIN","recordingEligible":false},"effects":["INDICATOR_SHOW","POLICY_APPLY"]}""");
        string? ack = inbox.Find("admitAck");
        h.Expect(ack is not null && ack.Contains("\"POLICY_APPLY\"", StringComparison.Ordinal) && !ack.Contains("not implemented", StringComparison.Ordinal) && Applied(ack).Contains("POLICY_APPLY"), "the admission's POLICY_APPLY, with its bundle come first, is acknowledged applied");
        h.Expect(Eventually.Reaches(() => sent.Count, 1) && sent.At(0).Contains("games.example.org", StringComparison.Ordinal), "and the extension is given the room's rules");
        string? blocked = inbox.Find("activityEvent");
        h.Expect(blocked is not null && blocked.Contains("\"kind\":\"APP_BLOCKED\"", StringComparison.Ordinal) && blocked.Contains("\"domain\":\"Steam\"", StringComparison.Ordinal) && blocked.Contains(_membership.ToString("D"), StringComparison.Ordinal), "the blocked application is closed and reported as the Mac reports it, under the membership");

        // @ac(W50-S6-AC3) Through the session, as the relay hears it: APP_BLOCKED once for each copy that closed, never for one still open.
        h.Expect(Eventually.Reaches(() => policy.Passes, 1) && screen.Asked.Order().SequenceEqual([10, 20, 30]), "Chess, which refuses its close, and Discord, which hides in the notification area, were asked with it");
        for (int pass = 2; pass <= 4; pass++)
        {
            clock.Advance(PolicyController.Renewal);
            _ = Eventually.Reaches(() => policy.Passes, pass);
        }

        h.Expect(policy.Passes == 4 && inbox.Find("activityEvent", TimeSpan.FromSeconds(2)) is null, "three passes later the relay has heard nothing more: Chess, still open, and Discord, still running, are never reported closed, and Steam is not reported twice (W50-S6-AC3)");
        screen.Apps.Add(new ClosableApp(11, 2, "Steam"));
        clock.Advance(PolicyController.Renewal);
        string? again = inbox.Find("activityEvent");
        h.Expect(again is not null && again.Contains("\"domain\":\"Steam\"", StringComparison.Ordinal) && Eventually.Reaches(() => policy.Passes, 5) && inbox.Find("activityEvent", TimeSpan.FromSeconds(2)) is null, "Steam opened again, a new copy, is closed and reported once more, once (W50-S6-AC3)");

        // Found by its type: the passes above renewed the policy to the extension as the clock moved.
        relay.Send($$"""{"type":"egressCheck","nonce":"0123456789abcdef","url":"{{"https" + "://" + "relay.example.org/egress"}}"}""");
        h.Expect(Eventually.Reaches(() => sent.CountOf("egressCheck"), 1), "the relay's egress check is passed to the extension");

        relay.Send($$"""{"type":"release","membershipId":"{{_membership:D}}","releasedAt":"2026-12-03T05:10:00.000Z","reason":"proctor","effects":["INDICATOR_CLEAR","POLICY_LIFT"]}""");
        string? released = inbox.Find("releaseAck");
        h.Expect(released is not null && Applied(released).Contains("POLICY_LIFT"), "the release's POLICY_LIFT is acknowledged applied");
        h.Expect(Eventually.Reaches(() => sent.CountOf("clear"), 1) && Field(sent.At(sent.Count - 1), "type") == "clear", "and the extension is cleared, nothing after it");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    private static string[] Applied(string ack)
    {
        using JsonDocument document = JsonDocument.Parse(ack);
        return document.RootElement.TryGetProperty("applied", out JsonElement applied) ? [.. applied.EnumerateArray().Select(e => e.GetString()!)] : [];
    }

    // Every message the agent sent, kept whatever its order, so a report that overtakes an acknowledgement is still found.
    internal sealed class Inbox(TestRelay relay)
    {
        private readonly List<string> _seen = [];

        // Waits ten seconds at most, or as long as a check that nothing came needs.
        public string? Find(string kind, TimeSpan? within = null)
        {
            var waiting = Stopwatch.StartNew();
            while (waiting.Elapsed < (within ?? TimeSpan.FromSeconds(10)))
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
        using var policy = new PolicyController(sent.Send, null, new TestClock(), _ => { }, theme: null, tell: null);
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
        using (var policy = new PolicyController(sent.Send, null, clock, _ => { }, theme: null, tell: null))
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
        var later = new PolicyController(stopping.Send, null, new TestClock(), _ => { }, theme: null, tell: null);
        later.Received(Policy());
        _ = later.Apply(_membership);
        later.Dispose();
        h.Expect(Eventually.Reaches(() => stopping.Count, 2) && Field(stopping.At(1), "type") == "clear" && Field(stopping.At(1), "reason") == "agent_shutdown", "an agent that stops clears the policy as it goes");
        h.Expect(stopping.InOrder, "and every frame reached the extension in the order it was decided");

        var big = new Recorded();
        using var crowded = new PolicyController(big.Send, null, new TestClock(), _ => { }, theme: null, tell: null);
        string[] many = [.. Enumerable.Range(0, 5000).Select(i => $"d{i}{new string('a', 90)}.example.org")];
        crowded.Received(Policy() with { BlockedDomains = many, AllowedDomains = many, NotifyDomains = many });
        h.Expect(crowded.Apply(_membership) is { } large && large.Contains("too large", StringComparison.Ordinal) && crowded.Active is null, "web rules too large for the extension's channel fail POLICY_APPLY with that reason, never a success with nothing delivered");
    }

    private static void Egress(Harness h)
    {
        h.Section("the egress check passed on only once its address is checked again (ADR-0077 decision 6)");

        var sent = new Recorded();
        var said = new List<string>();
        using var policy = new PolicyController(sent.Send, null, new TestClock(), said.Add, theme: null, tell: null);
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
        var closed = new List<string>();
        var told = new ShownNotices();
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, line =>
        {
            lock (said)
            {
                said.Add(line);
            }
        }, theme: null, tell: told.Show);
        policy.Closed += (_, app) =>
        {
            lock (closed)
            {
                closed.Add(app);
            }
        };
        policy.Received(Policy(null, "steam", "Discord", "Spotify", "ca", " "));
        h.Expect(Ended(policy, () => _ = policy.Apply(_membership)) && closer.Asked.Count == 3, "applied, the blocked applications are asked to close");
        h.Expect(closer.Asked.Order().SequenceEqual([10, 20, 40]) && closer.LastBlocked.SequenceEqual(["steam", "Discord", "Spotify"]), "only those the list names, matched as the Mac matches; nothing else is touched");

        // @ac(W50-S6-AC3) W35 counted one that hid as closed; it is still running, so it is still open (the builder's, for the owner to confirm).
        h.Expect(!closed.Contains("Spotify") && Count(said, "Spotify is blocked in this room: its windows left the screen") == 1, "one whose windows leave the screen while it runs on, in the notification area, is still open: never reported as closed, and that is said (W50-S6-AC3)");
        h.Expect(closed.SequenceEqual(["Steam"]) && told.Shown.Count(notice => notice.Title == "Steam was closed") == 1, "the one that ended is reported closed, and the student told");
        h.Expect(Count(said, "Discord is blocked in this room and stayed on the screen") == 1 && !closed.Contains("Discord"), "the one that stayed is said, and never reported as closed");
        h.Expect(Count(said, "2 of the room's block-list entries are not acted on") == 1, "an entry of one or two letters, or a space, is not acted on, and said: it would close nearly everything");

        closer.Apps.Add(new ClosableApp(11, 2, "Steam"));
        h.Expect(Ended(policy, () => clock.Advance(PolicyController.Renewal)) && closed.SequenceEqual(["Steam", "Steam"]) && told.Shown.Count(notice => notice.Title == "Steam was closed") == 1, "reopened, it is closed again at the next pass, and the student is not told twice");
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
        }, theme: null, tell: null);
        vendor.Received(Policy(null, "Microsoft"));
        _ = vendor.Apply(_membership);
        h.Expect(Eventually.Reaches(() => Count(wideSaid, "names more than 10"), 1) && wide.Asked.Count == 0, "a list naming more than ten of the open applications (a vendor's name, say) closes none of them, and says so");
    }

    // @ac(W50-S6-AC1) D155, D165: a running copy of a blocked application, told apart by its process and when that process started, is asked
    // to close once in a membership; one still open is not asked again at the next ten-second pass or after; a copy opened again is asked;
    // an edit to the room's list within the membership asks nothing again; a new membership starts afresh and a release forgets them all.
    private static void AskedOnce(Harness h)
    {
        h.Section("a running copy of a blocked application is asked to close once in a membership, told apart by its process and its start (W50-S6-AC1, D155, D165)");

        var closer = new MadeUpScreen();
        closer.Apps.AddRange([new ClosableApp(20, 5, "Chess"), new ClosableApp(30, 5, "Minecraft")]);
        closer.Stubborn.Add(20);
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, _ => { }, theme: null, tell: new ShownNotices().Show);
        policy.Received(Policy(null, "Chess", "Minecraft"));
        h.Expect(Ended(policy, () => _ = policy.Apply(_membership)) && closer.Asked.Order().SequenceEqual([20, 30]), "applied: Chess, with unsaved work, and Minecraft are each asked to close");
        h.Expect(Passes(policy, clock, 3) && closer.Asked.Count(pid => pid == 20) == 1, "Chess, still open, is not asked again at the next three ten-second passes: its save prompt does not come back every ten seconds");

        // The child saves and closes Chess, then opens it again: another process, asked as any copy is.
        _ = closer.Apps.RemoveAll(app => app.Pid == 20);
        closer.Apps.Add(new ClosableApp(21, 9, "Chess"));
        closer.Stubborn.Add(21);
        h.Expect(Passes(policy, clock, 1) && closer.Asked.Count(pid => pid == 21) == 1, "Chess opened again, a new process, is asked once");
        h.Expect(Passes(policy, clock, 1) && closer.Asked.Count(pid => pid == 21) == 1, "and not again at the pass after");

        // Windows gives that number to a copy that started later: told apart by its start, so it is asked.
        _ = closer.Apps.RemoveAll(app => app.Pid == 21);
        closer.Apps.Add(new ClosableApp(21, 10, "Chess"));
        h.Expect(Passes(policy, clock, 1) && closer.Asked.Count(pid => pid == 21) == 2, "a copy given the process number an earlier copy had is told apart by when it started, and asked");
        h.Expect(Ended(policy, () => policy.Received(Policy(null, "Chess", "Minecraft", "Discord"))) && closer.Asked.Count(pid => pid == 21) == 2, "the room's list edited by the proctor within the membership asks nothing again");

        // Its window not found again just as it was to be asked (the real closer looks again first): nothing was sent to it, so it has not
        // had its one asking.
        closer.Apps.Add(new ClosableApp(40, 11, "Minecraft"));
        closer.Missing.Add(40);
        h.Expect(Passes(policy, clock, 1) && !closer.Asked.Contains(40), "a copy whose window could not be found again just as it was to be asked is sent nothing");
        closer.Missing.Clear();
        h.Expect(Passes(policy, clock, 1) && closer.Asked.Count(pid => pid == 40) == 1, "so it has not had its one asking, and the next pass asks it");

        Guid next = Guid.Parse("11112222-3333-4444-8555-666677778888");
        policy.Received(Policy(next, "Chess"));
        h.Expect(Ended(policy, () => _ = policy.Apply(next)) && closer.Asked.Count(pid => pid == 21) == 3, "a new membership starts afresh: the copy still open is asked once in it");
        policy.Lift(next);
        h.Expect(policy.Kept == 0, "the release forgets every copy asked and everything the child was told");
        Guid third = Guid.Parse("99990000-1111-4222-8333-444455556666");
        policy.Received(Policy(third, "Chess"));
        h.Expect(Ended(policy, () => _ = policy.Apply(third)) && closer.Asked.Count(pid => pid == 21) == 4, "admitted again after the release, the copy still open is asked once more");
    }

    // @ac(W50-S6-AC2) D155: the child is told in the Mac's words (its PolicyController's closedNotice and notAllowedNotice), a title and a text:
    // a copy that closed and a copy still open after the patience; once each, never again at the passes after; told again for a copy opened
    // again (EveryTime, below) and in a new membership.
    private static void Told(Harness h)
    {
        h.Section("the child is told in the Mac's words: one that closed, and one still open after it was asked (W50-S6-AC2, D155)");

        var closer = new MadeUpScreen();
        closer.Apps.AddRange([new ClosableApp(20, 5, "Chess"), new ClosableApp(30, 5, "Minecraft")]);
        closer.Stubborn.Add(20);
        var told = new ShownNotices();
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, _ => { }, theme: null, tell: told.Show);
        policy.Received(Policy(null, "Chess", "Minecraft"));
        h.Expect(Ended(policy, () => _ = policy.Apply(_membership)) && told.Shown.Length == 2, "applied: the child is told about each");
        h.Expect(told.Shown.Contains(("Chess is not allowed in Grade 9 Mathematics", "Your school does not allow Chess during Grade 9 Mathematics. Save your work, then close it.")), "Chess, still open after it was asked, is not allowed in this room: the child is told so, and to save their work and close it, in the Mac's words");
        h.Expect(told.Shown.Contains(("Minecraft was closed", "Your school does not allow Minecraft during Grade 9 Mathematics.")), "Minecraft, which closed, is said to have closed and why, under the Mac's title, never Toesig's");
        h.Expect(!told.Shown.Any(notice => notice.Title.Contains("Chess was closed", StringComparison.Ordinal) || notice.Text.Contains("Chess was closed", StringComparison.Ordinal)), "and Chess is never said to have closed, when it is still open");
        h.Expect(Passes(policy, clock, 3) && told.Shown.Length == 2, "three passes later nothing has been said again");

        // Opened again in this membership, half a minute and more later: each copy is asked, and the child is told about each again.
        _ = closer.Apps.RemoveAll(app => app.Pid == 20);
        closer.Apps.AddRange([new ClosableApp(22, 6, "Chess"), new ClosableApp(31, 6, "Minecraft")]);
        closer.Stubborn.Add(22);
        h.Expect(Passes(policy, clock, 1) && closer.Asked.Order().SequenceEqual([20, 22, 30, 31]) && told.Shown.Skip(2).Order().SequenceEqual(told.Shown.Take(2).Order()), "Chess and Minecraft opened again are each asked, as the new copies they are, and the child is told about both again, in the same words");

        // Another membership: told again, naming its own room.
        Guid next = Guid.Parse("11112222-3333-4444-8555-666677778888");
        closer.Apps.Add(new ClosableApp(32, 7, "Minecraft"));
        policy.Received(Policy(next, "Chess", "Minecraft") with { RoomName = "English Essay" });
        h.Expect(Ended(policy, () => _ = policy.Apply(next)) && told.Shown.Skip(4).Order().SequenceEqual([("Chess is not allowed in English Essay", "Your school does not allow Chess during English Essay. Save your work, then close it."), ("Minecraft was closed", "Your school does not allow Minecraft during English Essay.")]), "a new membership tells the child again, naming its own room");

        h.Expect(PolicyCopy.NotAllowed("Chess", "\u200b ") == ("Chess is not allowed in this room", "Your school does not allow Chess during this room. Save your work, then close it.") && PolicyCopy.Closed("Chess", "") == ("Chess was closed", "Your school does not allow Chess during this room."), "a room with no name reads as this room, as the Windows agent has said since W35");
        h.Expect(PolicyCopy.Closed("\u200b", "Grade 9") == ("An application was closed", "Your school does not allow this application during Grade 9.") && PolicyCopy.NotAllowed("\n", "Grade 9") == ("An application is not allowed in Grade 9", "Your school does not allow this application during Grade 9. Save your work, then close it."), "and an application with no name as an application");
        string[] words = [.. new[] { PolicyCopy.Closed("Chess", "Grade 9"), PolicyCopy.NotAllowed("Chess", "Grade 9"), PolicyCopy.Closed("", ""), PolicyCopy.NotAllowed("", "") }.SelectMany(notice => new[] { notice.Title, notice.Text })];
        h.Expect(words.All(word => !Overclaim.Rule.IsMatch(word) && !word.Contains('\u2014', StringComparison.Ordinal) && !word.Contains('\u2013', StringComparison.Ordinal)), "and nothing the child is told claims more than the agent does (ADR-0017), nor carries a dash the house style refuses");
    }

    // @ac(W61-S13-AC1) @ac(W61-S13-AC2) The owner's: told every time that one is closed, "not more than once every half a minute, else they
    // might just spam". Until then a child who opened a blocked application a second time saw it vanish without a word.
    private static void EveryTime(Harness h)
    {
        h.Section("the child is told every time a blocked application is closed, and about the same one not more than once in half a minute (W61-S13)");

        var closer = new MadeUpScreen();
        var told = new ShownNotices();
        var reported = new List<string>();
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, _ => { }, theme: null, tell: told.Show);
        policy.Closed += (_, app) => Add(reported, app);
        policy.Received(Policy(null, "Notepad", "Chess", "Steam"));
        int pid = 100;
        void Open(string name, bool refuses = false)
        {
            closer.Apps.Add(new ClosableApp(++pid, 5, name));
            if (refuses)
            {
                closer.Stubborn.Add(pid);
            }
        }

        int Notices(string title) => told.Shown.Count(notice => notice.Title == title);

        Open("Notepad");
        h.Expect(Ended(policy, () => _ = policy.Apply(_membership)) && Notices("Notepad was closed") == 1, "Notepad is closed and the child told");
        Open("Notepad");
        h.Expect(Passes(policy, clock, 1) && closer.Apps.Count == 0 && Notices("Notepad was closed") == 1, "opened again ten seconds later, it is closed and nothing is said");
        Open("NOTEPAD");
        h.Expect(Passes(policy, clock, 1) && closer.Apps.Count == 0 && told.Shown.Length == 1, "nor twenty seconds after the notice, its name written in another case");
        h.Expect(Count(reported) == 3, "every one of them reported closed, told or not");
        h.Expect(Passes(policy, clock, 1) && told.Shown.Length == 1, "a closing that went without a notice leaves none owed: nothing is said at thirty seconds, when nothing was closed");
        Open("Notepad");
        h.Expect(Passes(policy, clock, 1) && Notices("Notepad was closed") == 2, "opened again after the half minute, it is closed and the child is told again");
        Open("Notepad");
        h.Expect(Passes(policy, clock, 1) && Notices("Notepad was closed") == 2, "and the half minute is counted from the last notice, not from the first");
        Open("Notepad");
        h.Expect(Passes(policy, clock, 2) && Notices("Notepad was closed") == 2, "a closing within it does not make it longer, nor is it told late");
        Open("Notepad");
        h.Expect(Passes(policy, clock, 1) && Notices("Notepad was closed") == 3, "so the next one after it is told");

        Open("Steam");
        h.Expect(Passes(policy, clock, 1) && Notices("Steam was closed") == 1, "another application's notice is its own: Steam closed ten seconds after Notepad's notice is told");

        // One that refuses: asked once and told once however long it stays; another copy of it told in its turn.
        Open("Chess", refuses: true);
        int first = pid;
        h.Expect(Passes(policy, clock, 5) && Notices("Chess is not allowed in Grade 9 Mathematics") == 1 && closer.Asked.Count(asked => asked == first) == 1, "Chess, which stays open for its unsaved work, is asked once and told of once, not again every half a minute (D155, D165)");
        Open("Chess", refuses: true);
        int second = pid;
        h.Expect(Passes(policy, clock, 1) && Notices("Chess is not allowed in Grade 9 Mathematics") == 2 && closer.Asked.Count(asked => asked == second) == 1, "a second copy, opened later, is asked once and told of too");
        Open("Chess", refuses: true);
        h.Expect(Passes(policy, clock, 5) && Notices("Chess is not allowed in Grade 9 Mathematics") == 2 && closer.Asked.Count(asked => asked == pid) == 1, "a third within half a minute of that is asked once and nothing more is said of it, then or later: the child had just been told the same");

        // Told of, then no pass for a minute, as when the computer sleeps: the first pass after it says nothing again.
        policy.Received(Policy(null, "Notepad", "Chess", "Steam", "Paint"));
        Open("Paint", refuses: true);
        h.Expect(Passes(policy, clock, 1) && Notices("Paint is not allowed in Grade 9 Mathematics") == 1 && Ended(policy, () => clock.Advance(TimeSpan.FromMinutes(1))) && Notices("Paint is not allowed in Grade 9 Mathematics") == 1, "a copy the child was told of is not told of again a minute later, though no pass came between");

        // Closed, then opened again and refusing: the last notice said that it was closed, which is not so of this copy.
        closer.Apps.Clear();
        Open("Chess");
        int closedBefore = Notices("Chess was closed");
        h.Expect(Passes(policy, clock, 1) && Notices("Chess was closed") == closedBefore + 1, "Chess, saved and closed, is opened again and closes: told");
        Open("Chess", refuses: true);
        h.Expect(Passes(policy, clock, 2) && Notices("Chess is not allowed in Grade 9 Mathematics") == 2, "opened again at once and staying open, nothing is said within the half minute");
        h.Expect(Passes(policy, clock, 1) && Notices("Chess is not allowed in Grade 9 Mathematics") == 3 && closer.Asked.Count(asked => asked == pid) == 1, "and at its end, still open, the child is told that it is not allowed, without its being asked again");

        // Closed, then opened again and hiding in the notification area: it is on no list of what is on the screen, and still owed its notice.
        closer.Apps.Clear();
        Open("Steam");
        h.Expect(Passes(policy, clock, 1) && Notices("Steam was closed") == 2, "Steam is closed again, minutes after its first notice, and told");
        Open("Steam");
        closer.ToTray.Add(pid);
        int hidden = pid;
        h.Expect(Passes(policy, clock, 2) && Notices("Steam is not allowed in Grade 9 Mathematics") == 0, "opened again at once, it hides, and nothing is said within the half minute");
        h.Expect(Passes(policy, clock, 1) && Notices("Steam is not allowed in Grade 9 Mathematics") == 1 && closer.Asked.Count(asked => asked == hidden) == 1, "once it is over the child is told that it is not allowed, though nothing of it is on the screen");
        h.Expect(Passes(policy, clock, 5) && Notices("Steam is not allowed in Grade 9 Mathematics") == 1, "once");

        // The same, but ended by the child before the half minute was over: nothing is owed for what no longer runs.
        Open("Notepad");
        h.Expect(Passes(policy, clock, 1), "Notepad is closed");
        Open("Notepad");
        closer.ToTray.Add(pid);
        h.Expect(Passes(policy, clock, 1), "opened again, it hides");
        closer.Hidden.Clear();
        h.Expect(Passes(policy, clock, 5) && Notices("Notepad is not allowed in Grade 9 Mathematics") == 0, "and one that hid and has ended since is not spoken of");

        // The same, and the list changed since, so it may no longer be blocked: with nothing on the screen to hold to the new list.
        Open("Notepad");
        h.Expect(Passes(policy, clock, 1), "Notepad is closed");
        Open("Notepad");
        closer.ToTray.Add(pid);
        h.Expect(Passes(policy, clock, 1), "opened again, it hides");
        policy.Received(Policy(null, "Chess", "Steam"));
        h.Expect(Passes(policy, clock, 5) && Notices("Notepad is not allowed in Grade 9 Mathematics") == 0, "nor one that has been taken off the list since");

        // The same, and the list only grew.
        Open("Steam");
        h.Expect(Passes(policy, clock, 1), "Steam is closed");
        Open("Steam");
        closer.ToTray.Add(pid);
        h.Expect(Passes(policy, clock, 1), "opened again, it hides");
        policy.Received(Policy(null, "Chess", "Steam", "Paint"));
        h.Expect(Passes(policy, clock, 5) && Notices("Steam is not allowed in Grade 9 Mathematics") == 2, "one that the list still names, with another added to it, is told of all the same");

        // One that could not be shown is not a notice: the half minute does not count from it.
        told.Failures = 1;
        Open("Steam");
        int steam = Notices("Steam was closed");
        h.Expect(Passes(policy, clock, 1) && Notices("Steam was closed") == steam && Passes(policy, clock, 1) && Notices("Steam was closed") == steam + 1, "a notice that could not be shown is shown at the next pass, ten seconds later");
    }

    // @ac(W50-S6-AC2) A notice that could not be shown is said in the agent's log once and tried again at the next pass, as the Mac's is,
    // without the application being asked again; a "was closed" notice is owed though the application has gone; a release takes an owed
    // notice with it.
    private static void Unshown(Harness h)
    {
        h.Section("a notice that could not be shown is tried again at the next pass, without asking again (W50-S6-AC2)");

        var closer = new MadeUpScreen();
        closer.Apps.Add(new ClosableApp(20, 5, "Chess"));
        closer.Stubborn.Add(20);
        var told = new ShownNotices { Failures = 1 };
        var said = new List<string>();
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, line => Add(said, line), theme: null, tell: told.Show);
        policy.Received(Policy(null, "Chess"));
        h.Expect(Ended(policy, () => _ = policy.Apply(_membership)) && closer.Asked.SequenceEqual([20]) && told.Shown.Length == 0 && told.Tried == 1, "Chess is asked, stays, and the notice telling the child why could not be shown");
        h.Expect(Count(said, "the student could not be told that Chess is not allowed in this room") == 1, "the agent's log says so");
        h.Expect(Passes(policy, clock, 1) && told.Shown.SequenceEqual([("Chess is not allowed in Grade 9 Mathematics", "Your school does not allow Chess during Grade 9 Mathematics. Save your work, then close it.")]), "the next pass shows it");
        h.Expect(closer.Asked.SequenceEqual([20]), "without asking Chess to close again, so no save prompt comes back");
        h.Expect(Passes(policy, clock, 3) && told.Shown.Length == 1 && closer.Asked.SequenceEqual([20]) && Count(said, "could not be told") == 1, "once shown it is not shown again, Chess is still not asked again, and the failure was said once");

        var gone = new MadeUpScreen();
        gone.Apps.Add(new ClosableApp(30, 5, "Minecraft"));
        var toldGone = new ShownNotices { Failures = 1 };
        var saidGone = new List<string>();
        var goneClock = new TestClock();
        using var closing = new PolicyController(new Recorded().Send, gone, goneClock, line => Add(saidGone, line), theme: null, tell: toldGone.Show);
        closing.Received(Policy(null, "Minecraft"));
        h.Expect(Ended(closing, () => _ = closing.Apply(_membership)) && gone.Asked.SequenceEqual([30]) && toldGone.Shown.Length == 0 && Count(saidGone, "the student could not be told that Minecraft was closed") == 1, "Minecraft closes, the notice saying so could not be shown, and the log says so");
        h.Expect(Passes(closing, goneClock, 1) && toldGone.Shown.SequenceEqual([("Minecraft was closed", "Your school does not allow Minecraft during Grade 9 Mathematics.")]), "the next pass tells the child, though Minecraft has gone: they saw it vanish, and are owed the reason");
        h.Expect(Passes(closing, goneClock, 2) && toldGone.Shown.Length == 1, "and once told, they are not told again");

        var stuck = new MadeUpScreen();
        stuck.Apps.Add(new ClosableApp(20, 5, "Chess"));
        stuck.Stubborn.Add(20);
        var never = new ShownNotices { Failures = int.MaxValue };
        var saidNever = new List<string>();
        var neverClock = new TestClock();
        using var unseen = new PolicyController(new Recorded().Send, stuck, neverClock, line => Add(saidNever, line), theme: null, tell: never.Show);
        unseen.Received(Policy(null, "Chess"));
        h.Expect(Ended(unseen, () => _ = unseen.Apply(_membership)) && Passes(unseen, neverClock, 4) && never.Tried == 5 && Count(saidNever, "could not be told") == 1 && stuck.Asked.SequenceEqual([20]), "a notification area that can never show one is tried at every pass, said in the log once, and Chess asked once");
        Guid next = Guid.Parse("11112222-3333-4444-8555-666677778888");
        unseen.Lift(_membership);
        unseen.Received(Policy(next, "Chess"));
        h.Expect(Ended(unseen, () => _ = unseen.Apply(next)) && Count(saidNever, "could not be told") == 2 && stuck.Asked.SequenceEqual([20, 20]), "the next membership asks again, and says its own failure once more");

        var owing = new MadeUpScreen();
        owing.Apps.Add(new ClosableApp(30, 5, "Minecraft"));
        var owed = new ShownNotices { Failures = 1 };
        var owedClock = new TestClock();
        using var released = new PolicyController(new Recorded().Send, owing, owedClock, _ => { }, theme: null, tell: owed.Show);
        released.Received(Policy(null, "Minecraft"));
        h.Expect(Ended(released, () => _ = released.Apply(_membership)) && owed.Tried == 1 && owed.Shown.Length == 0, "Minecraft closes, and the notice saying so could not be shown");
        released.Lift(_membership);
        released.Received(Policy(next, "Minecraft") with { RoomName = "English Essay" });
        h.Expect(Ended(released, () => _ = released.Apply(next)) && owed.Shown.Length == 0, "a notice owed when the student was released is not shown in the next membership, about another room");
    }

    // @ac(W50-S6-AC3) Reported closed once for each copy that closed, never for one still open; one that hid in the notification area, its
    // program still running, is still open (the builder's, for the owner to confirm: on the Mac an application that has not terminated has
    // refused): told it is not allowed, never reported and not asked again, its window brought back or not.
    private static void StillOpen(Harness h)
    {
        h.Section("a copy that closed is reported once; one still open, or hidden in the notification area, never (W50-S6-AC3)");

        var closer = new MadeUpScreen();
        closer.Apps.AddRange([new ClosableApp(10, 5, "Steam"), new ClosableApp(20, 5, "Chess"), new ClosableApp(30, 5, "Discord")]);
        closer.Stubborn.Add(20);
        closer.ToTray.Add(30);
        var told = new ShownNotices();
        var closed = new List<string>();
        var said = new List<string>();
        var clock = new TestClock();
        using var policy = new PolicyController(new Recorded().Send, closer, clock, line => Add(said, line), theme: null, tell: told.Show);
        policy.Closed += (_, app) => Add(closed, app);
        policy.Received(Policy(null, "Steam", "Chess", "Discord"));
        h.Expect(Ended(policy, () => _ = policy.Apply(_membership)) && closer.Asked.Order().SequenceEqual([10, 20, 30]), "applied: each is asked to close");
        h.Expect(closed.SequenceEqual(["Steam"]), "only Steam, which closed, is reported closed; Chess, which refused, never");
        h.Expect(told.Shown.Contains(("Discord is not allowed in Grade 9 Mathematics", "Your school does not allow Discord during Grade 9 Mathematics. Save your work, then close it.")) && !told.Shown.Any(notice => notice.Title.StartsWith("Discord was closed", StringComparison.Ordinal) || notice.Text.StartsWith("Discord was closed", StringComparison.Ordinal)), "Discord, its window gone and its program still running in the notification area, is still open: the child is told it is not allowed and to close it, never that it was closed");
        h.Expect(Count(said, "Discord is blocked in this room: its windows left the screen and its program still runs") == 1, "and the agent's log says why");

        // Its window brought back from the notification area is the same copy.
        closer.Apps.Add(new ClosableApp(30, 5, "Discord"));
        h.Expect(Passes(policy, clock, 3) && closer.Asked.Count(pid => pid == 30) == 1 && closer.Asked.Count(pid => pid == 20) == 1, "Discord's window brought back is the same copy, not asked again; nor is Chess");
        h.Expect(closed.SequenceEqual(["Steam"]) && told.Shown.Length == 3, "and three passes on nothing more is reported or said");

        closer.Apps.Add(new ClosableApp(11, 6, "Steam"));
        h.Expect(Passes(policy, clock, 1) && closed.SequenceEqual(["Steam", "Steam"]), "Steam opened again and closed is reported again: once for each copy that closed");
        h.Expect(Passes(policy, clock, 2) && closed.SequenceEqual(["Steam", "Steam"]), "and not again");
    }

    // Starts one pass over the screen and waits for it to end, so what the test reads next is what that pass did.
    private static bool Ended(PolicyController policy, Action start, TimeSpan? limit = null)
    {
        int before = policy.Passes;
        start();
        return limit is { } patient ? Eventually.Reaches(() => policy.Passes, before + 1, patient) : Eventually.Reaches(() => policy.Passes, before + 1);
    }

    // The next ten-second passes, as many as asked, each waited for before the clock moves again.
    private static bool Passes(PolicyController policy, TestClock clock, int count, TimeSpan? limit = null)
    {
        bool all = true;
        for (int pass = 0; pass < count; pass++)
        {
            all &= Ended(policy, () => clock.Advance(PolicyController.Renewal), limit);
        }

        return all;
    }

    private static void Add(List<string> list, string line)
    {
        lock (list)
        {
            list.Add(line);
        }
    }

    // @ac(W44-S7-AC1) ADR-0097 (D140): the cases the server's rule and the Mac agent's are tested with, so the three copies count alike.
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
        h.Section("which block-list entries the agent acts on: three letters or digits, no space at either end (W44-S7, ADR-0097)");
        foreach ((string entry, bool allowed) in _ruleCases)
        {
            h.Expect(BlockListRule.Allows(entry) == allowed, $"{Shown(entry)} is {(allowed ? "acted on" : "left out")}, as the server and the Mac decide");
        }

        h.Expect(BlockListRule.Allows("\u2167\u00b2\u02b0") && !BlockListRule.Allows("ab\ud800"), "every letter and number category counts (a Roman numeral, a superscript two, a modifier letter), and a lone surrogate does not");
    }

    private static string Shown(string entry) => '"' + string.Concat(entry.Select(c => c is < ' ' or > '~' ? $"\\u{(int)c:x4}" : c.ToString())) + '"';

    private static void Refused(Harness h)
    {
        // @ac(W44-S7-AC2) An entry the rule refuses closes nothing: it is never trimmed into one the rule allows, and is said once.
        h.Section("an entry the rule refuses closes nothing, even one a trim would have made usable (W44-S7, ADR-0097)");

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
        }, theme: null, tell: null);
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

    // @ac(W50-S6-AC2) The agent's composition gives its controller the notice of Toesig's own as its last argument, so the child is told
    // (the notification area's notice until W52-S15-AC2, which Windows can hold back); and a controller given none says each notice in the
    // log as not shown rather than counting it as shown, so a composition that drops it is seen (the senior review of W50, R1).
    private static void Wiring(Harness h)
    {
        h.Section("the block list's notices reach the child through the agent's own notice, and none wired is said (W50-S6-AC2, the senior review's R1, W52-S15-AC2)");

        string program = string.Join('\n', File.ReadAllLines(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs")).Select(line => line.Contains("//", StringComparison.Ordinal) ? line[..line.IndexOf("//", StringComparison.Ordinal)] : line));
        int start = program.IndexOf("_policy = new PolicyController(", StringComparison.Ordinal);
        int end = program.IndexOf("PolicyController policy = _policy;", StringComparison.Ordinal);
        string made = start >= 0 && end > start ? program[start..end] : "";
        h.Expect(System.Text.RegularExpressions.Regex.IsMatch(made, @"\snotices\.Show\);\s*$") && !made.Contains("Announce", StringComparison.Ordinal), "the agent's controller is given the notice's Show, as its last argument, and not the notification area's");

        var closer = new MadeUpScreen();
        closer.Apps.Add(new ClosableApp(10, 1, "Steam"));
        var said = new List<string>();
        using var policy = new PolicyController(new Recorded().Send, closer, new TestClock(), line => Add(said, line), theme: null, tell: null);
        policy.Received(Policy(null, "Steam"));
        _ = policy.Apply(_membership);
        h.Expect(Eventually.Reaches(() => Count(said, "the student could not be told that Steam was closed"), 1), "a controller given no notice says the child was not told, rather than counting the notice as shown");
    }

    private static void Effects(Harness h)
    {
        h.Section("POLICY_APPLY and POLICY_LIFT as the admission and release apply them (W35-S14-AC1, ADR-0015)");

        var sent = new Recorded();
        using var policy = new PolicyController(sent.Send, null, new TestClock(), _ => { }, theme: null, tell: null);
        var effects = new MembershipEffects(new ShownIndicator(), new NoCapture(), null, null, policy);
        var admission = new Admission(_membership, CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        EffectOutcome missing = effects.ApplyAdmission(admission, [MembershipEffects.IndicatorShow, MembershipEffects.PolicyApply]);
        h.Expect(missing.Failed.SingleOrDefault()?.Detail.Contains("no policy bundle", StringComparison.Ordinal) == true, "with no bundle, POLICY_APPLY is failed with its reason");
        policy.Received(Policy());
        EffectOutcome applied = effects.ApplyAdmission(admission, [MembershipEffects.PolicyApply]);
        h.Expect(applied.Applied.SequenceEqual([MembershipEffects.PolicyApply]) && applied.Failed.Count == 0, "with its bundle, it is applied and said so (sent again naming only what is still owed, the indicator naming the room)");
        EffectOutcome lifted = effects.ApplyRelease(_membership, [MembershipEffects.PolicyLift]);
        h.Expect(lifted.Applied.SequenceEqual([MembershipEffects.PolicyLift]) && policy.Active is null && Eventually.Reaches(() => sent.Count, 2) && Field(sent.At(1), "type") == "clear", "the release's POLICY_LIFT clears it, and is said applied");

        // @ac(W44-S2-AC5) The independent review before the first release to a family (W35-S18-AC6, R2-4): POLICY_APPLY asked nothing of the indicator, so an
        // admission for another membership while one was captured, its indicator refused, still put its block list in force, closing
        // applications under a banner that named another room. A room's rules are put in force only while the indicator names that room.
        var heldSent = new Recorded();
        using var heldPolicy = new PolicyController(heldSent.Send, null, new TestClock(), _ => { }, theme: null, tell: null);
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
            h.Expect(found.First(app => app.Pid == willing.Id) is { } gone && !closer.IsRunning(gone) && kept is not null && closer.IsRunning(kept) && !closer.IsRunning(kept with { Started = kept.Started + 1 }), "which copies still run is asked of Windows: not the one that ended, nor another process with a number it once gave");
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

    // @ac(W50-S6-AC1) On Windows itself, with the real closer and the policy's own ten-second passes: a window of the test's own that refuses
    // its close, as an application with unsaved work does, is sent WM_CLOSE once over four passes and is still running: asked once, never forced.
    private static void WindowsAskedOnce(Harness h)
    {
        h.Section("on Windows, a blocked window that refuses its close is asked once over four passes, and never forced (W50-S6-AC1)");

        string asked = Path.Combine(Path.GetTempPath(), "toesig-asked-" + Guid.NewGuid().ToString("N") + ".txt");
        using Process stubborn = Start(refuses: true, countIn: asked);
        try
        {
            var closer = new WindowsAppCloser(pid => pid == stubborn.Id, Path.GetTempPath());
            h.Expect(Eventually.Reaches(() => closer.Matching(["PowerShell"]).Count, 1, TimeSpan.FromSeconds(30)), "the test's window is on the screen, found by its program's description");
            var told = new ShownNotices();
            var clock = new TestClock();
            using var policy = new PolicyController(new Recorded().Send, closer, clock, _ => { }, theme: null, tell: told.Show);
            policy.Received(Policy(null, "PowerShell"));
            TimeSpan patient = WindowsAppCloser.Patience * 4;
            h.Expect(Ended(policy, () => _ = policy.Apply(_membership), patient) && Eventually.Reaches(() => Lines(asked), 1) && !stubborn.HasExited, "applied: it is asked to close, by WM_CLOSE to its window as its close button would, refuses, and is still running after the patience: never forced");
            h.Expect(Passes(policy, clock, 3, patient) && Lines(asked) == 1 && !stubborn.HasExited, "three ten-second passes later it has been asked once, and not again");
            h.Expect(told.Shown.Length == 1 && told.Shown[0].Title.EndsWith(" is not allowed in Grade 9 Mathematics", StringComparison.Ordinal), "and the child was told once that it is not allowed");
        }
        finally
        {
            // Only the test's own window, started above, is ended here.
            if (!stubborn.HasExited)
            {
                stubborn.Kill(entireProcessTree: true);
            }

            _ = stubborn.WaitForExit(5000);
            File.Delete(asked);
        }
    }

    // The lines a file holds, or none when it is not there yet.
    private static int Lines(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllLines(file).Length : 0;
        }
        catch (IOException)
        {
            // Being written by the window that counts: read again on the next look.
            return 0;
        }
    }

    // A window of the test's own, in PowerShell: one that closes when asked, or one that refuses its close, writing a line to a file of the
    // test's each time it is asked when one is named.
    private static Process Start(bool refuses, string? countIn = null)
    {
        string count = countIn is null ? "" : "Add-Content -LiteralPath '" + countIn.Replace("'", "''", StringComparison.Ordinal) + "' -Value 'asked'; ";
        string refusal = refuses ? "$f.add_FormClosing({ " + count + "$_.Cancel = $true }); " : "";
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
    internal sealed class Recorded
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

        public int CountOf(string type)
        {
            lock (_frames)
            {
                return _frames.Count(frame => Field(frame, "type") == type);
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

    // What the child was told, as the notification area would show it: each notice's title and text, in order; a number of notices may be
    // refused first, as a notification area that is stuck refuses them.
    internal sealed class ShownNotices
    {
        private readonly List<(string Title, string Text)> _shown = [];
        private int _tried;

        public int Failures { get; set; }

        public int Tried => Volatile.Read(ref _tried);

        public (string Title, string Text)[] Shown
        {
            get
            {
                lock (_shown)
                {
                    return [.. _shown];
                }
            }
        }

        public bool Show(string title, string text)
        {
            lock (_shown)
            {
                _ = Interlocked.Increment(ref _tried);
                if (Failures > 0)
                {
                    Failures--;
                    return false;
                }

                _shown.Add((title, text));
                return true;
            }
        }
    }

    internal sealed class MadeUpScreen : IAppCloser
    {
        private readonly Lock _gate = new();

        public List<ClosableApp> Apps { get; } = [];

        public HashSet<int> Stubborn { get; } = [];

        public HashSet<int> ToTray { get; } = [];

        // Copies whose windows are not found again just as they are to be asked: nothing is sent to them.
        public HashSet<int> Missing { get; } = [];

        public List<int> Asked { get; } = [];

        public Action? ReleaseFirst { get; set; }

        /// <summary>What hid in the notification area and still runs, on no list of what is on the screen.</summary>
        public List<ClosableApp> Hidden { get; } = [];

        public int NotAsked { get; private set; }

        public bool IsRunning(ClosableApp app)
        {
            lock (_gate)
            {
                return Apps.Contains(app) || Hidden.Contains(app);
            }
        }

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

                if (Missing.Contains(app.Pid))
                {
                    return CloseOutcome.NotAsked;
                }

                Asked.Add(app.Pid);
                if (Stubborn.Contains(app.Pid))
                {
                    return CloseOutcome.Stayed;
                }

                _ = Apps.Remove(app);
                if (!ToTray.Contains(app.Pid))
                {
                    return CloseOutcome.Ended;
                }

                Hidden.Add(app);
                return CloseOutcome.Hidden;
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
