namespace Toesig.Agent.Core.Capture;

/// <summary>
/// The one thing that authorises capture (ADR-0006, CLAUDE.md section 8): a room membership the agent holds because a proctor admitted
/// this computer. Only the agent's own core can make one, from an admission (S7), so nothing outside it can start capture; and once
/// released it stays released, so a loop that still holds it captures nothing on its next tick, whether or not it was stopped.
/// </summary>
public sealed class HeldMembership
{
    private int _released;

    internal HeldMembership(Guid id) => Id = id;

    public Guid Id { get; }

    public bool IsActive => Volatile.Read(ref _released) == 0;

    /// <summary>Ends it, for good: capture under it stops at the next tick, and no configuration can start it again.</summary>
    public void Release() => Interlocked.Exchange(ref _released, 1);
}
