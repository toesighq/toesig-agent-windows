using System.Globalization;

namespace Toesig.Agent.Core.Update;

/// <summary>What one update check came to.</summary>
public enum UpdateOutcome
{
    /// <summary>The feed could not be read; tried again at the next check.</summary>
    FeedUnavailable,

    /// <summary>The feed offers no build.</summary>
    NoneOffered,

    /// <summary>The build offered is this one, or older (never downgraded).</summary>
    Current,

    /// <summary>The build offered failed within the last day, so it is not tried again yet.</summary>
    CoolingOff,

    /// <summary>A membership is active, so nothing is changed now.</summary>
    Deferred,

    /// <summary>The build was refused: its hash, its package or its signature was not as it must be. Never installed.</summary>
    Refused,

    /// <summary>The build could not be downloaded, unpacked or checked, or did not pass its health check, so the current version stays.</summary>
    Failed,

    /// <summary>The build is now current, and the agent waits for the membership to end to restart into it.</summary>
    RestartPending,

    /// <summary>The build is now current, and the agent restarts into it.</summary>
    Restarted,
}

/// <summary>What the updater does outside itself, given so the tests can stand in for every part.</summary>
public interface IUpdateSteps
{
    /// <summary>This agent's own version.</summary>
    Version Running { get; }

    /// <summary>Whether a membership is active now, asked of the live state.</summary>
    bool InMembership();

    /// <summary>The feed's answer: false when it could not be read; the release offered, or none.</summary>
    Task<(bool Read, OfferedRelease? Release)> FeedAsync();

    /// <summary>Downloads the release to <paramref name="path"/>: null when it did, else why not.</summary>
    Task<string?> DownloadAsync(OfferedRelease release, string path);

    /// <summary>Whether every program and library in <paramref name="folder"/> is signed as a Toesig release must be: null when it is, else why not.</summary>
    string? Signature(string folder, Version version);

    /// <summary>Whether the agent in <paramref name="folder"/> runs and says it is <paramref name="version"/>.</summary>
    Task<bool> HealthyAsync(string folder, Version version);

    /// <summary>Ends this agent so the supervisor starts the current version.</summary>
    void Restart();
}

/// <summary>
/// The Windows agent's updates (W35-S15, ADR-0085, as the macOS agent's Updater): the feed asked on its own schedule, the build offered
/// downloaded, its SHA-256 checked against the feed's, its package unpacked into a fresh folder only if it holds nothing else, every
/// program and library's signature checked, the agent in it run to say its version, and only then moved into its version's place, the
/// pointer changed and the agent restarted into it. A membership is asked of the live state before the download, before the pointer changes
/// and before the restart: nothing changes during one, and a restart waits for it to end. A build refused or failed is never installed, is
/// said, and is not tried again for a day; the failures are kept beside the pointer, so a restarted agent (or one rolled back) knows them
/// too. Never a downgrade, and whatever a check meets, it ends as an outcome, never an exception.
/// </summary>
public sealed class Updater(IUpdateSteps steps, string programs, string workspace, TimeProvider time, Action<string> log)
{
    /// <summary>The first check after the agent starts.</summary>
    public static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(5);

    /// <summary>The checks after it.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>How long a build that failed is not tried again.</summary>
    public static readonly TimeSpan CoolOff = TimeSpan.FromDays(1);

    private int _checking;
    private bool _restartPending;

    /// <summary>One check, start to end; one at a time.</summary>
    public async Task<UpdateOutcome> CheckAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return UpdateOutcome.Deferred;
        }

        try
        {
            return await Check().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The agent is stopping: nothing is failed for it, and the next agent checks again.
            return UpdateOutcome.Deferred;
        }
#pragma warning disable CA1031 // Whatever a check meets outside its own handling (a membership asked that cannot be answered, a restart refused), it ends as an outcome, said, and the next check tries again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            log($"an update check ended early ({error.GetType().Name}); the next check tries again");
            return UpdateOutcome.Failed;
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }
    }

    // A version as the feed writes it, three numbers, so a version read with two parts never compares as older than itself.
    private static Version Three(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

    private async Task<UpdateOutcome> Check()
    {
        if (_restartPending)
        {
            return RestartIfFree();
        }

        bool read;
        OfferedRelease? release;
        try
        {
            (read, release) = await steps.FeedAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A feed that could not be asked, however, is asked again at the next check.
        catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
        {
            (read, release) = (false, null);
        }

        if (!read)
        {
            log("the release feed could not be read; it is asked again at the next check");
            return UpdateOutcome.FeedUnavailable;
        }

        if (release is null)
        {
            return UpdateOutcome.NoneOffered;
        }

        Version offered = Three(release.Version);
        if (offered <= Three(steps.Running))
        {
            return UpdateOutcome.Current;
        }

        if (FailedAt(offered) is { } failedAt && time.GetUtcNow() - failedAt is var age && age >= TimeSpan.Zero && age < CoolOff)
        {
            return UpdateOutcome.CoolingOff;
        }

        if (steps.InMembership())
        {
            return UpdateOutcome.Deferred;
        }

        string zip = Path.Combine(workspace, Guid.NewGuid().ToString("N") + ".zip");
        string folder = Path.Combine(VersionPointer.VersionsOf(programs), offered.ToString(3));
        string fresh = folder + ".new-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(workspace);
            if (await steps.DownloadAsync(release, zip).ConfigureAwait(false) is { } notDownloaded)
            {
                return Fail(offered, UpdateOutcome.Failed, $"version {offered} could not be downloaded ({notDownloaded})");
            }

            if (!ReleasePackage.Matches(zip, release.Sha256))
            {
                return Fail(offered, UpdateOutcome.Refused, $"version {offered} was refused: its SHA-256 is not the feed's");
            }

            // Unpacked into a fresh folder and checked there, so nothing left by an earlier try is ever trusted or in the way.
            if (ReleasePackage.Unpack(zip, fresh) is { } badPackage)
            {
                return Fail(offered, UpdateOutcome.Refused, $"version {offered} was refused: {badPackage}");
            }

            if (steps.Signature(fresh, offered) is { } unsigned)
            {
                return Fail(offered, UpdateOutcome.Refused, $"version {offered} was refused: {unsigned}");
            }

            if (!await steps.HealthyAsync(fresh, offered).ConfigureAwait(false))
            {
                return Fail(offered, UpdateOutcome.Failed, $"version {offered} did not pass its health check, so the current version stays");
            }

            if (steps.InMembership())
            {
                return UpdateOutcome.Deferred;
            }

            // The version this agent is not (the offer is newer), so its place is free to take, whatever an earlier try left there.
            ReleasePackage.RemoveQuietly(folder);
            Directory.Move(fresh, folder);
            VersionPointer.Point(programs, offered.ToString(3));
            log($"version {offered} is now current");
            _restartPending = true;
        }
#pragma warning disable CA1031 // Whatever a check meets after the feed (a network fault, a signature check that throws, a health check that cannot start), the current version stays, it is said, and the build waits a day.
        catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return Fail(offered, UpdateOutcome.Failed, $"version {offered} could not be installed ({error.GetType().Name})");
        }
        finally
        {
            ReleasePackage.RemoveQuietly(fresh);
            try
            {
                File.Delete(zip);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A download left behind is removed by the next check's workspace, or the uninstaller.
            }
        }

        // Made current: the restart, outside the failure's handling, so a membership asked or a restart refused never marks a good build failed.
        return RestartIfFree();
    }

    private UpdateOutcome RestartIfFree()
    {
        if (steps.InMembership())
        {
            return UpdateOutcome.RestartPending;
        }

        log("restarting into the current version");
        steps.Restart();
        _restartPending = false;
        return UpdateOutcome.Restarted;
    }

    private UpdateOutcome Fail(Version version, UpdateOutcome outcome, string said)
    {
        log(said);
        Remember(version, time.GetUtcNow());
        return outcome;
    }

    // The failures, kept beside the pointer as "version time" lines, so a restarted or rolled-back agent does not try the same build again.
    private string FailuresFile => Path.Combine(programs, "failed");

    private DateTimeOffset? FailedAt(Version version)
    {
        try
        {
            if (!File.Exists(FailuresFile) || new FileInfo(FailuresFile).Length > 16 * 1024)
            {
                return null;
            }

            foreach (string line in File.ReadAllLines(FailuresFile))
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

    private void Remember(Version version, DateTimeOffset at)
    {
        try
        {
            Directory.CreateDirectory(programs);
            string[] kept = File.Exists(FailuresFile) && new FileInfo(FailuresFile).Length <= 16 * 1024 ? File.ReadAllLines(FailuresFile) : [];
            string[] lines = [.. kept.Where(line => !line.StartsWith(version.ToString(3) + " ", StringComparison.Ordinal)).TakeLast(20), $"{version.ToString(3)} {at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)}"];
            string written = FailuresFile + ".new-" + Guid.NewGuid().ToString("N");
            File.WriteAllLines(written, lines);
            File.Move(written, FailuresFile, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log("a failed version could not be kept, so it may be tried again sooner than a day");
        }
    }
}
