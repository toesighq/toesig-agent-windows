using Toesig.Agent.Core.Connection;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC3) Reconnect backoff with full jitter, as the macOS agent's: each delay drawn evenly from zero to min(cap, first times
/// 2^attempt), one second first and a minute at most, with no overflow however long the retrying lasts. The reset of the attempt
/// count by serverHello belongs to the connection, which is not built yet.
/// </summary>
internal static class BackoffTests
{
    public static void Run(Harness h)
    {
        h.Section("the ceiling doubles from a second to a minute, and stays there");

        var highest = new Backoff(random: () => 1.0);
        h.Equal(highest.Delay(0), TimeSpan.FromSeconds(1), "the first retry waits at most a second");
        h.Equal(highest.Delay(1), TimeSpan.FromSeconds(2), "the second at most two");
        h.Equal(highest.Delay(5), TimeSpan.FromSeconds(32), "the sixth at most thirty-two");
        h.Equal(highest.Delay(6), TimeSpan.FromMinutes(1), "the seventh reaches the cap of a minute");
        h.Equal(highest.Delay(10_000), TimeSpan.FromMinutes(1), "and a day of retrying stays at the cap, with no overflow");
        h.Equal(new Backoff(random: () => 0.0).Delay(8), TimeSpan.Zero, "the lowest draw is no wait at all");
        h.Equal(highest.Delay(-1), TimeSpan.Zero, "a negative attempt waits for nothing");
        h.Equal(new Backoff(first: TimeSpan.Zero, random: () => 1.0).Delay(10_000), TimeSpan.Zero, "a zero first delay stays zero however many attempts fail, never nothing times infinity");

        h.Section("full jitter, not a fixed interval with a little noise");

        var backoff = new Backoff();
        TimeSpan[] draws = [.. Enumerable.Range(0, 10_000).Select(_ => backoff.Delay(3))];
        h.Expect(draws.All(d => d >= TimeSpan.Zero && d <= TimeSpan.FromSeconds(8)), "every draw for the fourth retry lies between nothing and eight seconds");
        h.Expect(draws.Any(d => d < TimeSpan.FromSeconds(1)) && draws.Any(d => d > TimeSpan.FromSeconds(7)), "and they reach both ends, so forty computers that failed together do not retry together");
        double mean = draws.Average(d => d.TotalSeconds);
        h.Expect(mean is > 3.7 and < 4.3, $"their mean is half the ceiling, as an even spread's is ({mean:0.00} s)");
    }
}
