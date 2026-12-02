namespace Toesig.Agent.Core.RunModel;

/// <summary>Taking one of the session locks of <see cref="SessionLocks"/> (ADR-0072 item 4).</summary>
public static class SessionLock
{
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
