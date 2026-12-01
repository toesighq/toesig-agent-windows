using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toesig.Agent.Core.Configuration;

/// <summary>
/// The launch configuration kept per user (%LOCALAPPDATA%\Toesig\launch.json, ADR-0076): the configuration's values and a version,
/// and nothing else, so it holds no credential, no device id, no consent and no progress. Read back through the same validation
/// that built it, so a file naming what this build refuses is refused too.
/// </summary>
public static class LaunchConfigurationFile
{
    private const int CurrentVersion = 1;

    public static void Write(string path, LaunchConfiguration configuration)
    {
        var record = new LaunchFile(
            CurrentVersion,
            configuration.Server.OriginalString,
            configuration.Relay.OriginalString,
            configuration.Tenant.ToString("D"),
            [.. configuration.Pins],
            configuration.TrustAnchor);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(record, LaunchFileContext.Default.LaunchFile));
        File.Move(temporary, path, overwrite: true);
    }

    public static LaunchConfigurationResult Read(string path)
    {
        LaunchFile? record;
        try
        {
            record = JsonSerializer.Deserialize(File.ReadAllText(path), LaunchFileContext.Default.LaunchFile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new LaunchConfigurationResult(null, [$"the launch configuration cannot be read: {error.Message}"]);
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
    [property: JsonPropertyName("pins")] string[]? Pins,
    [property: JsonPropertyName("trustAnchor"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TrustAnchor);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(LaunchFile))]
internal sealed partial class LaunchFileContext : JsonSerializerContext;
