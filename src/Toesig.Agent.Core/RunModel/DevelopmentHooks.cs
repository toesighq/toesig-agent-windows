namespace Toesig.Agent.Core.RunModel;

/// <summary>
/// What the run model's end-to-end test may change, in a development build only: where the logs go, a suffix on the session locks
/// so two test runs on one computer cannot collide, the agent's path, the supervisor's waits shortened, and a planted sequence of exit
/// codes for the agent. A release build compiles every one of these to its default and reads no environment variable at all, so
/// nothing set on a family's computer can change how the shipped agent runs.
/// </summary>
public static class DevelopmentHooks
{
#if TOESIG_DEVELOPMENT
    public static string? LogDirectory => Read("TOESIG_TEST_LOG_DIRECTORY");

    public static string LockSuffix => Read("TOESIG_TEST_LOCK_SUFFIX") ?? "";

    public static string? AgentPath => Read("TOESIG_TEST_AGENT_PATH");

    public static TimeSpan Wait(TimeSpan normal) =>
        int.TryParse(Read("TOESIG_TEST_WAIT_MS"), out int milliseconds) ? TimeSpan.FromMilliseconds(milliseconds) : normal;

    public static TimeSpan Hold => int.TryParse(Read("TOESIG_TEST_HOLD_MS"), out int milliseconds) ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero;

    /// <summary>The exit code for this run of the agent, from a planted list and a file counting the runs; null when none.</summary>
    public static int? NextExitCode()
    {
        if (Read("TOESIG_TEST_EXIT_CODES") is not { } list || Read("TOESIG_TEST_COUNTER") is not { } counter)
        {
            return null;
        }

        File.AppendAllText(counter, "run\n");
        int run = File.ReadAllLines(counter).Length - 1;
        string[] codes = list.Split(',');
        return int.Parse(codes[Math.Min(run, codes.Length - 1)], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string? Read(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
#else
    public static string? LogDirectory => null;

    public static string LockSuffix => "";

    public static string? AgentPath => null;

    public static TimeSpan Wait(TimeSpan normal) => normal;

    public static TimeSpan Hold => TimeSpan.Zero;

    public static int? NextExitCode() => null;
#endif
}
