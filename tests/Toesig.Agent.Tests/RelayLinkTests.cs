using System.Runtime.Versioning;
using System.Security.Cryptography;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC3) The agent's link to the relay (ADR-0080 decision 5), on a clock the test moves by hand: it runs the connection
/// again after every ending but a stop, first waiting a delay drawn by full jitter, and a greeting resets the attempt count, so a
/// link that was working retries within a second. A computer not enrolled is tried again too, sending nothing; each retry is logged
/// with its delay; a stop ends a wait at once; a link runs once at a time. The draws themselves are BackoffTests'.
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
#if TOESIG_DEVELOPMENT
            Reset(h, folder);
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
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))], null).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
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

#if TOESIG_DEVELOPMENT
    private static void Reset(Harness h, string folder)
    {
        h.Section("a greeting resets the attempt count, so a link that was working retries within a second (W35-S4-AC3, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "reset", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "45"), closeAfterHello: true);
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

        Volatile.Write(ref reachable, 0);
        h.Expect(clock.WaitFor(TimeSpan.FromSeconds(8)) && !clock.Waiting(TimeSpan.FromSeconds(15)), "the relay closes it, and the link tries again within a second, the greeting having reset the count, rather than after eight");
        h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(8)) && clock.WaitFor(TimeSpan.FromSeconds(10)), "and the next failure waits up to two seconds, counting again from there");

        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(5)), "a stop ends the link");
    }
#endif

    // Whether as many lines as wanted match, given five seconds of real time for the last run to finish.
    private static bool Settled(List<string> said, Func<string, bool> match, int count)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (waiting.Elapsed < TimeSpan.FromSeconds(5))
        {
            lock (said)
            {
                if (said.Count(match) >= count)
                {
                    return true;
                }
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
