namespace Toesig.Agent.Core.Video;

/// <summary>
/// Whether this computer's hardware encoder opens, asked once at the agent's start (ADR-0089 decision 7) with two guards on a graphics
/// driver's code; and, since W57, whether Windows' own encoder makes the sound of an exam, under the same two guards. It is waited for at most the patience given, so a driver that hangs never keeps the agent from its link. And it is
/// remembered as begun, in a marker file naming the agent's version, until it ends: a driver that crashed the agent while it was asked
/// leaves the marker behind, and the next start does not ask again, which would crash it again and leave the computer unsupervised for good
/// (the senior review of W35-S12). A new version asks again. Live video is then simply not offered, and stills carry on.
/// </summary>
public static class EncoderCheck
{
    /// <summary>What a start says when the last check of this version never ended.</summary>
    public const string NotAskedAgain = $"{Hardware} {Stopped}";

    private const string Hardware = "the hardware encoder";
    private const string Stopped = "stopped the agent when it was last asked, so this version does not ask it again";

    /// <summary>
    /// <paramref name="check"/>'s answer (null when an encoder opened, else why not), or why it was not asked or did not answer in time,
    /// naming <paramref name="encoder"/>.
    /// </summary>
    public static string? Run(Func<string?> check, string marker, string version, TimeSpan patience, string encoder = Hardware)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(encoder);
        if (Read(marker) == version)
        {
            return $"{encoder} {Stopped}";
        }

        // Without the marker the check is still asked: a computer whose folder cannot be written loses only the guard.
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, version);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
        }

        Task<string?> asking = Task.Run(check);
        string? why;
        try
        {
            why = asking.Wait(patience) ? asking.Result : $"{encoder} did not answer in time at the start";
        }
        catch (AggregateException problem)
        {
            why = $"{encoder} check failed ({problem.InnerException?.GetType().Name ?? "unknown"})";
        }

        // Ended, whatever it answered: the marker goes. A check still running keeps it until it ends, so one that never ends is not asked
        // again either.
        _ = asking.ContinueWith(_ => Remove(marker), TaskScheduler.Default);
        return why;
    }

    private static string? Read(string marker)
    {
        try
        {
            return File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Remove(string marker)
    {
        try
        {
            File.Delete(marker);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
        }
    }
}
