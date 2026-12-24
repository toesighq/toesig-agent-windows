using System.Runtime.Versioning;
using Microsoft.Win32;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Install;
using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S16-AC1) @ac(W35-S16-AC2) Toesig's per-user installation (ADR-0072): the package copied into the user's own program folder, a
/// per-user uninstall entry Windows lists, and no startup entry; removed with nothing left (the startup entry, the browsers' registration,
/// the uninstall entry, the agent's data and, once the uninstaller has exited, the program folder), and nothing outside Toesig's own ever
/// removed. Shown on folders and a registry key of the test's own, never the user's real ones.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class InstallTests
{
    public static void Run(Harness h)
    {
        string root = Path.Combine(Path.GetTempPath(), "toesig-install-" + Guid.NewGuid().ToString("N"));
        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try
        {
            using RegistryKey user = Registry.CurrentUser.CreateSubKey(keyName);
            var places = new InstallPlaces(Path.Combine(root, "Programs", "Toesig"), Path.Combine(root, "Data", "Toesig"), user);
            Installing(h, root, places);
            Removing(h, root, places);
            TellingTheSchool(h, root);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void Installing(Harness h, string root, InstallPlaces places)
    {
        h.Section("the package installed into the user's own program folder, listed for removal, and never set to start (W35-S16-AC1)");

        string package = Path.Combine(root, "package");
        Directory.CreateDirectory(Path.Combine(package, "runtimes"));
        File.WriteAllBytes(Path.Combine(package, Installation.AgentProgram), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(package, "Toesig.Supervisor.exe"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(package, "runtimes", "native.dll"), "a library");
        File.WriteAllText(Path.Combine(package, "desktop.ini"), "Windows' own");
        File.SetAttributes(Path.Combine(package, "desktop.ini"), FileAttributes.Hidden | FileAttributes.System);

        string empty = Path.Combine(root, "not-a-package");
        Directory.CreateDirectory(empty);
        h.Expect(Throws<ArgumentException>(() => Installation.Install(empty, places, "0.1.0")) && !Directory.Exists(places.Programs), "a folder that is not Toesig's package installs nothing");

        string downloads = Path.Combine(root, "downloads");
        Directory.CreateDirectory(downloads);
        File.WriteAllBytes(Path.Combine(downloads, Installation.AgentProgram), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(downloads, "holiday photos.jpg"), "a family's own file");
        h.Expect(Throws<ArgumentException>(() => Installation.Install(downloads, places, "0.1.0")) && !Directory.Exists(places.Programs), "a folder holding more than the package (a Downloads folder it was unpacked into) installs nothing, and copies none of it");
        h.Expect(Throws<ArgumentException>(() => Installation.Install(package, places with { Programs = Path.Combine(root, "Programs", "Other") }, "0.1.0")) && Throws<ArgumentException>(() => Installation.Install(package, places with { Programs = Path.Combine(package, "Toesig") }, "0.1.0")), "nor into a folder not named Toesig, or inside the package itself");

        string agent = Installation.Install(package, places, "0.1.0");
        h.Expect(agent == Path.Combine(places.Programs, Installation.AgentProgram) && File.Exists(agent) && File.Exists(Path.Combine(places.Programs, "runtimes", "native.dll")), "the package, folders and all, is copied into the program folder");
        h.Expect(!File.Exists(Path.Combine(places.Programs, "desktop.ini")), "while a hidden file Windows put there is neither copied nor taken for more than the package");
        using (RegistryKey? entry = places.User.OpenSubKey(Installation.UninstallKey))
        {
            h.Expect(entry?.GetValue("DisplayName") as string == "Toesig" && entry.GetValue("DisplayVersion") as string == "0.1.0" && entry.GetValue("UninstallString") as string == $"\"{agent}\" uninstall", "a per-user uninstall entry names Toesig, its version and how to remove it");
            h.Expect(entry?.GetValue("InstallLocation") as string == Path.GetFullPath(places.Programs) && entry.GetValue("NoModify") is 1 && entry.GetValue("NoRepair") is 1, "with where it is, and no modify or repair Toesig does not offer");
        }

        h.Expect(StartupEntry.Read(places.User) is null, "and no startup entry: setup writes that, last");
        File.WriteAllText(Path.Combine(places.Programs, "current"), "0.1.5");
        File.WriteAllText(Path.Combine(places.Programs, "previous"), "0.1.4");
        h.Expect(Installation.Install(package, places, "0.2.0") == agent && !File.Exists(Path.Combine(places.Programs, "current")) && !File.Exists(Path.Combine(places.Programs, "previous")), "installed again, an update's pointers are cleared, so the package just installed is what starts");
        h.Expect(Installation.Install(package, places, "0.2.0") == agent && places.User.OpenSubKey(Installation.UninstallKey)?.GetValue("DisplayVersion") as string == "0.2.0", "installed again, the files and the entry are replaced");
    }

    private static void Removing(Harness h, string root, InstallPlaces places)
    {
        h.Section("removed with nothing left, and nothing outside Toesig's own ever removed (W35-S16-AC2)");

        StartupEntry.Write(places.User, Path.Combine(places.Programs, "Toesig.Supervisor.exe"));
        string bridge = Path.Combine(places.Programs, "Toesig.Bridge.exe");
        File.WriteAllBytes(bridge, [0x4D, 0x5A]);
        _ = NativeMessagingRegistration.Register(places.User, Path.Combine(places.Data, "native-messaging"), bridge);
        File.WriteAllText(Path.Combine(places.Data, "credential"), "a credential");
        File.WriteAllText(Path.Combine(places.Data, "agent.log"), "a log");
        string beside = Path.Combine(root, "Data", "Other");
        Directory.CreateDirectory(beside);
        File.WriteAllText(Path.Combine(beside, "theirs.txt"), "another program's");

        // @ac(W52-S12-AC1) Until W52-S12 the entry was kept when anything was left, "so Toesig can be removed again from Settings", while the
        // program folder went all the same once the uninstaller exited: Settings went on listing a Toesig whose Uninstall had nothing to run.
        string held = Path.Combine(places.Data, "held.log");
        using (var holding = new FileStream(held, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            IReadOnlyList<string> partly = Installation.RemoveAllButPrograms(places, () => { });
            h.Expect(partly.SequenceEqual(["the agent's data"]), "a file still held open is said as left");
            h.Expect(places.User.OpenSubKey(Installation.UninstallKey) is null, "and the entry in Settings goes all the same: the program folder goes once the uninstaller exits, so its Uninstall would have nothing left to run");
        }

        _ = NativeMessagingRegistration.Register(places.User, Path.Combine(places.Data, "native-messaging"), bridge);
        // An earlier version's key under Brave's own name, which this version never writes (W50-S1-AC1), as a computer updated from it has.
        const string brave = @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.toesig.bridge";
        using (RegistryKey earlier = places.User.CreateSubKey(brave, writable: true))
        {
            earlier.SetValue("", Path.Combine(places.Data, "native-messaging", "com.toesig.bridge.json"), RegistryValueKind.String);
        }

        File.WriteAllText(Path.Combine(places.Data, "credential"), "a credential");
        StartupEntry.Write(places.User, Path.Combine(places.Programs, "Toesig.Supervisor.exe"));
        var order = new List<string>();
        IReadOnlyList<string> left = Installation.RemoveAllButPrograms(places, () => order.Add($"stopped with the startup entry {(StartupEntry.Read(places.User) is null ? "gone" : "there")}"));
        h.Expect(order.SequenceEqual(["stopped with the startup entry there", "stopped with the startup entry gone"]), "this user's Toesig programs are stopped first, before anything is removed, and again once no browser can start the bridge");
        h.Expect(left.Count == 0, "and everything is removed, nothing said as left");
        h.Expect(StartupEntry.Read(places.User) is null && places.User.OpenSubKey(Installation.UninstallKey) is null, "the startup entry and the uninstall entry are gone");
        h.Expect(NativeMessagingRegistration.Browsers.All(b => places.User.OpenSubKey(b.Key) is null), "and so is each browser's registration");
        // @ac(W50-S1-AC3) The uninstaller takes every key the agent may have written, an earlier version's under Brave's own name included, and the
        // keys above them it made for browsers that are not installed, left holding nothing.
        h.Expect(places.User.OpenSubKey(brave) is null && places.User.OpenSubKey(@"Software\BraveSoftware") is null, "an earlier version's key under Brave's own name included");
        string[] made = [@"Software\Google", @"Software\Chromium", @"Software\Microsoft\Edge", @"Software\Mozilla"];
        h.Expect(made.All(key => places.User.OpenSubKey(key) is null), "and the keys made for them, left holding nothing, with them");
        h.Expect(places.User.OpenSubKey(@"Software\Microsoft\Windows") is not null, "while the key above Edge's, which holds Windows' own branch (the startup entry's), stays");
        h.Expect(!Directory.Exists(places.Data), "and the agent's data, the credential with it");
        h.Expect(File.Exists(Path.Combine(beside, "theirs.txt")), "while another program's folder beside it is untouched");
        h.Expect(Directory.Exists(places.Programs), "the program folder is left for after the uninstaller exits");

        h.Expect(!Installation.IsProgramFolder(beside, places) && !Installation.IsProgramFolder(root, places), "a folder other than the one named is never taken for Toesig's program folder");
        h.Expect(Throws<InvalidOperationException>(() => Installation.RemoveProgramsAfterExit(places with { Programs = beside }, TimeSpan.FromSeconds(1))) && Directory.Exists(beside), "and is never removed");
        string elsewhere = Path.Combine(root, "Elsewhere", "Toesig");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllBytes(Path.Combine(elsewhere, Installation.AgentProgram), [0x4D, 0x5A]);
        h.Expect(!Installation.IsProgramFolder(elsewhere, places), "not even another folder named Toesig holding the agent's program");
        string emptied = Path.Combine(root, "Empty", "Toesig");
        Directory.CreateDirectory(emptied);
        h.Expect(!Installation.IsProgramFolder(emptied, places with { Programs = emptied }), "nor is the named folder if it does not hold the agent's program");

        string odd = Path.Combine(root, "50%", "Toesig");
        Directory.CreateDirectory(odd);
        File.WriteAllBytes(Path.Combine(odd, Installation.AgentProgram), [0x4D, 0x5A]);
        h.Expect(Installation.IsProgramFolder(odd, places with { Programs = odd }) && Throws<InvalidOperationException>(() => Installation.RemoveProgramsAfterExit(places with { Programs = odd }, TimeSpan.FromSeconds(1))) && Directory.Exists(odd), "a program folder whose path the command interpreter would read as more than a path is never handed to it");
        var busy = new FileStream(Path.Combine(places.Programs, Installation.AgentProgram), FileMode.Open, FileAccess.Read, FileShare.None);
        Installation.RemoveProgramsAfterExit(places, TimeSpan.FromSeconds(1));
        Thread.Sleep(TimeSpan.FromSeconds(3));
        bool stillThere = Directory.Exists(places.Programs);
        busy.Dispose();
        h.Expect(stillThere && Eventually.Reaches(() => Directory.Exists(places.Programs) ? 0 : 1, 1, TimeSpan.FromSeconds(30)), "a program folder still busy when the removal starts (the uninstaller closing) is tried again until it is gone");
        h.Expect(Directory.Exists(beside) && Directory.Exists(Path.Combine(root, "Programs")), "and nothing above or beside it");
    }

    private static bool Throws<T>(Action act)
        where T : Exception
    {
        try
        {
            act();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    // @ac(W35-S22-AC8) The school told of an uninstall before the credential goes (W12-S3-AC6, W11-S6-AC1): the server's route, with the
    // credential and nothing else, and what the parent reads says whether the school was told; until W35-S22 the uninstaller told nobody and
    // its question said the school would see the computer was no longer supervised.
    private static void TellingTheSchool(Harness h, string root)
    {
        h.Section("the school told of the uninstall, before the credential goes, and the parent told whether it was (W35-S22-AC8)");

        string server = "https" + "://" + "school.example";
        LaunchConfiguration where = LaunchConfiguration.Create(server, "wss" + "://" + "school.example/ws", Guid.NewGuid().ToString("D"), [Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))], null).Configuration
            ?? throw new InvalidOperationException("the configuration is refused");
        var store = new CredentialStore(Path.Combine(root, "credential-" + Guid.NewGuid().ToString("N")));
        byte[] secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        store.Save(where, Guid.NewGuid(), secret);
        var lines = new List<string>();

        var heard = new Answering(System.Net.HttpStatusCode.OK);
        using (var pinned = new System.Net.Http.HttpMessageInvoker(heard))
        {
            UninstallNotice told = SchoolNotice.TellAsync(where, store, pinned, lines.Add).GetAwaiter().GetResult();
            System.Net.Http.HttpRequestMessage? request = heard.Requests.SingleOrDefault();
            h.Expect(told == UninstallNotice.Told && request is not null && request.Method == System.Net.Http.HttpMethod.Post && request.RequestUri == new Uri(server + "/api/device/uninstall"), "the uninstall posts to the server's route on the school's own server");
            h.Expect(request?.Headers.Authorization is { Scheme: "Bearer" } bearer && bearer.Parameter == System.Buffers.Text.Base64Url.EncodeToString(secret), "with the device credential, as every credentialed call presents it");
            h.Expect(request is not null && request.Content is null, "and no body and no content type, which the route would refuse with an empty body");
            h.Expect(lines.Contains("the school was told this computer is being uninstalled"), "said in the log");
        }

        using (var refusing = new System.Net.Http.HttpMessageInvoker(new Answering(System.Net.HttpStatusCode.Unauthorized)))
        {
            h.Expect(SchoolNotice.TellAsync(where, store, refusing, lines.Add).GetAwaiter().GetResult() == UninstallNotice.NotTold, "a refusal is not counted as told");
        }

        using (var silent = new System.Net.Http.HttpMessageInvoker(new Answering(null)))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            UninstallNotice told = SchoolNotice.TellAsync(where, store, silent, lines.Add, TimeSpan.FromMilliseconds(300)).GetAwaiter().GetResult();
            h.Expect(told == UninstallNotice.NotTold && clock.Elapsed < TimeSpan.FromSeconds(5), "a school that does not answer is given up on in its time, and is not counted as told");
        }

        var nothing = new CredentialStore(Path.Combine(root, "none-" + Guid.NewGuid().ToString("N")));
        var unused = new Answering(System.Net.HttpStatusCode.OK);
        using (var pinned = new System.Net.Http.HttpMessageInvoker(unused))
        {
            h.Expect(SchoolNotice.TellAsync(where, nothing, pinned, lines.Add).GetAwaiter().GetResult() == UninstallNotice.NoSchool && unused.Requests.Count == 0, "with no credential kept, nothing is sent: a computer never set up with a school has no school to tell");
        }

        // @ac(W44-S2-AC7) The independent review before the first release to a family (W35-S18-AC6, R7-4 and R1-3): every credential that could not be
        // opened was "no school to tell", so a parent whose computer was set up with a school, its credential damaged or kept for another
        // server, was told it never was, and the school was never told either. Only a computer that keeps no credential has no school.
        string damagedPath = Path.Combine(root, "damaged-" + Guid.NewGuid().ToString("N"));
        new CredentialStore(damagedPath).Save(where, Guid.NewGuid(), System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        File.WriteAllBytes(damagedPath, System.Security.Cryptography.RandomNumberGenerator.GetBytes(64));
        LaunchConfiguration elsewhere = LaunchConfiguration.Create("https" + "://" + "other.example", "wss" + "://" + "other.example/ws", Guid.NewGuid().ToString("D"), [Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))], null).Configuration
            ?? throw new InvalidOperationException("the other configuration is refused");
        var notOpened = new Answering(System.Net.HttpStatusCode.OK);
        using (var pinned = new System.Net.Http.HttpMessageInvoker(notOpened))
        {
            h.Expect(SchoolNotice.TellAsync(where, new CredentialStore(damagedPath), pinned, lines.Add).GetAwaiter().GetResult() == UninstallNotice.NotTold, "a credential kept but damaged: the school could not be told, never that there was no school");
            h.Expect(SchoolNotice.TellAsync(elsewhere, store, pinned, lines.Add).GetAwaiter().GetResult() == UninstallNotice.NotTold, "and one kept for another server: the same, could not be told");
            h.Expect(notOpened.Requests.Count == 0, "and nothing is sent without a credential that opens");
        }

        h.Expect(SchoolNotice.WithoutConfiguration(launchFileExists: true, credentialFileExists: false) == UninstallNotice.NotTold && SchoolNotice.WithoutConfiguration(launchFileExists: false, credentialFileExists: false) == UninstallNotice.NoSchool, "a launch configuration there but unusable: could not be told; none at all and no credential: no school");
        // The security review of W44's diff: a credential kept with its launch configuration gone is a computer set up with a school.
        h.Expect(SchoolNotice.WithoutConfiguration(launchFileExists: false, credentialFileExists: true) == UninstallNotice.NotTold, "a credential kept with the launch configuration gone: set up, so could not be told, never no school");
        string installMode = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "InstallMode.cs"));
        h.Expect(installMode.Contains("SchoolNotice.WithoutConfiguration(File.Exists(launch), File.Exists(Toesig.Agent.Core.Enrolment.CredentialStore.DefaultPath))", StringComparison.Ordinal), "and the uninstaller asks it whether the launch configuration and the credential are there (its wiring, checked as text)");

        // The program folder goes only once the uninstaller has exited (RemoveProgramsAfterExit), so the closing words never say it already has
        // (the review, R5-5).
        h.Expect(UninstallCopy.Done([], UninstallNotice.Told).StartsWith("Toesig has been removed from this computer, but for its program files, which go once you close this message.", StringComparison.Ordinal), "the closing words say the program files go once the message is closed, never that they already have");

        h.Expect(UninstallCopy.Done([], UninstallNotice.Told).EndsWith(UninstallCopy.SchoolTold + " " + UninstallCopy.ExtensionStep, StringComparison.Ordinal) && UninstallCopy.Done([], UninstallNotice.NotTold).EndsWith(UninstallCopy.SchoolNotTold + " " + UninstallCopy.ExtensionStep, StringComparison.Ordinal), "what the parent reads at the end says whether the school was told");
        h.Expect(UninstallCopy.Done([], UninstallNotice.NoSchool).EndsWith(UninstallCopy.NoSchoolToTell + " " + UninstallCopy.ExtensionStep, StringComparison.Ordinal) && !UninstallCopy.Done([], UninstallNotice.NoSchool).Contains("stopped connecting", StringComparison.Ordinal), "and a computer never set up with a school is told there was none to tell, never that a school will see it stop connecting");

        // @ac(W52-S12-AC1) When something could not be removed, the last message names only steps that work once the program folder is gone:
        // the program files still go when it is closed, so nothing can be removed again from Settings, and the step is the Mac's, to ask the
        // school, who can help (the runbook's section 7 has the lines that do it). It used to say "Restart the computer, then remove Toesig
        // again from Settings."
        IReadOnlyList<string>[] partial = [["the agent's data"], ["the startup entry", "the browsers' registration"], ["the uninstall entry"]];
        foreach (UninstallNotice told in Enum.GetValues<UninstallNotice>())
        {
            foreach (IReadOnlyList<string> left in partial)
            {
                string said = UninstallCopy.Done(left, told);
                h.Expect(said.StartsWith($"Toesig has been removed from this computer, except {string.Join(" and ", left)}.", StringComparison.Ordinal), $"what could not be removed is named ({told}, {left.Count})");
                h.Expect(said.Contains(" Its program files go once you close this message. ", StringComparison.Ordinal) && said.Contains(" Ask your child's school to help remove what is left. ", StringComparison.Ordinal), $"the program files said to go once it is closed, never that they have, and the step is to ask the school ({told}, {left.Count})");
                h.Expect(!said.Contains("Settings", StringComparison.Ordinal) && !said.Contains("Restart", StringComparison.Ordinal) && !said.Contains("again", StringComparison.Ordinal), $"and no step that needs the program folder: nothing to remove again from Settings, no restart that would remove nothing ({told}, {left.Count})");
            }
        }

        h.Expect(UninstallCopy.All.Contains(UninstallCopy.Done(["the agent's data"], UninstallNotice.Told)), "and the partial message is among the words the honesty check walks");

        // @ac(W50-S9-AC2) The removal's last words, as the Mac's "Remove Toesig" ends (D183): the extension stays in each browser it was added
        // to, which the uninstall cannot reach, so the parent is told how to remove it there, in any browser, never Edge and Chrome alone.
        h.Equal(UninstallCopy.ExtensionStep, "If Toesig was added to a browser, remove it there too: open that browser's Extensions or Add-ons page and choose Remove beside Toesig.", "the step for the browser's half is the Mac's Remove Toesig's, word for word");
        h.Expect(Enum.GetValues<UninstallNotice>().All(told => UninstallCopy.Done([], told).EndsWith(" " + UninstallCopy.ExtensionStep, StringComparison.Ordinal) && UninstallCopy.Done(["the startup entry"], told).EndsWith(" " + UninstallCopy.ExtensionStep, StringComparison.Ordinal)), "and the uninstall's closing words end with it, whatever was removed and whether the school was told");
        h.Equal(UninstallCopy.ExtensionStep.Replace("remove it there too: ", "", StringComparison.Ordinal), Toesig.Agent.Core.Membership.WithdrawalCopy.BrowserStep, "in the same words as the withdrawal notice's step, as the Mac holds its two");
        h.Expect(UninstallCopy.All.Contains(UninstallCopy.ExtensionStep), "and it is among the words the honesty check walks");
        h.Expect(!UninstallCopy.Ask.Contains("no longer supervised", StringComparison.Ordinal) && UninstallCopy.Ask.Contains("If this computer can reach", StringComparison.Ordinal), "and the question before it promises nothing it cannot keep");
        string[] overclaims = [.. UninstallCopy.All.Where(text => Overclaim.Rule.IsMatch(text))];
        h.Expect(overclaims.Length == 0, overclaims.Length == 0 ? "no word of the uninstall's claims more than is true" : "overclaims: " + string.Join(" / ", overclaims));
    }

    // A server that answers every request with the status given, or never answers (null) until the caller gives up; it keeps what it was sent.
    private sealed class Answering(System.Net.HttpStatusCode? status) : System.Net.Http.HttpMessageHandler
    {
        public List<System.Net.Http.HttpRequestMessage> Requests { get; } = [];

        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (status is null)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            return new System.Net.Http.HttpResponseMessage(status ?? System.Net.HttpStatusCode.OK);
        }
    }
}
