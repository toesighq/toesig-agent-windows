using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC1) @ac(W53-S1-AC1) @ac(W53-S1-AC2) The beat (ADR-0080), against a relay inside the test and on a clock the test moves by
/// hand, so each beat's moment is exact and nothing waits on real time. Once the agent has answered the greeting it beats at once, and
/// then at the relay's cadence (since W53-S1: until then the first beat came an interval after the hello, and a Windows computer's
/// pictures were held by the relay for those ten seconds after every reconnect), each beat meeting the schema copy with a sequence from 1
/// and the greeting's nonce; the beats do not drift, one a whole interval late starts the cadence again, and a computer that wakes late
/// makes up with one beat, never a burst. The relay's timings are held within bounds, and an adjustment is said. A relay that does not
/// answer the upgrade or greet within thirty seconds, or acknowledges no beat for the silence limit, is given up on; only an
/// acknowledgement of a beat the agent sent counts, and only one of a beat sent an interval or more after the hello resets the link's
/// attempt count. One that fails the schema is never sent. The live half, against the dev stack, is the live suite's.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class HeartbeatTests
{
    private const string Version = "0.1.0";
    private const string Nonce = "abcdefghijklmnop0123";
    private static readonly Guid _tenant = Guid.NewGuid();

    public static void Run(Harness h)
    {
        Bounds(h);
        KeepAlive(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-heartbeat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Beats(h, folder);
            Bounded(h, folder);
            Deadlines(h, folder);
            Silence(h, folder);
            Stopping(h, folder);
            Checked(h, folder);
            Unreadable(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Bounds(Harness h)
    {
        h.Section("the relay's timings, held within bounds (ADR-0080 decision 2)");

        RelayTimings usual = Timings("10", "45");
        h.Expect(usual.Beat == TimeSpan.FromSeconds(10) && usual.Silence == TimeSpan.FromSeconds(45) && !usual.BeatAdjusted && !usual.SilenceAdjusted, "ADR-0003's ten and forty-five are taken as they come");
        h.Equal(Timings("10.0", "45").Beat, TimeSpan.FromSeconds(10), "a whole number written with a point is the same number");
        h.Expect(Timings("5", "45") is { BeatAdjusted: false } five && five.Beat == TimeSpan.FromSeconds(5), "five seconds, the floor, is taken");
        h.Expect(Timings("60", "300") is { BeatAdjusted: false, SilenceAdjusted: false } sixty && sixty.Beat == TimeSpan.FromSeconds(60) && sixty.Silence == TimeSpan.FromSeconds(300), "and so are sixty, the ceiling, and a grace of five minutes");

        RelayTimings fast = Timings("1", "45");
        h.Expect(fast.Beat == TimeSpan.FromSeconds(5) && fast.BeatAdjusted && fast.AskedBeat == 1, "a beat a second, which would cost the family ten times the data, is held to five, and the relay's number is kept to say so");
        h.Equal(Timings("4", "45").Beat, TimeSpan.FromSeconds(5), "and so is a beat every four seconds");
        h.Expect(Timings("61", "300") is { BeatAdjusted: true } slow && slow.Beat == TimeSpan.FromSeconds(60), "a beat slower than a minute is held to sixty");
        h.Equal(Timings("4000000000", "45").Beat, TimeSpan.FromSeconds(60), "and so is one past what 32 bits hold");
        RelayTimings huge = Timings("1e30", "1e30");
        h.Expect(huge.Beat == TimeSpan.FromSeconds(60) && huge.Silence == TimeSpan.FromSeconds(300), "and one past any timer, the grace with it");
        RelayTimings beyond = Timings("1e400", "1e400");
        h.Expect(beyond.Beat == TimeSpan.FromSeconds(60) && beyond.Silence == TimeSpan.FromSeconds(300), "even one past what a double holds");
        h.Equal(Timings("-3", "45").Beat, TimeSpan.FromSeconds(5), "and a number below zero, which the schema refuses first, is held to the floor all the same");

        RelayTimings tight = Timings("10", "15");
        h.Expect(tight.Silence == TimeSpan.FromSeconds(20) && tight.SilenceAdjusted && tight.AskedGrace == 15, "a grace shorter than two beats is held to two, so one lost acknowledgement never ends a connection");
        h.Expect(Timings("10", "20") is { SilenceAdjusted: false } two && two.Silence == TimeSpan.FromSeconds(20), "exactly two beats is taken");
        h.Expect(Timings("10", "301") is { SilenceAdjusted: true } lengthy && lengthy.Silence == TimeSpan.FromSeconds(300), "a grace longer than five minutes is held to five, a dead connection whatever the relay says");
        h.Equal(Timings("61", "45").Silence, TimeSpan.FromSeconds(120), "the grace's floor follows the beat the agent uses, not the one the relay asked for");

        using JsonDocument bare = JsonDocument.Parse("{\"type\":\"serverHello\"}");
        RelayTimings missing = RelayTimings.From(bare.RootElement);
        h.Expect(missing.Beat == TimeSpan.FromSeconds(10) && missing.Silence == TimeSpan.FromSeconds(45), "a greeting without them, which the schema refuses before this is asked, falls back to ADR-0003's");
        h.Expect(RelayTimings.UpgradeDeadline == TimeSpan.FromSeconds(30) && RelayTimings.GreetingDeadline == TimeSpan.FromSeconds(30), "and the upgrade and then the greeting are each waited for thirty seconds at most (decision 3)");
    }

    private static void KeepAlive(Harness h)
    {
        h.Section(".NET's own keep-alive frame is off, since the beat keeps the connection (ADR-0080 decision 4)");

        using ClientWebSocket socket = RelayConnection.NewSocket(new byte[32]);
        h.Expect(socket.Options.KeepAliveInterval == TimeSpan.Zero, "the connection is made with .NET's own keep-alive frame switched off, which the family would otherwise pay for");
    }

    private static RelayTimings Timings(string heartbeatSeconds, string graceSeconds)
    {
        using JsonDocument greeting = JsonDocument.Parse(TestRelay.Greeting(heartbeatSeconds, graceSeconds));
        return RelayTimings.From(greeting.RootElement);
    }

#if TOESIG_DEVELOPMENT
    private static void Beats(Harness h, string folder)
    {
        h.Section("a beat at once with the hello, then at the relay's cadence (W35-S4-AC1, W53-S1-AC1, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "beats", "credential"));
        Guid device = Guid.NewGuid();
        store.Save(where, device, RandomNumberGenerator.GetBytes(32));
        var clock = new TestClock();
        // A grace of five minutes, so that silence plays no part here; it is tested below.
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: TestRelay.Acknowledge);
        using var stop = new CancellationTokenSource();
        var said = new List<string>();
        var connection = new RelayConnection(where, store, Version, Note(said), relay.Connect, clock);
        Task<RelayResult> running = connection.RunAsync(stop.Token);

        h.Expect(Kind(relay.Next()) == "hello", "the agent answers the greeting first");
        // W53-S1-AC1: the first beat goes at once, with the clock standing still, so the relay records presence and hears the screen's state
        // as the connection begins, and ends at once its hold of a Windows computer's pictures, which waits for a beat (W47's D172).
        string? first = relay.Next(TimeSpan.FromSeconds(5));
        using (JsonDocument beat = JsonDocument.Parse(first ?? "{}"))
        {
            JsonElement sent = beat.RootElement;
            h.Expect(first is not null && ProtocolSchema.Embedded.Messages["Heartbeat"].Validate(sent) is null, "and it meets the schema copy, checked here apart from the agent's own check");
            h.Expect(Field(sent, "type") == "heartbeat" && Field(sent, "tenantId") == _tenant.ToString("D") && Field(sent, "deviceId") == device.ToString("D") && Field(sent, "protocolVersion") == ProtocolVersion.Current, "naming the tenant, the device the store kept and the protocol version");
            h.Expect(Field(sent, "state") == "active" && Sequence(first) == 1 && Field(sent, "nonce") == Nonce, "active, the first of its connection, with the greeting's nonce");
            h.Expect(!sent.TryGetProperty("screenPermission", out _), "and with no screen permission, which W35-S4-AC8 decides");
        }

        h.Expect(relay.Next(TimeSpan.FromMilliseconds(300)) is null, "the first beat goes with the hello, at once, and nothing more while the clock stands still");
        // The greeting woke the watch, which has set its limit from it; until then its deadline for the greeting, at thirty seconds,
        // could be taken for a beat's.
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(300)), "the watch's limit runs from the greeting");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(10)) && Sequence(relay.Next()) == 2, "the second beat is due an interval after the first, the sequence rising by one");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(20)) && Sequence(relay.Next()) == 3, "then one an interval later again");

        // The beat due at thirty fires five seconds late, as a busy computer's timer can: the clock moves to twenty-five, then jumps to
        // thirty-five. Each jump waits for the agent to have set the timer it overtakes.
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(30)), "the next is due at thirty");
        clock.Advance(TimeSpan.FromSeconds(5));
        clock.Jump(TimeSpan.FromSeconds(10));
        h.Expect(Sequence(relay.Next()) == 4 && clock.AdvanceTo(TimeSpan.FromSeconds(40)) && Sequence(relay.Next()) == 5, "a beat that comes late, by less than an interval, leaves the cadence where it was: each is due a whole interval after the one before was due, so the beats do not drift");

        // The beat due at fifty fires exactly one interval late: the clock jumps from forty to sixty.
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(50)), "the next is due at fifty");
        clock.Jump(TimeSpan.FromSeconds(20));
        h.Expect(Sequence(relay.Next()) == 6 && relay.Next(TimeSpan.FromMilliseconds(300)) is null && clock.AdvanceTo(TimeSpan.FromSeconds(70)) && Sequence(relay.Next()) == 7, "one a whole interval late starts the cadence again from itself, and is not followed at once by another");

        // A computer that slept: the clock jumps from seventy to a hundred and five, and the beat due at eighty fires twenty-five seconds late.
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(80)), "the next is due at eighty");
        clock.Jump(TimeSpan.FromSeconds(35));
        h.Expect(Sequence(relay.Next()) == 8 && relay.Next(TimeSpan.FromMilliseconds(300)) is null, "a computer that wakes having slept through beats sends one, never a burst");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(115)) && Sequence(relay.Next()) == 9, "and the cadence starts again from it, the next an interval on");

        stop.Cancel();
        RelayResult result = Wait(running);
        h.Expect(result is { End: RelayEnd.Stopped, Greeted: true, Answered: true }, $"the run ends when it is stopped, and says it was greeted and its beats acknowledged ({result.End})");
        h.Expect(!Snapshot(said).Any(line => line.Contains("nearest", StringComparison.Ordinal)), "and the relay's timings, within bounds, were taken without a word");

        // A connection run again starts its sequence again, with the new greeting's nonce.
        var again = new TestClock();
        using var second = new TestRelay(authority, TestRelay.Greeting("10", "300", nonce: "qrstuvwxyz9876543210"), answer: TestRelay.Acknowledge);
        using var stopAgain = new CancellationTokenSource();
        var rerun = new RelayConnection(where, store, Version, null, second.Connect, again);
        Task<RelayResult> runningAgain = rerun.RunAsync(stopAgain.Token);
        second.Next();
        string? fresh = second.Next();
        h.Expect(Sequence(fresh) == 1 && fresh is not null && fresh.Contains("qrstuvwxyz9876543210", StringComparison.Ordinal), "each connection's beats start again from 1, at once with its hello, with that connection's nonce");
        stopAgain.Cancel();
        Wait(runningAgain);
    }

    private static void Bounded(Harness h, string folder)
    {
        h.Section("the timings a relay names out of bounds are adjusted, and said (ADR-0080 decision 2, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "bounded", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));

        var clock = new TestClock();
        using (var hasty = new TestRelay(authority, TestRelay.Greeting("1", "45"), answer: TestRelay.Acknowledge))
        using (var stop = new CancellationTokenSource())
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), hasty.Connect, clock).RunAsync(stop.Token);
            hasty.Next();
            h.Expect(Sequence(hasty.Next()) == 1, "the first beat with the hello");
            h.Expect(clock.WaitFor(TimeSpan.FromSeconds(5)) && !clock.Waiting(TimeSpan.FromSeconds(1)), "a relay that asks for a beat every second gets no timer for one");
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(5)) && Sequence(hasty.Next()) == 2, "the agent beats every five seconds instead, the nearest it takes");
            h.Expect(Snapshot(said).Any(line => line.Contains("asked for a beat every 1 s", StringComparison.Ordinal) && line.Contains("every 5 s", StringComparison.Ordinal)), "and says so in the log, with both numbers");
            stop.Cancel();
            Wait(running);
        }

        clock = new TestClock();
        using (var tardy = new TestRelay(authority, TestRelay.Greeting("4000000000", "45"), answer: TestRelay.Acknowledge))
        using (var stop = new CancellationTokenSource())
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), tardy.Connect, clock).RunAsync(stop.Token);
            tardy.Next();
            h.Expect(Sequence(tardy.Next()) == 1 && clock.AdvanceTo(TimeSpan.FromSeconds(60)) && Sequence(tardy.Next()) == 2, "a relay that asks for a beat every four billion seconds is beaten every sixty, past any timer's limit no more");
            h.Expect(Snapshot(said).Any(line => line.Contains("every 60 s", StringComparison.Ordinal)) && Snapshot(said).Any(line => line.Contains("grace of 45 s", StringComparison.Ordinal) && line.Contains("after 120 s", StringComparison.Ordinal)), "and its grace, now under two beats, is held to two, each said");
            stop.Cancel();
            Wait(running);
        }
    }

    private static void Deadlines(Harness h, string folder)
    {
        h.Section("a relay that does not answer the upgrade, or does not greet, is given up on (ADR-0080 decision 3, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "deadlines", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));

        // A relay that completes the handshake and then never answers the upgrade, as a proxy whose far side has gone would.
        var clock = new TestClock();
        using (var stalling = new TestHttpsServer(authority.Server, _ => new ServedAnswer(0)))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), stalling.Connect, clock).RunAsync(limit.Token);
            h.Expect(Eventually.Reaches(() => stalling.Requests.Count, 1) && clock.WaitFor(TimeSpan.FromSeconds(30)), "the upgrade is asked for, with a deadline thirty seconds from the start");
            clock.Advance(TimeSpan.FromSeconds(29));
            h.Expect(!running.Wait(TimeSpan.FromMilliseconds(300)), "nothing happens before it");
            clock.Advance(TimeSpan.FromSeconds(1));
            RelayResult result = Wait(running);
            h.Expect(result.End == RelayEnd.Unreachable && Snapshot(said).Any(line => line.Contains("did not answer the connection within 30 s", StringComparison.Ordinal)), $"at thirty seconds the run ends, unreachable, saying why, and the link can try again ({result.End})");
        }

        // The relays below read the agent's close and never answer it, as a relay that has gone would not.
        clock = new TestClock();
        using (var mute = new TestRelay(authority, greeting: null, holdAfterClose: true))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), mute.Connect, clock).RunAsync(limit.Token);
            // The upgrade's own deadline falls on thirty seconds too, while the upgrade is under way: the greeting's is the second set there.
            h.Expect(clock.WaitFor(TimeSpan.FromSeconds(30), times: 2), "a deadline is set for the greeting, thirty seconds after the upgrade");
            clock.Advance(TimeSpan.FromSeconds(29));
            h.Expect(!running.Wait(TimeSpan.FromMilliseconds(300)) && mute.Closed is null, "nothing happens before it");
            clock.Advance(TimeSpan.FromSeconds(1));
            RelayResult result = Wait(running);
            h.Expect(result is { End: RelayEnd.NotGreeted, Greeted: false }, $"at thirty seconds the run ends, not greeted, waiting for no answer ({result.End})");
            h.Expect(mute.WaitClosed() is (1000, "no greeting"), "the relay is sent a close that says why");
            h.Expect(Snapshot(said).Any(line => line.Contains("did not greet", StringComparison.Ordinal)), "and the log says so");
        }

        // A greeting whose timings the schema refuses, here a beat past the largest whole number the protocol's numbers hold, is no greeting.
        clock = new TestClock();
        using (var overflowing = new TestRelay(authority, TestRelay.Greeting("10000000000000000", "45"), holdAfterClose: true))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), overflowing.Connect, clock).RunAsync(limit.Token);
            h.Expect(clock.WaitFor(TimeSpan.FromSeconds(30), times: 2) && clock.AdvanceTo(TimeSpan.FromSeconds(30)) && Wait(running) is { End: RelayEnd.NotGreeted } && overflowing.Next(TimeSpan.FromMilliseconds(300)) is null, "a greeting whose timings the schema refuses is never answered, and the run ends at thirty seconds, not greeted: the schema is the first bound");
            h.Expect(Snapshot(said).Any(line => line.Contains("serverHello message that fails its schema", StringComparison.Ordinal)), "the refusal said in the log");
        }
    }

    private static void Silence(Harness h, string folder)
    {
        h.Section("a relay that acknowledges no beat for the silence limit is given up on (ADR-0080 decision 4, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "silence", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));

        var clock = new TestClock();
        using (var deaf = new TestRelay(authority, TestRelay.Greeting("10", "45"), holdAfterClose: true))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), deaf.Connect, clock).RunAsync(limit.Token);
            deaf.Next();
            h.Expect(Kind(deaf.Next()) == "heartbeat", "the first beat goes with the hello, and is not answered");
            // The watch reads the clock and then sets its timer, so the clock stands still until it has: the greeting woke it, and its
            // limit runs from the greeting.
            h.Expect(clock.WaitFor(TimeSpan.FromSeconds(45)), "once greeted, the watch's limit is the grace from the greeting");
            bool beating = true;
            for (int at = 10; at <= 40 && beating; at += 10)
            {
                beating = clock.AdvanceTo(TimeSpan.FromSeconds(at)) && Kind(deaf.Next()) == "heartbeat";
            }

            h.Expect(beating, "a relay that answers no beat is still beaten at the cadence");
            clock.Advance(TimeSpan.FromSeconds(4));
            h.Expect(!running.Wait(TimeSpan.FromMilliseconds(300)) && deaf.Closed is null, "and kept until its grace has passed since the greeting, when no beat has been acknowledged");
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(45)), "when the silence limit is reached");
            RelayResult result = Wait(running);
            h.Expect(result is { End: RelayEnd.Silent, Greeted: true, Answered: false }, $"the run ends as silent, waiting for no answer ({result.End})");
            h.Expect(deaf.WaitClosed() is (1000, "silent"), "the relay is sent a close that says why");
            h.Expect(Snapshot(said).Any(line => line.Contains("acknowledged no beat", StringComparison.Ordinal)), "and the log says so");
        }

        // Beat five and grace ten: a silence limit shorter than the greeting's deadline.
        clock = new TestClock();
        using (var hush = new TestRelay(authority, TestRelay.Greeting("5", "10"), holdAfterClose: true))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            Task<RelayResult> running = new RelayConnection(where, store, Version, null, hush.Connect, clock).RunAsync(limit.Token);
            hush.Next();
            h.Expect(Kind(hush.Next()) == "heartbeat" && clock.WaitFor(TimeSpan.FromSeconds(10)) && clock.AdvanceTo(TimeSpan.FromSeconds(5)) && Kind(hush.Next()) == "heartbeat" && clock.AdvanceTo(TimeSpan.FromSeconds(10)) && Wait(running) is { End: RelayEnd.Silent }, "a silence limit shorter than the greeting's deadline is kept: the greeting wakes the watch, and a relay that acknowledges no beat for ten seconds is closed at ten, not at thirty");
        }

        // A relay that acknowledges each beat keeps the connection: each acknowledgement is let reach the agent before the clock moves on,
        // as it would in the ten seconds a real beat leaves it, so what is shown is the agent's rule and not how quickly this computer passes
        // a message on.
        clock = new TestClock();
        using (var answering = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: TestRelay.Acknowledge))
        using (var stop = new CancellationTokenSource())
        {
            var connection = new RelayConnection(where, store, Version, null, answering.Connect, clock);
            long[] acknowledged = [0];
            connection.Received += message =>
            {
                if (message.Type == "heartbeatAck")
                {
                    Interlocked.Increment(ref acknowledged[0]);
                }
            };
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            answering.Next();
            bool kept = Kind(answering.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref acknowledged[0]), 1) && clock.WaitFor(TimeSpan.FromSeconds(45));
            for (int at = 10; at <= 120 && kept; at += 10)
            {
                kept = clock.AdvanceTo(TimeSpan.FromSeconds(at)) && Kind(answering.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref acknowledged[0]), (at / 10) + 1);
            }

            h.Expect(kept && !running.IsCompleted, "a relay that acknowledges each beat keeps the connection for two minutes and more");
            stop.Cancel();
            Wait(running);
        }

        SilentDespite(h, authority, where, store, "a message that fails the schema", text => Kind(text) == "heartbeat" ? "{\"type\":\"heartbeatAck\",\"sequence\":\"one\",\"lock\":null}" : null);
        SilentDespite(h, authority, where, store, "a kind of message this agent does not know", text => Kind(text) == "heartbeat" ? "{\"type\":\"somethingNewer\"}" : null);
        SilentDespite(h, authority, where, store, "an acknowledgement of a beat it was never sent", text => Kind(text) == "heartbeat" ? "{\"type\":\"heartbeatAck\",\"sequence\":999,\"lock\":null}" : null);

        // A relay that answers every beat with the acknowledgement of the first: one acknowledgement counts once.
        clock = new TestClock();
        using (var stuck = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: text => Kind(text) == "heartbeat" ? "{\"type\":\"heartbeatAck\",\"sequence\":1,\"lock\":null}" : null, holdAfterClose: true))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var connection = new RelayConnection(where, store, Version, null, stuck.Connect, clock);
            long[] heard = [0];
            connection.Received += message =>
            {
                if (message.Type == "heartbeatAck")
                {
                    Interlocked.Increment(ref heard[0]);
                }
            };
            Task<RelayResult> running = connection.RunAsync(limit.Token);
            stuck.Next();
            bool repeated = Kind(stuck.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref heard[0]), 1) && clock.WaitFor(TimeSpan.FromSeconds(45));
            for (int at = 10; at <= 40 && repeated; at += 10)
            {
                repeated = clock.AdvanceTo(TimeSpan.FromSeconds(at)) && Kind(stuck.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref heard[0]), (at / 10) + 1);
            }

            // The one acknowledgement that counted is the first beat's, sent with the hello, at the greeting: the limit runs from it, and since
            // it was of that beat alone the run has not done its one job (W53-S1-AC2).
            h.Expect(repeated && clock.AdvanceTo(TimeSpan.FromSeconds(45)) && Wait(running) is { End: RelayEnd.Silent, Answered: false }, "a relay that answers every beat with the acknowledgement of the first counts it once: the connection is taken as silent a grace after that first acknowledgement, at forty-five seconds, and not answered, since only the beat sent with the hello was acknowledged");
        }

        // One connection run three times: each run counts its silence from its own greeting, and what an earlier run was acknowledged
        // carries nothing over, neither the answer nor the sequences acknowledged.
        clock = new TestClock();
        int quiet = 0;
        using (var acknowledging = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: TestRelay.Acknowledge))
        using (var silent = new TestRelay(authority, TestRelay.Greeting("10", "45"), holdAfterClose: true))
        using (var firstStop = new CancellationTokenSource())
        using (var thirdStop = new CancellationTokenSource())
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var connection = new RelayConnection(where, store, Version, null, (context, cancel) =>
                Volatile.Read(ref quiet) == 1 ? silent.Connect(context, cancel) : acknowledging.Connect(context, cancel), clock);
            long[] heard = [0];
            connection.Received += message =>
            {
                if (message.Type == "heartbeatAck")
                {
                    Interlocked.Increment(ref heard[0]);
                }
            };

            Task<RelayResult> first = connection.RunAsync(firstStop.Token);
            acknowledging.Next();
            bool answered = Kind(acknowledging.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref heard[0]), 1) && clock.WaitFor(TimeSpan.FromSeconds(45)) && clock.AdvanceTo(TimeSpan.FromSeconds(10)) && Kind(acknowledging.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref heard[0]), 2);
            firstStop.Cancel();
            answered = answered && Wait(first) is { End: RelayEnd.Stopped, Answered: true };

            clock.Advance(TimeSpan.FromSeconds(90));
            Volatile.Write(ref quiet, 1);
            Task<RelayResult> second = connection.RunAsync(limit.Token);
            silent.Next();
            // The hello reaching the relay does not mean the greeting has woken the watch yet: its timer is waited for before the clock moves.
            h.Expect(answered && clock.WaitFor(TimeSpan.FromSeconds(145)) && clock.AdvanceTo(TimeSpan.FromSeconds(145)) && Wait(second) is { End: RelayEnd.Silent, Answered: false }, "a connection run again counts its silence from its own greeting, a hundred seconds in, and its first run's acknowledgement carries nothing over");

            Volatile.Write(ref quiet, 0);
            Task<RelayResult> third = connection.RunAsync(thirdStop.Token);
            acknowledging.Next();
            bool again = Kind(acknowledging.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref heard[0]), 3) && clock.WaitFor(TimeSpan.FromSeconds(190)) && clock.AdvanceTo(TimeSpan.FromSeconds(155)) && Kind(acknowledging.Next()) == "heartbeat" && Eventually.Reaches(() => Interlocked.Read(ref heard[0]), 4);
            thirdStop.Cancel();
            h.Expect(again && Wait(third) is { End: RelayEnd.Stopped, Answered: true }, "and a third run's beats, acknowledged as the first run's were, count as an answer: the sequences an earlier run had acknowledged are its own");
        }

        // @ac(W53-S1-AC2) Only an acknowledgement of a beat sent an interval or more after the hello resets the link's attempt count (ADR-0080
        // decision 5): a relay that acknowledges the beat sent with the hello and closes at once, as one whose resume fails while presence is
        // still recorded may, has not done the connection's one job, so it is tried again with the delay growing, never every second.
        clock = new TestClock();
        using (var closing = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: TestRelay.Acknowledge, closeAfter: text => Kind(text) == "heartbeat"))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            Task<RelayResult> running = new RelayConnection(where, store, Version, null, closing.Connect, clock).RunAsync(limit.Token);
            closing.Next();
            bool beat = Sequence(closing.Next()) == 1;
            h.Expect(beat && Wait(running) is { End: RelayEnd.Closed, Greeted: true, Answered: false }, "a relay that acknowledges the beat sent with the hello and closes at once: greeted, and not answered, so the link's delay grows");
        }

        clock = new TestClock();
        using (var closingLater = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: TestRelay.Acknowledge, closeAfter: text => Kind(text) == "heartbeat" && Sequence(text) == 2))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            Task<RelayResult> running = new RelayConnection(where, store, Version, null, closingLater.Connect, clock).RunAsync(limit.Token);
            closingLater.Next();
            bool beats = Sequence(closingLater.Next()) == 1 && clock.WaitFor(TimeSpan.FromSeconds(45)) && clock.AdvanceTo(TimeSpan.FromSeconds(10)) && Sequence(closingLater.Next()) == 2;
            h.Expect(beats && Wait(running) is { End: RelayEnd.Closed, Answered: true }, "and one that acknowledges the beat an interval later as well, then closes: answered, as a relay that acknowledged the first beat was until W53-S1, ten seconds in");
        }
    }

    // Only an acknowledgement of a beat the agent sent shows the relay took it: a relay that answers each beat with anything else is taken
    // as silent at the limit all the same.
    private static void SilentDespite(Harness h, TestAuthority authority, LaunchConfiguration where, CredentialStore store, string what, Func<string, string?> answer)
    {
        var clock = new TestClock();
        using var answering = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer, holdAfterClose: true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<RelayResult> running = new RelayConnection(where, store, Version, null, answering.Connect, clock).RunAsync(limit.Token);
        answering.Next();
        bool beating = Kind(answering.Next()) == "heartbeat" && clock.WaitFor(TimeSpan.FromSeconds(45));
        for (int at = 10; at <= 40 && beating; at += 10)
        {
            beating = clock.AdvanceTo(TimeSpan.FromSeconds(at)) && Kind(answering.Next()) == "heartbeat";
        }

        h.Expect(beating && clock.AdvanceTo(TimeSpan.FromSeconds(45)) && Wait(running) is { End: RelayEnd.Silent, Answered: false }, $"a relay that answers each beat with {what}, never acknowledging one, is taken as silent at the limit all the same");
    }

    private static void Stopping(Harness h, string folder)
    {
        h.Section("no beat once a stop is under way (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "stopping", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        var clock = new TestClock();
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: TestRelay.Acknowledge);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = new RelayConnection(where, store, Version, null, relay.Connect, clock).RunAsync(stop.Token);
        relay.Next();
        h.Expect(Sequence(relay.Next()) == 1, "a connection beating, its first beat with its hello");
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(10)), "with its next beat due");
        stop.Cancel();
        clock.Advance(TimeSpan.FromSeconds(10));
        h.Expect(relay.Next(TimeSpan.FromMilliseconds(300)) is null && relay.WaitClosed() is (1000, "stopped"), "is stopped: the relay hears the close, and no beat after it, though one fell due");
        h.Expect(Wait(running).End == RelayEnd.Stopped, "and the run ends as stopped");
    }

    private static void Checked(Harness h, string folder)
    {
        h.Section("each beat is checked against the schema copy before it is sent, and the sequence never wraps (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "checked", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        var clock = new TestClock();
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: TestRelay.Acknowledge);
        using var stop = new CancellationTokenSource();
        var said = new List<string>();
        var connection = new RelayConnection(where, store, Version, Note(said), relay.Connect, clock) { FirstSequence = int.MaxValue };
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        relay.Next();
        Func<long> refusals = () => Snapshot(said).Count(line => line.Contains("beat does not meet the schema", StringComparison.Ordinal));
        h.Expect(Sequence(relay.Next()) == int.MaxValue, "a beat at the schema's ceiling for the sequence is sent, with the hello");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(10)) && relay.Next(TimeSpan.FromMilliseconds(300)) is null && Eventually.Reaches(refusals, 1), "the next, past it, fails the agent's own check and is not sent, the count never wrapping to a number the relay has seen, and it is said");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(20)) && relay.Next(TimeSpan.FromMilliseconds(300)) is null, "nor is any after it");
        h.Expect(refusals() == 1, "which is said once");
        stop.Cancel();
        Wait(running);
    }

    // @ac(W53-S1-AC1) The first beat goes with the hello and ends the relay's hold of the connection's pictures when it says active, so a
    // reading of the lock that throws must say locked, never active, as the agent's own reader takes a state it cannot read (D210; the
    // security review of W53, finding 1).
    private static void Unreadable(Harness h, string folder)
    {
        h.Section("a beat whose reading of the lock throws says locked, never active (W53-S1-AC1, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "unreadable", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        var clock = new TestClock();
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: TestRelay.Acknowledge);
        using var stop = new CancellationTokenSource();
        var connection = new RelayConnection(where, store, Version, null, relay.Connect, clock) { Locked = () => throw new InvalidOperationException("the test's reader cannot be asked") };
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(Kind(relay.Next()) == "hello", "greeted, the hello sent");
        string? beat = relay.Next();
        using (JsonDocument sent = JsonDocument.Parse(beat ?? "{}"))
        {
            h.Expect(Kind(beat) == "heartbeat" && Field(sent.RootElement, "state") == "locked", "the beat with the hello says locked when the lock cannot be read, so the relay goes on holding what it holds for a lock");
        }

        stop.Cancel();
        Wait(running);
    }

    private static string? Kind(string? text)
    {
        try
        {
            using JsonDocument message = JsonDocument.Parse(text ?? "null");
            return Field(message.RootElement, "type");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static long? Sequence(string? text)
    {
        try
        {
            using JsonDocument message = JsonDocument.Parse(text ?? "null");
            return message.RootElement.ValueKind == JsonValueKind.Object && message.RootElement.TryGetProperty("sequence", out JsonElement value)
                && value.TryGetInt64(out long sequence) ? sequence : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // The log as it stands, read under the lock its writer takes, so a check never races a line being written.
    private static List<string> Snapshot(List<string> said)
    {
        lock (said)
        {
            return [.. said];
        }
    }

    private static Action<string> Note(List<string> said) => line =>
    {
        lock (said)
        {
            said.Add(line);
        }
    };

    // A run's end, given ten seconds of real time at most, so a run that never ends fails the test rather than holding it.
    private static RelayResult Wait(Task<RelayResult> running) =>
        running.Wait(TimeSpan.FromSeconds(10)) ? running.Result : new RelayResult(RelayEnd.Unreachable, CloseReason: "the run did not end");

    private static LaunchConfiguration Configure(TestAuthority authority, string anchor) =>
        LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], anchor).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");
#endif
}
