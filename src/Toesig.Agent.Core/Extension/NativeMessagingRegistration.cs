using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Core.Extension;

/// <summary>Which manifest a browser's key names.</summary>
public enum NativeManifest
{
    /// <summary>The Chromium family's: the extension named by its origin, in <c>allowed_origins</c>.</summary>
    Chromium,

    /// <summary>Firefox's: the add-on named by its ID, in <c>allowed_extensions</c>, and nothing Firefox's schema does not list.</summary>
    Firefox,
}

/// <summary>The two manifests a registration wrote, each by its full path.</summary>
public sealed record NativeManifests(string Chromium, string Firefox);

/// <summary>What the agent's start did about the browsers.</summary>
public enum BrowserRegistration
{
    /// <summary>Nothing written: the agent is not running from the installed program folder, and no development hook names a scratch place.</summary>
    NotHere,

    /// <summary>Nothing written: there is no bridge beside the agent for a browser to start.</summary>
    NoBridge,

    /// <summary>Every supported browser's key and both manifests written.</summary>
    Registered,

    /// <summary>The registration failed, and the agent goes on with the browsers reported as not covered.</summary>
    Failed,
}

/// <summary>
/// The native-messaging host's registration (W35-S14-AC5, W50-S1, as the macOS agent's BrowserInstall, ADR-0037, ADR-0108): for this
/// Windows user only, under the keys in the user's part of the registry that the supported browsers read, each naming a manifest in the
/// agent's own folder that lets the extension alone start the bridge. The Chromium family's manifest names the extension's id and Firefox's
/// its add-on ID, each in a file of its own. Nothing machine-wide and no administrator. The agent's start registers through
/// <see cref="AtStart"/>, where the place it may write is decided (<see cref="NativeMessagingPlace"/>), and setup through
/// <see cref="Register"/>; the uninstaller removes it all through <see cref="Unregister"/>.
/// </summary>
/// <remarks>
/// <para>
/// Which keys each browser reads on Windows, in its own order (under HKCU\Software, then HKLM's), with where that was read (W50-S1-AC1):
/// </para>
/// <code>
///   Browser                      Keys it reads, in order           Where that was read
///   Chrome, every channel        Google\Chrome                     Chromium's launch_context_win.cc: one constant, whatever the channel
///   Chromium                     Chromium, then Google\Chrome      Chromium's launch_context_win.cc, for a build not branded Google's
///   Edge, every channel          Microsoft\Edge, then Chromium,    Microsoft's Edge native-messaging page, which says only the first
///                                then Google\Chrome                key found is read
///   Brave                        Chromium, then Google\Chrome,     brave-core's brave_main_delegate.cc points its hosts at Chrome's on
///                                never its own                     Linux and macOS alone, and Brave builds as Chromium-branded
///   Opera                        Google\Chrome                     Opera's message-passing page, and a test reported on its forum;
///                                                                  its source is not published, so whether it reads Chromium's first
///                                                                  is not known
///   Vivaldi                      Chromium, then Google\Chrome      Vivaldi's published source (version 6.0, 2023), Chromium's file unchanged
///   Arc                          Chromium, then Google\Chrome      the two keys, and no other, among the strings of ArcCore.dll, the
///                                                                  engine in Arc's Windows package, since Arc publishes no source
///   Firefox, every channel       Mozilla                           Firefox's NativeManifests.sys.mjs
///   Tor Browser, never covered   Mozilla                           Tor Browser's NativeManifests.sys.mjs, the same code
/// </code>
/// <para>
/// So Chrome's key reaches every Chromium browser here (Edge and Chromium when their own is missing); Chromium's is read first by Chromium,
/// Brave, Vivaldi and Arc; Edge's is read by Edge, which reads no other once its own is there. All three name the one Chromium manifest, so
/// Edge allows exactly the extension the others do: an ID Edge Add-ons gives the extension would have to be added to that manifest
/// (ADR-0108, the stores). Mozilla's names Firefox's manifest, which is its own file: Firefox refuses a manifest holding any property its
/// schema does not list (Firefox's native_manifest.json and Schemas.sys.mjs), and Chromium requires allowed_origins, so one file cannot serve
/// both families. Brave's own key, BraveSoftware\Brave-Browser, was written until W50 and, as far as Brave's source shows, is read by
/// nothing: it is never written now and is removed wherever an earlier version left it.
/// </para>
/// <para>
/// Every key is written at each start, and by setup, whether or not its browser is installed (W50-S1-AC3, the builder's decision, for the
/// owner to confirm): on Windows a key can be written before its browser exists, unlike the Mac's folders, whose presence is how the Mac
/// agent tells that a browser is installed (so the Mac writes only for the browsers it finds); each is one string value of this user's own;
/// and a browser installed later finds its host with nothing to watch for and nothing more to do. Removal takes each key away, and the keys
/// above it that are then left holding nothing, so nothing made for a browser that is not installed stays behind.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public static class NativeMessagingRegistration
{
    /// <summary>The host's name, which the extension asks the browser for.</summary>
    public const string HostName = "com.toesig.bridge";

    /// <summary>The extension's id, derived from the public key its manifest carries (as the macOS agent's).</summary>
    public const string ExtensionId = "cpbcecjcfmhlofiehfcfdpjajkbjogkl";

    /// <summary>
    /// The add-on's ID in Firefox, which its manifest declares and Mozilla keeps once signed (ADR-0108, as the macOS agent's): written in
    /// parts, so that this public source holds nothing shaped like an address.
    /// </summary>
    public const string FirefoxExtensionId = "extension" + "@" + "toesig.co.za";

    /// <summary>Each key written under the user's Software key, named for the browser whose own key it is, and the manifest it names.</summary>
    public static readonly IReadOnlyList<(string Browser, string Key, NativeManifest Manifest)> Browsers =
    [
        ("Chrome", @"Software\Google\Chrome\NativeMessagingHosts\" + HostName, NativeManifest.Chromium),
        ("Chromium", @"Software\Chromium\NativeMessagingHosts\" + HostName, NativeManifest.Chromium),
        ("Edge", @"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName, NativeManifest.Chromium),
        ("Firefox", @"Software\Mozilla\NativeMessagingHosts\" + HostName, NativeManifest.Firefox),
    ];

    /// <summary>Keys an earlier version wrote and this one never does: Brave's own, which Brave never reads. Removed wherever they are.</summary>
    public static readonly IReadOnlyList<string> Retired =
    [
        @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + HostName,
    ];

    /// <summary>Where a manifest is written in <paramref name="folder"/>: the Chromium family's under the host's name, Firefox's beside it.</summary>
    public static string ManifestPath(string folder, NativeManifest manifest) =>
        Path.Combine(folder, manifest == NativeManifest.Firefox ? HostName + ".firefox.json" : HostName + ".json");

    /// <summary>
    /// Writes both manifests into <paramref name="folder"/>, each naming <paramref name="bridge"/>, and then points every browser's key under
    /// <paramref name="root"/> (the user's own, HKCU, in use; a test's own key in the tests) at its manifest. Each manifest is written beside
    /// itself and moved into place, so a browser never reads half of one, and no key is written until both are there.
    /// </summary>
    public static NativeManifests Register(RegistryKey root, string folder, string bridge)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!Path.IsPathFullyQualified(bridge) || !File.Exists(bridge))
        {
            throw new ArgumentException("the bridge must be an existing program named by its full path", nameof(bridge));
        }

        Directory.CreateDirectory(folder);
        var written = new NativeManifests(ManifestPath(folder, NativeManifest.Chromium), ManifestPath(folder, NativeManifest.Firefox));
        Write(written.Chromium, bridge, writer =>
        {
            writer.WriteStartArray("allowed_origins");
            writer.WriteStringValue($"chrome-extension://{ExtensionId}/");
            writer.WriteEndArray();
        });

        // Firefox's schema lists five properties, and Firefox refuses a manifest holding any other: these four and allowed_extensions.
        Write(written.Firefox, bridge, writer =>
        {
            writer.WriteStartArray("allowed_extensions");
            writer.WriteStringValue(FirefoxExtensionId);
            writer.WriteEndArray();
        });

        foreach ((_, string key, NativeManifest manifest) in Browsers)
        {
            using RegistryKey host = root.CreateSubKey(key, writable: true);
            host.SetValue("", manifest == NativeManifest.Firefox ? written.Firefox : written.Chromium, RegistryValueKind.String);
        }

        return written;
    }

    /// <summary>Removes each retired key under <paramref name="root"/>, with the keys above it left holding nothing.</summary>
    public static void RemoveRetired(RegistryKey root)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (string key in Retired)
        {
            Remove(root, key);
        }
    }

    /// <summary>
    /// Removes every key the agent may have written under <paramref name="root"/>, the retired ones included, with the keys above them left
    /// holding nothing, and both manifests in <paramref name="folder"/>, with any draft a write left beside them.
    /// </summary>
    public static void Unregister(RegistryKey root, string folder)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach ((_, string key, _) in Browsers)
        {
            Remove(root, key);
        }

        RemoveRetired(root);
        foreach (NativeManifest manifest in new[] { NativeManifest.Chromium, NativeManifest.Firefox })
        {
            string path = ManifestPath(folder, manifest);
            foreach (string file in new[] { path, path + ".new" }.Where(File.Exists))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>
    /// The agent's registration at its start (W50-S1-AC3, AC4): where <paramref name="place"/> is null, nothing is written; otherwise the
    /// bridge beside the agent registered for every supported browser in the place's key beneath <paramref name="hive"/> (the user's own
    /// hive in use) and its folder, and an earlier version's retired keys removed. What happened is said once, naming no path. A failure is
    /// said and never ends the agent: the browsers are then reported as not covered.
    /// </summary>
    public static BrowserRegistration AtStart(NativeMessagingPlace? place, string bridge, RegistryKey hive, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(hive);
        ArgumentNullException.ThrowIfNull(log);
        if (place is null)
        {
            log(NativeMessagingPlace.NothingWritten(DevelopmentHooks.BrowserHookNames));
            return BrowserRegistration.NotHere;
        }

        if (!File.Exists(bridge))
        {
            log("browsers: no browser is connected and nothing is written for one, because there is no bridge beside the agent");
            return BrowserRegistration.NoBridge;
        }

        RegistryKey? scratch = null;
        try
        {
            scratch = place.Scratch ? hive.CreateSubKey(place.Subkey, writable: true) : null;
            RegistryKey root = scratch ?? hive;
            _ = Register(root, place.Folder, bridge);
            string removed = "";
            try
            {
                RemoveRetired(root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                removed = $"; the key an earlier version wrote for Brave could not be removed ({error.GetType().Name})";
            }

            log($"browsers: the bridge is registered for every supported browser, installed or not{(place.Scratch ? ", in the scratch key and folder the development hooks name" : "")}{removed}");
            return BrowserRegistration.Registered;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            log($"browsers: the bridge could not be registered for this user's browsers ({error.GetType().Name}); they will be reported as not covered");
            return BrowserRegistration.Failed;
        }
        finally
        {
            scratch?.Dispose();
        }
    }

    // One manifest: the four properties both families require, then the one that names the extension, written beside the manifest and moved
    // into place.
    private static void Write(string manifest, string bridge, Action<Utf8JsonWriter> allowed)
    {
        using (var stream = new FileStream(manifest + ".new", FileMode.Create, FileAccess.Write))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("name", HostName);
            writer.WriteString("description", "Toesig agent bridge");
            writer.WriteString("path", bridge);
            writer.WriteString("type", "stdio");
            allowed(writer);
            writer.WriteEndObject();
        }

        File.Move(manifest + ".new", manifest, overwrite: true);
    }

    // A key, and then each key above it that holds nothing more (no value and no key beneath it), up to but never the Software key itself: a
    // key the agent made for a browser that is not installed goes with it, and a key holding anything of a browser's or another program's
    // stays. Windows deletes a key's values with it, so a key holding any is looked for first and left; a key with a key beneath it Windows
    // refuses to delete, which ends the climb there.
    private static void Remove(RegistryKey root, string key)
    {
        root.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        for (string above = Above(key); above.Contains('\\', StringComparison.Ordinal); above = Above(above))
        {
            using (RegistryKey? opened = root.OpenSubKey(above))
            {
                if (opened is not null && opened.ValueCount > 0)
                {
                    return;
                }
            }

            try
            {
                root.DeleteSubKey(above, throwOnMissingSubKey: false);
            }
            catch (InvalidOperationException)
            {
                // A key beneath it, a browser's or another program's: it holds something, and stays.
                return;
            }
        }
    }

    private static string Above(string key) => key[..Math.Max(0, key.LastIndexOf('\\'))];
}
