using System.ComponentModel;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC6) The supervisor's rules (ADR-0072 items 3 and 4), driven without processes or real time: a non-zero exit is
/// restarted after ten seconds and a clean one is not; an agent that found its lock held, or that could not be started at all, is
/// tried again once a minute with a log line each time; only a failed start counts as one, never a failure while waiting on a
/// running agent; a stop request ends the supervisor. The executables, their manifests and a run on this computer are in
/// <see cref="RunModelTests"/>.
/// </summary>
internal static class SupervisionTests
{
    // An exit code no agent returns, standing in these tests for an agent Windows could not start at all (error 2: no such file).
    private const int Unstartable = int.MinValue;

    public static void Run(Harness h)
    {
        h.Section("what the supervisor does after each kind of exit");

        SupervisorDecision clean = SupervisorPolicy.AfterExit(ExitCodes.Clean);
        SupervisorDecision crashed = SupervisorPolicy.AfterExit(1);
        SupervisorDecision locked = SupervisorPolicy.AfterExit(ExitCodes.LockHeld);
        h.Expect(!clean.Restart, "a clean exit is not restarted, so the uninstaller and the updater can stop the agent without a fight");
        h.Expect(crashed.Restart && crashed.After == TimeSpan.FromSeconds(10), "a non-zero exit is restarted after ten seconds");
        h.Expect(SupervisorPolicy.AfterExit(-1073741819).Restart, "and so is a crash, whatever its code");
        h.Expect(locked.Restart && locked.After == TimeSpan.FromMinutes(1), "a held lock is tried again after a minute, not every ten seconds");
        h.Expect(ExitCodes.LockHeld != ExitCodes.Clean, "and has a code of its own, so it is never taken for a clean stop");
        SupervisorDecision unconfigured = SupervisorPolicy.AfterExit(ExitCodes.NotConfigured);
        h.Expect(unconfigured.Restart && unconfigured.After == TimeSpan.FromMinutes(1) && unconfigured.Why.Contains("no usable launch configuration", StringComparison.Ordinal), "an agent with no usable launch configuration is tried again after a minute, saying why (ADR-0072 item 4)");
        h.Expect(SessionLocks.Agent.StartsWith(@"Local\", StringComparison.Ordinal) && SessionLocks.Supervisor.StartsWith(@"Local\", StringComparison.Ordinal) && SessionLocks.Agent != SessionLocks.Supervisor, "each has its own lock, in the user's own session");

        h.Section("the loop: run, decide, wait, run again, until a clean stop or a stop request");

        Driven crashThenClean = Drive([1, 1, ExitCodes.Clean]);
        h.Expect(crashThenClean.Runs == 3 && crashThenClean.Waits.SequenceEqual([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)]), "two crashes are each restarted after ten seconds, and the clean stop after them ends it");
        h.Expect(crashThenClean.Log.Count == 3 && crashThenClean.Log[^1].Contains("stopped cleanly", StringComparison.Ordinal), "with a log line for every exit");

        Driven lockHeld = Drive([ExitCodes.LockHeld, ExitCodes.LockHeld, ExitCodes.Clean]);
        h.Expect(lockHeld.Runs == 3 && lockHeld.Waits.SequenceEqual([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)]), "a held lock is retried once a minute");
        h.Expect(lockHeld.Log.Take(2).All(line => line.Contains("lock", StringComparison.Ordinal)), "and each retry is in the log, so a lock someone else holds is seen there");

        Driven cleanFirst = Drive([ExitCodes.Clean]);
        h.Expect(cleanFirst.Runs == 1 && cleanFirst.Waits.Count == 0, "a clean first exit is the end: nothing restarted, no wait");

        h.Section("an agent that cannot be started: tried again in a minute, never the end of the supervisor (added 2026-12-02)");

        SupervisorDecision missing = SupervisorPolicy.AfterStartFailure(new AgentNotStartedException(new Win32Exception(2)));
        h.Expect(missing.Restart && missing.After == TimeSpan.FromMinutes(1), "an agent that could not be started is tried again after a minute");
        h.Expect(missing.Why.Contains("could not be started (Windows error 2)", StringComparison.Ordinal), "and the log line gives Windows' error number");
        SupervisorDecision named = SupervisorPolicy.AfterStartFailure(new AgentNotStartedException(new InvalidOperationException(@"C:\Users\someone\AppData\Local\Programs\Toesig")));
        h.Expect(named.Restart && named.Why.Contains(nameof(InvalidOperationException), StringComparison.Ordinal) && !named.Why.Contains("someone", StringComparison.Ordinal), "never the message, which can name the path and so the user's account: for a failure not Windows' own, its kind");

        Driven unstartable = Drive([Unstartable, Unstartable, ExitCodes.Clean]);
        h.Expect(unstartable.Thrown is null && unstartable.Runs == 3 && unstartable.Waits.SequenceEqual([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)]), $"an agent that cannot be started is tried again once a minute, and runs once it can{Threw(unstartable)}");
        h.Expect(unstartable.Log.Count == 3 && unstartable.Log.Take(2).All(line => line.Contains("could not be started (Windows error 2)", StringComparison.Ordinal)), "with a line in the log for each attempt");

        Driven failedTask = Drive(run => run == 0 ? Task.FromException<int>(new AgentNotStartedException(new InvalidOperationException("no process"))) : Task.FromResult(ExitCodes.Clean));
        h.Expect(failedTask.Thrown is null && failedTask.Runs == 2 && failedTask.Waits.SequenceEqual([TimeSpan.FromMinutes(1)]) && failedTask.Log[0].Contains(nameof(InvalidOperationException), StringComparison.Ordinal), $"and so is a start that fails later, as a failed task{Threw(failedTask)}");

        Driven waiting = Drive(_ => throw new Win32Exception(5));
        h.Expect(waiting.Thrown is Win32Exception && waiting.Runs == 1 && waiting.Log.Count == 0, "a failure while waiting on a running agent is not taken for a failed start, so no second agent is started beside the first");
        Driven bug = Drive(_ => throw new FormatException("a fault of the supervisor's own"));
        h.Expect(bug.Thrown is FormatException && bug.Runs == 1, "and a fault of the supervisor's own is not hidden behind a retry");

        h.Section("the session ending: nothing is started while Windows says it is, and the agent is started again once it goes on (ADR-0072 item 6)");

        TimeSpan poll = SupervisorPolicy.SessionEndingPoll;
        TimeSpan ten = TimeSpan.FromSeconds(10);

        SupervisorDecision ended = SupervisorPolicy.AfterExit(ExitCodes.SessionEnded);
        h.Expect(ended.Restart && ended.Why.Contains("stopped for the end of the session", StringComparison.Ordinal) && ExitCodes.SessionEnded != ExitCodes.Clean && ExitCodes.SessionEnded != ExitCodes.LockHeld, "the agent's exit for the end of a session has a code of its own, answered by starting it again, never taken for a stop on purpose");

        // Windows says the session is ending at the second and third questions, which come before the restart, then that it goes on.
        int asked = 0;
        Driven crashWhileEnding = Drive([1, 1, ExitCodes.Clean], sessionEnding: () => ++asked is 2 or 3);
        h.Expect(crashWhileEnding.Thrown is null && crashWhileEnding.Runs == 3 && crashWhileEnding.Waits.SequenceEqual([ten, poll, poll, ten]), "an agent that crashes while the session ends is not started while it does: the supervisor asks Windows before every start, and starts it once the session goes on");
        h.Expect(crashWhileEnding.Log.Count(line => line.Contains("the session is ending, so the agent is not started while it does", StringComparison.Ordinal)) == 1 && crashWhileEnding.Log.Count(line => line.Contains("the session went on, so the agent is started", StringComparison.Ordinal)) == 1, "saying why each time");

        int askedEnded = 0;
        Driven endedThenWentOn = Drive([ExitCodes.SessionEnded, ExitCodes.Clean], sessionEnding: () => ++askedEnded == 2);
        h.Expect(endedThenWentOn.Thrown is null && endedThenWentOn.Runs == 2 && endedThenWentOn.Waits.SequenceEqual([ten, poll]), "an agent that stopped for the end of a session is started again once the session goes on, so a notice forged during a sign-out that is then cancelled costs a pause, not the agent");

        Driven raced = Drive([ExitCodes.SessionEnded, ExitCodes.Clean], sessionEnding: () => false);
        h.Expect(raced.Thrown is null && raced.Runs == 2, "even when the session went on before the supervisor could ask: the exit's own code says what it was, so no moment of a cancelled sign-out stops supervision");

        Driven onPurpose = Drive([ExitCodes.Clean], sessionEnding: () => false);
        h.Expect(onPurpose.Runs == 1 && onPurpose.Log.Count == 1 && onPurpose.Log[0].Contains("stopped cleanly", StringComparison.Ordinal), "while a clean exit, a stop on purpose, still ends the supervisor");

        int polls = (int)(SupervisorPolicy.SessionEndingLongest / poll);
        Driven stuck = Drive([1], sessionEnding: () => true);
        h.Expect(stuck.Runs >= 2 && stuck.Waits.Take(polls).All(wait => wait == poll) && stuck.Log.Any(line => line.Contains("still says the session is ending after ten minutes", StringComparison.Ordinal)), "and Windows saying the session is ending for ten minutes on end is waited out, the agent then started");

        Driven goesOn = Drive([1, 1, ExitCodes.Clean], sessionEnding: () => false);
        h.Expect(goesOn.Runs == 3 && goesOn.Waits.SequenceEqual([ten, ten]), "a session that is not ending changes nothing");

        using var stopWhileEnding = new CancellationTokenSource();
        int endingRuns = 0;
        var endingLoop = new SupervisorLoop(
            _ =>
            {
                endingRuns++;
                return Task.FromResult(1);
            },
            (_, token) =>
            {
                stopWhileEnding.Cancel();
                return Task.FromCanceled(token);
            },
            _ => { },
            () => true);
        OperationCanceledException? escapedWhileEnding = Caught(() => endingLoop.RunAsync(stopWhileEnding.Token).GetAwaiter().GetResult());
        h.Expect(escapedWhileEnding is null && endingRuns == 0, "and a stop request while it waits ends the supervisor quietly, the agent never started into the end of a session");

        h.Section("a stop request ends the supervisor, whether it comes during a wait or while the agent runs");

        using var duringWait = new CancellationTokenSource();
        int stoppedRuns = 0;
        var stopping = new SupervisorLoop(
            _ =>
            {
                stoppedRuns++;
                return Task.FromResult(1);
            },
            (_, token) =>
            {
                duringWait.Cancel();
                return Task.FromCanceled(token);
            },
            _ => { });
        stopping.RunAsync(duringWait.Token).GetAwaiter().GetResult();
        h.Equal(stoppedRuns, 1, "a stop request during the wait ends the supervisor without another start (a sign-out, a shutdown)");

        using var whileRunning = new CancellationTokenSource();
        int runningRuns = 0;
        var interrupted = new SupervisorLoop(
            token =>
            {
                runningRuns++;
                whileRunning.Cancel();
                return Task.FromCanceled<int>(token);
            },
            (_, _) => Task.CompletedTask,
            _ => { });
        OperationCanceledException? escaped = Caught(() => interrupted.RunAsync(whileRunning.Token).GetAwaiter().GetResult());
        h.Expect(escaped is null && runningRuns == 1, "and one while the agent runs ends it quietly, not with an error");
    }

    private sealed record Driven(List<string> Log, List<TimeSpan> Waits, int Runs, Exception? Thrown);

    private static string Threw(Driven driven) => driven.Thrown is null ? "" : $" (it threw {driven.Thrown.GetType().Name})";

    private static OperationCanceledException? Caught(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (OperationCanceledException error)
        {
            return error;
        }
    }

    private static Driven Drive(int[] exits, Func<bool>? sessionEnding = null) => Drive(
        run =>
        {
            int exit = exits[Math.Min(run, exits.Length - 1)];
            return exit == Unstartable ? throw new AgentNotStartedException(new Win32Exception(2)) : Task.FromResult(exit);
        },
        sessionEnding);

    // The agent is a function of the run's number, from zero. Whatever the loop throws is caught and handed back, so a check names
    // what went wrong instead of the whole suite stopping on it.
    private static Driven Drive(Func<int, Task<int>> agent, Func<bool>? sessionEnding = null)
    {
        var log = new List<string>();
        var waits = new List<TimeSpan>();
        int runs = 0;

        // A supervisor that never stops would hang this test; it is stopped after twenty runs, or five thousand waits (one that
        // polls for ever), instead, and the counts then fail.
        using var enough = new CancellationTokenSource();
        var loop = new SupervisorLoop(
            _ =>
            {
                if (++runs >= 20)
                {
                    enough.Cancel();
                }

                return agent(runs - 1);
            },
            (delay, _) =>
            {
                waits.Add(delay);
                if (waits.Count < 5_000)
                {
                    return Task.CompletedTask;
                }

                enough.Cancel();
                return Task.FromCanceled(enough.Token);
            },
            log.Add,
            sessionEnding);
        try
        {
            loop.RunAsync(enough.Token).GetAwaiter().GetResult();
            return new Driven(log, waits, runs, null);
        }
        catch (Exception error) when (error is AgentNotStartedException or Win32Exception or FormatException or OperationCanceledException)
        {
            return new Driven(log, waits, runs, error);
        }
    }
}
