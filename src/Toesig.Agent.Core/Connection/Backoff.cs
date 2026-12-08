namespace Toesig.Agent.Core.Connection;

/// <summary>
/// Reconnect backoff (W35-S4-AC3, as W2-S4-AC2): full jitter, a delay drawn evenly between zero and min(cap, base times 2^attempt),
/// as the macOS agent draws it, base one second and cap one minute. Not a fixed interval with a little noise: forty computers
/// reconnecting the moment the power comes back would meet again on every retry, each collision lining them up for the next; full
/// jitter spreads them on the first retry and keeps them spread. The attempt count is the connection's, reset once the relay has
/// acknowledged a beat (ADR-0080), so a relay that greets and then drops the connection does not reset it.
/// </summary>
public sealed class Backoff
{
    // A power of two past this is far beyond any cap, and computing it is how arithmetic overflows after a day of retrying; the link's
    // attempt count stops here too, since no further count changes a delay.
    internal const int MaximumExponent = 32;

    private readonly Func<double> _random;

    /// <param name="random">Uniform in [0, 1); the tests pass their own to see the bounds.</param>
    public Backoff(TimeSpan? first = null, TimeSpan? cap = null, Func<double>? random = null)
    {
        First = first ?? TimeSpan.FromSeconds(1);
        Cap = cap ?? TimeSpan.FromMinutes(1);
        _random = random ?? Random.Shared.NextDouble;
    }

    /// <summary>The ceiling of the first retry's delay.</summary>
    public TimeSpan First { get; }

    /// <summary>No delay is longer than this, however many attempts have failed.</summary>
    public TimeSpan Cap { get; }

    /// <summary>The delay before retry number <paramref name="attempt"/>, counting from zero; none for a negative attempt.</summary>
    public TimeSpan Delay(int attempt)
    {
        if (attempt < 0)
        {
            return TimeSpan.Zero;
        }

        double exponential = First.TotalSeconds * Math.Pow(2, Math.Min(attempt, MaximumExponent));
        double ceiling = Math.Max(0, Math.Min(Cap.TotalSeconds, exponential));
        return TimeSpan.FromSeconds(_random() * ceiling);
    }
}
