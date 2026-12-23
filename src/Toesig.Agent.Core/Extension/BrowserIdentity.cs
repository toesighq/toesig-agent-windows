using System.Diagnostics;

namespace Toesig.Agent.Core.Extension;

/// <summary>A browser Toesig knows on Windows.</summary>
/// <param name="Token">The name the agent gives it on the wire and in its log: chrome, edge, brave, chromium, opera, vivaldi, arc, firefox, tor.</param>
/// <param name="Shown">The name the proctor reads.</param>
/// <param name="FamilyName">The name a family reads in the notification-area menu, as the Mac's BrowserInstall names them.</param>
/// <param name="CanAttach">Whether Toesig's extension can be added to it: never for Tor Browser.</param>
/// <param name="NotCoveredReason">Why Toesig never works in it, said to the proctor, or null.</param>
public sealed record KnownBrowser(string Token, string Shown, string FamilyName, bool CanAttach = true, string? NotCoveredReason = null);

/// <summary>A program running on the computer that is a browser Toesig knows.</summary>
/// <param name="Browser">Which browser.</param>
/// <param name="Name">The name it is said by: the browser's own, or an edition's ("Google Chrome Canary", "Firefox Nightly").</param>
/// <param name="IsOtherEdition">Another edition of a browser (Chrome Beta, Dev or Canary, Edge Beta, Dev or Canary, Brave Beta, Dev or Nightly, Opera GX, beta or developer): said by its own name and never covered.</param>
/// <param name="Identity">Its program's full path, which is what a connection's starter must be for it to be covered.</param>
public sealed record RunningBrowser(KnownBrowser Browser, string Name, bool IsOtherEdition, string Identity)
{
    /// <summary>Whether an extension attached from this very program covers it: never Tor Browser or another edition.</summary>
    public bool CanBeCovered => Browser.CanAttach && !IsOtherEdition;
}

/// <summary>
/// Which browser a program is, on Windows (W50-S2-AC2, as the macOS agent's BrowserIdentity after the W48 reviews): known by its program,
/// never by a window's title or a process name alone, because every edition of a browser shares its browser's file name and Tor Browser's
/// is firefox.exe. First by the folder its own installer puts it in (Chromium's install modes for Chrome, Brave's for Brave, Microsoft's
/// for Edge, Mozilla's NSIS branding for Firefox), then by its package where it is one (Arc; Firefox from the Microsoft Store), and only
/// where its folder is none of those, by the product its own version resource names. An edition other than a browser's release (the
/// Mac's "another channel") is said by its own name and never covered, and a connection it starts is nobody's (W50-S2-AC1): Toesig is not
/// added to it and gives it no room's policy, so "does not work in this edition" is true. Firefox Developer Edition and Nightly are
/// Firefox, as on a Mac: they read Mozilla's key and Toesig can be added to them, and each is covered only by its own connection. A copy of a
/// browser in a folder of the family's choosing whose program says it is that browser is that browser. Anything else, a program that says
/// it is Chrome for Testing among them, is a browser Toesig does not know: neither covered nor pointed out, as the Restrictions page says.
/// This tells an honest computer's browsers apart; it is corroborating evidence and never proof, since a student who controls the
/// computer can put any program in any folder (CLAUDE.md section 11).
/// </summary>
public static class BrowserIdentity
{
    private static readonly KnownBrowser _chrome = new("chrome", "Google Chrome", "Chrome");
    private static readonly KnownBrowser _edge = new("edge", "Microsoft Edge", "Edge");
    private static readonly KnownBrowser _brave = new("brave", "Brave", "Brave");
    private static readonly KnownBrowser _chromium = new("chromium", "Chromium", "Chromium");
    private static readonly KnownBrowser _opera = new("opera", "Opera", "Opera");
    private static readonly KnownBrowser _vivaldi = new("vivaldi", "Vivaldi", "Vivaldi");
    private static readonly KnownBrowser _arc = new("arc", "Arc", "Arc");
    private static readonly KnownBrowser _firefox = new("firefox", "Firefox", "Firefox");
    private static readonly KnownBrowser _tor = new("tor", "Tor Browser", "Tor Browser", CanAttach: false, NotCoveredReason: "Toesig does not work in Tor Browser, which is built to keep what is done in it private");

    /// <summary>Every browser Toesig knows on Windows: the Mac's list without Safari, which Windows does not have.</summary>
    public static IReadOnlyList<KnownBrowser> Table { get; } = [_chrome, _edge, _brave, _chromium, _opera, _vivaldi, _arc, _firefox, _tor];

    /// <summary>The browser a token names, or null.</summary>
    public static KnownBrowser? ByToken(string token) => Table.FirstOrDefault(browser => browser.Token == token);

    /// <summary>
    /// The browser the program at <paramref name="path"/> is, or null when it is not one Toesig knows. <paramref name="productName"/> reads
    /// a program's version resource (Windows' own, when not given), asked only where the folder is not one an installer uses.
    /// </summary>
    public static RunningBrowser? Of(string path, Func<string, string?>? productName = null)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        string file = Path.GetFileName(full).ToLowerInvariant();
        string[] folders = [.. Folders(full)];
        string? Folder(int up) => up < folders.Length ? folders[up] : null;
        bool Is(int up, string name) => string.Equals(Folder(up), name, StringComparison.OrdinalIgnoreCase);
        string? package = Package(folders);
        string? product = null;
        string? Product() => product ??= (productName ?? ProductOf)(full);
        RunningBrowser Release(KnownBrowser browser) => new(browser, browser.Shown, false, full);
        RunningBrowser Named(KnownBrowser browser, string name) => new(browser, name, false, full);
        RunningBrowser Edition(KnownBrowser browser, string name) => new(browser, name, true, full);

        switch (file)
        {
            case "chrome.exe":
                // Chromium's install modes: Google\Chrome, Chrome Beta, Chrome Dev and Chrome SxS (Canary), each with an Application folder, in
                // Program Files, Program Files (x86) or the user's own; Chromium's own is Chromium\Application.
                if (Is(0, "Application") && Is(2, "Google"))
                {
                    return Folder(1)?.ToUpperInvariant() switch
                    {
                        "CHROME" => Release(_chrome),
                        "CHROME BETA" => Edition(_chrome, "Google Chrome Beta"),
                        "CHROME DEV" => Edition(_chrome, "Google Chrome Dev"),
                        "CHROME SXS" => Edition(_chrome, "Google Chrome Canary"),
                        _ => ByProduct(),
                    };
                }

                return Is(0, "Application") && Is(1, "Chromium") ? Release(_chromium) : ByProduct();

            case "msedge.exe":
                if (Is(0, "Application") && Is(2, "Microsoft"))
                {
                    return Folder(1)?.ToUpperInvariant() switch
                    {
                        "EDGE" => Release(_edge),
                        "EDGE BETA" => Edition(_edge, "Microsoft Edge Beta"),
                        "EDGE DEV" => Edition(_edge, "Microsoft Edge Dev"),
                        "EDGE SXS" => Edition(_edge, "Microsoft Edge Canary"),
                        _ => ByProduct(),
                    };
                }

                return ByProduct();

            case "brave.exe":
                // Brave's install modes: BraveSoftware\Brave-Browser, -Beta, -Dev and -Nightly. brave.exe is Brave's alone, so a copy elsewhere
                // is Brave.
                if (Is(0, "Application") && Is(2, "BraveSoftware"))
                {
                    return Folder(1)?.ToUpperInvariant() switch
                    {
                        "BRAVE-BROWSER-BETA" => Edition(_brave, "Brave Beta"),
                        "BRAVE-BROWSER-DEV" => Edition(_brave, "Brave Dev"),
                        "BRAVE-BROWSER-NIGHTLY" => Edition(_brave, "Brave Nightly"),
                        _ => Release(_brave),
                    };
                }

                return Release(_brave);

            case "opera.exe":
                // Opera runs from a folder named after its version, inside its own folder: Opera's for Opera, and each other edition's own
                // for it (Opera GX, Opera beta and Opera developer, as Opera's installer names them; the senior review of W50, R9).
                string? family = IsVersion(Folder(0)) ? Folder(1) : Folder(0);
                return family?.ToUpperInvariant() switch
                {
                    "OPERA GX" => Edition(_opera, "Opera GX"),
                    "OPERA BETA" => Edition(_opera, "Opera beta"),
                    "OPERA DEVELOPER" => Edition(_opera, "Opera developer"),
                    _ => Release(_opera),
                };

            case "vivaldi.exe":
                // Vivaldi's installer, and its standalone install, put it in an Application folder; vivaldi.exe is Vivaldi's alone.
                return Release(_vivaldi);

            case "arc.exe":
                // Arc for Windows is an MSIX package (TheBrowserCompany.Arc, publisher ttt1ap7aakyb4); an Arc.exe outside it may be anything.
                return package is { } arc && arc.StartsWith("TheBrowserCompany.Arc_", StringComparison.OrdinalIgnoreCase) && arc.EndsWith("_ttt1ap7aakyb4", StringComparison.OrdinalIgnoreCase)
                    ? Release(_arc)
                    : null;

            case "firefox.exe":
                // Mozilla's installer names the folder after the brand: Mozilla Firefox (release, Beta and ESR), Firefox Developer Edition,
                // Firefox Nightly; the Store's package is Mozilla.Firefox (publisher n80bbvh6b1yt2). Tor Browser's build puts its firefox.exe
                // in Tor Browser\Browser.
                if (package is { } store && store.StartsWith("Mozilla.Firefox_", StringComparison.OrdinalIgnoreCase) && store.EndsWith("_n80bbvh6b1yt2", StringComparison.OrdinalIgnoreCase))
                {
                    return Release(_firefox);
                }

                if (Is(0, "Browser") && Is(1, "Tor Browser"))
                {
                    return Release(_tor);
                }

                return Folder(0)?.ToUpperInvariant() switch
                {
                    "MOZILLA FIREFOX" => Release(_firefox),
                    "FIREFOX DEVELOPER EDITION" => Named(_firefox, "Firefox Developer Edition"),
                    "FIREFOX NIGHTLY" => Named(_firefox, "Firefox Nightly"),
                    _ => ByProduct(),
                };

            default:
                return null;
        }

        // A known program in a folder no installer uses: the product its own version resource names, and nothing else.
        RunningBrowser? ByProduct() => (file, Product()) switch
        {
            ("chrome.exe", "Google Chrome") => Release(_chrome),
            ("chrome.exe", "Chromium") => Release(_chromium),
            ("msedge.exe", "Microsoft Edge") => Release(_edge),
            ("firefox.exe", "Firefox") => Release(_firefox),
            ("firefox.exe", "Firefox Developer Edition") => Named(_firefox, "Firefox Developer Edition"),
            ("firefox.exe", "Firefox Nightly") => Named(_firefox, "Firefox Nightly"),
            ("firefox.exe", "Tor Browser") => Release(_tor),
            _ => null,
        };
    }

    // The folders a path is in, nearest first.
    private static IEnumerable<string> Folders(string full)
    {
        for (string? folder = Path.GetDirectoryName(full); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            string name = Path.GetFileName(folder);
            if (name.Length == 0)
            {
                yield break;
            }

            yield return name;
        }
    }

    // The package folder a path is in, under Windows' own WindowsApps folder, or null.
    private static string? Package(string[] folders)
    {
        int at = Array.FindIndex(folders, name => string.Equals(name, "WindowsApps", StringComparison.OrdinalIgnoreCase));
        return at > 0 ? folders[at - 1] : null;
    }

    private static bool IsVersion(string? name) => name is { Length: > 0 } && name.All(c => char.IsAsciiDigit(c) || c == '.') && char.IsAsciiDigit(name[0]);

    // What a program's version resource names as its product, or null when it cannot be read.
    private static string? ProductOf(string path)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(path).ProductName?.Trim();
        }
        catch (Exception error) when (error is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
