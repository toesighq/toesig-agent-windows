using System.Diagnostics;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.RunModel;

// The supervisor (ADR-0072 item 3): one per user session, held by its own session-local lock, so a second one stops cleanly and
// leaves the first in charge. It starts the agent installed beside it, waits for it, and decides by SupervisorPolicy, a line in its
// log for every exit.
var log = new AgentLog(Path.Combine(DevelopmentHooks.LogDirectory ?? AgentLog.Folder, "supervisor.log"));
using var mutex = new Mutex(initiallyOwned: false, SessionLocks.Supervisor + DevelopmentHooks.LockSuffix);
if (!SessionLock.TryTake(mutex))
{
    log.Write("another supervisor is already running in this session, so this one stops");
    return ExitCodes.Clean;
}

try
{
    string agent = DevelopmentHooks.AgentPath ?? Path.Combine(AppContext.BaseDirectory, "Toesig.Agent.exe");
    log.Write("started");
    var loop = new SupervisorLoop(
        async stop =>
        {
            using Process process = Process.Start(new ProcessStartInfo(agent) { UseShellExecute = false })
                ?? throw new InvalidOperationException("the agent did not start");
            await process.WaitForExitAsync(stop).ConfigureAwait(false);
            return process.ExitCode;
        },
        (delay, stop) => Task.Delay(DevelopmentHooks.Wait(delay), stop),
        log.Write);
    // Waited on, not awaited: the lock belongs to this thread, and must be released by it.
    loop.RunAsync(CancellationToken.None).GetAwaiter().GetResult();
    return ExitCodes.Clean;
}
finally
{
    mutex.ReleaseMutex();
}
