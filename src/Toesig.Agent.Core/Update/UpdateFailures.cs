using System.Globalization;

namespace Toesig.Agent.Core.Update;

/// <summary>
/// The versions that failed, kept beside the pointer as "version time" lines (ADR-0085 decision 7, as amended): written by the updater for a
/// build it refused or that failed, and by the supervisor for one it rolled back, so no agent tries the same build again for a day.
/// </summary>
public static class UpdateFailures
{
    private const long Largest = 16 * 1024;

    private static string FileIn(string programs) => Path.Combine(programs, "failed");

    /// <summary>When <paramref name="version"/> last failed, or null.</summary>
    public static DateTimeOffset? FailedAt(string programs, Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        string file = FileIn(programs);
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > Largest)
            {
                return null;
            }

            foreach (string line in File.ReadAllLines(file))
            {
                string[] parts = line.Split(' ');
                if (parts.Length == 2 && parts[0] == version.ToString(3) && DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at))
                {
                    return at;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Unreadable, nothing is known to have failed.
        }

        return null;
    }

    /// <summary>Keeps that <paramref name="version"/> failed at <paramref name="at"/>; false when it could not be kept.</summary>
    public static bool Remember(string programs, Version version, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(version);
        string file = FileIn(programs);
        try
        {
            Directory.CreateDirectory(programs);
            string[] kept = File.Exists(file) && new FileInfo(file).Length <= Largest ? File.ReadAllLines(file) : [];
            string[] lines = [.. kept.Where(line => !line.StartsWith(version.ToString(3) + " ", StringComparison.Ordinal)).TakeLast(20), $"{version.ToString(3)} {at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)}"];
            string written = file + ".new-" + Guid.NewGuid().ToString("N");
            File.WriteAllLines(written, lines);
            File.Move(written, file, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// The supervisor's rollback (ADR-0085 decision 7): a version made current whose agent fails to start (ends with a crash's code) three times
/// within two minutes of being started is rolled back to the version before. An exit the supervisor expects (stopped cleanly, the lock held,
/// the session ending, no configuration, an update) is never counted.
/// </summary>
public sealed class RollbackWatch
{
    /// <summary>The window the failures fall in.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    /// <summary>How many failures in the window roll back.</summary>
    public const int Failures = 3;

    private readonly List<DateTimeOffset> _failures = [];
    private string? _version;
    private int _notStarted;

    /// <summary>
    /// Whether a version's agent that could not be started at all calls for a rollback: three times in a row, however far apart, since the
    /// supervisor waits a minute between such tries and three never fall in the window.
    /// </summary>
    public bool NotStarted(string? version)
    {
        if (version != _version)
        {
            _version = version;
            _failures.Clear();
            _notStarted = 0;
        }

        if (version is null || ++_notStarted < Failures)
        {
            return false;
        }

        _notStarted = 0;
        return true;
    }

    /// <summary>Whether the agent of <paramref name="version"/> exiting with <paramref name="exitCode"/> at <paramref name="at"/> calls for a rollback.</summary>
    public bool Exited(string? version, int exitCode, DateTimeOffset at)
    {
        if (version != _version)
        {
            _version = version;
            _failures.Clear();
        }

        // It started, so the run of starts that failed is over.
        _notStarted = 0;
        if (version is null || exitCode is RunModel.ExitCodes.Clean or RunModel.ExitCodes.LockHeld or RunModel.ExitCodes.SessionEnded or RunModel.ExitCodes.NotConfigured or RunModel.ExitCodes.Updated)
        {
            return false;
        }

        _failures.Add(at);
        _failures.RemoveAll(failed => at - failed > Window);
        if (_failures.Count < Failures)
        {
            return false;
        }

        _failures.Clear();
        return true;
    }
}
