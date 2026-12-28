using System.Text.Json;
using System.Text.Json.Serialization;
using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Core.Configuration;

/// <summary>
/// The launch configuration kept per user (ADR-0076): the configuration's values and a version, and nothing else, so it holds no
/// credential, no device id, no consent and no progress. Read back through the same validation that built it, so a file naming
/// what this build refuses is refused too, and never trusted further than that: whoever controls the computer can edit it. The agent's
/// file always names its school; setup keeps what the installer gave it, which may name none (W50-S8, D149), in a record of its own
/// beside it, in the same form, so the file the agent reads at its start is never one without a school.
/// </summary>
public static class LaunchConfigurationFile
{
    private const int CurrentVersion = 1;

    // Far larger than any real configuration; a bigger file is refused, so a hostile one cannot exhaust memory.
    private const int MaximumBytes = 16 * 1024;

    private const string TemporaryPrefix = ".launch-";

    // A write takes milliseconds; a temporary file this old belongs to a write that will never finish.
    private static readonly TimeSpan _staleAfter = TimeSpan.FromMinutes(10);

    /// <summary>Where the agent keeps it: %LOCALAPPDATA%\Toesig\launch.json for the user it runs as.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig", "launch.json");

    /// <summary>Where setup keeps what the installer gave it: setup.json, beside the agent's configuration at <paramref name="launchPath"/>.</summary>
    public static string SetupPathBeside(string launchPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(launchPath))!, "setup.json");

    /// <summary>
    /// Writes the file atomically: a uniquely named temporary file beside it, flushed to disk, then moved over it, and removed if
    /// anything fails. A temporary file an earlier write left behind (the computer lost power between the two steps) is swept away
    /// first, once it is old enough that no write can still be using it.
    /// </summary>
    /// <remarks>
    /// The agent's file: a configuration that names no school is refused, before anything is written, since the agent reads this file at
    /// its start and runs only for a school (W50-S8-AC2). Setup keeps one naming none with <see cref="WriteForSetup"/>.
    /// </remarks>
    public static void Write(string path, LaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.NamedTenant is null)
        {
            throw new ArgumentException("the agent's launch configuration always names its school: setup keeps one naming none in its own record", nameof(configuration));
        }

        Keep(path, configuration);
    }

    /// <summary>
    /// Writes the agent's file as <see cref="Write"/> does, and returns what undoes it: the file that was there before written back in the
    /// same way, or the new one taken away where there was none. For an enrolment whose credential then cannot be kept, so a computer set up
    /// for one school is never left with its old credential and a configuration naming another (the security review of W50, S3).
    /// </summary>
    public static Action WriteUndoably(string path, LaunchConfiguration configuration)
    {
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        Write(path, configuration);
        return PutBack(path, before);
    }

    /// <summary>
    /// Writes setup's record of a server it found by its school's short name (W61-S10), with the name, and returns what puts back the record
    /// that was there before, or takes the new one away where there was none: a code refused leaves nothing behind.
    /// </summary>
    public static Action WriteFoundUndoably(string path, LaunchConfiguration configuration, string school)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!ServerCard.IsFor(school, configuration))
        {
            throw new ArgumentException("a server found by its school's short name is at the one address that the name makes", nameof(configuration));
        }

        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        Keep(path, configuration, school);
        return PutBack(path, before);
    }

    private static Action PutBack(string path, byte[]? before) =>
        () =>
        {
            if (before is null)
            {
                File.Delete(path);
                return;
            }

            string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            string temporary = Path.Combine(directory, $"{TemporaryPrefix}{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(before);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        };

    /// <summary>Writes setup's record of what the installer gave it, as <see cref="Write"/> writes the agent's, naming a school or none.</summary>
    public static void WriteForSetup(string path, LaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Keep(path, configuration);
    }

    private static void Keep(string path, LaunchConfiguration configuration, string? school = null)
    {
        var record = new LaunchFile(
            CurrentVersion,
            configuration.Server.AbsoluteUri,
            configuration.Relay.AbsoluteUri,
            configuration.NamedTenant?.ToString("D"),
            [.. configuration.Pins],
            configuration.TrustAnchor,
            school);
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        SweepStale(directory);
        string temporary = Path.Combine(directory, $"{TemporaryPrefix}{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, record, LaunchFileContext.Default.LaunchFile);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// Reads and validates the agent's file, or says why it cannot be used: one that names no school is refused. Never throws: a hostile
    /// file is a refusal, not a crash.
    /// </summary>
    public static LaunchConfigurationResult Read(string path) => Read(path, LaunchConfiguration.Create);

    /// <summary>
    /// Reads setup's record as <see cref="Read"/> reads the agent's file, a record naming no school included. One that says a school's short
    /// name (W61-S10) must have the one address that the name makes: a record that says another was changed, and is refused.
    /// </summary>
    public static LaunchConfigurationResult ReadForSetup(string path) => Read(path, LaunchConfiguration.CreateForSetup);

    private static LaunchConfigurationResult Read(string path, Func<string?, string?, string?, IReadOnlyList<string?>?, string?, LaunchConfigurationResult> validate)
    {
        LaunchFile? record;
        try
        {
            if (!File.Exists(path))
            {
                return new LaunchConfigurationResult(null, ["there is no launch configuration"]);
            }

            // One handle, and never more than one byte past the limit read from it: a file that grows after its size was looked
            // at is still refused, not read whole. Shared for writing and deleting too, so setup replacing the file at the same
            // moment is not refused because the agent is reading it.
            byte[] buffer = new byte[MaximumBytes + 1];
            int length;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            }

            if (length > MaximumBytes)
            {
                return new LaunchConfigurationResult(null, [$"the launch configuration is larger than {MaximumBytes} bytes"]);
            }

            // Through a stream, which skips a UTF-8 byte order mark as reading the text did.
            using var json = new MemoryStream(buffer, 0, length, writable: false);
            record = JsonSerializer.Deserialize(json, LaunchFileContext.Default.LaunchFile);
        }
        catch (Exception error)
        {
            return new LaunchConfigurationResult(null, [$"the launch configuration cannot be read: {error.GetType().Name}"]);
        }

        if (record is null || record.Version != CurrentVersion)
        {
            return new LaunchConfigurationResult(null, [$"the launch configuration is not version {CurrentVersion}"]);
        }

        LaunchConfigurationResult read = validate(record.Server, record.Relay, record.Tenant, record.Pins, record.TrustAnchor);
        if (record.School is not { } school || read.Configuration is not { } where)
        {
            return read;
        }

        return ServerCard.IsFor(school, where)
            ? read with { School = school }
            : new LaunchConfigurationResult(null, ["the launch configuration's server is not the one its school's short name makes"]);
    }

    private static void SweepStale(string directory)
    {
        DateTime cutoff = DateTime.UtcNow - _staleAfter;
        foreach (string stale in Directory.EnumerateFiles(directory, $"{TemporaryPrefix}*.tmp"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(stale) < cutoff)
                {
                    File.Delete(stale);
                }
            }
            catch (IOException)
            {
                // In use or already gone: the next write tries again.
            }
            catch (UnauthorizedAccessException)
            {
                // Not this user's to remove; it does not stop the write.
            }
        }
    }
}

internal sealed record LaunchFile(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("server")] string? Server,
    [property: JsonPropertyName("relay")] string? Relay,
    [property: JsonPropertyName("tenant"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tenant,
    [property: JsonPropertyName("pins")] string?[]? Pins,
    [property: JsonPropertyName("trustAnchor"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TrustAnchor,
    [property: JsonPropertyName("school"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? School);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(LaunchFile))]
internal sealed partial class LaunchFileContext : JsonSerializerContext;
