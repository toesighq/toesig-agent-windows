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
/// @ac(W35-S4-AC1) The beat (ADR-0080), against a relay inside the test and on a clock the test moves by hand, so each beat's moment
/// is exact and nothing waits on real time. Once the agent has answered the greeting it beats at the relay's cadence, the first beat
/// an interval after its hello, each beat meeting the schema copy with a sequence from 1 and the greeting's nonce; the beats do not
/// drift, and a computer that wakes late makes up with one beat, never a burst. The relay's timings are held within bounds, and an
/// adjustment is said. A relay that does not greet within thirty seconds, or sends nothing for the silence limit, is sent a close and
/// the run ends, while anything the relay sends keeps the connection. No beat is sent once a stop is under way, and one that fails the
/// schema is never sent. The live half, against the dev stack, needs virtualisation.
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
            Stopping(h, folder);
            Checked(h, folder);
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
        h.Equal(RelayTimings.GreetingDeadline, TimeSpan.FromSeconds(30), "and a greeting is waited for thirty seconds at most (decision 3)");
    }

    private static void KeepAlive(Harness h)
    {
        h.Section(".NET's own keep-alive frame is off, since the beat keeps the connection (ADR-0080 decision 4)");

        using ClientWebSocket socket = RelayConnection.NewSocket(new byte[32]);
        h.Expect(socket.Options.KeepAliveInterval == TimeSpan.Zero, "the connection is made with no keep-alive frame of .NET's own, which the family would pay for");
    }

    private static RelayTimings Timings(string heartbeatSeconds, string graceSeconds)
    {
        using JsonDocument greeting = JsonDocument.Parse(TestRelay.Greeting(heartbeatSeconds, graceSeconds));
        return RelayTimings.From(greeting.RootElement);
    }

#if TOESIG_DEVELOPMENT
    private static void Beats(Harness h, string folder)
    {
        h.Section("a beat at the relay's cadence, the first an interval after the hello (W35-S4-AC1, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "beats", "credential"));
        Guid device = Guid.NewGuid();
        store.Save(where, device, RandomNumberGenerator.GetBytes(32));
        var clock = new TestClock();
        // A grace of five minutes, so that silence plays no part here; it is tested below.
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: Acknowledge);
        using var stop = new CancellationTokenSource();
        var said = new List<string>();
        var connection = new RelayConnection(where, store, Version, Note(said), relay.Connect, clock);
        Task<RelayResult> running = connection.RunAsync(stop.Token);

        h.Expect(Kind(relay.Next()) == "hello", "the agent answers the greeting first");
        h.Expect(relay.Next(TimeSpan.FromMilliseconds(300)) is null, "and sends nothing more while the clock stands still: no beat goes with the hello");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(10)), "the first beat is due an interval after the hello");
        string? first = relay.Next();
        using (JsonDocument beat = JsonDocument.Parse(first ?? "{}"))
        {
            JsonElement sent = beat.RootElement;
            h.Expect(first is not null && ProtocolSchema.Embedded.Messages["Heartbeat"].Validate(sent) is null, "and it meets the schema copy, checked here apart from the agent's own check");
            h.Expect(Field(sent, "type") == "heartbeat" && Field(sent, "tenantId") == _tenant.ToString("D") && Field(sent, "deviceId") == device.ToString("D") && Field(sent, "protocolVersion") == ProtocolVersion.Current, "naming the tenant, the device the store kept and the protocol version");
            h.Expect(Field(sent, "state") == "active" && Sequence(first) == 1 && Field(sent, "nonce") == Nonce, "active, the first of its connection, with the greeting's nonce");
            h.Expect(!sent.TryGetProperty("screenPermission", out _), "and with no screen permission, which W35-S4-AC8 decides");
        }

        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(20)) && Sequence(relay.Next()) == 2 && clock.AdvanceTo(TimeSpan.FromSeconds(30)) && Sequence(relay.Next()) == 3, "then one every interval, each due a whole interval after the one before was due, so they do not drift, the sequence rising by one");

        // The clock jumps from thirty to sixty-five, as a computer's does when it wakes: the beat due at forty fires late.
        clock.Jump(TimeSpan.FromSeconds(35));
        h.Expect(Sequence(relay.Next()) == 4 && relay.Next(TimeSpan.FromMilliseconds(300)) is null, "a computer that wakes having slept through three beats sends one, never a burst");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(75)) && Sequence(relay.Next()) == 5, "and the cadence starts again from it, the next an interval on");

        stop.Cancel();
        RelayResult result = Wait(running);
        h.Expect(result is { End: RelayEnd.Stopped, Greeted: true }, $"the run ends when it is stopped, and says it was greeted ({result.End})");
        h.Expect(!Snapshot(said).Any(line => line.Contains("nearest", StringComparison.Ordinal)), "and the relay's timings, within bounds, were taken without a word");

        // A connection run again starts its sequence again, with the new greeting's nonce.
        var again = new TestClock();
        using var second = new TestRelay(authority, TestRelay.Greeting("10", "300", nonce: "qrstuvwxyz9876543210"), answer: Acknowledge);
        using var stopAgain = new CancellationTokenSource();
        var rerun = new RelayConnection(where, store, Version, null, second.Connect, again);
        Task<RelayResult> runningAgain = rerun.RunAsync(stopAgain.Token);
        second.Next();
        string? fresh = again.AdvanceTo(TimeSpan.FromSeconds(10)) ? second.Next() : null;
        h.Expect(Sequence(fresh) == 1 && fresh is not null && fresh.Contains("qrstuvwxyz9876543210", StringComparison.Ordinal), "each connection's beats start again from 1, with that connection's nonce");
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
        using (var hasty = new TestRelay(authority, TestRelay.Greeting("1", "45"), answer: Acknowledge))
        using (var stop = new CancellationTokenSource())
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), hasty.Connect, clock).RunAsync(stop.Token);
            hasty.Next();
            h.Expect(clock.WaitFor(TimeSpan.FromSeconds(5)) && !clock.Waiting(TimeSpan.FromSeconds(1)), "a relay that asks for a beat every second gets no timer for one");
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(5)) && Sequence(hasty.Next()) == 1, "the agent beats every five seconds instead, the nearest it takes");
            h.Expect(Snapshot(said).Any(line => line.Contains("asked for a beat every 1 s", StringComparison.Ordinal) && line.Contains("every 5 s", StringComparison.Ordinal)), "and says so in the log, with both numbers");
            stop.Cancel();
            Wait(running);
        }

        clock = new TestClock();
        using (var tardy = new TestRelay(authority, TestRelay.Greeting("4000000000", "45"), answer: Acknowledge))
        using (var stop = new CancellationTokenSource())
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), tardy.Connect, clock).RunAsync(stop.Token);
            tardy.Next();
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(60)) && Sequence(tardy.Next()) == 1, "a relay that asks for a beat every four billion seconds is beaten every sixty, past any timer's limit no more");
            h.Expect(Snapshot(said).Any(line => line.Contains("every 60 s", StringComparison.Ordinal)) && Snapshot(said).Any(line => line.Contains("grace of 45 s", StringComparison.Ordinal) && line.Contains("after 120 s", StringComparison.Ordinal)), "and its grace, now under two beats, is held to two, each said");
            stop.Cancel();
            Wait(running);
        }
    }

    private static void Deadlines(Harness h, string folder)
    {
        h.Section("a relay that does not greet, or falls silent, is sent a close (ADR-0080 decisions 3 and 4, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "deadlines", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));

        // Both relays here read the agent's close and never answer it, as a relay that has gone would not.
        var clock = new TestClock();
        using (var mute = new TestRelay(authority, greeting: null, holdAfterClose: true))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), mute.Connect, clock).RunAsync(limit.Token);
            h.Expect(clock.WaitFor(TimeSpan.FromSeconds(30)), "a deadline is set for the greeting, thirty seconds after the upgrade");
            clock.Advance(TimeSpan.FromSeconds(29));
            h.Expect(!running.Wait(TimeSpan.FromMilliseconds(300)) && mute.Closed is null, "nothing happens before it");
            clock.Advance(TimeSpan.FromSeconds(1));
            RelayResult result = Wait(running);
            h.Expect(result is { End: RelayEnd.NotGreeted, Greeted: false }, $"at thirty seconds the run ends, not greeted, waiting for no answer ({result.End})");
            h.Expect(mute.WaitClosed() is (1000, "no greeting"), "the relay is sent a close that says why");
            h.Expect(Snapshot(said).Any(line => line.Contains("did not greet", StringComparison.Ordinal)), "and the log says so");
        }

        clock = new TestClock();
        using (var deaf = new TestRelay(authority, TestRelay.Greeting("10", "45"), holdAfterClose: true))
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            var said = new List<string>();
            Task<RelayResult> running = new RelayConnection(where, store, Version, Note(said), deaf.Connect, clock).RunAsync(limit.Token);
            deaf.Next();
            bool beating = true;
            for (int at = 10; at <= 40 && beating; at += 10)
            {
                beating = clock.AdvanceTo(TimeSpan.FromSeconds(at)) && Kind(deaf.Next()) == "heartbeat";
            }

            h.Expect(beating, "a relay that answers no beat is still beaten at the cadence");
            clock.Advance(TimeSpan.FromSeconds(4));
            h.Expect(!running.Wait(TimeSpan.FromMilliseconds(300)) && deaf.Closed is null, "and kept until its grace has passed since it last said anything, here the greeting");
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(45)), "when the silence limit is reached");
            RelayResult result = Wait(running);
            h.Expect(result is { End: RelayEnd.Silent, Greeted: true }, $"the run ends as silent, waiting for no answer ({result.End})");
            h.Expect(deaf.WaitClosed() is (1000, "silent"), "the relay is sent a close that says why");
            h.Expect(Snapshot(said).Any(line => line.Contains("nothing came from the relay", StringComparison.Ordinal)), "and the log says so");
        }

        KeptBy(h, authority, where, store, "an acknowledgement of each beat", Acknowledge, connection =>
        {
            long[] acknowledged = [0];
            connection.Received += message =>
            {
                if (message.Type == "heartbeatAck")
                {
                    Interlocked.Increment(ref acknowledged[0]);
                }
            };
            return () => Interlocked.Read(ref acknowledged[0]);
        });
        KeptBy(h, authority, where, store, "a message that fails the schema", text => Kind(text) == "heartbeat" ? "{\"type\":\"heartbeatAck\",\"sequence\":\"one\",\"lock\":null}" : null, connection => () => connection.Inbound.Refused);
        KeptBy(h, authority, where, store, "a kind of message this agent does not know", text => Kind(text) == "heartbeat" ? "{\"type\":\"somethingNewer\"}" : null, connection => () => connection.Inbound.UnknownTypes);
    }

    // A relay that answers each beat keeps the connection: each answer is let reach the agent before the clock moves on, as it would in
    // the ten seconds a real beat leaves it, so what is shown is the agent's rule and not how quickly this computer passes a message on.
    private static void KeptBy(Harness h, TestAuthority authority, LaunchConfiguration where, CredentialStore store, string what, Func<string, string?> answer, Func<RelayConnection, Func<long>> counting)
    {
        var clock = new TestClock();
        using var answering = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer);
        using var stop = new CancellationTokenSource();
        var connection = new RelayConnection(where, store, Version, null, answering.Connect, clock);
        Func<long> answered = counting(connection);
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        answering.Next();
        bool kept = true;
        for (int at = 10; at <= 120 && kept; at += 10)
        {
            kept = clock.AdvanceTo(TimeSpan.FromSeconds(at)) && Kind(answering.Next()) == "heartbeat" && Reaches(answered, at / 10);
        }

        h.Expect(kept && !running.IsCompleted, $"a relay that answers each beat, with {what}, keeps the connection for two minutes and more");
        stop.Cancel();
        Wait(running);
    }

    // Whether a count reaches what is wanted within five seconds of real time.
    private static bool Reaches(Func<long> count, long wanted)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (count() < wanted)
        {
            if (waiting.Elapsed > TimeSpan.FromSeconds(5))
            {
                return false;
            }

            Thread.Sleep(2);
        }

        return true;
    }

    private static void Stopping(Harness h, string folder)
    {
        h.Section("no beat once a stop is under way (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "stopping", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        var clock = new TestClock();
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: Acknowledge);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = new RelayConnection(where, store, Version, null, relay.Connect, clock).RunAsync(stop.Token);
        relay.Next();
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(10)) && Sequence(relay.Next()) == 1, "a connection beating");
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(20)), "with its next beat due");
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
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: Acknowledge);
        using var stop = new CancellationTokenSource();
        var said = new List<string>();
        var connection = new RelayConnection(where, store, Version, Note(said), relay.Connect, clock) { FirstSequence = int.MaxValue };
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        relay.Next();
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(10)) && Sequence(relay.Next()) == int.MaxValue, "a beat at the schema's ceiling for the sequence is sent");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(20)) && relay.Next(TimeSpan.FromMilliseconds(300)) is null, "the next, past it, fails the agent's own check and is not sent, the count never wrapping to a number the relay has seen");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(30)) && relay.Next(TimeSpan.FromMilliseconds(300)) is null, "nor is any after it");
        h.Expect(Snapshot(said).Count(line => line.Contains("beat does not meet the schema", StringComparison.Ordinal)) == 1, "which is said once");
        stop.Cancel();
        Wait(running);
    }

    private static string? Acknowledge(string text) =>
        Kind(text) == "heartbeat" ? "{\"type\":\"heartbeatAck\",\"sequence\":" + Sequence(text) + ",\"lock\":null}" : null;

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
