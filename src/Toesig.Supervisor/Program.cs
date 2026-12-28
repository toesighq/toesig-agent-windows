using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Update;

// The supervisor (ADR-0072 item 3): one per user session, held by its own session-local lock, so a second one stops cleanly and
// leaves the first in charge. A name held by something that is not a lock is tried again once a minute, saying so each time, until
// it is free. It starts the agent installed beside it, waits for it, and decides by SupervisorPolicy, a line in its log for every
// exit. After any exit it asks Windows whether the session is ending, and while it is, starts nothing, asking again until the session
// goes on (when the agent is started again) or ends, which ends the supervisor too; it keeps no window and never stops for the end
// of a session (ADR-0072 item 6). A crash is logged and ends it at once.
var log = new AgentLog(Path.Combine(DevelopmentHooks.LogDirectory ?? AgentLog.Folder, "supervisor.log"));
Crashes.Quietly(log, "the supervisor");
string name = SessionLocks.Supervisor + DevelopmentHooks.LockSuffix;
LockAttempt attempt = SessionLock.Take(name);
while (attempt.State == LockState.Unavailable)
{
    log.Write($"this session's supervisor lock could not be opened ({attempt.Why}): something else in the session holds its name; trying again in a minute");
    Thread.Sleep(DevelopmentHooks.Wait(SupervisorPolicy.LockRetryDelay));
    attempt = SessionLock.Take(name);
}

if (attempt.Lock is not { } mutex)
{
    log.Write("another supervisor is already running in this session, so this one stops");
    return ExitCodes.Clean;
}

using (mutex)
{
    try
    {
        string version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        log.Started(version);
        if (DevelopmentHooks.CrashIn("supervisor"))
        {
            throw new InvalidOperationException("a crash planted by the run model's test");
        }

        // The agent the pointer names (ADR-0085 decision 1), read before each start, or the folder's own; and a new version whose agent
        // keeps failing to start rolled back to the one before, and kept as failed so it is not installed again for a day (decision 7).
        string programs = AppContext.BaseDirectory;
        var rollback = new RollbackWatch();
        int? lastExit = null;
        var loop = new SupervisorLoop(
            async stop =>
            {
                (string agent, string? current) = DevelopmentHooks.AgentPath is { } planted ? (planted, null) : VersionPointer.Resolve(programs);

                // Only the start can fail as "not started": a failure while waiting on a running agent is not one.
                Process process;
                try
                {
                    // A version whose runtime cannot start exits, and counts towards its rollback, rather than holding a dialog of
                    // Windows' own on the student's screen.
                    var start = new ProcessStartInfo(agent) { UseShellExecute = false };
                    start.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";
                    LastAgent.NoDump(start.Environment);
                    foreach (string argument in LastAgent.Arguments(lastExit))
                    {
                        start.ArgumentList.Add(argument);
                    }

                    process = Process.Start(start) ?? throw new InvalidOperationException("no process was started");
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    // A version whose agent cannot even be started counts towards its rollback too.
                    if (rollback.NotStarted(current) && current is not null && Version.TryParse(current, out Version? broken))
                    {
                        _ = UpdateFailures.Remember(programs, broken, DateTimeOffset.UtcNow);
                        log.Write(VersionPointer.Back(programs) ? $"version {current} could not be started, so it was rolled back to the one before" : $"version {current} could not be started, and there was no version to roll back to");
                    }

                    throw new AgentNotStartedException(error);
                }

                using (process)
                {
                    await process.WaitForExitAsync(stop).ConfigureAwait(false);
                    lastExit = process.ExitCode;
                    if (rollback.Exited(current, process.ExitCode, DateTimeOffset.UtcNow) && current is not null && Version.TryParse(current, out Version? failed))
                    {
                        _ = UpdateFailures.Remember(programs, failed, DateTimeOffset.UtcNow);
                        log.Write(VersionPointer.Back(programs)
                            ? $"version {current} kept failing to start, so it was rolled back to the one before"
                            : $"version {current} kept failing to start, and there was no version to roll back to");
                    }

                    return process.ExitCode;
                }
            },
            (delay, stop) => Task.Delay(DevelopmentHooks.Wait(delay), stop),
            log.Write,
            EndOfSession.SessionIsEnding);

        // Waited on, not awaited: the lock belongs to this thread, and must be released by it.
        loop.RunAsync(CancellationToken.None).GetAwaiter().GetResult();
        return ExitCodes.Clean;
    }
    finally
    {
        mutex.ReleaseMutex();
    }
}
