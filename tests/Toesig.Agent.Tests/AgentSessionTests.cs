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
        // Capture's start sends the topology as it starts, so it may reach the relay before the admission's acknowledgement does.
        string?[] next = [relay.Next(), relay.Next()];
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
    }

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

        public IndicatorContent? Shown => Volatile.Read(ref _shown);

        public bool IsShowing => Shown is not null;

        public void Show(IndicatorContent content) => Volatile.Write(ref _shown, content);

        public void Clear() => Volatile.Write(ref _shown, null);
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
