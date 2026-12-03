using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace Toesig.Agent.Core.Extension;

/// <summary>
/// The native-messaging host's registration (W35-S14-AC5, as the macOS agent's BrowserInstall, ADR-0037): for this Windows user only,
/// under each Chromium browser's own key in the user's part of the registry (Chrome, Edge, Brave), each naming a manifest in the agent's
/// own folder that lets the one extension id alone start the bridge. Nothing machine-wide and no administrator. Firefox waits: its
/// manifest names the extension by a Firefox id, and the extension has none yet. Removed by <see cref="Unregister"/>; setup and the
/// uninstaller (S8, S16) are what will call the two.
/// </summary>
[SupportedOSPlatform("windows")]
public static class NativeMessagingRegistration
{
    /// <summary>The host's name, which the extension asks the browser for.</summary>
    public const string HostName = "com.toesig.bridge";

    /// <summary>The extension's id, derived from the public key its manifest carries (as the macOS agent's).</summary>
    public const string ExtensionId = "cpbcecjcfmhlofiehfcfdpjajkbjogkl";

    /// <summary>Each browser's key under the user's Software key.</summary>
    public static readonly IReadOnlyList<(string Browser, string Key)> Browsers =
    [
        ("Chrome", @"Software\Google\Chrome\NativeMessagingHosts\" + HostName),
        ("Edge", @"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName),
        ("Brave", @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + HostName),
    ];

    /// <summary>
    /// Writes the manifest into <paramref name="folder"/> naming <paramref name="bridge"/>, and points each browser's key under
    /// <paramref name="root"/> (the user's own, HKCU, in use; a test's own subkey in the tests) at it.
    /// </summary>
    public static string Register(RegistryKey root, string folder, string bridge)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!Path.IsPathFullyQualified(bridge) || !File.Exists(bridge))
        {
            throw new ArgumentException("the bridge must be an existing program named by its full path", nameof(bridge));
        }

        Directory.CreateDirectory(folder);
        string manifest = Path.Combine(folder, HostName + ".json");
        using (var stream = new FileStream(manifest + ".new", FileMode.Create, FileAccess.Write))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("name", HostName);
            writer.WriteString("description", "Toesig agent bridge");
            writer.WriteString("path", bridge);
            writer.WriteString("type", "stdio");
            writer.WriteStartArray("allowed_origins");
            writer.WriteStringValue($"chrome-extension://{ExtensionId}/");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        File.Move(manifest + ".new", manifest, overwrite: true);
        foreach ((_, string key) in Browsers)
        {
            using RegistryKey host = root.CreateSubKey(key, writable: true);
            host.SetValue("", manifest, RegistryValueKind.String);
        }

        return manifest;
    }

    /// <summary>Removes each browser's key under <paramref name="root"/> and the manifest in <paramref name="folder"/>.</summary>
    public static void Unregister(RegistryKey root, string folder)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach ((_, string key) in Browsers)
        {
            root.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        string manifest = Path.Combine(folder, HostName + ".json");
        foreach (string file in new[] { manifest, manifest + ".new" }.Where(File.Exists))
        {
            File.Delete(file);
        }
    }
}
