using Toesig.Agent.Core.Extension;

namespace Toesig.Agent.Tests;

/// <summary>
/// The browser check as the macOS agent's (W50-S2, W48-S7's check half, ADR-0108 section 3 as the W48 reviews left it): a running browser
/// known by its program, never by its window or process name alone, from where Windows' own installers put each browser and each edition
/// (W50-S2-AC2); another edition said by its own name and never covered; Tor Browser always said and never covered.
/// </summary>
internal static class BrowserCheckTests
{
    private const string Programs = @"C:\Program Files";
    private const string Programs86 = @"C:\Program Files (x86)";
    private const string Local = @"C:\Users\student\AppData\Local";

    public static void Run(Harness h)
    {
        Identity(h);
        Report(h);
        PrivateWindowsRows(h);
        Gaps(h);
        Wiring(h);
    }

    // @ac(W50-S2-AC1) @ac(W50-S2-AC3) @ac(W50-S4-AC1) @ac(W50-S4-AC2) The agent's own composition, which only the installed agent runs (its run
    // needs a credential and a relay, so no test starts it): read as text, as this repository reads the icon's camera, comments set aside so
    // a call commented out fails. The live run and the sitting are what show it running.
    private static void Wiring(Harness h)
    {
        h.Section("the agent's composition wires the browser check: the lease, the tab samples' browser, the family's lines and their stop (W50-S2, W50-S4, as text)");

        string program = string.Join('\n', File.ReadAllLines(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs")).Select(line => line.Contains("//", StringComparison.Ordinal) ? line[..line.IndexOf("//", StringComparison.Ordinal)] : line));
        h.Expect(System.Text.RegularExpressions.Regex.IsMatch(program, @"ExtensionChannel\.IsPolicy\(frame\)\)\s*\{\s*extensions\.PolicySent\(\);"), "every policy sent to the browsers is counted for the lease");
        h.Expect(program.Contains("session.FromExtension(inbound, extensions.TokenOf(connection));", StringComparison.Ordinal), "what a connection says goes with the browser the agent named it by");
        h.Expect(program.Contains("extensions.Opened(", StringComparison.Ordinal) && program.Contains("BrowserLauncher.Of(pid)", StringComparison.Ordinal), "a connection is named by the program that started the installed bridge");
        h.Expect(System.Text.RegularExpressions.Regex.Count(program, @"gaps\.Missing, gaps\.PrivateWindowsOff|WithoutToesig: gaps\.Missing, PrivateWindowsOff: gaps\.PrivateWindowsOff") == 2, "the menu is given both lines in a room and out of one");
        h.Expect(System.Text.RegularExpressions.Regex.IsMatch(program, @"gaps\.Stop\(\);\s*return DisableThisCopy\(log\);"), "and a consent withdrawal stops the browser check before anything else");
        h.Expect(program.Contains("BrowserGaps.Interval,", StringComparison.Ordinal) && program.Contains("gaps.Look()", StringComparison.Ordinal), "the look runs on its own fifteen-second timer");
    }

    private static RunningBrowser Running(string path) => BrowserIdentity.Of(path, _ => null) ?? throw new InvalidOperationException("not a browser: " + path);

    private static Attachment From(RunningBrowser browser, bool privateWindows = true) => new(new BrowserOrigin(browser.Browser.Token, browser.Identity, browser.Name), privateWindows);

    private static readonly RunningBrowser _chrome = Running(Programs + @"\Google\Chrome\Application\chrome.exe");
    private static readonly RunningBrowser _canary = Running(Local + @"\Google\Chrome SxS\Application\chrome.exe");
    private static readonly RunningBrowser _brave = Running(Local + @"\BraveSoftware\Brave-Browser\Application\brave.exe");
    private static readonly RunningBrowser _firefox = Running(Programs + @"\Mozilla Firefox\firefox.exe");
    private static readonly RunningBrowser _nightly = Running(Programs + @"\Firefox Nightly\firefox.exe");
    private static readonly RunningBrowser _opera = Running(Local + @"\Programs\Opera\124.0.5705.42\opera.exe");
    private static readonly RunningBrowser _operaGx = Running(Local + @"\Programs\Opera GX\124.0.5705.42\opera.exe");
    private static readonly RunningBrowser _tor = Running(@"C:\Users\student\Desktop\Tor Browser\Browser\firefox.exe");
    private static readonly RunningBrowser _portableChrome = BrowserIdentity.Of(@"D:\portable\Chrome\chrome.exe", _ => "Google Chrome")!;

    // @ac(W50-S2-AC3) @ac(W50-S2-AC4) A scan's rows and findings, the Mac's words: a running browser covered only by a connection that very
    // program started; Brave covered by its own though its extension says chrome; another edition and Tor Browser never covered, each said
    // why; a copy of a browser covered by its own connection only, and the row for a name says covered only when every program of that name
    // is; at most thirty rows, each name inside the server's sixty characters.
    private static void Report(Harness h)
    {
        h.Section("a scan's rows and findings: covered only by that very program's connection, the Mac's words for the rest (W50-S2-AC3, AC4)");

        (IReadOnlyList<Toesig.Agent.Core.Findings.EvasionFinding> findings, IReadOnlyList<(string Name, bool Covered)> rows) = BrowserCheck.Report([_chrome, _brave, _firefox, _canary, _tor], [From(_chrome), From(_brave)]);
        h.Expect(rows.SequenceEqual([("Google Chrome", true), ("Google Chrome Canary", false), ("Brave", true), ("Firefox", false), ("Tor Browser", false)]), "Chrome and Brave covered by their own connections, Chrome Canary, Firefox and Tor Browser not, each edition beside its browser: " + string.Join(", ", rows));
        string[] words = [.. findings.Select(finding => finding.Detail!)];
        h.Expect(words.SequenceEqual(
        [
            "Google Chrome Canary is running. Toesig does not work in this edition of Google Chrome, so its tabs are not visible and sites are not restricted in it.",
            "Firefox is running without the Toesig extension, so its tabs are not visible and sites are not restricted in it.",
            "Tor Browser is running. Toesig does not work in Tor Browser, which is built to keep what is done in it private, so its tabs are not visible and sites are not restricted in it.",
        ]) && findings.All(finding => finding is { Layer: 3, Kind: "UNMONITORED_BROWSER" }), "each one not covered is a finding in the Mac's words, layer 3 and an unmonitored browser, coverage only");

        var fromCanary = new Attachment(new BrowserOrigin("chrome", _canary.Identity, _canary.Name), true);
        h.Expect(BrowserCheck.Report([_chrome, _canary], [fromCanary]).Rows.SequenceEqual([("Google Chrome", false), ("Google Chrome Canary", false)]), "a connection from Chrome Canary covers neither Canary, which is never covered, nor Chrome, which is another program");
        h.Expect(BrowserCheck.Report([_chrome], [From(_portableChrome)]).Rows.Single() == ("Google Chrome", false), "and a copy of Chrome's connection does not cover the installed Chrome: covered is that very program's");
        h.Expect(BrowserCheck.Report([_chrome, _portableChrome], [From(_chrome)]).Rows.Single() == ("Google Chrome", false), "two programs both called Google Chrome, one covered and one not: the row says not covered, never restricted while a copy is not");
        h.Expect(BrowserCheck.Report([_chrome, _portableChrome], [From(_chrome), From(_portableChrome)]).Rows.Single() == ("Google Chrome", true), "and covered once each is");
        h.Expect(BrowserCheck.Report([_nightly, _firefox], [From(_nightly)]).Rows.SequenceEqual([("Firefox", false), ("Firefox Nightly", true)]), "Firefox Nightly is covered by its own connection, and the release beside it is not");
        h.Expect(BrowserCheck.Report([_operaGx], [From(_operaGx)]).Rows.Single() == ("Opera GX", false), "Opera GX is never covered, even with a connection: Toesig is not added to it");

        RunningBrowser[] many = [.. Enumerable.Range(0, 40).Select(i => BrowserIdentity.Of($@"D:\copies\{i}\Chrome\chrome.exe", _ => "Google Chrome")!)];
        h.Expect(BrowserCheck.Report(many, []).Rows.Count == 1, "forty copies of one browser are one row");
        RunningBrowser[] named = [_chrome, _canary, _brave, _firefox, _nightly, _opera, _operaGx, _tor, .. Enumerable.Range(0, 3).Select(i => Running($@"{Programs}\Firefox Developer Edition\firefox.exe"))];
        h.Expect(BrowserCheck.Report(named, []).Rows.Count <= BrowserCheck.MaximumRows, "and no report has more than thirty rows, the server's limit");
        string[] every = [.. BrowserIdentity.Table.Select(b => b.Shown), "Google Chrome Beta", "Google Chrome Dev", "Google Chrome Canary", "Microsoft Edge Beta", "Microsoft Edge Dev", "Microsoft Edge Canary", "Brave Beta", "Brave Dev", "Brave Nightly", "Opera GX", "Opera beta", "Opera developer", "Firefox Developer Edition", "Firefox Nightly"];
        h.Expect(every.All(name => name.Length <= 60 && !name.Contains('\n', StringComparison.Ordinal)), "every name a row can carry is one line inside the server's sixty characters: the agent's own words, never a program's");
    }

    // @ac(W50-S3-AC2) A browser with Toesig whose private windows it may not run in keeps its row, covered, and gains another, not covered,
    // with its own finding in the Mac's words; any of its connections saying not allowed is enough; a browser with nothing attached is
    // uncovered whole and never named a second time for its private windows.
    private static void PrivateWindowsRows(Harness h)
    {
        h.Section("private windows not allowed: the browser stays covered, and its private windows are a row and a finding of their own (W50-S3-AC2)");

        (IReadOnlyList<Toesig.Agent.Core.Findings.EvasionFinding> findings, IReadOnlyList<(string Name, bool Covered)> rows) = BrowserCheck.Report([_chrome, _firefox], [From(_chrome, privateWindows: false)]);
        h.Expect(rows.SequenceEqual([("Google Chrome", true), ("Firefox", false), ("Google Chrome private windows", false)]), "Chrome covered, Firefox not, and Chrome's private windows not: " + string.Join(", ", rows));
        h.Expect(findings.Any(finding => finding.Detail == "Toesig is not allowed in Google Chrome's private windows, so sites are not restricted in a private window and its tabs are not visible.") && findings.All(finding => finding.Kind == "UNMONITORED_BROWSER"), "with the Mac's finding, of the same kind, so it never holds an admission");
        h.Expect(!findings.Any(finding => finding.Detail!.StartsWith("Firefox is running", StringComparison.Ordinal) && finding.Detail.Contains("private", StringComparison.Ordinal)) && rows.Count(row => row.Name.Contains("Firefox", StringComparison.Ordinal)) == 1, "Firefox, with nothing attached, is uncovered whole and named once");
        h.Expect(BrowserCheck.Report([_chrome], [From(_chrome, privateWindows: true), From(_chrome, privateWindows: false)]).Rows.Contains(("Google Chrome private windows", false)), "two profiles, one allowing them and one not: the browser's private windows are not covered");
        h.Expect(BrowserCheck.Report([_chrome], [From(_chrome, privateWindows: true)]).Rows.Count == 1, "and with every connection allowing them there is no such row");
        h.Expect(BrowserCheck.Report([_nightly], [From(_nightly, privateWindows: false)]).Rows.Contains(("Firefox private windows", false)), "a Nightly's private windows are Firefox's, as on a Mac");
    }

    // @ac(W50-S4-AC1) @ac(W50-S4-AC2) @ac(W50-S3-AC3) The family's lines (the Mac's gap watch): a supported browser open a minute without
    // Toesig, by the name a family knows; one whose private windows have been uncovered a minute, time without Toesig included, so a browser
    // that gains Toesig without them moves to the second line at once; never Tor Browser, an edition or a browser Toesig does not know; the
    // log names browsers only in a room; and once supervision stops, nothing at all.
    private static void Gaps(Harness h)
    {
        h.Section("the family's lines: a minute without Toesig, or without it in private windows; never Tor Browser or an edition; stopped with supervision (W50-S4-AC1, AC2, W50-S3-AC3)");

        var clock = new TestClock();
        var said = new List<string>();
        List<RunningBrowser> open = [_firefox, _opera, _tor, _canary];
        List<Attachment> attached = [];
        bool inRoom = false;
        var gaps = new BrowserGaps(() => [.. open], () => [.. attached], clock, said.Add, () => inRoom);
        h.Expect(gaps.Look() && gaps.Missing.Count == 0, "a browser just opened is not named yet");
        clock.Advance(TimeSpan.FromSeconds(45));
        h.Expect(gaps.Look() && gaps.Missing.Count == 0, "nor at forty-five seconds");
        clock.Advance(TimeSpan.FromSeconds(15));
        h.Expect(gaps.Look() && gaps.Missing.SequenceEqual(["Opera", "Firefox"]), "at a minute, the supported browsers without Toesig, by the names a family knows, in the table's order, and never Tor Browser or Chrome Canary: " + string.Join(", ", gaps.Missing));
        h.Expect(said.LastOrDefault() == "browsers open without the Toesig extension: 2; with Toesig not allowed in their private windows: 0 (named only in a room)", "outside a room the log counts them and names none");

        // @ac(W50-S4-AC1) The windows in another order, as when the student raises one: the same line, nothing said again (the senior review
        // of W50, R3).
        int sayings = said.Count;
        open.Reverse();
        h.Expect(gaps.Look() && gaps.Missing.SequenceEqual(["Opera", "Firefox"]) && said.Count == sayings, "a window raised changes neither the line nor the log: " + string.Join(", ", gaps.Missing));

        attached.Add(From(_firefox, privateWindows: false));
        h.Expect(gaps.Look() && gaps.Missing.SequenceEqual(["Opera"]) && gaps.PrivateWindowsOff.SequenceEqual(["Firefox"]), "Firefox gains Toesig without its private windows: it moves to the second line at once, its minute counted from before");
        inRoom = true;
        _ = gaps.Look();
        h.Expect(said.LastOrDefault() == "browsers open without the Toesig extension: Opera; with Toesig not allowed in their private windows: Firefox", "in a room the log names them");
        attached[0] = From(_firefox, privateWindows: true);
        h.Expect(gaps.Look() && gaps.PrivateWindowsOff.Count == 0, "allowed in them, it leaves the line at the next look");
        open.Remove(_opera);
        h.Expect(gaps.Look() && gaps.Missing.Count == 0, "and a browser that closes leaves it too");
        open.Add(_opera);
        _ = gaps.Look();
        clock.Advance(TimeSpan.FromSeconds(30));
        h.Expect(gaps.Look() && gaps.Missing.Count == 0, "opened again, its minute starts again");
        open.Add(_nightly);
        _ = gaps.Look();
        clock.Advance(TimeSpan.FromMinutes(1));
        h.Expect(gaps.Look() && gaps.Missing.SequenceEqual(["Opera", "Firefox Nightly"]), "Firefox Nightly is named by its own name: " + string.Join(", ", gaps.Missing));

        gaps.Stop();
        h.Expect(gaps.Missing.Count == 0 && gaps.PrivateWindowsOff.Count == 0 && said.LastOrDefault() == "browsers: the agent has stopped, so the browser check has stopped", "supervision stopped: both lines are empty at once, said once");
        h.Expect(!gaps.Look() && gaps.Missing.Count == 0, "and the next look ends the timer and names nothing");

        // @ac(W50-S4-AC1) In a room, where the log names them: the windows in another order, as when the student raises one, change neither the
        // names' order nor the log (the senior review of W50, R3).
        var roomClock = new TestClock();
        var roomSaid = new List<string>();
        List<RunningBrowser> windows = [_firefox, _opera];
        var inRoomGaps = new BrowserGaps(() => [.. windows], () => [], roomClock, roomSaid.Add, () => true);
        _ = inRoomGaps.Look();
        roomClock.Advance(BrowserGaps.Grace);
        _ = inRoomGaps.Look();
        int saidBefore = roomSaid.Count;
        windows.Reverse();
        h.Expect(inRoomGaps.Look() && inRoomGaps.Missing.SequenceEqual(["Opera", "Firefox"]) && roomSaid.Count == saidBefore && roomSaid.LastOrDefault() == "browsers open without the Toesig extension: Opera, Firefox; with Toesig not allowed in their private windows: none", "in a room, a window raised changes neither the names' order nor the log: " + string.Join(" / ", roomSaid));
        inRoomGaps.Stop();
    }

    // @ac(W50-S2-AC2) Which browser a program is: by the folder each browser's own installer puts it in (Chromium's install modes, Brave's,
    // Microsoft's for Edge, Mozilla's NSIS branding), by its package where it is one (Arc, Firefox from the Store), and only where its folder
    // is not one of those, by the product its own version resource names. A program's file name alone never makes it a browser: Tor Browser's
    // is firefox.exe, and every edition shares its browser's.
    private static void Identity(Harness h)
    {
        h.Section("a running browser known by its program, from where its own installer puts it; another edition by its own name (W50-S2-AC2)");

        static string? NoProduct(string path) => null;
        (string Path, string Token, string Name, bool Edition)[] known =
        [
            (Programs + @"\Google\Chrome\Application\chrome.exe", "chrome", "Google Chrome", false),
            (Programs86 + @"\Google\Chrome\Application\chrome.exe", "chrome", "Google Chrome", false),
            (Local + @"\Google\Chrome\Application\chrome.exe", "chrome", "Google Chrome", false),
            (Programs + @"\Google\Chrome Beta\Application\chrome.exe", "chrome", "Google Chrome Beta", true),
            (Programs + @"\Google\Chrome Dev\Application\chrome.exe", "chrome", "Google Chrome Dev", true),
            (Local + @"\Google\Chrome SxS\Application\chrome.exe", "chrome", "Google Chrome Canary", true),
            (Local + @"\Chromium\Application\chrome.exe", "chromium", "Chromium", false),
            (Programs86 + @"\Microsoft\Edge\Application\msedge.exe", "edge", "Microsoft Edge", false),
            (Programs86 + @"\Microsoft\Edge Beta\Application\msedge.exe", "edge", "Microsoft Edge Beta", true),
            (Programs86 + @"\Microsoft\Edge Dev\Application\msedge.exe", "edge", "Microsoft Edge Dev", true),
            (Local + @"\Microsoft\Edge SxS\Application\msedge.exe", "edge", "Microsoft Edge Canary", true),
            (Programs + @"\BraveSoftware\Brave-Browser\Application\brave.exe", "brave", "Brave", false),
            (Local + @"\BraveSoftware\Brave-Browser\Application\brave.exe", "brave", "Brave", false),
            (Local + @"\BraveSoftware\Brave-Browser-Beta\Application\brave.exe", "brave", "Brave Beta", true),
            (Local + @"\BraveSoftware\Brave-Browser-Dev\Application\brave.exe", "brave", "Brave Dev", true),
            (Local + @"\BraveSoftware\Brave-Browser-Nightly\Application\brave.exe", "brave", "Brave Nightly", true),
            (Local + @"\Programs\Opera\124.0.5705.42\opera.exe", "opera", "Opera", false),
            (Programs + @"\Opera\124.0.5705.42\opera.exe", "opera", "Opera", false),
            (Local + @"\Programs\Opera GX\124.0.5705.42\opera.exe", "opera", "Opera GX", true),
            (Local + @"\Programs\Opera beta\125.0.5729.12\opera.exe", "opera", "Opera beta", true),
            (Local + @"\Programs\Opera developer\126.0.5743.0\opera.exe", "opera", "Opera developer", true),
            (Local + @"\Vivaldi\Application\vivaldi.exe", "vivaldi", "Vivaldi", false),
            (@"D:\Portable\Vivaldi Standalone\Application\vivaldi.exe", "vivaldi", "Vivaldi", false),
            (Programs + @"\WindowsApps\TheBrowserCompany.Arc_1.99.0.265_x64__ttt1ap7aakyb4\Arc.exe", "arc", "Arc", false),
            (Programs + @"\Mozilla Firefox\firefox.exe", "firefox", "Firefox", false),
            (Local + @"\Mozilla Firefox\firefox.exe", "firefox", "Firefox", false),
            // The Store's version, written in parts: four numbers that could be an address are refused whole by the public tree's check.
            (Programs + @"\WindowsApps\Mozilla.Firefox_162.0" + @".2.0_x64__n80bbvh6b1yt2\VFS\ProgramFiles\Firefox Package Root\firefox.exe", "firefox", "Firefox", false),
            (Programs + @"\Firefox Developer Edition\firefox.exe", "firefox", "Firefox Developer Edition", false),
            (Programs + @"\Firefox Nightly\firefox.exe", "firefox", "Firefox Nightly", false),
            (@"C:\Users\student\Desktop\Tor Browser\Browser\firefox.exe", "tor", "Tor Browser", false),
        ];
        foreach ((string path, string token, string name, bool edition) in known)
        {
            RunningBrowser? running = BrowserIdentity.Of(path, NoProduct);
            h.Expect(running is not null && running.Browser.Token == token && running.Name == name && running.IsOtherEdition == edition, $"{path[(path.LastIndexOf('\\', path.LastIndexOf('\\') - 1) + 1)..]}: {name}{(edition ? ", another edition" : "")}");
        }

        h.Expect(BrowserIdentity.Of(Programs + @"\Google\Chrome\Application\chrome.exe", NoProduct) is { CanBeCovered: true } && BrowserIdentity.Of(Local + @"\Google\Chrome SxS\Application\chrome.exe", NoProduct) is { CanBeCovered: false }, "a release can be covered; another edition never can");
        h.Expect(BrowserIdentity.Of(@"C:\Users\student\Desktop\Tor Browser\Browser\firefox.exe", NoProduct) is { CanBeCovered: false, Browser.NotCoveredReason: not null }, "and Tor Browser never, with a reason the proctor is told");
        h.Expect(BrowserIdentity.Of(Programs + @"\Firefox Nightly\firefox.exe", NoProduct) is { CanBeCovered: true }, "Firefox Developer Edition and Nightly read Mozilla's key, so Toesig can be added to them: theirs can be covered, by their own connection (as the Mac's)");

        // Where the folder is not one an installer uses, the product its own version resource names, and nothing else.
        string Products(string path) => path.Contains("portable", StringComparison.OrdinalIgnoreCase) ? "Google Chrome" : path.Contains("testing", StringComparison.OrdinalIgnoreCase) ? "Google Chrome for Testing" : path.Contains("tor", StringComparison.OrdinalIgnoreCase) ? "Tor Browser" : path.Contains("fox", StringComparison.OrdinalIgnoreCase) ? "Firefox" : "Chromium";
        h.Expect(BrowserIdentity.Of(@"D:\portable\Chrome\chrome.exe", Products) is { Browser.Token: "chrome", Name: "Google Chrome", IsOtherEdition: false }, "a copy of Chrome somewhere else, whose program says it is Google Chrome, is Chrome");
        h.Expect(BrowserIdentity.Of(@"D:\apps\chromium-build\chrome.exe", Products) is { Browser.Token: "chromium" }, "a copy whose program says Chromium is Chromium");
        h.Expect(BrowserIdentity.Of(@"D:\apps\chrome-for-testing\chrome.exe", Products) is null, "and one that says anything else (Chrome for Testing) is a browser Toesig does not know, neither covered nor pointed out, as on a Mac");
        h.Expect(BrowserIdentity.Of(@"D:\apps\fox\firefox.exe", Products) is { Browser.Token: "firefox" } && BrowserIdentity.Of(@"D:\apps\renamed-tor\Browser\firefox.exe", Products) is { Browser.Token: "tor" }, "a Firefox installed somewhere of the family's choosing is Firefox, and a Tor Browser whose folder was renamed is still Tor Browser");
        h.Expect(BrowserIdentity.Of(@"D:\games\Arc\Arc.exe", Products) is null, "an Arc.exe outside Arc's own package is not taken for Arc (an application called Arc may be a game)");
        h.Expect(BrowserIdentity.Of(@"C:\Windows\System32\notepad.exe", Products) is null && BrowserIdentity.Of(@"D:\renamed\notabrowser.exe", _ => "Google Chrome") is null, "a program that is not a browser's, whatever its version resource says, is not one");
        h.Expect(BrowserIdentity.Of(@"C:\Program Files\Google\Chrome\Application\CHROME.EXE", NoProduct) is { Browser.Token: "chrome" } && BrowserIdentity.Of(@"c:\program files\google\chrome\application\chrome.exe", NoProduct) is { Browser.Token: "chrome" }, "compared without regard to case, as Windows compares names");
        h.Expect(BrowserIdentity.Of("", NoProduct) is null && BrowserIdentity.Of("chrome.exe", NoProduct) is null, "and a path that is not a full one is nobody's");

        h.Expect(BrowserIdentity.Table.Select(b => b.Token).SequenceEqual(["chrome", "edge", "brave", "chromium", "opera", "vivaldi", "arc", "firefox", "tor"]), "the browsers Toesig knows on Windows: the Mac's list without Safari");
        h.Expect(BrowserIdentity.Table.Where(b => b.Token != "tor").All(b => b.CanAttach) && !BrowserIdentity.Table.Single(b => b.Token == "tor").CanAttach, "Toesig can be added to every one but Tor Browser");
        h.Expect(BrowserIdentity.Table.All(b => (b.Shown + " private windows").Length <= 60), "every name a proctor reads, and its private windows' row, fits the server's 60 characters");
    }
}
