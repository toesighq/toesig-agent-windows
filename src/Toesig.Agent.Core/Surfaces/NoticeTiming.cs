namespace Toesig.Agent.Core.Surfaces;

/// <summary>
/// How long a notice to the student stays on the screen (W52-S15-AC2), as the Mac's <c>NoticeTiming</c> (W46-S8-AC1): by its words, at two
/// and a half a second (slower than a person reads, since these are read over a child's shoulder), never under twelve seconds (the Mac's
/// eight went by unnoticed at the Windows sitting, O34, W60-S5-AC6) and never over two minutes, because the notice takes no click and cannot be closed, so it must not stay for ever either.
/// </summary>
public static class NoticeTiming
{
    /// <summary>The shortest a notice stays.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromSeconds(12);

    /// <summary>The longest a notice stays.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(120);

    /// <summary>The words a second a notice is given to be read at.</summary>
    public const double WordsPerSecond = 2.5;

    /// <summary>How long the notice headed <paramref name="title"/> and saying <paramref name="detail"/> stays on the screen.</summary>
    public static TimeSpan OnScreen(string title, string detail)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(detail);
        int words = $"{title} {detail}".Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        double seconds = Math.Clamp(words / WordsPerSecond, Shortest.TotalSeconds, Longest.TotalSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}
