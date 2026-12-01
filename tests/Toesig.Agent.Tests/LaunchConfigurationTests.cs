using System.Text;
using System.Text.Json;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC4) The server, relay, tenant and pins come from configuration given to setup and kept per user, never from source;
/// a release build refuses unencrypted addresses and any trust anchor, which only a development build may use. The private
/// server's real values never appear here: the names are reserved (.invalid) and the pins are made up.
/// </summary>
internal static class LaunchConfigurationTests
{
    private const string Server = "https://api.example.invalid";
    private const string Relay = "wss://api.example.invalid/ws";
    private const string Tenant = "7b0c9f3e-1d2a-4c5b-9e8f-0a1b2c3d4e5f";
    private static readonly string _pin = Convert.ToBase64String(new byte[32]);
    private static readonly string _otherPin = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());

    public static void Run(Harness h)
    {
        h.Section("what a launch configuration must be");

        LaunchConfigurationResult good = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin], trustAnchor: null);
        h.Expect(good.Configuration is not null && good.Problems.Count == 0, "an HTTPS server, a WSS relay, a UUID tenant and a pin are accepted");
        h.Equal(good.Configuration?.Server.AbsoluteUri, "https://api.example.invalid/", "the server is kept as its normalised origin");
        h.Expect(good.Configuration?.UsesTls == true, "and the connection is encrypted, so pinned");
        h.Expect(Refused(Server, Relay, "not-a-uuid", [_pin], null), "a tenant that is not a UUID is refused");
        h.Expect(Refused(Server, Relay, Tenant, [], null), "no pin for an encrypted connection is refused rather than allowed (NC-5)");
        h.Expect(Refused(Server, Relay, Tenant, [null], null), "a missing pin is refused, not a crash");
        h.Expect(Refused(Server, Relay, Tenant, ["not base64!"], null), "a pin that is not base64 is refused");
        h.Expect(Refused(Server, Relay, Tenant, [Convert.ToBase64String(new byte[20])], null), "a pin that is not a SHA-256 is refused");
        h.Expect(Refused(Server, Relay, Tenant, [" " + _pin], null) && Refused(Server, Relay, Tenant, [_pin + "\n"], null), "a pin with whitespace is refused, not stored in a form that never matches");
        h.Expect(Refused(Server, Relay, Tenant, [_pin, "not base64!"], null), "one bad pin among good ones is refused, not dropped");
        h.Equal(LaunchConfiguration.Create(Server, Relay, Tenant, [_pin, _pin, _otherPin], null).Configuration?.Pins.Count, 2, "a repeated pin is kept once");
        h.Expect(Refused("https://user:secret@api.example.invalid", Relay, Tenant, [_pin], null), "a server address carrying a user name is refused");
        h.Expect(Refused("https://api.example.invalid/?x=1", Relay, Tenant, [_pin], null), "a server address with a query is refused");
        h.Expect(Refused("https://api.example.invalid/api", Relay, Tenant, [_pin], null), "a server with a path is refused: it must be an origin");
        h.Expect(Refused(Server, "wss://api.example.invalid/ws#frag", Tenant, [_pin], null), "a relay address with a fragment is refused");
        h.Expect(Refused(" " + Server, Relay, Tenant, [_pin], null), "an address with surrounding spaces is refused");
        h.Expect(Refused("ftp://api.example.invalid", Relay, Tenant, [_pin], null), "a server that is not HTTP at all is refused");
        h.Expect(Refused("wss://api.example.invalid", Relay, Tenant, [_pin], null), "a server given as a WebSocket URL is refused");
        h.Expect(Refused(Server, "https://api.example.invalid/ws", Tenant, [_pin], null), "a relay given as an HTTPS URL is refused");
        h.Expect(Refused(Server, "not a url", Tenant, [_pin], null), "a relay that is not a URL is refused");

        h.Section("a release build refuses what only the dev stack needs; a development build allows it");

        bool plainServer = LaunchConfiguration.Create("http://api.example.invalid", Relay, Tenant, [_pin], null).Configuration is not null;
        bool plainRelay = LaunchConfiguration.Create(Server, "ws://api.example.invalid/ws", Tenant, [_pin], null).Configuration is not null;
        bool plainUnpinned = LaunchConfiguration.Create("http://api.example.invalid", "ws://api.example.invalid/ws", Tenant, [], null).Configuration is not null;
        string absoluteAnchor = Path.Combine(Path.GetTempPath(), "dev-ca.crt");
        bool anchor = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin], trustAnchor: absoluteAnchor).Configuration is not null;
#if TOESIG_DEVELOPMENT
        h.Expect(BuildKind.IsDevelopment, "this is a development build");
        h.Expect(plainServer && plainRelay && anchor, "a development build may use the dev stack's plain addresses and its trust anchor");
        h.Expect(plainUnpinned, "and needs no pin for a connection that is not encrypted, as on macOS");
        h.Expect(Refused(Server, Relay, Tenant, [_pin], "dev-ca.crt") && Refused(Server, Relay, Tenant, [_pin], ""), "a trust anchor that is not an absolute path is refused");
#else
        h.Expect(!BuildKind.IsDevelopment, "this is a release build");
        h.Expect(!plainServer, "a release build refuses an http:// server");
        h.Expect(!plainRelay, "a release build refuses a ws:// relay");
        h.Expect(!plainUnpinned, "and so never runs a connection without a pin");
        h.Expect(!anchor, "a release build refuses any trust anchor");
#endif

        h.Section("the launch configuration file: exactly the values, read back or refused, never a crash");

        string directory = Path.Combine(Path.GetTempPath(), "toesig-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(directory, "nested", "launch.json");
            LaunchConfigurationFile.Write(path, good.Configuration!);
            h.Expect(File.Exists(path), "writing creates the folder it needs");
            h.Expect(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "and leaves no temporary file behind");
            LaunchConfigurationResult back = LaunchConfigurationFile.Read(path);
            h.Expect(back.Configuration == good.Configuration, "it reads back what was written");

            using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
            {
                string keys = string.Join(',', document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
                h.Equal(keys, "pins,relay,server,tenant,version", "it holds the values and its version, and nothing else (no credential, no progress)");
            }

#if TOESIG_DEVELOPMENT
            LaunchConfiguration withAnchor = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin], absoluteAnchor).Configuration!;
            LaunchConfigurationFile.Write(path, withAnchor);
            h.Expect(LaunchConfigurationFile.Read(path).Configuration == withAnchor, "a development build's trust anchor is kept and read back");
#endif

            // A file complete and valid in every way but its version, so the version alone must refuse it.
            File.WriteAllText(path, FileWith(version: 99, Server));
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is null, "a file of an unknown version is refused, though everything else in it is valid");
            File.WriteAllText(path, FileWith(version: 1, Server));
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is not null, "and the same file at version 1 is read");
            File.WriteAllText(path, "{ not json");
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is null, "a file that is not JSON is refused");
            File.WriteAllText(path, $$"""{"version": 1, "server": "{{Server}}", "relay": "{{Relay}}", "tenant": "{{Tenant}}", "pins": [null]}""");
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is null, "a hostile file with a null pin is refused, not a crash");
            File.WriteAllText(path, $$"""{"version": 1, "server": "{{Server}}", "relay": "{{Relay}}", "tenant": "{{Tenant}}", "pins": 5}""");
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is null, "a value of the wrong type is refused");
            File.WriteAllText(path, FileWith(version: 1, Server).Replace("}", ", \"padding\": \"" + new string('x', 20_000) + "\"}", StringComparison.Ordinal));
            h.Expect(LaunchConfigurationFile.Read(path).Problems.Any(p => p.Contains("larger than", StringComparison.Ordinal)), "a file far larger than any configuration is refused, not read whole");
            File.WriteAllText(path, FileWith(version: 1, Server), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is not null, "a file that starts with a byte order mark is read");
            File.WriteAllText(path, FileWith(version: 1, "http://api.example.invalid"));
#if TOESIG_DEVELOPMENT
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is not null, "a development build reads a file with a plain server");
#else
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is null, "a release build refuses a file that names a plain server, as it refuses the value");
#endif
            h.Expect(LaunchConfigurationFile.Read(Path.Combine(directory, "missing.json")).Problems.Count > 0, "a missing file is a problem, not an empty configuration");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static string FileWith(int version, string server) =>
        $$"""{"version": {{version}}, "server": "{{server}}", "relay": "{{Relay}}", "tenant": "{{Tenant}}", "pins": ["{{_pin}}"]}""";

    private static bool Refused(string server, string relay, string tenant, string?[] pins, string? anchor)
    {
        LaunchConfigurationResult result = LaunchConfiguration.Create(server, relay, tenant, pins, anchor);
        return result.Configuration is null && result.Problems.Count > 0;
    }
}
