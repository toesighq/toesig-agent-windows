using System.Reflection;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.RunModel;

// The agent (ADR-0072): one per user session, held by its session-local lock. Another agent already holding it means this one
// exits with a code of its own, which the supervisor answers by trying again in a minute. Until the connection exists (W35-S2) the
// agent holds its lock and waits; a development build's test hooks can make it stop with a chosen code.
var log = new AgentLog(Path.Combine(DevelopmentHooks.LogDirectory ?? AgentLog.Folder, "agent.log"));
using var mutex = new Mutex(initiallyOwned: false, SessionLocks.Agent + DevelopmentHooks.LockSuffix);
if (!SessionLock.TryTake(mutex))
{
    log.Write("another agent holds this session's lock, so this one stops for the supervisor to try again later");
    return ExitCodes.LockHeld;
}

try
{
    string version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    log.Started(version);
    if (DevelopmentHooks.NextExitCode() is { } planted)
    {
        Thread.Sleep(DevelopmentHooks.Hold);
        log.Write($"stopping with the planted code {planted}");
        return planted;
    }

    // Nothing to do yet but hold the lock until the process is ended.
    using var ended = new ManualResetEventSlim();
    AppDomain.CurrentDomain.ProcessExit += (_, _) => ended.Set();
    ended.Wait();
    return ExitCodes.Clean;
}
finally
{
    mutex.ReleaseMutex();
}
