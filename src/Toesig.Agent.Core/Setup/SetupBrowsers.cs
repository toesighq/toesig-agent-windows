using System.Runtime.Versioning;
using Microsoft.Win32;
using Toesig.Agent.Core.Extension;

namespace Toesig.Agent.Core.Setup;

/// <summary>Which of the computer's folders a browser's program is installed under.</summary>
public enum SetupBrowserRoot
{
    /// <summary>The 64-bit Program Files folder.</summary>
    ProgramFiles,

    /// <summary>The 32-bit Program Files folder.</summary>
    ProgramFilesX86,

    /// <summary>The Windows user's own local application data folder, where a browser installed for that user alone is put.</summary>
    LocalApplicationData,
}

/// <summary>
/// A browser setup can add Toesig to: the name the step says it by; where its installer puts it, any one of them there meaning it is on this
/// computer; and the keys under the Windows user's own Software key it reads a native-messaging host from, in the order it reads them.
/// </summary>
public sealed record SetupBrowser(string Name, IReadOnlyList<(SetupBrowserRoot Root, string Path)> Programs, IReadOnlyList<string> HostKeys);

/// <summary>The folders a browser's program is installed under, each named in full by Windows, or empty where it names none.</summary>
public sealed record SetupBrowserFolders(string ProgramFiles, string ProgramFilesX86, string LocalApplicationData)
{
    /// <summary>This computer's Program Files folders and this Windows user's own local application data folder.</summary>
    public static SetupBrowserFolders ForThisUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The folder for <paramref name="root"/>, or null when it is not a full path: a path that is not is never looked in, since it
    /// would be read from wherever setup was started.</summary>
    public string? Of(SetupBrowserRoot root)
    {
        string folder = root switch
        {
            SetupBrowserRoot.ProgramFiles => ProgramFiles,
            SetupBrowserRoot.ProgramFilesX86 => ProgramFilesX86,
            SetupBrowserRoot.LocalApplicationData => LocalApplicationData,
            _ => "",
        };
        return folder.Length > 0 && Path.IsPathFullyQualified(folder) ? folder : null;
    }
}

/// <summary>
/// The browsers setup can add Toesig to on Windows (W50-S9-AC1; W48, ADR-0108), in the order the step names them: Chrome, Edge, Brave,
/// Chromium, Opera, Vivaldi, Arc and Firefox, the macOS agent's supported browsers less Safari, which Windows does not have. Setup's own list,
/// kept apart from the table the browser check names a running browser and a connection by, so what a parent reads at setup changes only
/// here. A browser is found when its program is where its installer puts it, for every user of the computer or for this one alone: another
/// edition (Chrome Beta, Dev or Canary; Edge Beta, Dev or Canary; Brave Beta, Dev or Nightly; Opera GX) is installed in a folder of its own
/// and is none of these, and nor is a profile a browser since removed has left behind. Firefox Developer Edition and Nightly read Firefox's
/// registration and are found as Firefox, as the Mac counts them. Tor Browser is not here: Toesig never works in it, and setup says so
/// whatever is found.
/// </summary>
public static class SetupBrowsers
{
    /// <summary>The name setup says Tor Browser by, the one browser it always names as never covered.</summary>
    public const string TorBrowser = "Tor Browser";

    // Where each browser reads a native-messaging host's registration in the user's own part of the registry. Chrome reads its own key
    // alone; a browser built from Chromium without Google's branding (Chromium, Brave, Vivaldi and Arc) reads Chromium's key, then Chrome's;
    // Edge its own, then Chromium's, then Chrome's; Opera Chrome's; Firefox Mozilla's alone, which no Chromium browser reads (each browser's
    // own documentation or source).
    private const string Chrome = @"Software\Google\Chrome\NativeMessagingHosts";
    private const string Edge = @"Software\Microsoft\Edge\NativeMessagingHosts";
    private const string Chromium = @"Software\Chromium\NativeMessagingHosts";
    private const string Mozilla = @"Software\Mozilla\NativeMessagingHosts";

    private const SetupBrowserRoot All64 = SetupBrowserRoot.ProgramFiles;
    private const SetupBrowserRoot All32 = SetupBrowserRoot.ProgramFilesX86;
    private const SetupBrowserRoot Own = SetupBrowserRoot.LocalApplicationData;

    /// <summary>Every browser setup can add Toesig to, in the order the step names them.</summary>
    public static IReadOnlyList<SetupBrowser> Supported { get; } =
    [
        new("Google Chrome", [(All64, @"Google\Chrome\Application\chrome.exe"), (All32, @"Google\Chrome\Application\chrome.exe"), (Own, @"Google\Chrome\Application\chrome.exe")], [Chrome]),

        // Edge's release is installed for every user, in the 32-bit folder on 64-bit Windows.
        new("Microsoft Edge", [(All32, @"Microsoft\Edge\Application\msedge.exe"), (All64, @"Microsoft\Edge\Application\msedge.exe")], [Edge, Chromium, Chrome]),
        new("Brave", [(All64, @"BraveSoftware\Brave-Browser\Application\brave.exe"), (All32, @"BraveSoftware\Brave-Browser\Application\brave.exe"), (Own, @"BraveSoftware\Brave-Browser\Application\brave.exe")], [Chromium, Chrome]),
        new("Chromium", [(Own, @"Chromium\Application\chrome.exe"), (All64, @"Chromium\Application\chrome.exe"), (All32, @"Chromium\Application\chrome.exe")], [Chromium, Chrome]),

        // Opera runs from a folder named for its version, under its own folder, whose launcher's name is not one this list relies on.
        new("Opera", [(Own, @"Programs\Opera"), (All64, "Opera"), (All32, "Opera")], [Chrome]),
        new("Vivaldi", [(Own, @"Vivaldi\Application\vivaldi.exe"), (All64, @"Vivaldi\Application\vivaldi.exe"), (All32, @"Vivaldi\Application\vivaldi.exe")], [Chromium, Chrome]),

        // Arc is installed as a package, whose program a user cannot read: the package's own folder for this user is there instead.
        new("Arc", [(Own, @"Packages\TheBrowserCompany.Arc_ttt1ap7aakyb4")], [Chromium, Chrome]),

        // Installed for every user, or for this one alone when Program Files cannot be written; Developer Edition and Nightly beside it; or
        // from the Microsoft Store, as a package.
        new(
            "Firefox",
            [
                (All64, @"Mozilla Firefox\firefox.exe"), (All32, @"Mozilla Firefox\firefox.exe"), (Own, @"Mozilla Firefox\firefox.exe"),
                (All64, @"Firefox Developer Edition\firefox.exe"), (Own, @"Firefox Developer Edition\firefox.exe"),
                (All64, @"Firefox Nightly\firefox.exe"), (Own, @"Firefox Nightly\firefox.exe"),
                (Own, @"Packages\Mozilla.Firefox_n80bbvh6b1yt2"),
            ],
            [Mozilla]),
    ];

    /// <summary>The browsers setup can add Toesig to that are installed on this computer, in the step's order.</summary>
    public static IReadOnlyList<SetupBrowser> Found(SetupBrowserFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return [.. Supported.Where(browser => browser.Programs.Any(program => folders.Of(program.Root) is { } root && There(Path.Combine(root, program.Path))))];
    }

    /// <summary>
    /// Whether <paramref name="browser"/> would find the bridge under <paramref name="user"/> (the user's own key, HKCU, in use; a test's own
    /// subkey in the tests): the first of its keys that is there decides, as the browser reads no other once it has found one, and it must
    /// name, by its full path, a manifest that is there.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static bool Reached(RegistryKey user, SetupBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(browser);
        foreach (string hosts in browser.HostKeys)
        {
            using RegistryKey? host = user.OpenSubKey(hosts + @"\" + NativeMessagingRegistration.HostName);
            if (host is not null)
            {
                return host.GetValue("") is string manifest && Path.IsPathFullyQualified(manifest) && File.Exists(manifest);
            }
        }

        return false;
    }

    private static bool There(string path) => File.Exists(path) || Directory.Exists(path);
}
