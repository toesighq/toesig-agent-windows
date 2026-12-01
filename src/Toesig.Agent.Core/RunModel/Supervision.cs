namespace Toesig.Agent.Core.RunModel;

/// <summary>The exit codes the agent and the supervisor agree on (ADR-0072 item 4).</summary>
public static class ExitCodes
{
    /// <summary>Stopped on purpose: by the uninstaller, the updater, a sign-out or a shutdown. Never restarted.</summary>
    public const int Clean = 0;

    /// <summary>
    /// Another agent already holds this session's lock. Its own code, so the supervisor answers it with a slow retry and a log line
    /// rather than the ten-second rule, which would restart a duplicate for ever, or a clean stop, which would let anything that
    /// takes the name first stop the agent with nothing logged. 75 is sysexits' "try again later".
    /// </summary>
    public const int LockHeld = 75;
}

/// <summary>The names of the two session-local locks: one agent and one supervisor per user session (ADR-0072 item 4).</summary>
public static class SessionLocks
{
    // "Local\" is Windows' namespace for the user's own session, so the same name in another session is another lock.
    public const string Agent = @"Local\Toesig.Agent";

    public const string Supervisor = @"Local\Toesig.Supervisor";
}

/// <summary>What the supervisor does after the agent exits: start it again after a wait, or stop.</summary>
public readonly record struct SupervisorDecision(bool Restart, TimeSpan After, string Why);

/// <summary>
/// The macOS LaunchAgent's rule, kept on Windows (ADR-0072 item 3): a non-zero exit is restarted after ten seconds and a clean exit
/// is not, so the uninstaller and the updater can stop the agent without a fight; and an agent that found its lock held is tried
/// again once a minute, with a line in the log each time.
/// </summary>
public static class SupervisorPolicy
{
    public static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan LockRetryDelay = TimeSpan.FromMinutes(1);

    public static SupervisorDecision AfterExit(int exitCode) => exitCode switch
    {
        ExitCodes.Clean => new SupervisorDecision(false, TimeSpan.Zero, "the agent stopped cleanly, so it is not started again"),
        ExitCodes.LockHeld => new SupervisorDecision(true, LockRetryDelay, "another agent holds this session's lock; trying again in a minute"),
        _ => new SupervisorDecision(true, RestartDelay, $"the agent exited with code {exitCode}; starting it again in ten seconds"),
    };
}

/// <summary>
/// The supervisor's whole job: start the agent, wait for it, and decide by <see cref="SupervisorPolicy"/>. It reads nothing from the
/// network, holds no credential and draws no window (ADR-0072 item 3). The agent's start and the wait are given to it, so the tests
/// drive it without processes or real time.
/// </summary>
public sealed class SupervisorLoop(Func<CancellationToken, Task<int>> runAgent, Func<TimeSpan, CancellationToken, Task> wait, Action<string> log)
{
    /// <summary>Runs until the agent stops cleanly or the supervisor is told to stop (a sign-out, a shutdown).</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            int exitCode = await runAgent(stop).ConfigureAwait(false);
            SupervisorDecision decision = SupervisorPolicy.AfterExit(exitCode);
            log(decision.Why);
            if (!decision.Restart)
            {
                return;
            }

            try
            {
                await wait(decision.After, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
