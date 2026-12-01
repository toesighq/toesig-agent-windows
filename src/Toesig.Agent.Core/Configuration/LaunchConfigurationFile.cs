using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toesig.Agent.Core.Configuration;

/// <summary>
/// The launch configuration kept per user (ADR-0076): the configuration's values and a version, and nothing else, so it holds no
/// credential, no device id, no consent and no progress. Read back through the same validation that built it, so a file naming
/// what this build refuses is refused too, and never trusted further than that: whoever controls the computer can edit it.
/// </summary>
public static class LaunchConfigurationFile
{
    private const int CurrentVersion = 1;

    // Far larger than any real configuration; a bigger file is refused, so a hostile one cannot exhaust memory.
    private const int MaximumBytes = 16 * 1024;

    /// <summary>Where the agent keeps it: %LOCALAPPDATA%\Toesig\launch.json for the user it runs as.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig", "launch.json");

    /// <summary>Writes the file atomically: a uniquely named temporary file beside it, flushed to disk, then moved over it.</summary>
    public static void Write(string path, LaunchConfiguration configuration)
    {
        var record = new LaunchFile(
            CurrentVersion,
            configuration.Server.AbsoluteUri,
            configuration.Relay.AbsoluteUri,
            configuration.Tenant.ToString("D"),
            [.. configuration.Pins],
            configuration.TrustAnchor);
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".launch-{Guid.NewGuid():N}.tmp");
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

    /// <summary>Reads and validates the file, or says why it cannot be used. Never throws: a hostile file is a refusal, not a crash.</summary>
    public static LaunchConfigurationResult Read(string path)
    {
        LaunchFile? record;
        try
        {
            if (!File.Exists(path))
            {
                return new LaunchConfigurationResult(null, ["there is no launch configuration"]);
            }

            // One handle, and never more than one byte past the limit read from it: a file that grows after its size was looked
            // at is still refused, not read whole.
            byte[] buffer = new byte[MaximumBytes + 1];
            int length;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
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

        return LaunchConfiguration.Create(record.Server, record.Relay, record.Tenant, record.Pins, record.TrustAnchor);
    }
}

internal sealed record LaunchFile(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("server")] string? Server,
    [property: JsonPropertyName("relay")] string? Relay,
    [property: JsonPropertyName("tenant")] string? Tenant,
    [property: JsonPropertyName("pins")] string?[]? Pins,
    [property: JsonPropertyName("trustAnchor"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TrustAnchor);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(LaunchFile))]
internal sealed partial class LaunchFileContext : JsonSerializerContext;
