using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S7-AC1) @ac(W35-S5-AC2) @ac(W35-S5-AC5) @ac(W35-S5-AC7) @ac(W35-S4-AC4) @ac(W35-S7-AC2) @ac(W35-S7-AC3) The session on a real connection to a relay inside the test: an
/// admission over the wire shows the indicator, starts capture and is acknowledged; the topology and frames in their envelope reach the
/// relay as binary messages naming the membership; a release over the wire stops capture, clears the indicator and is acknowledged, and no
/// frame follows its acknowledgement; and the hello reports the screen permission it is given. With an indicator and a capture source that
/// record and capture nothing. Development build, for the test's trust anchor.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class AgentSessionTests
{
    private static readonly Guid _tenant = Guid.NewGuid();
    private static readonly Guid _membership = Guid.Parse("11223344-5566-4778-8899-aabbccddeeff");

    public static void Run(Harness h)
    {
        h.Section("the beat says locked while capture is interrupted, and the hello reports what Windows lets capture (W35-S5-AC8, ADR-0082)");

        h.Expect(AgentHeartbeat.Problem(AgentHeartbeat.Build(_tenant, Guid.NewGuid(), 1, "abcdefghijklmnop0123", "locked")) is null, "a beat saying locked meets the schema copy");
        string permission = Toesig.Agent.Core.Capture.Windows.DesktopDuplicationSource.Permission();
        h.Expect(permission is "granted" or "denied", $"the screen permission is granted or denied, asked without capturing (this computer: {permission})");

        h.Section("the session's directives and capture on a real connection (W35-S7-AC1, W35-S5)");
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
            Owed(h, folder);
            Unshaken(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#else
        h.Expect(true, "shown in the development build, which may trust the test's own authority (ADR-0076)");
#endif
    }

#if TOESIG_DEVELOPMENT
    private static void OverTheWire(Harness h, string folder)
    {
        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        Guid device = Guid.NewGuid();
        store.Save(where, device, RandomNumberGenerator.GetBytes(32));

        // The relay answers the hello with an admission and the admission's acknowledgement with a release, as a proctor would.
        // The first connection is closed by the relay once the admission is acknowledged, as a dropped network would end it.
        int acks = 0;
        using var relay = new TestRelay(
            authority,
            TestRelay.Greeting("10", "300"),
            answer: text => Kind(text) == "hello" ? Admit() : null,
            closeAfter: text => Kind(text) == "admitAck" && Interlocked.Increment(ref acks) == 1);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        var indicator = new RecordingIndicator();
        var source = new QuietSource();
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromMilliseconds(50)), _ => { });
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);

        string? hello = relay.Next();
        h.Expect(Kind(hello) == "hello" && Field(hello, "screenPermission") == "granted", "the hello reports the screen permission the agent was given");
        // Capture's start sends the topology as it starts, so it may reach the relay before the admission's acknowledgement does; the first
        // beat goes with the hello since W53-S1, and is passed over here.
        string? NotBeat()
        {
            string? text = relay.Next();
            return Kind(text) == "heartbeat" ? relay.Next() : text;
        }

        string?[] next = [NotBeat(), NotBeat()];
        string? admitted = next.FirstOrDefault(m => Kind(m) == "admitAck");
        string? topology = next.FirstOrDefault(m => Kind(m) == "displayTopology");
        h.Expect(admitted is not null && Field(admitted, "membershipId") == _membership.ToString("D"), "the admission over the wire is acknowledged, naming its membership");
        h.Expect(Applied(admitted).SequenceEqual(["INDICATOR_SHOW", "CAPTURE_START"]), "with the indicator shown and capture started, each said applied");
        h.Expect(indicator.Shown?.Lines[0] == "Grade 9 Mathematics", "the indicator names the room the admission named");
        h.Expect(topology is not null && Field(topology, "membershipId") == _membership.ToString("D"), "and the topology is sent for the membership as capture starts");

        // The relay drops the connection after the acknowledgement; the agent connects again, still holding the membership.
        Task<RelayResult> first = running;
        h.Expect(first.Wait(TimeSpan.FromSeconds(10)), "the first connection ends when the relay closes it");
        running = connection.RunAsync(stop.Token);
        string? again = Until(relay, "hello");
        h.Expect(again is not null && Field(again, "activeMembershipId") == _membership.ToString("D"), "the hello on the new connection names the membership the agent still holds, so the relay can tell a reconnect and stand down a room it no longer knows");
        // The relay admits again on the new connection, as it does after a reconnect: the topology is said for the connection, and
        // again by the re-admission that finds capture running.
        int topologies = 0;
        string? readmitted = null;
        for (int i = 0; i < 6 && readmitted is null; i++)
        {
            string? text = relay.Next();
            topologies += Kind(text) == "displayTopology" ? 1 : 0;
            readmitted = Kind(text) == "admitAck" ? text : null;
        }

        h.Expect(readmitted is not null && Applied(readmitted).SequenceEqual(["INDICATOR_SHOW", "CAPTURE_START"]), "the re-admission on the new connection is acknowledged, capture already running for it");
        h.Expect(topologies == 2, "the topology is said again to the new connection, and once more by the re-admission that found capture running");
        while (relay.NextFrame(TimeSpan.Zero) is not null)
        {
            // Frames of the first connection.
        }

        byte[]? frame = relay.NextFrame();
        h.Expect(session.Capture.IsCapturing && indicator.IsShowing, "capture and the indicator carried on across the reconnect");
        h.Expect(frame is { Length: > 76 } && Convert.ToHexString(frame, 52, 16) == "11223344556647788899AABBCCDDEEFF" && string.Equals(Convert.ToHexString(frame, 36, 16), device.ToString("N"), StringComparison.OrdinalIgnoreCase), "and frames reach the relay on the new connection as binary messages in their envelope, naming the device and the membership");

        // @ac(W35-S23-AC5) (W28-S2-AC4, W29-S4-AC2): a display plugged in during the session, said by Windows to the indicator on the screen, is
        // followed: the displays read again and the topology sent again, naming both.
        displays = [new(0, "display", 1920, 1080, true), new(1, "second display", 1280, 1024, false)];
        indicator.SayDisplaysChanged();

        // The next topology that names both displays, read past any earlier one still waiting (the senior review of W35's fifty-second
        // milestone, M2): a one-display topology after the change would be the refresh reading the old displays, and is not taken for it.
        string? followed = null;
        for (int i = 0; i < 6 && (followed is null || Displays(followed) != 2); i++)
        {
            followed = Until(relay, "displayTopology");
        }

        h.Expect(followed is not null && Field(followed, "membershipId") == _membership.ToString("D") && Displays(followed) == 2, "a display added during the session, as the indicator heard Windows say it, sends the topology again with both displays");

        // A flood of the message, as any program running as the student could send it, settles into one refresh (the security review of
        // W35's fifty-second milestone, L2).
        for (int i = 0; i < 20; i++)
        {
            indicator.SayDisplaysChanged();
        }

        int flood = 0;
        DateTime listenUntil = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < listenUntil)
        {
            flood += Kind(relay.Next(TimeSpan.FromMilliseconds(200))) == "displayTopology" ? 1 : 0;
        }

        h.Expect(flood == 1, $"twenty changes said at once send the topology once, not twenty times ({flood})");

        // @ac(W60-S7-AC4) Somebody starts watching: the relay asks for a picture, and is told again which displays there are, since it keeps no
        // list of them. For another stay, nothing.
        relay.Send($$"""{"type":"stillKeyframe","membershipId":"{{Guid.NewGuid():D}}"}""");
        bool others = false;
        for (DateTime until = DateTime.UtcNow + TimeSpan.FromMilliseconds(800); DateTime.UtcNow < until;)
        {
            others |= Kind(relay.Next(TimeSpan.FromMilliseconds(200))) == "displayTopology";
        }

        relay.Send($$"""{"type":"stillKeyframe","membershipId":"{{_membership:D}}"}""");
        string? watched = Until(relay, "displayTopology");
        h.Expect(!others && watched is not null && Displays(watched) == 2 && Field(watched, "membershipId") == _membership.ToString("D"), "a teacher starts watching: the displays are said again for them, and for no stay but the one held");

        // The release, sent by the relay on the new connection: the test asks the relay to send it now.
        relay.Send(Release());
        string? released = Until(relay, "releaseAck");
        h.Expect(released is not null && Applied(released).SequenceEqual(["CAPTURE_STOP", "INDICATOR_CLEAR"]) && Failed(released) == 0, "the release over the wire is acknowledged: capture stopped and the indicator cleared, nothing failed");
        h.Expect(indicator.Shown is null && !session.Capture.IsCapturing, "the indicator is gone and capture has stopped");
        // One socket keeps order, so every frame written before the acknowledgement had reached the relay before the acknowledgement did.
        while (relay.NextFrame(TimeSpan.Zero) is not null)
        {
        }

        int captures = source.Captures;
        h.Expect(relay.NextFrame(TimeSpan.FromMilliseconds(400)) is null && source.Captures == captures, "and after it, nothing more is captured and no frame comes");

        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    // A release owed across a reconnect, sent first after the hello as the server sends one (W2-S4-AC3), is applied before anything else and
    // the agent never admits itself again; an agent that stopped before it could apply one starts again holding nothing, and confirms it all
    // the same, so the server can close the span (W35-S4-AC4, W35-S7-AC2).
    private static void Owed(Harness h, string folder)
    {
        h.Section("a release owed across a reconnect, the first thing after the hello, applied before anything else and the agent never admitting itself again; and one an agent stopped before applying, confirmed when it starts again holding nothing (W35-S4-AC4, W35-S7-AC2, ADR-0015)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "owed-credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];

        // The relay admits on the first hello and drops the connection once the admission is acknowledged; on the next hello the release the
        // proctor gave while the computer was away is the first thing it sends, with no admission before it.
        int hellos = 0, acks = 0;
        string? standDown = null;
        using (var relay = new TestRelay(
            authority,
            TestRelay.Greeting("10", "300"),
            answer: text => Kind(text) == "hello" ? (Interlocked.Increment(ref hellos) == 1 ? Admit() : Release("RELEASED")) : null,
            closeAfter: text => Kind(text) == "admitAck" && Interlocked.Increment(ref acks) == 1))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var source = new QuietSource();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { });
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            h.Expect(Until(relay, "admitAck") is not null && session.Capture.IsCapturing && running.Wait(TimeSpan.FromSeconds(10)), "admitted and capturing on the first connection, which the relay then drops");
            running = connection.RunAsync(stop.Token);
            string? again = Until(relay, "hello");
            var heard = new List<string>();
            string? released = null;
            for (int i = 0; i < 20 && released is null; i++)
            {
                if (relay.Next() is not { } text)
                {
                    break;
                }

                heard.Add(text);
                released = Kind(text) == "releaseAck" ? text : null;
            }

            h.Expect(again is not null && Field(again, "activeMembershipId") == _membership.ToString("D"), "the hello on the new connection names the membership the computer still holds");
            h.Expect(released is not null && Field(released, "membershipId") == _membership.ToString("D") && Applied(released).SequenceEqual(["CAPTURE_STOP", "INDICATOR_CLEAR"]) && Failed(released) == 0, "the owed release, the first thing the relay sends after the hello, is applied and acknowledged with nothing failed: here the stand-down of a membership the server no longer knows (RELEASED)");
            standDown = released;
            h.Expect(!heard.Exists(text => Kind(text) == "admitAck") && indicator.Shown is null && !session.Capture.IsCapturing, "the student never admitted again: no admission acknowledged on the new connection, the indicator gone and capture stopped");
            while (relay.NextFrame(TimeSpan.Zero) is not null)
            {
                // Frames written before the acknowledgement.
            }

            int captures = source.Captures;
            h.Expect(relay.NextFrame(TimeSpan.FromMilliseconds(400)) is null && source.Captures == captures, "and after it nothing is captured and no frame comes");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }

        // An agent stopped before it could apply the release starts again holding nothing: the release is still the first thing it hears.
        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) == "hello" ? Release() : null))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var source = new QuietSource();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { });
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            string? hello = Until(relay, "hello");
            string? confirmed = Until(relay, "releaseAck");
            h.Expect(hello is not null && Field(hello, "activeMembershipId") is null, "an agent started again holding nothing names no membership in its hello");
            h.Expect(confirmed is not null && Field(confirmed, "membershipId") == _membership.ToString("D") && Applied(confirmed).SequenceEqual(["CAPTURE_STOP", "INDICATOR_CLEAR"]) && Failed(confirmed) == 0, "and the release owed from before it stopped is confirmed all the same, with nothing failed, so the server can close the span");
            h.Expect(source.Captures == 0 && indicator.Shown is null && !session.Capture.IsCapturing, "nothing captured and nothing shown for it");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }

        // A consent withdrawn while the student is supervised arrives as a release too, and takes the same path as the stand-down.
        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) == "hello" ? Admit() : Kind(text) == "admitAck" ? Release("WITHDRAWN") : null))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var source = new QuietSource();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { });
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            string? admitted = Until(relay, "admitAck");
            string? withdrawn = Until(relay, "releaseAck");
            h.Expect(admitted is not null && withdrawn is not null && Failed(withdrawn) == 0 && standDown is not null && Applied(withdrawn).SequenceEqual(Applied(standDown)) && indicator.Shown is null && !session.Capture.IsCapturing, "a consent withdrawn mid-session (WITHDRAWN) takes the same path as the stand-down: the same effects applied, nothing failed, the indicator gone and capture stopped");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }

        // @ac(W35-S22-AC1) And then the withdrawal itself, which the relay sends once the release is confirmed: acted on, once, with the
        // server's headline and body for the household, and never its steps for a Mac (W12-S7-AC3). Until W35-S22 it was accepted and dropped.
        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) switch
        {
            "hello" => Admit(),
            "admitAck" => Release("WITHDRAWN"),
            "releaseAck" => Withdraw(),
            _ => null,
        }))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var source = new QuietSource();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { });
            var told = new List<(string Headline, IReadOnlyList<string> Body)>();
            session.Withdrawn += (headline, body) =>
            {
                lock (told)
                {
                    told.Add((headline, body));
                }
            };
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            string? released = Until(relay, "releaseAck");
            bool heard = SpinWait.SpinUntil(() => { lock (told) { return told.Count > 0; } }, TimeSpan.FromSeconds(10));
            Thread.Sleep(300);
            (string Headline, IReadOnlyList<string> Body)[] said;
            lock (told)
            {
                said = [.. told];
            }

            h.Expect(released is not null && heard && said.Length == 1, "W35-S22-AC1: once the withdrawal's release is confirmed, the withdrawal that follows is acted on, and once");
            h.Expect(said.Length == 1 && said[0].Headline == "Supervision has stopped on this computer" && said[0].Body.Count == 1 && said[0].Body[0].StartsWith("Example School has recorded that consent", StringComparison.Ordinal), "the household is to read the server's headline and body, as the server wrote them");
            h.Expect(said.Length == 1 && !said[0].Body.Any(line => line.Contains("Finder", StringComparison.Ordinal) || line.Contains("Bin", StringComparison.Ordinal)), "and never the server's steps for removing Toesig from a Mac");
            h.Expect(indicator.Shown is null && !session.Capture.IsCapturing, "nothing is shown or captured");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }

        // A withdrawal that arrives while a membership is still held, which the relay never sends: the membership is let go on this computer
        // first, every effect stopped, and nothing acknowledged, since no release was sent for it.
        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) switch
        {
            "hello" => Admit(),
            "admitAck" => Withdraw(),
            _ => null,
        }))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var source = new QuietSource();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { });
            int heard = 0;
            session.Withdrawn += (_, _) => Interlocked.Increment(ref heard);
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            string? admitted = Until(relay, "admitAck");
            bool told = SpinWait.SpinUntil(() => Volatile.Read(ref heard) > 0, TimeSpan.FromSeconds(10));
            h.Expect(admitted is not null && told, "a withdrawal while a membership is still held is acted on");
            h.Expect(SpinWait.SpinUntil(() => indicator.Shown is null && !session.Capture.IsCapturing, TimeSpan.FromSeconds(5)), "and the membership is let go on this computer first: the indicator gone and capture stopped");
            var after = new List<string>();
            while (relay.Next(TimeSpan.FromMilliseconds(500)) is { } text)
            {
                after.Add(text);
            }

            h.Expect(!after.Exists(text => Kind(text) == "releaseAck"), "and no release is acknowledged, since none was sent");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }

        // @ac(W35-S22-AC1) After the withdrawal nothing is acted on, an admission least of all, whatever arrives before the link is stopped:
        // the agent holds itself to the withdrawal, never only the server's ordering (the security review of W35's fifty-first milestone).
        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) switch
        {
            "hello" => Withdraw(),
            _ => null,
        }))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var source = new QuietSource();
            var lines = new List<string>();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            });
            int heard = 0;
            session.Withdrawn += (_, _) => Interlocked.Increment(ref heard);
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            bool told = SpinWait.SpinUntil(() => Volatile.Read(ref heard) > 0, TimeSpan.FromSeconds(10));
            relay.Send(Admit());
            var after = new List<string>();
            while (relay.Next(TimeSpan.FromMilliseconds(1500)) is { } text)
            {
                after.Add(text);
            }

            bool said;
            lock (lines)
            {
                said = lines.Any(line => line.Contains("arrived after consent was withdrawn", StringComparison.Ordinal));
            }

            h.Expect(told && !after.Exists(text => Kind(text) == "admitAck") && indicator.Shown is null && !session.Capture.IsCapturing, "an admission sent after the withdrawal is not acted on: nothing acknowledged, shown or captured");
            h.Expect(said, "and the agent says it ignored what came after the withdrawal");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }

        // @ac(W35-S22-AC9) Each capture configuration the agent applies is written to its log, as the Mac's is (W22-S7-AC1, W26-S1-AC7): the
        // membership, the scope, the ceiling, the floor and each display's mode and width.
        string focus = $$"""{"type":"captureConfig","membershipId":"{{_membership:D}}","captureScope":"FULL_DESKTOP","ceilingMs":1000,"keyframeMs":30000,"displays":[{"displayIndex":0,"mode":"focused","maxWidthPx":1600}]}""";
        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) switch
        {
            "hello" => Admit(),
            "admitAck" => focus,
            _ => null,
        }))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var source = new QuietSource();
            var lines = new List<string>();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(source, () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            });
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            string? admitted = Until(relay, "admitAck");
            string? written = null;
            bool logged = SpinWait.SpinUntil(() =>
            {
                lock (lines)
                {
                    written = lines.FirstOrDefault(line => line.StartsWith("a capture configuration was applied: ", StringComparison.Ordinal));
                }

                return written is not null;
            }, TimeSpan.FromSeconds(10));
            h.Expect(admitted is not null && logged && written!.Contains($"membership {_membership:D}", StringComparison.Ordinal) && written.Contains("scope FullDesktop", StringComparison.Ordinal), "W35-S22-AC9: a focus the relay sends is written to the agent's log as applied, naming the membership and the scope");
            h.Expect(written is not null && written.Contains("at most one frame every 1000 ms", StringComparison.Ordinal) && written.Contains("a keyframe at least every 30000 ms", StringComparison.Ordinal) && written.Contains("0 Focused at 1600 pixels", StringComparison.Ordinal), "with its ceiling, its floor and the display's mode and width");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }
    }

    // @ac(W44-S2-AC3) @ac(W44-S2-AC4) What the independent review before the first release to a family found in the session (W35-S18-AC6): a release whose exam stop threw
    // skipped every other effect and was never acknowledged (R2-1), and a withdrawal let a membership go only when capture was held, so a
    // banner shown for an admission whose capture never started stayed up (R2-2).
    private static void Unshaken(Harness h, string folder)
    {
        h.Section("a release is applied and acknowledged whatever the exam's stop throws, and a withdrawal lets go of a membership whose banner is up though its capture never started (W35-S18-AC6's review, R2-1, R2-2, ADR-0015)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "unshaken-credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];

        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) == "hello" ? Admit() : null))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            var exam = new Toesig.Agent.Core.Exam.ExamController(new QuietNotice(), new StalledDevice(), new FakeMicrophone(), new NoAsk(), () => (Toesig.Agent.Core.Exam.PrivacyState.Allowed, Toesig.Agent.Core.Exam.PrivacyState.Allowed), () => null);
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(new QuietSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, exam: exam);
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            h.Expect(Until(relay, "admitAck") is not null && session.Capture.IsCapturing && indicator.Shown is not null, "admitted and capturing, with an exam whose devices throw when they are closed, as a stalled driver's can");
            relay.Send(Release());
            string? released = Until(relay, "releaseAck");
            h.Expect(released is not null && Applied(released).Contains("INDICATOR_CLEAR") && !session.Capture.IsCapturing && indicator.Shown is null, "the release is acknowledged, capture stopped and the banner cleared, though the exam's stop threw");
            h.Expect(released is not null && FailedEffects(released).Contains("CAPTURE_STOP"), "and the exam's stop is said as capture not stopped, so the release stays owed rather than looking complete");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }

        string bannerOnly = Admit().Replace("\"effects\":[\"INDICATOR_SHOW\",\"CAPTURE_START\"]", "\"effects\":[\"INDICATOR_SHOW\"]", StringComparison.Ordinal);
        using (var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) == "hello" ? bannerOnly : null))
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
            var indicator = new RecordingIndicator();
            using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(new QuietSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { });
            int told = 0;
            session.Withdrawn += (_, _) => Interlocked.Increment(ref told);
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            h.Expect(Until(relay, "admitAck") is not null && indicator.Shown is not null && !session.Capture.IsCapturing && session.Admitted is not null, "an admission whose capture did not start: the banner is up and the room is admitted, with nothing held for capture");
            relay.Send(Withdraw());
            h.Expect(Eventually.Reaches(() => Volatile.Read(ref told), 1, TimeSpan.FromSeconds(5)) && Eventually.Reaches(() => indicator.Shown is null ? 1 : 0, 1, TimeSpan.FromSeconds(5)) && session.Admitted is null, "a withdrawal lets that membership go on this computer: the banner cleared and the room no longer admitted, before the household is told");
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }
    }

    private static string[] FailedEffects(string? text)
    {
        using JsonDocument document = JsonDocument.Parse(text ?? "{}");
        return document.RootElement.TryGetProperty("failed", out JsonElement failed) ? [.. failed.EnumerateArray().Select(e => e.GetProperty("effect").GetString()!)] : [];
    }

    private sealed class QuietNotice : Toesig.Agent.Core.Exam.IExamNotice
    {
        public bool IsShowing => false;

        public string? Show(string line) => null;

        public string? Clear() => null;
    }

    // A device whose driver has stalled: closing it throws, as a wait on a faulted close rethrows.
    private sealed class StalledDevice : Toesig.Agent.Core.Exam.IExamDevice
    {
        public bool IsOn => false;

        public string? Open() => "stalled";

        public void Close() => throw new InvalidOperationException("the driver stalled");
    }

    private sealed class NoAsk : Toesig.Agent.Core.Exam.IExamAsk
    {
        public string? WhyNoCamera() => null;

        public Task<Toesig.Agent.Core.Exam.ExamGrant?> AskAsync(Toesig.Agent.Core.Exam.ExamQuestion question, CancellationToken takenDown) => Task.FromResult<Toesig.Agent.Core.Exam.ExamGrant?>(null);
    }

    // The server's withdrawal as withdrawalNotice.ts writes it, its steps for a Mac included; the school's name made up.
    internal static string Withdraw() =>
        """{"type":"withdraw","headline":"Supervision has stopped on this computer","body":"Example School has recorded that consent to supervise this computer was withdrawn. Toesig has stopped watching the screen and will not start again.  Anything already collected is kept for the school's normal retention period and then deleted automatically.","howToRemove":"You can now remove Toesig from this computer: 1. Open Finder and go to Applications. 2. Drag Toesig to the Bin. 3. Empty the Bin. Nothing else needs uninstalling, and nothing is left running."}""";

    private static string Admit() =>
        $$"""{"type":"admit","membershipId":"{{_membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"SUPERVISED_STUDY","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"APP_AND_DOMAIN","recordingEligible":false},"effects":["INDICATOR_SHOW","CAPTURE_START"]}""";

    // A release as the server sends it: a proctor's ends with ENDED_BY_PROCTOR, a membership the server no longer knows is stood down with
    // RELEASED and a consent withdrawn ends with WITHDRAWN.
    private static string Release(string reason = "ENDED_BY_PROCTOR") =>
        $$"""{"type":"release","membershipId":"{{_membership:D}}","releasedAt":"2026-12-03T05:10:00.000Z","reason":"{{reason}}","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""";

    private static string? Until(TestRelay relay, string kind)
    {
        for (int i = 0; i < 20; i++)
        {
            if (relay.Next() is not { } text)
            {
                return null;
            }

            if (Kind(text) == kind)
            {
                return text;
            }
        }

        return null;
    }

    private static string? Kind(string? text) => Field(text, "type");

    private static string? Field(string? text, string name)
    {
        if (text is null)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
    }

    private static string[] Applied(string? text)
    {
        using JsonDocument document = JsonDocument.Parse(text ?? "{}");
        return document.RootElement.TryGetProperty("applied", out JsonElement applied) ? [.. applied.EnumerateArray().Select(e => e.GetString()!)] : [];
    }

    private static int Failed(string? text)
    {
        using JsonDocument document = JsonDocument.Parse(text ?? "{}");
        return document.RootElement.TryGetProperty("failed", out JsonElement failed) ? failed.GetArrayLength() : -1;
    }

    private sealed class RecordingIndicator : IIndicatorSurface
    {
        private IndicatorContent? _shown;

        public event Action? DisplaysChanged;

        public IndicatorContent? Shown => Volatile.Read(ref _shown);

        public bool IsShowing => Shown is not null;

        public void Show(IndicatorContent content) => Volatile.Write(ref _shown, content);

        public void Clear() => Volatile.Write(ref _shown, null);

        // What the real indicator does when Windows tells the window on the screen the displays changed.
        public void SayDisplaysChanged() => DisplaysChanged?.Invoke();
    }

    // How many displays a displayTopology names.
    private static int Displays(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty("displays", out JsonElement displays) && displays.ValueKind == JsonValueKind.Array ? displays.GetArrayLength() : -1;
    }

    private sealed class QuietSource : ICaptureSource
    {
        private int _captures;

        public int Captures => Volatile.Read(ref _captures);

        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth)
        {
            return new Surface(Interlocked.Increment(ref _captures));
        }

        public void Discard()
        {
        }

        private sealed class Surface(int level) : ICaptureSurface
        {
            public bool Unchanged => false;

            // A picture that changes at every capture, so a frame goes at every ceiling.
            public byte[] Greyscale(int width, int height) => Enumerable.Repeat((byte)(level * 40), width * height).ToArray();

            public byte[] Jpeg(int maximumWidth, int quality) => [0xFF, 0xD8, 0xFF, 0xD9];

            public void Dispose()
            {
            }
        }
    }
#endif
}
