using System.Text.Json;
using System.Text.RegularExpressions;
using Toesig.Agent.Core;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S1-AC5) The protocol schema this repository carries, the version it was copied at and the version the agent speaks
/// all agree, so a copy refreshed without the agent following it (or the reverse) fails here rather than on a family's computer.
/// </summary>
internal static partial class ProtocolVersionTests
{
    public static void Run(Harness h)
    {
        h.Section("protocol version: the schema copy, its VERSION file and the agent agree");

        string dir = Path.Combine(AppContext.BaseDirectory, "protocol");
        string version = File.ReadAllText(Path.Combine(dir, "VERSION")).Trim();
        using JsonDocument schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "schema.json")));
        string? schemaVersion = schema.RootElement.GetProperty("$frame").GetProperty("protocolVersion").GetString();

        h.Expect(MajorMinor().IsMatch(version), "VERSION is MAJOR.MINOR");
        h.Equal(schemaVersion, version, "the schema's own protocol version is the one in VERSION");
        h.Equal(ProtocolVersion.Current, version, "the agent speaks the version the schema was copied at");
    }

    // [0-9], not \d, which in .NET also matches digits from other scripts.
    [GeneratedRegex(@"^[0-9]+\.[0-9]+$")]
    private static partial Regex MajorMinor();
}
