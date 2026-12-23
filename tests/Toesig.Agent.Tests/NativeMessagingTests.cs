using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Install;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S14-AC5) The native-messaging host registered for this Windows user only, for the extension alone, and removed again (ADR-0037,
/// ADR-0108): under the keys each supported browser reads, Chrome's, Chromium's, Edge's and Mozilla's, each naming a manifest in the agent's
/// own folder, the Chromium family's naming the extension's id and Firefox's its add-on ID; Brave's own key, which Brave never reads, no
/// longer written and removed where an earlier version wrote it; every key written whether or not its browser is installed; removal taking
/// every key the agent may have written, both manifests and the keys left holding nothing; and only an agent running from the installed
/// program folder, or a development build whose hooks name a scratch key and folder, ever writing anything. Shown on a test's own key under
/// HKCU\Software\ToesigTests and its own folders, never the user's real ones.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class NativeMessagingTests
{
    private const string Chrome = @"Software\Google\Chrome\NativeMessagingHosts\com.toesig.bridge";
    private const string Chromium = @"Software\Chromium\NativeMessagingHosts\com.toesig.bridge";
    private const string Edge = @"Software\Microsoft\Edge\NativeMessagingHosts\com.toesig.bridge";
    private const string Mozilla = @"Software\Mozilla\NativeMessagingHosts\com.toesig.bridge";
    private const string Brave = @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.toesig.bridge";

    public static void Run(Harness h)
    {
        Keys(h);
        Retired(h);
        Manifests(h);
        Interrupted(h);
        Removal(h);
        Place(h);
        AtTheStart(h);
        Hooks(h);
        Wiring(h);
    }

    // @ac(W50-S1-AC1) The keys each browser reads, written for this user only: Chrome's (read by Chrome in every channel and by Brave, Opera,
    // Vivaldi and Arc; by Edge and Chromium after their own), Chromium's (read first by Chromium, Brave, Vivaldi and Arc), Edge's (read first
    // by Edge) and Mozilla's (Firefox's, and Tor Browser's, which Toesig never covers); never Brave's own, which Brave never reads.
    private static void Keys(Harness h)
    {
        h.Section("the keys each supported browser reads, written for this user only, and Brave's own key no longer (W50-S1-AC1)");

        h.Expect(NativeMessagingRegistration.Browsers.Select(b => b.Key).SequenceEqual([Chrome, Chromium, Edge, Mozilla]), "the keys written are Chrome's, Chromium's, Edge's and Mozilla's, each under the user's own Software key, and no other");
        h.Expect(NativeMessagingRegistration.Browsers.Select(b => b.Browser).SequenceEqual(["Chrome", "Chromium", "Edge", "Firefox"]), "each named for the browser whose own key it is");
        h.Expect(NativeMessagingRegistration.Browsers.Select(b => b.Manifest).SequenceEqual([NativeManifest.Chromium, NativeManifest.Chromium, NativeManifest.Chromium, NativeManifest.Firefox]), "Mozilla's names Firefox's manifest, and the other three the Chromium family's");
        h.Expect(NativeMessagingRegistration.Retired.SequenceEqual([Brave]) && NativeMessagingRegistration.Browsers.All(b => b.Key != Brave), "Brave's own key is retired: never written, since Brave reads Chromium's key and then Chrome's");

        using var scratch = new Scratch();
        NativeManifests written = NativeMessagingRegistration.Register(scratch.Root, scratch.Hosts, scratch.Bridge);
        foreach ((string browser, string key, NativeManifest manifest) in NativeMessagingRegistration.Browsers)
        {
            using RegistryKey? opened = scratch.Root.OpenSubKey(key);
            string expected = manifest == NativeManifest.Firefox ? written.Firefox : written.Chromium;
            h.Expect(opened?.GetValue("") as string == expected && opened.GetValueKind("") == RegistryValueKind.String, $"{browser}'s key names its manifest by its full path, as a string value");
        }

        h.Expect(scratch.Root.OpenSubKey(Brave) is null && scratch.Root.OpenSubKey(@"Software\BraveSoftware") is null, "and nothing at all is written under Brave's own key");

        // What each browser reads, and the source that says so, recorded where the keys are (the research's table, kept with the code).
        string source = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent.Core", "Extension", "NativeMessagingRegistration.cs"));
        string[] recorded = ["launch_context_win.cc", "Edge native-messaging page", "brave_main_delegate.cc", "Opera's message-passing page", "Vivaldi's published source", "ArcCore.dll", "NativeManifests.sys.mjs", "Tor Browser"];
        string[] missing = [.. recorded.Where(name => !source.Contains(name, StringComparison.Ordinal))];
        h.Expect(missing.Length == 0, missing.Length == 0 ? "the registration's source records what each browser reads and where that was read" : "the registration's source no longer records: " + string.Join(", ", missing));
    }

    // @ac(W50-S1-AC1) Brave's own key, which earlier versions wrote, removed wherever it was: with the keys above it that Toesig made for a Brave
    // that is not installed, and never a key that holds anything of Brave's or of another program's.
    private static void Retired(Harness h)
    {
        h.Section("Brave's own key, written by earlier versions, removed where it is, and nothing of Brave's or another program's with it (W50-S1-AC1)");

        using var scratch = new Scratch();
        Plant(scratch.Root, Brave, "an earlier version's manifest");
        Plant(scratch.Root, @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.other.host", "another program's manifest");
        NativeMessagingRegistration.RemoveRetired(scratch.Root);
        h.Expect(scratch.Root.OpenSubKey(Brave) is null, "an earlier version's key under Brave's own name is removed");
        h.Expect(scratch.Root.OpenSubKey(@"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.other.host")?.GetValue("") as string == "another program's manifest", "while another program's host beside it is left as it was");

        scratch.Root.DeleteSubKeyTree(@"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.other.host");
        Plant(scratch.Root, Brave, "an earlier version's manifest");
        using (RegistryKey installed = scratch.Root.CreateSubKey(@"Software\BraveSoftware\Brave-Browser", writable: true))
        {
            installed.SetValue("lastrun", "Brave's own", RegistryValueKind.String);
        }

        NativeMessagingRegistration.RemoveRetired(scratch.Root);
        h.Expect(scratch.Root.OpenSubKey(@"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts") is null && scratch.Root.OpenSubKey(@"Software\BraveSoftware\Brave-Browser")?.GetValue("lastrun") as string == "Brave's own", "with Brave installed, the key above it left empty goes, and Brave's own key, holding its own value, stays");

        scratch.Root.DeleteSubKeyTree(@"Software\BraveSoftware");
        Plant(scratch.Root, Brave, "an earlier version's manifest");
        NativeMessagingRegistration.RemoveRetired(scratch.Root);
        h.Expect(scratch.Root.OpenSubKey(@"Software\BraveSoftware") is null && scratch.Root.OpenSubKey("Software") is not null, "with no Brave here, every key Toesig made for it goes, holding nothing, and never the Software key itself");
        NativeMessagingRegistration.RemoveRetired(scratch.Root);
        h.Expect(scratch.Root.OpenSubKey(@"Software\BraveSoftware") is null, "and removing it again, with nothing there, fails nothing");
    }

    // @ac(W50-S1-AC2) Firefox's manifest is its own file holding exactly the five properties Firefox's schema allows, the add-on ID alone allowed;
    // the Chromium family's is as it was, the one Chrome id alone allowed.
    private static void Manifests(Harness h)
    {
        h.Section("Firefox's manifest its own file with the five properties Firefox allows, and the Chromium family's unchanged (W50-S1-AC2)");

        using var scratch = new Scratch();
        NativeManifests written = NativeMessagingRegistration.Register(scratch.Root, scratch.Hosts, scratch.Bridge);
        h.Expect(written.Chromium == NativeMessagingRegistration.ManifestPath(scratch.Hosts, NativeManifest.Chromium) && written.Firefox == NativeMessagingRegistration.ManifestPath(scratch.Hosts, NativeManifest.Firefox), "the registration says where each manifest is");
        h.Expect(written.Chromium != written.Firefox && Path.GetDirectoryName(written.Chromium) == scratch.Hosts && Path.GetDirectoryName(written.Firefox) == scratch.Hosts && File.Exists(written.Chromium) && File.Exists(written.Firefox), "two files, each its own, in the agent's native-messaging folder");

        // Each read only where the file is, so a manifest that is missing fails its checks rather than ending the suite.
        using (JsonDocument chromium = JsonDocument.Parse(File.Exists(written.Chromium) ? File.ReadAllText(written.Chromium) : "{}"))
        {
            JsonElement m = chromium.RootElement;
            h.Expect(m.EnumerateObject().Select(p => p.Name).SequenceEqual(["name", "description", "path", "type", "allowed_origins"]), "the Chromium family's manifest holds what it held: name, description, path, type and allowed_origins");
            h.Expect(Text(m, "name") == "com.toesig.bridge" && Text(m, "path") == scratch.Bridge && Text(m, "type") == "stdio" && Text(m, "description") is { Length: > 0 }, "naming the host the extension asks for and the bridge, started over standard input and output");
            h.Expect(Strings(m, "allowed_origins").SequenceEqual(["chrome-extension" + "://" + NativeMessagingRegistration.ExtensionId + "/"]) && NativeMessagingRegistration.ExtensionId == "cpbcecjcfmhlofiehfcfdpjajkbjogkl", "and lets the extension's one Chrome id alone start it");
        }

        using (JsonDocument firefox = JsonDocument.Parse(File.Exists(written.Firefox) ? File.ReadAllText(written.Firefox) : "{}"))
        {
            JsonElement m = firefox.RootElement;
            h.Expect(m.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(["allowed_extensions", "description", "name", "path", "type"]), "Firefox's manifest holds exactly the five properties its schema allows, since Firefox refuses a manifest with any other: " + string.Join(", ", m.EnumerateObject().Select(p => p.Name)));
            h.Expect(Text(m, "name") == "com.toesig.bridge" && Text(m, "path") == scratch.Bridge && Text(m, "type") == "stdio" && Text(m, "description") is { Length: > 0 }, "the same host, the same bridge, over standard input and output, with a description");
            h.Expect(Strings(m, "allowed_extensions").SequenceEqual([NativeMessagingRegistration.FirefoxExtensionId]) && NativeMessagingRegistration.FirefoxExtensionId == "extension" + "@" + "toesig.co.za", "and lets the add-on's ID alone start it, as the extension's Firefox build declares it (ADR-0108)");
            h.Expect(FirefoxName().IsMatch(Text(m, "name") ?? "") && (Text(m, "name") ?? "").All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '.'), "a host name both families accept: Firefox's pattern, and the lower-case letters, digits, underscores and dots Chromium allows");
        }

        h.Expect(!Directory.EnumerateFiles(scratch.Hosts).Any(f => f.EndsWith(".new", StringComparison.Ordinal)) && Directory.EnumerateFiles(scratch.Hosts).Count() == 2, "nothing else is left in the folder, not even a manifest's draft");
        NativeManifests again = NativeMessagingRegistration.Register(scratch.Root, scratch.Hosts, scratch.Bridge);
        h.Expect(again == written && Directory.EnumerateFiles(scratch.Hosts).Count() == 2, "registered again at the next start, the same two files are written over");
    }

    // @ac(W50-S1-AC2) Both written atomically: each manifest written beside itself and moved into place, so a write that cannot finish leaves the
    // one before it whole, and the keys are written only once both manifests are there.
    private static void Interrupted(Harness h)
    {
        h.Section("each manifest written beside itself and moved into place, so an interrupted write leaves the last one whole (W50-S1-AC2)");

        using var scratch = new Scratch();
        Directory.CreateDirectory(scratch.Hosts);
        string firefox = NativeMessagingRegistration.ManifestPath(scratch.Hosts, NativeManifest.Firefox);
        string chromium = NativeMessagingRegistration.ManifestPath(scratch.Hosts, NativeManifest.Chromium);
        File.WriteAllText(firefox, "the manifest before");
        bool threw;
        using (new FileStream(firefox + ".new", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            threw = Throws<IOException>(() => NativeMessagingRegistration.Register(scratch.Root, scratch.Hosts, scratch.Bridge));
        }

        h.Expect(threw && File.ReadAllText(firefox) == "the manifest before", "Firefox's manifest, its draft held by another program, is left exactly as it was, and the registration says it failed");
        h.Expect(NativeMessagingRegistration.Browsers.All(b => scratch.Root.OpenSubKey(b.Key) is null), "and no key is written, so none ever names a manifest that is not finished");

        File.WriteAllText(chromium, "the manifest before");
        using (new FileStream(chromium + ".new", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            threw = Throws<IOException>(() => NativeMessagingRegistration.Register(scratch.Root, scratch.Hosts, scratch.Bridge));
        }

        h.Expect(threw && File.ReadAllText(chromium) == "the manifest before", "and the same for the Chromium family's");
        NativeManifests written = NativeMessagingRegistration.Register(scratch.Root, scratch.Hosts, scratch.Bridge);
        h.Expect(File.ReadAllText(written.Firefox).Contains("allowed_extensions", StringComparison.Ordinal) && File.ReadAllText(written.Chromium).Contains("allowed_origins", StringComparison.Ordinal) && !File.Exists(firefox + ".new") && !File.Exists(chromium + ".new"), "once nothing holds them, both are written and no draft is left");
    }

    // @ac(W50-S1-AC3) Every supported browser's key written whether or not that browser is installed, and removal taking every key the agent may
    // have written, Brave's included, both manifests and the keys above them it left holding nothing; and the release check's list of keys follows.
    private static void Removal(Harness h)
    {
        h.Section("every key written whether or not its browser is installed, and removal taking every key and both manifests (W50-S1-AC3)");

        using var scratch = new Scratch();
        h.Expect(scratch.Root.SubKeyCount == 0 && scratch.Root.ValueCount == 0, "a user's hive holding nothing of any browser (a test's own empty key)");
        NativeManifests written = NativeMessagingRegistration.Register(scratch.Root, scratch.Hosts, scratch.Bridge);
        h.Expect(NativeMessagingRegistration.Browsers.All(b => scratch.Root.OpenSubKey(b.Key) is not null), "in it every supported browser's key is written, so a browser installed later finds its host with nothing more to do");

        Plant(scratch.Root, Brave, written.Chromium);
        Plant(scratch.Root, @"Software\Google\Chrome\NativeMessagingHosts\com.other.host", "another program's manifest");
        using (RegistryKey edge = scratch.Root.CreateSubKey(@"Software\Microsoft\Edge", writable: true))
        {
            edge.SetValue("UsageStatsInSample", 1, RegistryValueKind.DWord);
        }

        File.WriteAllText(written.Firefox + ".new", "a draft a power cut left");
        File.WriteAllText(written.Chromium + ".new", "a draft a power cut left");
        File.WriteAllText(Path.Combine(scratch.Hosts, "another program's file.json"), "not Toesig's");
        NativeMessagingRegistration.Unregister(scratch.Root, scratch.Hosts);
        h.Expect(NativeMessagingRegistration.Browsers.All(b => scratch.Root.OpenSubKey(b.Key) is null) && scratch.Root.OpenSubKey(Brave) is null, "removed: every key the agent may have written, an earlier version's under Brave's own name included");
        h.Expect(!File.Exists(written.Chromium) && !File.Exists(written.Firefox) && !File.Exists(written.Chromium + ".new") && !File.Exists(written.Firefox + ".new"), "and both manifests, with any draft left beside them");
        h.Expect(File.Exists(Path.Combine(scratch.Hosts, "another program's file.json")), "while a file that is not Toesig's is left");
        h.Expect(scratch.Root.OpenSubKey(@"Software\Chromium") is null && scratch.Root.OpenSubKey(@"Software\Mozilla") is null && scratch.Root.OpenSubKey(@"Software\BraveSoftware") is null && scratch.Root.OpenSubKey(@"Software\Microsoft\Edge\NativeMessagingHosts") is null, "and the keys above them that were left holding nothing, made for browsers that are not installed");
        h.Expect(scratch.Root.OpenSubKey(@"Software\Google\Chrome\NativeMessagingHosts\com.other.host")?.GetValue("") as string == "another program's manifest" && scratch.Root.OpenSubKey(@"Software\Microsoft\Edge")?.GetValue("UsageStatsInSample") is 1 && scratch.Root.OpenSubKey("Software") is not null, "while another program's host, a browser's own key holding its own value and the Software key itself stay");
        NativeMessagingRegistration.Unregister(scratch.Root, scratch.Hosts);
        h.Expect(scratch.Root.OpenSubKey(@"Software\Google\Chrome\NativeMessagingHosts\com.other.host") is not null, "and removing again, with nothing of Toesig's there, fails nothing and takes nothing");

        // The release check refuses to run where any key the agent may have written is already there, and takes away what its run wrote: its
        // list is exactly the code's.
        string script = File.ReadAllText(Path.Combine(Repository.Root(), "scripts", "check-release-agent.ps1"));
        string[] listed = [.. KeyInScript().Matches(script).Select(m => m.Value).Distinct()];
        string[] keys = [.. NativeMessagingRegistration.Browsers.Select(b => b.Key), .. NativeMessagingRegistration.Retired];
        h.Expect(listed.Order(StringComparer.Ordinal).SequenceEqual(keys.Order(StringComparer.Ordinal)), "the release check lists every key the agent may have written, Brave's included, and no other: " + string.Join(", ", listed));
    }

    // @ac(W50-S1-AC4) The decision, in one small function: an agent running from the installed program folder, or a version folder beneath it,
    // registers in the user's own keys and folder; a development build's hooks naming a scratch key and folder redirect it, wherever it runs;
    // anything else registers nothing.
    private static void Place(Harness h)
    {
        h.Section("only an agent running from the installed program folder registers, and the development hooks redirect it (W50-S1-AC4)");

        string root = Path.Combine(Path.GetTempPath(), "toesig-place-" + Guid.NewGuid().ToString("N"));
        string programs = Path.Combine(root, "Local", "Programs", "Toesig");
        string data = Path.Combine(root, "Local", "Toesig");
        string own = Path.Combine(data, "native-messaging");
        string build = Path.Combine(root, "toesig-agent-windows", "src", "Toesig.Agent", "bin", "Debug", "net10.0-windows");
        string scratchKey = @"Software\ToesigTests\" + Guid.NewGuid().ToString("N");
        string scratchFolder = Path.Combine(root, "scratch hosts");

        h.Expect(NativeMessagingPlace.For(programs, programs, data, null, null) == new NativeMessagingPlace("", own), "run from the installed program folder: this user's own keys and the agent's native-messaging folder");
        h.Expect(NativeMessagingPlace.For(Path.Combine(programs, "0.2.0") + Path.DirectorySeparatorChar, programs, data, null, null) == new NativeMessagingPlace("", own), "and from a version folder an update made beneath it");
        h.Expect(NativeMessagingPlace.For(programs.ToUpperInvariant(), programs, data, null, null) == new NativeMessagingPlace("", own), "the folder written in another case being the same folder");
        h.Expect(NativeMessagingPlace.For(programs + "2", programs, data, null, null) is null, "a folder beside it whose name begins with the same letters is not it, and registers nothing");
        h.Expect(NativeMessagingPlace.For(build, programs, data, null, null) is null, "a development build's own folder registers nothing");
        h.Expect(NativeMessagingPlace.For(Path.Combine(root, "Downloads", "toesig-agent-windows-x64"), programs, data, null, null) is null, "nor does a package run from where it was unpacked, nor a test");
        h.Expect(NativeMessagingPlace.For(programs, null, null, null, null) is null, "nor anything where no program folder can be named for this user");
        h.Expect(NativeMessagingPlace.For(Path.GetDirectoryName(programs)!, programs, data, null, null) is null, "nor the folder above the program folder");

        var scratch = new NativeMessagingPlace(scratchKey, scratchFolder);
        h.Expect(NativeMessagingPlace.For(build, programs, data, scratchKey, scratchFolder) == scratch && scratch.Scratch, "a development build whose hooks name a key beneath HKCU\\Software\\ToesigTests and a folder registers there");
        h.Expect(NativeMessagingPlace.For(programs, programs, data, scratchKey, scratchFolder) == scratch, "the hooks redirecting it even from the installed folder, so a test never writes the user's own");
        h.Expect(!new NativeMessagingPlace("", own).Scratch, "and the user's own place is not taken for a scratch one");

        string[] refused = [@"Software\Google\Chrome", @"Software\ToesigTests", @"Software\ToesigTests\", @"Software\ToesigTests\\x", @"\Software\ToesigTests\x", @"HKEY_CURRENT_USER\Software\ToesigTests\x", @"Software\ToesigTestsMore\x", @"Software\ToesigTests\ ", ""];
        string[] taken = [.. refused.Where(key => NativeMessagingPlace.For(build, programs, data, key, scratchFolder) is not null)];
        h.Expect(taken.Length == 0, taken.Length == 0 ? "a key anywhere but beneath HKCU\\Software\\ToesigTests is no scratch key: the hooks then name nothing" : "taken for scratch keys: " + string.Join(" | ", taken));
        h.Expect(NativeMessagingPlace.For(build, programs, data, scratchKey, "scratch hosts") is null && NativeMessagingPlace.For(build, programs, data, scratchKey, null) is null && NativeMessagingPlace.For(build, programs, data, null, scratchFolder) is null, "nor does a folder that is not a full path, or either hook without the other");
        h.Expect(NativeMessagingPlace.For(programs, programs, data, @"Software\Google\Chrome", scratchFolder) == new NativeMessagingPlace("", own), "and hooks that name nothing leave the installed agent where it registers");

        h.Expect(Installation.IsWithin(Path.Combine(programs, "0.2.0"), programs) && Installation.IsWithin(programs, programs) && !Installation.IsWithin(programs + "2", programs) && !Installation.IsWithin(root, programs), "the test is the updater's own: the program folder or a folder beneath it");

        h.Equal(NativeMessagingPlace.NothingWritten(null), "browsers: no browser is connected and nothing is written for one, because this agent is not running from the installed program folder", "a release build says once why nothing is written, in the Mac's manner, naming no hook");
        h.Equal(NativeMessagingPlace.NothingWritten("A and B"), "browsers: no browser is connected and nothing is written for one, because this agent is not running from the installed program folder and A and B name no scratch key and folder", "and a development build names the hooks that would have it write");
    }

    // @ac(W50-S1-AC4) What the agent does at its start, for each place: nothing written, and said once, where there is none; every key and both
    // manifests in the user's own hive from the installed folder; in the scratch key and folder the hooks name; an earlier version's Brave key
    // removed; and a registration that fails said, never ending the agent.
    private static void AtTheStart(Harness h)
    {
        h.Section("at the agent's start: nothing written outside the installed folder, said once; the place decided written; a failure said (W50-S1-AC4)");

        using var hive = new Scratch();
        string programs = Path.Combine(hive.Folder, "Programs", "Toesig");
        string data = Path.Combine(hive.Folder, "Data", "Toesig");
        string build = Path.Combine(hive.Folder, "build");
        Directory.CreateDirectory(programs);
        Directory.CreateDirectory(build);
        string installed = Path.Combine(programs, "Toesig.Bridge.exe");
        string built = Path.Combine(build, "Toesig.Bridge.exe");
        File.WriteAllBytes(installed, [0x4D, 0x5A]);
        File.WriteAllBytes(built, [0x4D, 0x5A]);
        var said = new List<string>();

        BrowserRegistration outside = NativeMessagingRegistration.AtStart(NativeMessagingPlace.For(build, programs, data, null, null), built, hive.Root, said.Add);
        h.Expect(outside == BrowserRegistration.NotHere && hive.Root.SubKeyCount == 0 && !Directory.Exists(data), "run from anywhere but the installed folder, nothing is written in the hive or the folders, though the bridge is beside it");
        h.Expect(said.SequenceEqual([NativeMessagingPlace.NothingWritten(DevelopmentHooks.BrowserHookNames)]), "and the log says so, once: " + string.Join(" / ", said));

        said.Clear();
        Plant(hive.Root, Brave, "an earlier version's manifest");
        BrowserRegistration own = NativeMessagingRegistration.AtStart(NativeMessagingPlace.For(programs, programs, data, null, null), installed, hive.Root, said.Add);
        string hosts = Path.Combine(data, "native-messaging");
        h.Expect(own == BrowserRegistration.Registered && NativeMessagingRegistration.Browsers.All(b => hive.Root.OpenSubKey(b.Key)?.GetValue("") is string named && Path.GetDirectoryName(named) == hosts), "run from the installed folder, every key is written in the user's hive, naming the manifests in the agent's own folder");
        string? bridgeNamed = null;
        if (File.Exists(NativeMessagingRegistration.ManifestPath(hosts, NativeManifest.Chromium)))
        {
            using JsonDocument chromium = JsonDocument.Parse(File.ReadAllText(NativeMessagingRegistration.ManifestPath(hosts, NativeManifest.Chromium)));
            bridgeNamed = Text(chromium.RootElement, "path");
        }

        h.Expect(File.Exists(NativeMessagingRegistration.ManifestPath(hosts, NativeManifest.Firefox)) && bridgeNamed == installed, "both manifests there, naming the bridge installed beside the agent");
        h.Expect(hive.Root.OpenSubKey(Brave) is null && hive.Root.OpenSubKey(@"Software\BraveSoftware") is null, "and an earlier version's key under Brave's own name is removed at the start");
        h.Expect(said.Count == 1 && said[0].StartsWith("browsers: ", StringComparison.Ordinal) && said.All(line => !line.Contains(hosts, StringComparison.OrdinalIgnoreCase)), "said once, without the folder's path: " + string.Join(" / ", said));

        // The hive here is a test's own key standing for the user's, so even a registration that ignored the scratch key would write nothing real.
        using var other = new Scratch();
        string scratchKey = @"Software\ToesigTests\" + Guid.NewGuid().ToString("N");
        said.Clear();
        BrowserRegistration hooked = NativeMessagingRegistration.AtStart(NativeMessagingPlace.For(build, programs, data, scratchKey, other.Hosts), built, other.Root, said.Add);
        using (RegistryKey? redirected = other.Root.OpenSubKey(scratchKey))
        {
            h.Expect(hooked == BrowserRegistration.Registered && redirected is not null && NativeMessagingRegistration.Browsers.All(b => redirected.OpenSubKey(b.Key)?.GetValue("") is string named && Path.GetDirectoryName(named) == other.Hosts), "with the hooks, a development build writes every key beneath the scratch key and the manifests in the scratch folder");
        }

        h.Expect(NativeMessagingRegistration.Browsers.All(b => other.Root.OpenSubKey(b.Key) is null), "and nothing in the hive's own keys");
        h.Expect(said.Count == 1 && said[0].Contains("scratch", StringComparison.Ordinal), "said as the scratch key and folder: " + string.Join(" / ", said));

        using var noBridge = new Scratch();
        said.Clear();
        string missing = Path.Combine(noBridge.Folder, "Programs", "Toesig");
        BrowserRegistration none = NativeMessagingRegistration.AtStart(NativeMessagingPlace.For(missing, missing, Path.Combine(noBridge.Folder, "Data", "Toesig"), null, null), Path.Combine(missing, "Toesig.Bridge.exe"), noBridge.Root, said.Add);
        h.Expect(none == BrowserRegistration.NoBridge && noBridge.Root.SubKeyCount == 0 && said.Count == 1 && said[0].Contains("no bridge", StringComparison.Ordinal), "with no bridge beside the agent, nothing is written, and that is said");

        using var failing = new Scratch();
        said.Clear();
        string blocked = Path.Combine(failing.Folder, "Data", "Toesig");
        Directory.CreateDirectory(blocked);
        File.WriteAllText(Path.Combine(blocked, "native-messaging"), "a file where the folder would be");
        string failingPrograms = Path.Combine(failing.Folder, "Programs", "Toesig");
        Directory.CreateDirectory(failingPrograms);
        File.WriteAllBytes(Path.Combine(failingPrograms, "Toesig.Bridge.exe"), [0x4D, 0x5A]);
        BrowserRegistration failed = BrowserRegistration.Registered;
        bool threw = Throws<Exception>(() => failed = NativeMessagingRegistration.AtStart(NativeMessagingPlace.For(failingPrograms, failingPrograms, blocked, null, null), Path.Combine(failingPrograms, "Toesig.Bridge.exe"), failing.Root, said.Add));
        h.Expect(!threw && failed == BrowserRegistration.Failed && said.Count == 1 && said[0].Contains("could not be registered", StringComparison.Ordinal), "a registration that fails is said, by its kind, and the agent goes on: " + string.Join(" / ", said));
    }

    // @ac(W50-S1-AC4) The hooks are a development build's alone: read there, and never in a release build, whose binaries name none of them (the
    // run model's scan for the development hooks' prefix, which these two carry).
    private static void Hooks(Harness h)
    {
        h.Section("the browser hooks are a development build's alone (W50-S1-AC4)");

        string[] names = ["TOESIG_TEST_BROWSER_REGISTRY", "TOESIG_TEST_BROWSER_HOSTS"];
        try
        {
            Environment.SetEnvironmentVariable(names[0], @"Software\ToesigTests\set");
            Environment.SetEnvironmentVariable(names[1], @"C:\set");
#if TOESIG_DEVELOPMENT
            h.Expect(DevelopmentHooks.BrowserRegistry == @"Software\ToesigTests\set" && DevelopmentHooks.BrowserHosts == @"C:\set", "a development build reads both hooks");
            h.Expect(DevelopmentHooks.BrowserHookNames == string.Join(" and ", names), "and names them in the line that says nothing is written");
#else
            h.Expect(DevelopmentHooks.BrowserRegistry is null && DevelopmentHooks.BrowserHosts is null && DevelopmentHooks.BrowserHookNames is null, "even with both set, a release build reads neither and names neither");
#endif
        }
        finally
        {
            foreach (string name in names)
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }

        h.Expect(names.All(name => name.StartsWith("TOESIG_TEST_", StringComparison.Ordinal)), "each carries the development hooks' prefix, which the run model's scan of the release binaries looks for");
    }

    // @ac(W50-S1-AC3) @ac(W50-S1-AC4) The agent's start decides with that function, from where it runs, the installed folders and the hooks, and
    // registers through the start's own steps and nowhere else; the updater asks the same question of the same function. Its wiring, checked as
    // text, since the program's start is not a library the tests can call.
    private static void Wiring(Harness h)
    {
        h.Section("the agent's start registers through the decision, at each start, and the updater asks the same question (W50-S1-AC3, AC4)");

        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(program.Contains("NativeMessagingPlace.For(AppContext.BaseDirectory, places?.Programs, places?.Data, DevelopmentHooks.BrowserRegistry, DevelopmentHooks.BrowserHosts)", StringComparison.Ordinal), "the agent's start decides from where it runs, this user's installed folders and the development hooks");
        h.Expect(program.Contains("NativeMessagingRegistration.AtStart(place, bridge, Microsoft.Win32.Registry.CurrentUser, log)", StringComparison.Ordinal), "and registers through the start's own steps, in this user's hive");
        h.Expect(!program.Contains("NativeMessagingRegistration.Register(", StringComparison.Ordinal), "and nowhere else, so no path writes around the decision");
        h.Expect(program.Contains("Toesig.Agent.Core.Install.Installation.IsWithin(AppContext.BaseDirectory, programs)", StringComparison.Ordinal), "the updater asks the same question of the same function");
        string setup = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent.Core", "Setup", "WindowsSetupSteps.cs"));
        h.Expect(setup.Contains("NativeMessagingRegistration.Register(_user, _nativeFolder, bridge)", StringComparison.Ordinal), "and setup registers every key as it did, from the folder it was installed to");
    }

    // A manifest's string property, or null where it has none.
    private static string? Text(JsonElement manifest, string name) =>
        manifest.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // A manifest's list of strings, or none where it has no such list.
    private static string?[] Strings(JsonElement manifest, string name) =>
        manifest.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null)] : [];

    // A key under root holding a default value, as a registration writes one.
    private static void Plant(RegistryKey root, string key, string value)
    {
        using RegistryKey planted = root.CreateSubKey(key, writable: true);
        planted.SetValue("", value, RegistryValueKind.String);
    }

    private static bool Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    // Firefox's pattern for a native host's name (its native_manifest.json schema).
    [GeneratedRegex(@"^\w+(\.\w+)*$")]
    private static partial Regex FirefoxName();

    // A browser key as the release check writes it: quoted, from Software to the host's name.
    [GeneratedRegex(@"(?<=')Software\\[^']*\\com\.toesig\.bridge(?=')")]
    private static partial Regex KeyInScript();

    /// <summary>A test's own key under HKCU\Software\ToesigTests and its own folder, with a stand-in bridge in it; both removed at the end.</summary>
    private sealed class Scratch : IDisposable
    {
        public Scratch()
        {
            Root = Registry.CurrentUser.CreateSubKey(Subkey, writable: true);
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Bridge, [0x4D, 0x5A]);
        }

        public string Subkey { get; } = @"Software\ToesigTests\" + Guid.NewGuid().ToString("N");

        public RegistryKey Root { get; }

        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "toesig-native-" + Guid.NewGuid().ToString("N"));

        public string Hosts => Path.Combine(Folder, "native-messaging");

        public string Bridge => Path.Combine(Folder, "Toesig.Bridge.exe");

        public void Dispose()
        {
            Root.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(Subkey, throwOnMissingSubKey: false);
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
    }
}
