using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.RunModel;

// The supervisor (ADR-0072 item 3): one per user session, held by its own session-local lock, so a second one stops cleanly and
// leaves the first in charge. A name held by something that is not a lock is tried again once a minute, saying so each time, until
// it is free. It starts the agent installed beside it, waits for it, and decides by SupervisorPolicy, a line in its log for every
// exit, asking Windows before every start whether the session is ending; Windows' notice that it is, confirmed, stops it (ADR-0072
// item 6). A crash is logged and ends it at once.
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
        using var endOfSession = new EndOfSession("supervisor", log.Write);
        string version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        log.Started(version);
        if (DevelopmentHooks.CrashIn("supervisor"))
        {
            throw new InvalidOperationException("a crash planted by the run model's test");
        }

        string agent = DevelopmentHooks.AgentPath ?? Path.Combine(AppContext.BaseDirectory, "Toesig.Agent.exe");
        var loop = new SupervisorLoop(
            async stop =>
            {
                // Only the start can fail as "not started": a failure while waiting on a running agent is not one.
                Process process;
                try
                {
                    process = Process.Start(new ProcessStartInfo(agent) { UseShellExecute = false })
                        ?? throw new InvalidOperationException("no process was started");
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    throw new AgentNotStartedException(error);
                }

                using (process)
                {
                    await process.WaitForExitAsync(stop).ConfigureAwait(false);
                    return process.ExitCode;
                }
            },
            (delay, stop) => Task.Delay(DevelopmentHooks.Wait(delay), stop),
            log.Write,
            EndOfSession.SessionIsEnding);

        // Waited on, not awaited: the lock belongs to this thread, and must be released by it.
        loop.RunAsync(endOfSession.Ending).GetAwaiter().GetResult();
        if (endOfSession.Ending.IsCancellationRequested)
        {
            log.Write("the session is ending, so the supervisor stops");
        }

        return ExitCodes.Clean;
    }
    finally
    {
        mutex.ReleaseMutex();
    }
}
