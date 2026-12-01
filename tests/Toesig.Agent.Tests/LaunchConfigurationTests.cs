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

    public static void Run(Harness h)
    {
        h.Section("what a launch configuration must be");

        LaunchConfigurationResult good = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin], trustAnchor: null);
        h.Expect(good.Configuration is not null && good.Problems.Count == 0, "an HTTPS server, a WSS relay, a UUID tenant and a pin are accepted");
        h.Expect(Refused(Server, Relay, "not-a-uuid", [_pin], null), "a tenant that is not a UUID is refused");
        h.Expect(Refused(Server, Relay, Tenant, [], null), "no pin is refused rather than allowed (NC-5)");
        h.Expect(Refused(Server, Relay, Tenant, ["not base64!"], null), "a pin that is not base64 is refused");
        h.Expect(Refused(Server, Relay, Tenant, [Convert.ToBase64String(new byte[20])], null), "a pin that is not a SHA-256 is refused");
        h.Expect(Refused(Server, Relay, Tenant, [_pin, "not base64!"], null), "one bad pin among good ones is refused, not dropped");
        h.Expect(Refused("https://user:secret@api.example.invalid", Relay, Tenant, [_pin], null), "a server address carrying a user name is refused");
        h.Expect(Refused("https://api.example.invalid/?x=1", Relay, Tenant, [_pin], null), "a server address with a query is refused");
        h.Expect(Refused(Server, "wss://api.example.invalid/ws#frag", Tenant, [_pin], null), "a relay address with a fragment is refused");
        h.Expect(Refused("ftp://api.example.invalid", Relay, Tenant, [_pin], null), "a server that is not HTTP at all is refused");
        h.Expect(Refused(Server, "not a url", Tenant, [_pin], null), "a relay that is not a URL is refused");

        h.Section("a release build refuses what only the dev stack needs; a development build allows it");

        bool plainServer = LaunchConfiguration.Create("http://api.example.invalid", Relay, Tenant, [_pin], null).Configuration is not null;
        bool plainRelay = LaunchConfiguration.Create(Server, "ws://api.example.invalid/ws", Tenant, [_pin], null).Configuration is not null;
        bool anchor = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin], trustAnchor: "C:/dev-ca.crt").Configuration is not null;
#if TOESIG_DEVELOPMENT
        h.Expect(BuildKind.IsDevelopment, "this is a development build");
        h.Expect(plainServer && plainRelay && anchor, "a development build may use the dev stack's plain addresses and its trust anchor");
#else
        h.Expect(!BuildKind.IsDevelopment, "this is a release build");
        h.Expect(!plainServer, "a release build refuses an http:// server");
        h.Expect(!plainRelay, "a release build refuses a ws:// relay");
        h.Expect(!anchor, "a release build refuses any trust anchor");
#endif

        h.Section("the launch configuration file: exactly the values, read back or refused");

        string directory = Path.Combine(Path.GetTempPath(), "toesig-launch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "launch.json");
            LaunchConfigurationFile.Write(path, good.Configuration!);
            LaunchConfigurationResult back = LaunchConfigurationFile.Read(path);
            h.Expect(back.Configuration == good.Configuration, "it reads back what was written");

            using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
            {
                string keys = string.Join(',', document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
                h.Equal(keys, "pins,relay,server,tenant,version", "it holds the values and its version, and nothing else (no credential, no progress)");
            }

            // A file complete and valid in every way but its version, so the version alone must refuse it.
            File.WriteAllText(path, FileWith(version: 99, Server));
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is null, "a file of an unknown version is refused, though everything else in it is valid");
            File.WriteAllText(path, FileWith(version: 1, Server));
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is not null, "and the same file at version 1 is read");
            File.WriteAllText(path, "{ not json");
            h.Expect(LaunchConfigurationFile.Read(path).Configuration is null, "a file that is not JSON is refused");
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
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string FileWith(int version, string server) =>
        $$"""{"version": {{version}}, "server": "{{server}}", "relay": "{{Relay}}", "tenant": "{{Tenant}}", "pins": ["{{_pin}}"]}""";

    private static bool Refused(string server, string relay, string tenant, string[] pins, string? anchor)
    {
        LaunchConfigurationResult result = LaunchConfiguration.Create(server, relay, tenant, pins, anchor);
        return result.Configuration is null && result.Problems.Count > 0;
    }
}
