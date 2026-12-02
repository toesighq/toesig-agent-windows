using System.Runtime.Versioning;
using System.Security.Cryptography;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC3) The agent's link to the relay (ADR-0080 decision 5), on a clock the test moves by hand: it runs the connection
/// again after every ending but a stop, first waiting a delay drawn by full jitter, and a greeting resets the attempt count once the
/// connection it greeted has had a beat acknowledged, so a link that was working retries within a second while a relay that greets and
/// closes at once is retried with the delay growing. A computer not enrolled is tried again too, sending nothing; a run that throws is an
/// ending like any other, and a log that fails stops nothing; each retry is logged with its delay; a stop ends a wait at once; a link runs
/// once at a time. The draws themselves are BackoffTests'.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class RelayLinkTests
{
    private const string Version = "0.1.0";
    private static readonly Guid _tenant = Guid.NewGuid();

    // The highest draw of each delay, in seconds: doubling from one to the cap of a minute, and staying there.
    private static readonly int[] _highest = [1, 2, 4, 8, 16, 32, 60, 60];

    public static void Run(Harness h)
    {
        string folder = Path.Combine(Path.GetTempPath(), "toesig-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Retries(h, folder);
            Failures(h, folder);
#if TOESIG_DEVELOPMENT
            Reset(h, folder);
            Brief(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Retries(Harness h, string folder)
    {
        h.Section("every ending but a stop is tried again, the delay doubling to a minute (W35-S4-AC3)");

        // Nothing kept, so each run ends at once and sends nothing: what is left to see is the link's waiting.
        LaunchConfiguration where = Unpinned();
        var store = new CredentialStore(Path.Combine(folder, "retries", "credential"));
        var clock = new TestClock();
        var said = new List<string>();
        var connection = new RelayConnection(where, store, Version, Note(said));
        var link = new RelayLink(connection, Note(said), new Backoff(random: () => 1.0), clock);
        using var stop = new CancellationTokenSource();
        Task running = link.RunAsync(stop.Token);

        bool waited = true;
        TimeSpan at = TimeSpan.Zero;
        foreach (int seconds in _highest.TakeWhile(_ => waited))
        {
            at += TimeSpan.FromSeconds(seconds);
            waited = clock.AdvanceTo(at);
        }

        h.Expect(waited, "after each ending the link waits a full-jitter delay, here the highest draw: a second, then two, four and on to a minute, and a minute after that");
        h.Expect(Settled(said, line => line.Contains("not enrolled", StringComparison.Ordinal), 9), "a computer not enrolled is tried again each time, since the store is read on every run, and sends nothing meanwhile");
        h.Expect(Snapshot(said).Any(line => line.Contains("trying the relay again in 1.0 s", StringComparison.Ordinal)) && Snapshot(said).Any(line => line.Contains("trying the relay again in 60.0 s", StringComparison.Ordinal)), "each retry is logged with its delay");
        h.Expect(!running.IsCompleted, "and the link goes on for as long as it is not stopped");

        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(5)), "a stop during a wait ends the link at once, the clock not moving");

        var once = new RelayLink(connection, null, new Backoff(random: () => 1.0), clock);
        using var holding = new CancellationTokenSource();
        Task first = once.RunAsync(holding.Token);
        string? second = null;
        try
        {
            once.RunAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (InvalidOperationException error)
        {
            second = error.Message;
        }

        holding.Cancel();
        h.Expect(second is not null && second.Contains("once at a time", StringComparison.Ordinal) && first.Wait(TimeSpan.FromSeconds(5)), "a second run of a link while one is going is refused, and the first ends when it is stopped");
    }

    private static void Failures(Harness h, string folder)
    {
        h.Section("a run that fails in a way nothing foresaw is an ending like any other, and a log that fails stops nothing (ADR-0080 decision 5)");

        LaunchConfiguration where = Unpinned();
        var store = new CredentialStore(Path.Combine(folder, "failures", "credential"));

        // A connection whose log fails once, so its first run throws.
        var clock = new TestClock();
        int calls = 0;
        var connectionSaid = new List<string>();
        var fragile = new RelayConnection(where, store, Version, line =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new IOException("a log that failed once");
            }

            Note(connectionSaid)(line);
        });
        var said = new List<string>();
        var link = new RelayLink(fragile, Note(said), new Backoff(random: () => 1.0), clock);
        using (var stop = new CancellationTokenSource())
        {
            Task running = link.RunAsync(stop.Token);
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(1)) && clock.WaitFor(TimeSpan.FromSeconds(3)), "a run that throws, here because its log failed, is followed by the delay and another run, as any ending is");
            h.Expect(Snapshot(said).Any(line => line.Contains("failed (IOException)", StringComparison.Ordinal)) && Settled(connectionSaid, line => line.Contains("not enrolled", StringComparison.Ordinal), 1), "said by its kind, and the next run goes ahead");
            stop.Cancel();
            h.Expect(running.Wait(TimeSpan.FromSeconds(5)), "and a stop still ends the link");
        }

        // A link whose own log always fails.
        clock = new TestClock();
        var unheard = new RelayLink(new RelayConnection(where, store, Version), _ => throw new IOException("a log that always fails"), new Backoff(random: () => 1.0), clock);
        using (var stop = new CancellationTokenSource())
        {
            Task running = unheard.RunAsync(stop.Token);
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(1)) && clock.AdvanceTo(TimeSpan.FromSeconds(3)) && !running.IsCompleted, "a link whose own log fails goes on trying all the same");
            stop.Cancel();
            running.Wait(TimeSpan.FromSeconds(5));
        }
    }

#if TOESIG_DEVELOPMENT
    private static void Reset(Harness h, string folder)
    {
        h.Section("a greeting whose connection had a beat acknowledged resets the attempt count, so a link that was working retries within a second (W35-S4-AC3, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Pinned(authority, folder);
        var store = new CredentialStore(Path.Combine(folder, "reset", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        // The relay acknowledges the first beat, then closes the connection.
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: Acknowledge, closeAfter: text => text.Contains("\"type\":\"heartbeat\"", StringComparison.Ordinal));
        int closed = new Uri(TestFileServer.Nowhere()).Port;
        int reachable = 0;
        var clock = new TestClock();
        var said = new List<string>();
        var connection = new RelayConnection(where, store, Version, Note(said), (context, cancel) =>
            Volatile.Read(ref reachable) == 1 ? relay.Connect(context, cancel) : TestHttpsServer.Open(closed, cancel), clock);
        var link = new RelayLink(connection, Note(said), new Backoff(random: () => 1.0), clock);
        using var stop = new CancellationTokenSource();
        Task running = link.RunAsync(stop.Token);

        // Three runs that cannot reach the relay wait one second, then two, then four.
        bool rising = clock.AdvanceTo(TimeSpan.FromSeconds(1)) && clock.AdvanceTo(TimeSpan.FromSeconds(3)) && clock.WaitFor(TimeSpan.FromSeconds(7));
        Volatile.Write(ref reachable, 1);
        rising = rising && clock.AdvanceTo(TimeSpan.FromSeconds(7));
        h.Expect(rising && relay.Next() is { } hello && hello.Contains("\"type\":\"hello\"", StringComparison.Ordinal), "a link that could not reach the relay three times reaches it on the fourth, and is greeted");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(17)) && relay.Next() is { } beat && beat.Contains("\"type\":\"heartbeat\"", StringComparison.Ordinal), "beats, and the relay acknowledges the beat before it closes the connection");

        Volatile.Write(ref reachable, 0);
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(18)) && !clock.Waiting(TimeSpan.FromSeconds(25)), "the link tries again within a second, the count reset by the greeting of a connection that had a beat acknowledged, rather than after eight");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(18)) && clock.WaitFor(TimeSpan.FromSeconds(20)), "and the next failure waits up to two seconds, counting again from there");

        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(5)), "a stop ends the link");
    }

    private static void Brief(Harness h, string folder)
    {
        h.Section("a relay that greets and closes at once, again and again, is retried with the delay growing (ADR-0080 decision 5, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Pinned(authority, folder);
        var store = new CredentialStore(Path.Combine(folder, "brief", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "45"), closeAfter: text => text.Contains("\"type\":\"hello\"", StringComparison.Ordinal));
        var clock = new TestClock();
        var connection = new RelayConnection(where, store, Version, null, relay.Connect, clock);
        var link = new RelayLink(connection, null, new Backoff(random: () => 1.0), clock);
        using var stop = new CancellationTokenSource();
        Task running = link.RunAsync(stop.Token);

        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(1)) && clock.AdvanceTo(TimeSpan.FromSeconds(3)) && clock.WaitFor(TimeSpan.FromSeconds(7)) && !clock.Waiting(TimeSpan.FromSeconds(4)), "each run is greeted, but the relay closes it before any beat is acknowledged, so the count is not reset and the delay doubles as for any failure: a second, then two, then four, never a storm");
        h.Expect(relay.Connections == 3, $"three connections in seven seconds ({relay.Connections})");

        stop.Cancel();
        running.Wait(TimeSpan.FromSeconds(5));
    }

    private static string? Acknowledge(string text)
    {
        const string marker = "\"sequence\":";
        int at = text.IndexOf(marker, StringComparison.Ordinal);
        if (!text.Contains("\"type\":\"heartbeat\"", StringComparison.Ordinal) || at < 0)
        {
            return null;
        }

        string sequence = string.Concat(text[(at + marker.Length)..].TakeWhile(char.IsAsciiDigit));
        return "{\"type\":\"heartbeatAck\",\"sequence\":" + sequence + ",\"lock\":null}";
    }

    private static LaunchConfiguration Pinned(TestAuthority authority, string folder) =>
        LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");
#endif

    private static LaunchConfiguration Unpinned() =>
        LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))], null).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");

    // Whether as many lines as wanted match, given five seconds of real time for the last run to finish.
    private static bool Settled(List<string> said, Func<string, bool> match, int count)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (waiting.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (Snapshot(said).Count(match) >= count)
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return false;
    }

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
}
