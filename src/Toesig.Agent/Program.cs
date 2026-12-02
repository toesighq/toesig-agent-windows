using System.Reflection;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.RunModel;

// The agent (ADR-0072): one per user session, held by its session-local lock. Another agent already holding it, or something that is
// not a lock holding its name, means this one exits with a code of its own, which the supervisor answers by trying again in a minute.
// A crash is logged and ends the process at once. Until the connection exists (W35-S2) the agent holds its lock and waits; a
// development build's test hooks can make it stop with a chosen code, or crash.
var log = new AgentLog(Path.Combine(DevelopmentHooks.LogDirectory ?? AgentLog.Folder, "agent.log"));
Crashes.Quietly(log, "the agent");
LockAttempt attempt = SessionLock.Take(SessionLocks.Agent + DevelopmentHooks.LockSuffix);
if (attempt.Lock is not { } mutex)
{
    log.Write(attempt.State == LockState.Held
        ? "another agent holds this session's lock, so this one stops for the supervisor to try again later"
        : $"this session's lock could not be opened ({attempt.Why}): something else in the session holds its name, so this one stops for the supervisor to try again later");
    return ExitCodes.LockHeld;
}

using (mutex)
{
    try
    {
        string version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        log.Started(version);
        if (DevelopmentHooks.CrashIn("agent"))
        {
            throw new InvalidOperationException("a crash planted by the run model's test");
        }

        if (DevelopmentHooks.NextExitCode() is { } planted)
        {
            DevelopmentHooks.WaitForRelease();
            log.Write($"stopping with the planted code {planted}");
            return planted;
        }

        // Nothing ends this wait yet. Sign-out and shutdown handling (W35-S4-AC9) will end it and stop the agent cleanly; until then
        // Windows ends the process, its lock is left abandoned, and the next agent takes it over (RunModelTests).
        using var stop = new ManualResetEventSlim();
        stop.Wait();
        return ExitCodes.Clean;
    }
    finally
    {
        mutex.ReleaseMutex();
    }
}
