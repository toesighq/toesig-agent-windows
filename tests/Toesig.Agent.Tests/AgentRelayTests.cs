using System.Runtime.Versioning;
using System.Security.Cryptography;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC11) @ac(W35-S4-AC7) The agent's connection to the relay as its program runs it (ADR-0072 item 4, as amended before the eleventh
/// milestone's code): with no usable launch configuration the agent is not started and says why, naming no value; with one the link
/// runs, a computer not yet enrolled sending nothing, and stopping it sends the relay its close within a second. The real program's
/// exit code for a missing configuration is RunModelTests'.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class AgentRelayTests
{
    private const string Version = "0.1.0";

    public static void Run(Harness h)
    {
        string folder = Path.Combine(Path.GetTempPath(), "toesig-agentrelay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Unusable(h, folder);
            NotEnrolled(h, folder);
#if TOESIG_DEVELOPMENT
            Connected(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Unusable(Harness h, string folder)
    {
        h.Section("no usable launch configuration: the agent says why and is not started (ADR-0072 item 4)");

        var said = new List<string>();
        AgentRelay? none = AgentRelay.Start(Path.Combine(folder, "missing.json"), Path.Combine(folder, "credential"), Version, Note(said));
        h.Expect(none is null && Snapshot(said).Any(line => line.Contains("no usable launch configuration (there is no launch configuration)", StringComparison.Ordinal)), "a missing configuration starts no link, and the log says why");

        string broken = Path.Combine(folder, "broken.json");
        File.WriteAllText(broken, "{\"version\":1,\"server\":\"https://api.example.invalid\",\"relay\":\"wss://api.example.invalid/ws\",\"tenant\":\"school-seventeen\",\"pins\":[]}");
        var brokenSaid = new List<string>();
        h.Expect(AgentRelay.Start(broken, Path.Combine(folder, "credential"), Version, Note(brokenSaid)) is null, "nor does one its rules refuse");
        h.Expect(Snapshot(brokenSaid).Count == 1 && !Snapshot(brokenSaid)[0].Contains("school-seventeen", StringComparison.Ordinal), "and the line saying why names no value of it");
    }

    private static void NotEnrolled(Harness h, string folder)
    {
        h.Section("a usable configuration and no credential: the link runs, sending nothing, and stops at once (ADR-0072 item 4)");

        string launch = Write(folder, "unenrolled.json", "https://api.example.invalid", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), null);
        var said = new List<string>();
        using AgentRelay? relay = AgentRelay.Start(launch, Path.Combine(folder, "unenrolled-credential"), Version, Note(said));
        h.Expect(relay is not null && Eventually.Reaches(() => Snapshot(said).Count(line => line.Contains("not enrolled", StringComparison.Ordinal)), 1), "a computer not yet enrolled runs its link, which sends nothing and says so");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        h.Expect(relay is not null && relay.Stop() && clock.Elapsed < AgentRelay.StopWait + TimeSpan.FromSeconds(1), "and stopping it ends the link within a second");
        h.Expect(relay is not null && relay.Running.IsCompleted, "the link has ended, which is what the program watches for");

        // Let go without a stop: the link ends all the same, and a stop after it is harmless.
        AgentRelay? dropped = AgentRelay.Start(launch, Path.Combine(folder, "unenrolled-credential"), Version, Note(said));
        dropped?.Dispose();
        h.Expect(dropped is not null && dropped.Running.Wait(TimeSpan.FromSeconds(5)) && dropped.Stop(), "a relay let go without a stop ends its link, and a stop afterwards does no harm");
    }

#if TOESIG_DEVELOPMENT
    private static void Connected(Harness h, string folder)
    {
        h.Section("enrolled: the link connects, and stopping it sends the relay its close (development build)");

        using var authority = new TestAuthority();
        string launch = Write(folder, "enrolled.json", "https://" + TestAuthority.Host, TestAuthority.PinOf(authority.Server), authority.WriteRoot(folder));
        LaunchConfiguration where = LaunchConfigurationFile.Read(launch).Configuration ?? throw new InvalidOperationException("the test's configuration is refused");
        string credential = Path.Combine(folder, "enrolled-credential");
        new CredentialStore(credential).Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var test = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: TestRelay.Acknowledge);
        var said = new List<string>();
        using AgentRelay? relay = AgentRelay.Start(launch, credential, Version, Note(said), test.Connect, time: null, tier: "FAMILY");
        h.Expect(relay is not null && test.Next() is { } hello && hello.Contains("\"type\":\"hello\"", StringComparison.Ordinal) && hello.Contains("\"distributionTier\":\"FAMILY\"", StringComparison.Ordinal), "the agent's link reaches the relay and answers its greeting, naming the tier its build gave, here a family's");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        h.Expect(relay is not null && relay.Stop() && clock.Elapsed < AgentRelay.StopWait + TimeSpan.FromSeconds(1), "stopping it ends the link within a second");
        h.Expect(test.WaitClosed() is (1000, "stopped"), "and the relay is sent the close that says why");

        // A relay that never answers the close: the end of the session still waits only a second, the link left to end on its own.
        using var gone = new TestRelay(authority, TestRelay.Greeting("10", "45"), answer: TestRelay.Acknowledge, holdAfterClose: true);
        using AgentRelay? held = AgentRelay.Start(launch, credential, Version, Note(said), gone.Connect, time: null);
        bool greeted = held is not null && gone.Next() is { } heldHello && heldHello.Contains("\"type\":\"hello\"", StringComparison.Ordinal);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        bool ended = held is not null && held.Stop();
        // A second of the agent's, and a second more for a busy runner; the link itself would wait five for the relay's answer.
        h.Expect(greeted && !ended && waited.Elapsed < AgentRelay.StopWait + TimeSpan.FromSeconds(1), $"a relay that never answers the close holds the stop for no more than a second ({waited.Elapsed.TotalSeconds:F1} s)");
        h.Expect(Snapshot(said).Any(line => line.Contains("had not ended a second after it was stopped", StringComparison.Ordinal)), "and the log says the agent went on without the relay's answer");
    }
#endif

    private static string Write(string folder, string name, string server, string pin, string? anchor)
    {
        string path = Path.Combine(folder, name);
        LaunchConfigurationFile.Write(path, LaunchConfiguration.Create(server, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [pin], anchor).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused"));
        return path;
    }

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
