using System.Text;
using System.Text.Json;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC4) The server, relay, tenant and pins come from configuration given to setup and kept per user, never from source;
/// a release build refuses unencrypted addresses and any trust anchor, which only a development build may use. The private
/// server's real values never appear here: the names are reserved (.invalid) and the pins are made up. Addresses this source must
/// not hold whole (an IP address, a user part) are assembled at run time.
/// </summary>
internal static class LaunchConfigurationTests
{
    private const string Server = "https://api.example.invalid";
    private const string Relay = "wss://api.example.invalid/ws";
    private const string Tenant = "7b0c9f3e-1d2a-4c5b-9e8f-0a1b2c3d4e5f";
    private const string OtherTenant = "1c2d3e4f-5a6b-4c7d-8e9f-a0b1c2d3e4f5";
    private const int MaximumBytes = 16 * 1024;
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
        h.Expect(Refused(Server, Relay, "{" + Tenant + "}", [_pin], null) && Refused(Server, Relay, Tenant.Replace("-", "", StringComparison.Ordinal), [_pin], null), "and one written in another UUID format");
        h.Expect(Refused(Server, Relay, Guid.Empty.ToString("D"), [_pin], null), "and the nil UUID, which names no tenant");
        h.Expect(Refused(Server, Relay, Tenant, [], null), "no pin for an encrypted connection is refused rather than allowed (NC-5)");
        h.Expect(Refused(Server, Relay, Tenant, [null], null), "a missing pin is refused, not a crash");
        h.Expect(Refused(Server, Relay, Tenant, ["not base64!"], null), "a pin that is not base64 is refused");
        h.Expect(Refused(Server, Relay, Tenant, [Convert.ToBase64String(new byte[20])], null), "a pin that is not a SHA-256 is refused");
        h.Expect(Refused(Server, Relay, Tenant, [" " + _pin], null) && Refused(Server, Relay, Tenant, [_pin + "\n"], null), "a pin with whitespace is refused, not stored in a form that never matches");
        h.Expect(Refused(Server, Relay, Tenant, [_pin, "not base64!"], null), "one bad pin among good ones is refused, not dropped");
        h.Equal(LaunchConfiguration.Create(Server, Relay, Tenant, [_pin, _pin, _otherPin], null).Configuration?.Pins.Count, 2, "a repeated pin is kept once");
        h.Expect(Refused("https://user@api.example.invalid", Relay, Tenant, [_pin], null), "a server address carrying a user name is refused");
        h.Expect(Refused("https://" + "@api.example.invalid", Relay, Tenant, [_pin], null), "and one with an empty user part, which Uri reports as none");
        h.Expect(Refused("https://api.example.invalid/?x=1", Relay, Tenant, [_pin], null), "a server address with a query is refused");
        h.Expect(Refused("https://api.example.invalid/api", Relay, Tenant, [_pin], null), "a server with a path is refused: it must be an origin");
        h.Expect(Refused(Server, "wss://api.example.invalid/ws#frag", Tenant, [_pin], null), "a relay address with a fragment is refused");
        h.Expect(Refused(" " + Server, Relay, Tenant, [_pin], null), "an address with surrounding spaces is refused");
        h.Expect(Refused("ftp://api.example.invalid", Relay, Tenant, [_pin], null), "a server that is not HTTP at all is refused");
        h.Expect(Refused("wss://api.example.invalid", Relay, Tenant, [_pin], null), "a server given as a WebSocket URL is refused");
        h.Expect(Refused(Server, "https://api.example.invalid/ws", Tenant, [_pin], null), "a relay given as an HTTPS URL is refused");
        h.Expect(Refused(Server, "not a url", Tenant, [_pin], null), "a relay that is not a URL is refused");
        h.Expect(Refused("https://api.example.invalid.", Relay, Tenant, [_pin], null), "a host with a trailing dot is refused");
        h.Expect(Refused("https://api.example.invalid:0", Relay, Tenant, [_pin], null), "port 0 is refused");
        h.Expect(
            Refused("https://" + string.Join('.', 127, 0, 0, 1), Relay, Tenant, [_pin], null)
            && Refused("https://" + "1234", Relay, Tenant, [_pin], null)
            && Refused("https://" + "0x7f.1", Relay, Tenant, [_pin], null)
            && Refused("https://" + "[::1]", Relay, Tenant, [_pin], null),
            "an IP address is refused, however it is written");
        h.Expect(Refused("https://" + "api" + (char)0x3002 + "example.invalid", Relay, Tenant, [_pin], null), "a host with a character from another script is refused");
        h.Expect(Refused(Server, "wss://" + "1234/ws", Tenant, [_pin], null), "and the relay is held to the same rules");

        h.Section("two configurations are the same only when every value is");

        LaunchConfiguration pair = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin, _otherPin], null).Configuration!;
        LaunchConfiguration same = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin, _otherPin], null).Configuration!;
        h.Expect(pair == same && pair.GetHashCode() == same.GetHashCode(), "the same values make an equal configuration, with the same hash");
        h.Expect(LaunchConfiguration.Create(Server, Relay, Tenant, [_pin], null).Configuration != LaunchConfiguration.Create(Server, Relay, Tenant, [_otherPin], null).Configuration, "another pin makes another configuration, though there are as many");
        h.Expect(pair != LaunchConfiguration.Create(Server, Relay, OtherTenant, [_pin, _otherPin], null).Configuration, "and so does another tenant");
        h.Expect(pair != LaunchConfiguration.Create(Server, "wss://api.example.invalid/other", Tenant, [_pin, _otherPin], null).Configuration, "and another relay");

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
        h.Expect(Refused(Server, "ws://api.example.invalid/ws", Tenant, [], null) && Refused("http://api.example.invalid", Relay, Tenant, [], null), "but needs one when either address is encrypted");
        h.Expect(LaunchConfiguration.Create("http://api.example.invalid", "ws://api.example.invalid/ws", Tenant, [], null).Configuration?.UsesTls == false, "a plain connection is not reported as encrypted");
        h.Expect(LaunchConfiguration.Create(Server, "ws://api.example.invalid/ws", Tenant, [_pin], null).Configuration?.UsesTls == false, "nor a half-encrypted one");
        h.Expect(Refused(Server, Relay, Tenant, [_pin], "dev-ca.crt") && Refused(Server, Relay, Tenant, [_pin], ""), "a trust anchor that is not an absolute path is refused");
        char separator = Path.DirectorySeparatorChar;
        h.Expect(Refused(Server, Relay, Tenant, [_pin], $"{separator}{separator}server{separator}share{separator}dev-ca.crt"), "and so is one on a network share");
        LaunchConfiguration withAnchor = LaunchConfiguration.Create(Server, Relay, Tenant, [_pin], absoluteAnchor).Configuration!;
        h.Expect(withAnchor != good.Configuration, "a configuration with an anchor is not the same as one without");
#else
        h.Expect(!BuildKind.IsDevelopment, "this is a release build");
        h.Expect(!plainServer, "a release build refuses an http:// server");
        h.Expect(!plainRelay, "a release build refuses a ws:// relay");
        h.Expect(!plainUnpinned, "and so never runs a connection without a pin");
        h.Expect(!anchor, "a release build refuses any trust anchor");
#endif

        h.Section("the launch configuration file: exactly the values, read back or refused, never a crash");

        h.Equal(LaunchConfigurationFile.DefaultPath, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig", "launch.json"), "its place is Toesig/launch.json in the local application data of the user the agent runs as");

        string directory = Path.Combine(Path.GetTempPath(), "toesig-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(directory, "nested", "launch.json");
            string folder = Path.GetDirectoryName(path)!;
            LaunchConfigurationFile.Write(path, good.Configuration!);
            h.Expect(File.Exists(path), "writing creates the folder it needs");
            h.Expect(!Directory.EnumerateFiles(folder, "*.tmp").Any(), "and leaves no temporary file behind");
            LaunchConfigurationResult back = LaunchConfigurationFile.Read(path);
            h.Expect(back.Configuration == good.Configuration, "it reads back what was written");

            using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
            {
                string keys = string.Join(',', document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
                h.Equal(keys, "pins,relay,server,tenant,version", "it holds the values and its version, and nothing else (no credential, no progress)");
            }

            // A temporary file a write left behind when the computer lost power, and one a write might be using now.
            string stale = Path.Combine(folder, ".launch-stale.tmp");
            string recent = Path.Combine(folder, ".launch-recent.tmp");
            File.WriteAllText(stale, "");
            File.WriteAllText(recent, "");
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-1));
            LaunchConfigurationFile.Write(path, good.Configuration!);
            h.Expect(!File.Exists(stale) && File.Exists(recent), "a write sweeps away an old temporary file and leaves a recent one alone");
            File.Delete(recent);

            // A target that is a folder, so the move that would replace it fails after the temporary file was written.
            string occupied = Path.Combine(directory, "occupied");
            Directory.CreateDirectory(occupied);
            bool failed = false;
            try
            {
                LaunchConfigurationFile.Write(occupied, good.Configuration!);
            }
            catch (IOException)
            {
                failed = true;
            }
            catch (UnauthorizedAccessException)
            {
                failed = true;
            }

            h.Expect(failed && !Directory.EnumerateFiles(directory, "*.tmp").Any(), "a write that cannot replace its target fails and removes its temporary file");

#if TOESIG_DEVELOPMENT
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

            string valid = FileWith(version: 1, Server);
            File.WriteAllText(path, valid + new string(' ', MaximumBytes - Encoding.UTF8.GetByteCount(valid)));
            h.Expect(new FileInfo(path).Length == MaximumBytes && LaunchConfigurationFile.Read(path).Configuration is not null, "a file of exactly 16 KB is read");
            File.AppendAllText(path, " ");
            h.Expect(LaunchConfigurationFile.Read(path).Problems.Any(p => p.Contains("larger than", StringComparison.Ordinal)), "and one a byte longer is refused, not read whole");
            File.WriteAllText(path, valid.Replace("}", ", \"padding\": \"" + new string('x', 1_000_000) + "\"}", StringComparison.Ordinal));
            h.Expect(LaunchConfigurationFile.Read(path).Problems.Any(p => p.Contains("larger than", StringComparison.Ordinal)), "and so is one far larger than any configuration");

            File.WriteAllText(path, valid, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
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
