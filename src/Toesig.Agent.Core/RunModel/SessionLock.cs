namespace Toesig.Agent.Core.RunModel;

/// <summary>What became of an attempt to take a session lock.</summary>
public enum LockState
{
    /// <summary>This process holds it now, and must release it.</summary>
    Taken,

    /// <summary>A live process holds it.</summary>
    Held,

    /// <summary>
    /// The name could not be opened as a lock at all: something that is not a lock holds it, or Windows refused it. Answered as a
    /// held lock, with a log line of its own (ADR-0072 item 4, added after the fifth milestone's security review, M3).
    /// </summary>
    Unavailable,
}

/// <summary>
/// One attempt to take a session lock: the lock itself when it was taken, which the caller then releases and disposes; and when it
/// was unavailable, the kind of error that said so (never its message).
/// </summary>
public readonly record struct LockAttempt(LockState State, Mutex? Lock, string? Why);

/// <summary>Taking one of the session locks of <see cref="SessionLocks"/> (ADR-0072 item 4).</summary>
public static class SessionLock
{
    /// <summary>Opens the lock of this name and takes it without waiting. Nothing here throws for a name someone else holds.</summary>
    public static LockAttempt Take(string name)
    {
        Mutex mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, name);
        }
        catch (Exception error) when (error is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
            return new LockAttempt(LockState.Unavailable, null, error.GetType().Name);
        }

        if (!TryTake(mutex))
        {
            mutex.Dispose();
            return new LockAttempt(LockState.Held, null, null);
        }

        return new LockAttempt(LockState.Taken, mutex, null);
    }

    /// <summary>
    /// Takes the lock without waiting: true when this process now holds it, including when the process that held it before died
    /// holding it (Windows calls that abandoned, and hands it on); false when a live process holds it.
    /// </summary>
    public static bool TryTake(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }
}
