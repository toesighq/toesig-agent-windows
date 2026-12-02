using System.ComponentModel;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC6) The supervisor's rules (ADR-0072 items 3 and 4), driven without processes or real time: a non-zero exit is
/// restarted after ten seconds and a clean one is not; an agent that found its lock held, or that could not be started at all, is
/// tried again once a minute with a log line each time; a stop request ends the supervisor. The executables, their manifests and a
/// run on this computer are in <see cref="RunModelTests"/>.
/// </summary>
internal static class SupervisionTests
{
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
        h.Expect(SessionLocks.Agent.StartsWith(@"Local\", StringComparison.Ordinal) && SessionLocks.Supervisor.StartsWith(@"Local\", StringComparison.Ordinal) && SessionLocks.Agent != SessionLocks.Supervisor, "each has its own lock, in the user's own session");

        h.Section("the loop: run, decide, wait, run again, until a clean stop or a stop request");

        (List<string> crashThenClean, List<TimeSpan> waits1, int runs1) = Drive([1, 1, ExitCodes.Clean]);
        h.Expect(runs1 == 3 && waits1.SequenceEqual([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)]), "two crashes are each restarted after ten seconds, and the clean stop after them ends it");
        h.Expect(crashThenClean.Count == 3 && crashThenClean[^1].Contains("stopped cleanly", StringComparison.Ordinal), "with a log line for every exit");

        (List<string> lockLog, List<TimeSpan> waits2, int runs2) = Drive([ExitCodes.LockHeld, ExitCodes.LockHeld, ExitCodes.Clean]);
        h.Expect(runs2 == 3 && waits2.SequenceEqual([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)]), "a held lock is retried once a minute");
        h.Expect(lockLog.Take(2).All(line => line.Contains("lock", StringComparison.Ordinal)), "and each retry is in the log, so a lock someone else holds is seen there");

        (_, List<TimeSpan> waits3, int runs3) = Drive([ExitCodes.Clean]);
        h.Expect(runs3 == 1 && waits3.Count == 0, "a clean first exit is the end: nothing restarted, no wait");

        h.Section("an agent that cannot be started: tried again in a minute, never the end of the supervisor (added 2026-12-02)");

        SupervisorDecision missing = SupervisorPolicy.AfterStartFailure(new Win32Exception(2));
        h.Expect(missing.Restart && missing.After == TimeSpan.FromMinutes(1), "an agent that could not be started is tried again after a minute");
        h.Expect(missing.Why.Contains("could not be started (Windows error 2)", StringComparison.Ordinal), "and the log line gives Windows' error number");
        SupervisorDecision named = SupervisorPolicy.AfterStartFailure(new InvalidOperationException(@"C:\Users\someone\AppData\Local\Programs\Toesig"));
        h.Expect(named.Restart && named.Why.Contains(nameof(InvalidOperationException), StringComparison.Ordinal) && !named.Why.Contains("someone", StringComparison.Ordinal), "never the message, which can name the path and so the user's account");

        (List<string> startLog, List<TimeSpan> waits4, int runs4) = Drive([Unstartable, Unstartable, ExitCodes.Clean]);
        h.Expect(runs4 == 3 && waits4.SequenceEqual([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)]), "an agent that cannot be started is tried again once a minute, and runs once it can");
        h.Expect(startLog.Count == 3 && startLog.Take(2).All(line => line.Contains("could not be started (Windows error 2)", StringComparison.Ordinal)), "with a line in the log for each attempt");

        (List<string> faultLog, List<TimeSpan> waits5, int runs5) = Drive(run => run == 0 ? Task.FromException<int>(new InvalidOperationException("no process")) : Task.FromResult(ExitCodes.Clean));
        h.Expect(runs5 == 2 && waits5.SequenceEqual([TimeSpan.FromMinutes(1)]) && faultLog[0].Contains(nameof(InvalidOperationException), StringComparison.Ordinal), "and so is a start that fails later, as a failed task");

        Exception? bug = null;
        try
        {
            Drive(_ => throw new FormatException("a fault of the supervisor's own"));
        }
        catch (FormatException thrown)
        {
            bug = thrown;
        }

        h.Expect(bug is not null, "a fault in the supervisor itself is not taken for a failed start and retried for ever");

        using var stop = new CancellationTokenSource();
        int stoppedRuns = 0;
        var stopping = new SupervisorLoop(
            _ =>
            {
                stoppedRuns++;
                return Task.FromResult(1);
            },
            (_, token) =>
            {
                stop.Cancel();
                return Task.FromCanceled(token);
            },
            _ => { });
        stopping.RunAsync(stop.Token).GetAwaiter().GetResult();
        h.Equal(stoppedRuns, 1, "a stop request during the wait ends the supervisor without another start (a sign-out, a shutdown)");
    }

    // An exit code no agent returns, standing in these tests for an agent Windows could not start at all (error 2: no such file).
    private const int Unstartable = int.MinValue;

    private static (List<string> Log, List<TimeSpan> Waits, int Runs) Drive(int[] exits) => Drive(run =>
    {
        int exit = exits[Math.Min(run, exits.Length - 1)];
        return exit == Unstartable ? throw new Win32Exception(2) : Task.FromResult(exit);
    });

    // The agent is a function of the run's number, from zero.
    private static (List<string> Log, List<TimeSpan> Waits, int Runs) Drive(Func<int, Task<int>> agent)
    {
        var log = new List<string>();
        var waits = new List<TimeSpan>();
        int runs = 0;

        // A supervisor that never stops would hang this test; it is stopped after twenty runs instead, and the counts then fail.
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
                return Task.CompletedTask;
            },
            log.Add);
        loop.RunAsync(enough.Token).GetAwaiter().GetResult();
        return (log, waits, runs);
    }
}
