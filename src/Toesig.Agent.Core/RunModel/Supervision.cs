using System.ComponentModel;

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

    /// <summary>
    /// The agent stopped for the end of the session, on Windows' notice, confirmed (ADR-0072 item 6). A code of its own, never 0, so
    /// the supervisor starts it again once the session goes on: a sign-out cancelled at any moment, even between this exit and the
    /// supervisor's question to Windows, costs a pause and not the agent. Chosen beside the lock-held code.
    /// </summary>
    public const int SessionEnded = 76;

    /// <summary>
    /// The agent found no usable launch configuration (ADR-0072 item 4, as amended before the eleventh milestone's code). Answered as a
    /// held lock is, with a retry once a minute and a log line each time: setup writes the configuration before the startup entry, so
    /// this is one that went missing or broke, and a repair is noticed within a minute without a broken agent restarted every ten
    /// seconds.
    /// </summary>
    public const int NotConfigured = 77;

    /// <summary>The agent ended itself to start the version an update made current (ADR-0085 decision 8): started again at once.</summary>
    public const int Updated = 78;
}

/// <summary>The names of the two session-local locks: one agent and one supervisor per user session (ADR-0072 item 4).</summary>
public static class SessionLocks
{
    // "Local\" is Windows' namespace for the user's own session, so the same name in another session is another lock.
    public const string Agent = @"Local\Toesig.Agent";

    public const string Supervisor = @"Local\Toesig.Supervisor";

    /// <summary>Setup's own lock: one setup at a time in a session, so two windows never each redeem a code.</summary>
    public const string Setup = @"Local\Toesig.Setup";
}

/// <summary>What the supervisor does after the agent exits: start it again after a wait, or stop.</summary>
public readonly record struct SupervisorDecision(bool Restart, TimeSpan After, string Why);

/// <summary>
/// The macOS LaunchAgent's rule, kept on Windows (ADR-0072 item 3): a non-zero exit is restarted after ten seconds and a clean exit
/// is not, so the uninstaller and the updater can stop the agent without a fight; and an agent that found its lock held, or that
/// could not be started at all, is tried again once a minute, with a line in the log each time.
/// </summary>
public static class SupervisorPolicy
{
    public static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan LockRetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How often the supervisor asks Windows again while it says the session is ending (ADR-0072 item 6, as revised after the sixth
    /// milestone's security review, M1): nothing is started meanwhile, and the agent is started again if the session goes on.
    /// </summary>
    public static readonly TimeSpan SessionEndingPoll = TimeSpan.FromSeconds(5);

    /// <summary>The longest it waits for a session said to be ending; a real sign-out ends the supervisor long before.</summary>
    public static readonly TimeSpan SessionEndingLongest = TimeSpan.FromMinutes(10);

    public const string WhileEnding = "the session is ending, so the agent is not started while it does";

    public const string WentOn = "the session went on, so the agent is started";

    public const string StillEnding = "Windows still says the session is ending after ten minutes, so the agent is started";

    public static SupervisorDecision AfterExit(int exitCode) => exitCode switch
    {
        ExitCodes.Clean => new SupervisorDecision(false, TimeSpan.Zero, "the agent stopped cleanly, so it is not started again"),
        ExitCodes.LockHeld => new SupervisorDecision(true, LockRetryDelay, "another agent holds this session's lock; trying again in a minute"),
        ExitCodes.SessionEnded => new SupervisorDecision(true, RestartDelay, "the agent stopped for the end of the session, so it is started again once the session goes on"),
        ExitCodes.NotConfigured => new SupervisorDecision(true, LockRetryDelay, "the agent has no usable launch configuration; trying again in a minute"),
        ExitCodes.Updated => new SupervisorDecision(true, TimeSpan.Zero, "the agent ended itself for an update, so the current version is started at once"),
        _ => new SupervisorDecision(true, RestartDelay, $"the agent exited with code {exitCode}; starting it again in ten seconds"),
    };

    /// <summary>
    /// What to do when the agent could not be started at all (ADR-0072 item 3, added 2026-12-02): its file missing, half-way through
    /// being replaced by an update or refused by Windows. Tried again in a minute, as a held lock is, so the supervisor never ends
    /// there. The log line gives Windows' error number, or for a failure that is not Windows' own its kind, never the message: that
    /// names the path, and so the user's account.
    /// </summary>
    public static SupervisorDecision AfterStartFailure(AgentNotStartedException failure)
    {
        Exception cause = failure.InnerException ?? failure;
        string what = cause is Win32Exception windows ? $"Windows error {windows.NativeErrorCode}" : cause.GetType().Name;
        return new SupervisorDecision(true, LockRetryDelay, $"the agent could not be started ({what}); trying again in a minute");
    }
}

/// <summary>
/// The agent could not be started at all: what the supervisor's start of the agent throws, around what Windows said. Only the start
/// throws it, so a failure while waiting on an agent that is running is never taken for one (the security review's L5).
/// </summary>
public sealed class AgentNotStartedException : Exception
{
    public AgentNotStartedException()
        : base("the agent could not be started")
    {
    }

    public AgentNotStartedException(string message)
        : base(message)
    {
    }

    public AgentNotStartedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AgentNotStartedException(Exception cause)
        : base("the agent could not be started", cause)
    {
    }
}

/// <summary>
/// The supervisor's whole job: start the agent, wait for it, and decide by <see cref="SupervisorPolicy"/>. It reads nothing from the
/// network, holds no credential and draws no window (ADR-0072 item 3). The agent's start and the wait are given to it, so the tests
/// drive it without processes or real time.
/// </summary>
public sealed class SupervisorLoop(Func<CancellationToken, Task<int>> runAgent, Func<TimeSpan, CancellationToken, Task> wait, Action<string> log, Func<bool>? sessionEnding = null)
{
    /// <summary>Runs until the agent stops cleanly or the supervisor is told to stop (a sign-out, a shutdown).</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            // Before every start, Windows is asked whether the session is ending. While it says so, nothing is started; it is asked
            // again until the session goes on (a sign-out cancelled, perhaps after a program ended the agent or forged a notice it
            // believed) or ends, which ends the supervisor too. Ten minutes at most.
            if (sessionEnding is not null && sessionEnding())
            {
                log(SupervisorPolicy.WhileEnding);
                bool wentOn = false;
                for (TimeSpan waited = TimeSpan.Zero; waited < SupervisorPolicy.SessionEndingLongest && !wentOn; waited += SupervisorPolicy.SessionEndingPoll)
                {
                    try
                    {
                        await wait(SupervisorPolicy.SessionEndingPoll, stop).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    wentOn = !sessionEnding();
                }

                log(wentOn ? SupervisorPolicy.WentOn : SupervisorPolicy.StillEnding);
            }

            SupervisorDecision decision;
            try
            {
                decision = SupervisorPolicy.AfterExit(await runAgent(stop).ConfigureAwait(false));
            }
            catch (AgentNotStartedException failure)
            {
                // Windows would not start it: tried again later, never the end of the supervisor. Any other fault is the
                // supervisor's own, and is not hidden behind a retry.
                decision = SupervisorPolicy.AfterStartFailure(failure);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }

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
