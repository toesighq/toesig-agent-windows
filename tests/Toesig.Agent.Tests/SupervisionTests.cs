using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC6) The supervisor's rules (ADR-0072 items 3 and 4), driven without processes or real time: a non-zero exit is
/// restarted after ten seconds and a clean one is not; an agent that found its lock held is tried again once a minute with a log
/// line each time; a stop request ends the supervisor. The executables, their manifests and a run on this machine are the rest of the
/// criterion, still to come.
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

    private static (List<string> Log, List<TimeSpan> Waits, int Runs) Drive(int[] exits)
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

                return Task.FromResult(exits[Math.Min(runs - 1, exits.Length - 1)]);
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
