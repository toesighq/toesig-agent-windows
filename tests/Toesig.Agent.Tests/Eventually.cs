using System.Diagnostics;

namespace Toesig.Agent.Tests;

/// <summary>
/// Waits in real time for something another thread does, five seconds at most, so a test that needs the agent or a relay inside the
/// test to have got somewhere first says what it waits for and never sleeps a guessed time.
/// </summary>
internal static class Eventually
{
    /// <summary>Whether <paramref name="count"/> reaches <paramref name="wanted"/> within five seconds.</summary>
    public static bool Reaches(Func<long> count, long wanted)
    {
        var waiting = Stopwatch.StartNew();
        while (count() < wanted)
        {
            if (waiting.Elapsed > TimeSpan.FromSeconds(5))
            {
                return false;
            }

            Thread.Sleep(2);
        }

        return true;
    }

    /// <summary>Whether <paramref name="count"/> reaches <paramref name="wanted"/> within <paramref name="limit"/>, asked every 50 ms: for something slow to start, as another program's window.</summary>
    public static bool Reaches(Func<long> count, long wanted, TimeSpan limit)
    {
        var waiting = Stopwatch.StartNew();
        while (count() < wanted)
        {
            if (waiting.Elapsed > limit)
            {
                return false;
            }

            Thread.Sleep(50);
        }

        return true;
    }
}
