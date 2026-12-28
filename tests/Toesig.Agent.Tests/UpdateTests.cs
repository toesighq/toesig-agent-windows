using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Update;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S15-AC1) @ac(W35-S15-AC2) @ac(W35-S15-AC3) The Windows agent's updates (ADR-0085, as W2-S5 on macOS): the feed read as the
/// protocol says, its download address https only; a build checked against the feed's SHA-256, unpacked into its version's folder only if
/// it holds nothing else, signed, and healthy before the pointer the supervisor follows names it; never a downgrade; never during a
/// membership, asked before the download, before the pointer changes and before the restart; a refused or failed build never installed, said,
/// and not tried again for a day. The runtime's files, which SignPath does not sign, held to the runtime list a build's own signed library
/// carries, read from it without loading it; and the feed asked for this computer's processor. Shown on folders of the test's own with a
/// feed and a download the test stands in for.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class UpdateTests
{
    private static readonly string _hash = new('a', 64);

    public static void Run(Harness h)
    {
        Feed(h);
        RuntimeList(h);
        string root = Path.Combine(Path.GetTempPath(), "toesig-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Package(h, root);
            Pointer(h, root);
            Updating(h, root);
            Rollback(h, root);
            OnWindows(h);
#if TOESIG_DEVELOPMENT
            Server(h, root);
#endif
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    private static string Address(string rest) => "https" + "://" + rest;

    private static void Feed(Harness h)
    {
        h.Section("the release feed read as the protocol says, its download address https only (W35-S15-AC1, ADR-0077 decision 6)");

        h.Expect(ReleaseFeed.TryRead(Json("""{"version":null}"""), out OfferedRelease? none) && none is null, "no build offered is read as none");
        h.Expect(ReleaseFeed.TryRead(Json($$"""{"version":"1.2.3","url":"{{Address("releases.example.org/toesig-1.2.3.zip")}}","sha256":"{{_hash}}"}"""), out OfferedRelease? offered) && offered is { Version: { Major: 1, Minor: 2, Build: 3 } } && offered.Sha256 == _hash, "a build is read with its version, address and SHA-256");
        string[] refused =
        [
            $$"""{"version":"1.2","url":"{{Address("releases.example.org/a.zip")}}","sha256":"{{_hash}}"}""",
            $$"""{"version":"1.2.3","url":"{{"http" + "://" + "releases.example.org/a.zip"}}","sha256":"{{_hash}}"}""",
            $$"""{"version":"1.2.3","url":"{{Address("someone" + "@" + "releases.example.org/a.zip")}}","sha256":"{{_hash}}"}""",
            $$"""{"version":"1.2.3","url":"{{Address("releases.example.org/a.zip")}}","sha256":"{{_hash.ToUpperInvariant()}}"}""",
            $$"""{"version":"1.2.3","url":"{{Address("releases.example.org/a.zip")}}","sha256":"{{_hash}}","signature":"x"}""",
            """{"version":null,"url":"x"}""",
            "not json",
        ];
        h.Expect(refused.All(text => !ReleaseFeed.TryRead(Json(text), out _)), "a version not of three numbers, a plain http or user-part address, an upper-case hash, a field the protocol does not have, or not JSON: refused, never repaired");
    }

    private static string Zip(string root, params (string Name, string Text)[] entries)
    {
        string path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, string text) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text);
        }

        return path;
    }

    private static void Package(Harness h, string root)
    {
        h.Section("a build unpacked only if it holds nothing but programs and libraries, all inside its folder (W35-S15-AC3, ADR-0085 decision 4)");

        string good = Zip(root, ("Toesig.Agent.exe", "agent"), ("Toesig.Agent.Core.dll", "core"), ("runtimes/win-x64/native.dll", "native"));
        string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(good)));
        h.Expect(ReleasePackage.Matches(good, hash) && !ReleasePackage.Matches(good, _hash) && !ReleasePackage.Matches(good, "zz"), "the download's SHA-256 is compared with the feed's, exactly");
        string into = Path.Combine(root, "unpacked", "1.2.3");
        h.Expect(ReleasePackage.Unpack(good, into) is null && File.Exists(Path.Combine(into, "runtimes", "win-x64", "native.dll")), "a package of programs and libraries is unpacked into its version's folder");
        h.Expect(ReleasePackage.Unpack(good, into) is { } again && again.Contains("exists", StringComparison.Ordinal), "never over a folder already there");

        (string Name, string[] Entries)[] bad =
        [
            ("an entry outside its folder", ["Toesig.Agent.exe", "../outside.dll"]),
            ("an entry that is not a program or library", ["Toesig.Agent.exe", "run-me.bat"]),
            ("no agent", ["Toesig.Agent.Core.dll"]),
            ("a name holding a stream", ["Toesig.Agent.exe", "run.bat:x.dll"]),
            ("a device's name", ["Toesig.Agent.exe", "CON.dll"]),
            ("a part ending in a dot", ["Toesig.Agent.exe", "lib./x.dll"]),
        ];
        foreach ((string name, string[] entries) in bad)
        {
            string zip = Zip(root, [.. entries.Select(entry => (entry, "x"))]);
            string folder = Path.Combine(root, "refused", Guid.NewGuid().ToString("N"));
            h.Expect(ReleasePackage.Unpack(zip, folder) is not null && !Directory.Exists(folder) && !File.Exists(Path.Combine(root, "refused", "outside.dll")), $"a package with {name} is refused, and nothing of it unpacked");
        }
    }

    private static void Pointer(Harness h, string root)
    {
        h.Section("the pointer the supervisor follows: a version, written whole, never followed to a folder that is not sound (ADR-0085 decision 1)");

        string programs = Path.Combine(root, "pointer");
        Directory.CreateDirectory(programs);
        h.Expect(VersionPointer.AgentToStart(programs) == Path.Combine(programs, "Toesig.Agent.exe"), "with no pointer, the agent at the folder's root is started, as a first install has it");
        Directory.CreateDirectory(Path.Combine(VersionPointer.VersionsOf(programs), "1.2.3"));
        File.WriteAllText(Path.Combine(VersionPointer.VersionsOf(programs), "1.2.3", "Toesig.Agent.exe"), "agent");
        VersionPointer.Point(programs, "1.2.3");
        h.Expect(VersionPointer.Read(programs) == "1.2.3" && VersionPointer.AgentToStart(programs) == Path.Combine(VersionPointer.VersionsOf(programs), "1.2.3", "Toesig.Agent.exe"), "pointed at a version, its folder's agent is started");
        File.WriteAllText(Path.Combine(programs, "current"), @"..\..\elsewhere");
        h.Expect(VersionPointer.Read(programs) is null && VersionPointer.AgentToStart(programs) == Path.Combine(programs, "Toesig.Agent.exe"), "a pointer that is not a version is never followed");
        File.WriteAllText(Path.Combine(programs, "current"), "9.9.9");
        h.Expect(VersionPointer.AgentToStart(programs) == Path.Combine(programs, "Toesig.Agent.exe"), "nor one naming a folder that is not there");
        VersionPointer.Point(programs, "1.2.3");
        Directory.CreateDirectory(Path.Combine(VersionPointer.VersionsOf(programs), "1.3.0"));
        File.WriteAllText(Path.Combine(VersionPointer.VersionsOf(programs), "1.3.0", "Toesig.Agent.exe"), "agent");
        VersionPointer.Point(programs, "1.3.0");
        h.Expect(VersionPointer.Read(programs, "previous") == "1.2.3" && VersionPointer.Back(programs) && VersionPointer.Read(programs) == "1.2.3", "moving on keeps the version before, and the pointer can go back to it");
        h.Expect(Throws(() => VersionPointer.Point(programs, "../1.2.3")), "and is never pointed at anything but a version");

        foreach (string old in new[] { "1.0.0", "1.0.5" })
        {
            Directory.CreateDirectory(Path.Combine(VersionPointer.VersionsOf(programs), old));
        }

        VersionPointer.Point(programs, "1.3.0");
        VersionPointer.Prune(programs, "1.0.5");
        h.Expect(Directory.Exists(Path.Combine(VersionPointer.VersionsOf(programs), "1.0.5")), "the folder the running agent came from is never pruned under it");
        VersionPointer.Prune(programs);
        h.Expect(Directory.EnumerateDirectories(VersionPointer.VersionsOf(programs)).Select(Path.GetFileName).Order().SequenceEqual(["1.2.3", "1.3.0"]), "older version folders are pruned, the current and the one before kept for a rollback");
        h.Expect(VersionPointer.Resolve(programs) == (Path.Combine(VersionPointer.VersionsOf(programs), "1.3.0", "Toesig.Agent.exe"), "1.3.0"), "and the supervisor reads the agent and its version together, from one read");

        string first = Path.Combine(root, "first");
        Directory.CreateDirectory(Path.Combine(VersionPointer.VersionsOf(first), "1.1.0"));
        File.WriteAllText(Path.Combine(VersionPointer.VersionsOf(first), "1.1.0", "Toesig.Agent.exe"), "agent");
        VersionPointer.Point(first, "1.1.0");
        h.Expect(VersionPointer.Back(first) && VersionPointer.Read(first) is null && VersionPointer.AgentToStart(first) == Path.Combine(first, "Toesig.Agent.exe"), "the first update from the agent at the root goes back to the root's agent, having no version before it");
    }

    private static void Updating(Harness h, string root)
    {
        h.Section("an update checked, healthy, made current and restarted into, never during a membership (W35-S15-AC1, AC2, AC3)");

        string programs = Path.Combine(root, "programs");
        Directory.CreateDirectory(programs);
        var clock = new TestClock();
        var said = new List<string>();
        var steps = new MadeUpSteps(root);
        var updater = new Updater(steps, programs, Path.Combine(root, "workspace"), clock, said.Add);

        steps.Offer = null;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.NoneOffered, "no build offered: nothing done");
        steps.FeedRead = false;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.FeedUnavailable && said.Count == 1, "a feed that cannot be read is said, and asked again at the next check");
        steps.FeedRead = true;
        steps.OfferVersion(new Version(1, 0, 0));
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Current && steps.Downloads == 0, "the build this agent already is: nothing downloaded");
        steps.OfferVersion(new Version(0, 9, 0));
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Current && steps.Downloads == 0, "an older build: never a downgrade");

        steps.OfferVersion(new Version(1, 1, 0));
        steps.Member = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Deferred && steps.Downloads == 0, "during a membership nothing is even downloaded");
        steps.Member = false;

        steps.WrongHash = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Refused && VersionPointer.Read(programs) is null && !Directory.Exists(Path.Combine(VersionPointer.VersionsOf(programs), "1.1.0")), "a download whose SHA-256 is not the feed's is refused, and nothing of it unpacked");
        steps.WrongHash = false;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.CoolingOff, "and that version is not tried again for a day");
        clock.Advance(Updater.CoolOff);

        steps.Unsigned = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Refused && VersionPointer.Read(programs) is null && !Directory.Exists(Path.Combine(VersionPointer.VersionsOf(programs), "1.1.0")), "an unsigned build is refused unconditionally, and its folder removed");
        steps.Unsigned = false;
        clock.Advance(Updater.CoolOff);

        steps.Sick = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Failed && VersionPointer.Read(programs) is null && said.Any(line => line.Contains("health check", StringComparison.Ordinal)), "a build that fails its health check never becomes current, and that is said");
        steps.Sick = false;
        clock.Advance(Updater.CoolOff);

        steps.ThrowSignature = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Failed && VersionPointer.Read(programs) is null, "a check that throws partway ends as a failure, said, never an exception, and nothing made current");
        steps.ThrowSignature = false;
        var fresh = new Updater(steps, programs, Path.Combine(root, "workspace"), clock, said.Add);
        h.Expect(fresh.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.CoolingOff, "and a new agent (one restarted, or rolled back) knows the failure too: it is kept beside the pointer");
        clock.Advance(Updater.CoolOff);
        steps.ThrowFeed = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.FeedUnavailable, "a feed that throws is a feed not read");
        steps.ThrowFeed = false;
        steps.CancelDownload = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Deferred && updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Deferred, "a check cut short as the agent stops is never counted as the build failing");
        steps.CancelDownload = false;
        h.Expect(!Directory.EnumerateDirectories(VersionPointer.VersionsOf(programs), "*.new-*").Any(), "and no half-checked folder is ever left behind");

        steps.MemberAfterHealth = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Deferred && VersionPointer.Read(programs) is null && !Directory.Exists(Path.Combine(VersionPointer.VersionsOf(programs), "1.1.0")), "a membership that begins while the build is checked: nothing made current, nothing left in its place");
        steps.MemberAfterHealth = false;

        // Something holding what an earlier try left there (an antivirus scan, say): the good build waits for the next check, and no failure
        // is kept for it, so it is never cooled off for a day (the senior review of the whole of W35, L5).
        string holding = Path.Combine(VersionPointer.VersionsOf(programs), "1.1.0");
        Directory.CreateDirectory(holding);
        using (var locked = new FileStream(Path.Combine(holding, "held.dll"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Deferred && VersionPointer.Read(programs) is null && said.Any(line => line.Contains("could not be cleared yet", StringComparison.Ordinal)), "a version's folder something still holds: the update waits, nothing made current, and that is said");
            h.Expect(new Updater(steps, programs, Path.Combine(root, "workspace"), clock, said.Add).CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Deferred, "and no failure is kept for it: a new agent tries the build again rather than cooling it off for a day");
        }

        ReleasePackage.RemoveQuietly(holding);

        string leftover = Path.Combine(VersionPointer.VersionsOf(programs), "1.1.0");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "half.dll"), "an earlier try's");
        File.WriteAllText(Path.Combine(programs, "current"), "1.1.0");

        steps.MemberAfterPoint = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.RestartPending && VersionPointer.Read(programs) == "1.1.0" && steps.Restarts == 0, "made current as a membership begins: the restart waits for it to end");
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.RestartPending && steps.Restarts == 0, "and still waits while it lasts");
        steps.Member = false;
        steps.MemberAfterPoint = false;
        steps.RefuseRestart = true;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Failed && VersionPointer.Read(programs) == "1.1.0", "a restart Windows refuses is said, and the build stays current, never counted as failed");
        steps.RefuseRestart = false;
        int downloaded = steps.Downloads;
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Restarted && steps.Restarts == 1 && steps.Downloads == downloaded, "and restarts at the next check, once the membership has ended, with nothing downloaded again");
        h.Expect(VersionPointer.AgentToStart(programs) == Path.Combine(VersionPointer.VersionsOf(programs), "1.1.0", "Toesig.Agent.exe"), "the supervisor now starts the new version");
        h.Expect(!Directory.EnumerateFiles(Path.Combine(root, "workspace")).Any(), "and no download is left behind");
        h.Expect(!File.Exists(Path.Combine(leftover, "half.dll")) && File.Exists(Path.Combine(leftover, "Toesig.Agent.exe")), "a folder an earlier try left, though the pointer named it, was replaced whole, never trusted");

        steps.Running = new Version(1, 2);
        steps.OfferVersion(new Version(1, 2, 0));
        h.Expect(updater.CheckAsync().GetAwaiter().GetResult() == UpdateOutcome.Current, "a version read with two parts is the same version, never older than itself");
    }

    private static void Rollback(Harness h, string root)
    {
        h.Section("the supervisor's rollback: a new version whose agent keeps failing to start goes back to the one before (ADR-0085 decision 7)");

        h.Expect(SupervisorPolicy.AfterExit(ExitCodes.Updated) is { Restart: true } updated && updated.After == TimeSpan.Zero, "an agent that ended itself for an update is started again at once");
        var watch = new RollbackWatch();
        var now = new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.Zero);
        h.Expect(!watch.Exited("1.1.0", 1, now) && !watch.Exited("1.1.0", 1, now.AddSeconds(20)) && watch.Exited("1.1.0", 1, now.AddSeconds(40)), "three failed starts of a new version within two minutes call for a rollback");
        h.Expect(!watch.Exited("1.1.0", 1, now.AddMinutes(5)) && !watch.Exited("1.1.0", 1, now.AddMinutes(8)) && !watch.Exited("1.1.0", 1, now.AddMinutes(11)), "failures spread wider than two minutes do not");
        int[] expected = [ExitCodes.Clean, ExitCodes.LockHeld, ExitCodes.SessionEnded, ExitCodes.NotConfigured, ExitCodes.Updated];
        var calm = new RollbackWatch();
        h.Expect(expected.All(code => !calm.Exited("1.1.0", code, now) && !calm.Exited("1.1.0", code, now) && !calm.Exited("1.1.0", code, now)), "an exit the supervisor expects (stopped, the lock held, the session ending, no configuration, an update) is never counted");
        var root0 = new RollbackWatch();
        h.Expect(!root0.Exited(null, 1, now) && !root0.Exited(null, 1, now) && !root0.Exited(null, 1, now), "nor is the agent at the folder's root, which has nothing to roll back to");

        string programs = Path.Combine(root, "rollback");
        Directory.CreateDirectory(programs);
        var unstartable = new RollbackWatch();
        h.Expect(!unstartable.NotStarted("1.1.0") && !unstartable.NotStarted("1.1.0") && unstartable.NotStarted("1.1.0"), "a version whose agent cannot even be started three times in a row is rolled back, though those tries are a minute apart");
        var recovered = new RollbackWatch();
        _ = recovered.NotStarted("1.1.0");
        _ = recovered.NotStarted("1.1.0");
        _ = recovered.Exited("1.1.0", ExitCodes.Clean, now);
        h.Expect(!recovered.NotStarted("1.1.0"), "while one that started in between begins its count again");
        h.Expect(UpdateFailures.Remember(programs, new Version(1, 1, 0), now) && UpdateFailures.FailedAt(programs, new Version(1, 1, 0)) == now && UpdateFailures.FailedAt(programs, new Version(1, 2, 0)) is null, "a rolled-back version is kept as failed, for the updater not to install it again for a day");
    }

    private static void RuntimeList(Harness h)
    {
        h.Section("the runtime list a build carries, read strictly and from a library on disk without loading it (ADR-0085 decision 4 as amended)");

        string a = new('a', 64), b = new('b', 64);
        RuntimeManifest? read = RuntimeManifest.Parse(RuntimeManifest.Write([new("coreclr.dll", a), new("Accessibility.dll", b)]));
        h.Expect(read is { Files.Count: 2 } && read.Files["Accessibility.dll"] == b && read.Files["coreclr.dll"] == a, "a list as written is read back, each name with its hash");
        h.Expect(RuntimeManifest.Write([new("b.dll", a), new("a.dll", b)]) == $"{b}  a.dll\n{a}  b.dll\n", "it is written one file a line, hash, two spaces and name, in the order of the names");
        h.Expect(RuntimeManifest.Parse($"{a}  coreclr.dll\r\n") is { Files.Count: 1 }, "a list a Windows checkout gave Windows line endings still reads");
        h.Expect(read is not null && !read.Files.ContainsKey("CORECLR.DLL"), "a name is matched exactly, never in another case");
        string[] malformed =
        [
            "",
            $"{a} coreclr.dll",
            $"{a.ToUpperInvariant()}  coreclr.dll",
            $"{a[..63]}  coreclr.dll",
            $"{a}  ../coreclr.dll",
            $"{a}  sub/coreclr.dll",
            $"{a}  coreclr.dll:stream",
            $"{a}  b.dll\n{a}  a.dll",
            $"{a}  A.dll\n{b}  a.dll",
            $"{a}  a.dll\n{a}  a.dll",
            $"{a}  .hidden",
        ];
        h.Expect(malformed.All(text => RuntimeManifest.Parse(text) is null), "and nothing else is: not an empty list, one space, a hash in capitals or cut short, a folder or a stream in a name, names out of order, a name said twice in one case or two nor a hidden name");

        foreach (string processor in (string[])["win-x64", "win-arm64"])
        {
            h.Expect(RuntimeManifest.Compiled(processor) is { Files.Count: > 200 }, $"{processor}'s list is compiled into the agent's library");
        }

#if TOESIG_DEVELOPMENT
        const string Built = "Debug";
#else
        const string Built = "Release";
#endif
        string folder = Path.Combine(Repository.Root(), "src", "Toesig.Agent", "bin", Built, "net10.0-windows");
        RuntimeManifest? onDisk = RuntimeManifest.ReadFrom(Path.Combine(folder, "Toesig.Agent.Core.dll"), "win-x64");
        RuntimeManifest? compiled = RuntimeManifest.Compiled("win-x64");
        h.Expect(onDisk is not null && compiled is not null && onDisk.Files.Count == compiled.Files.Count && onDisk.Files.All(file => compiled.Files[file.Key] == file.Value), "the list is read from a build's library on disk, the same list as compiled in");
        h.Expect(RuntimeManifest.ReadFrom(Path.Combine(folder, "Toesig.Agent.Core.dll"), "win-ia64") is null && RuntimeManifest.ReadFrom(Path.Combine(folder, "Toesig.Agent.Surfaces.dll"), "win-x64") is null && RuntimeManifest.ReadFrom(Path.Combine(folder, "Toesig.Agent.runtimeconfig.json"), "win-x64") is null && RuntimeManifest.ReadFrom(Path.Combine(folder, "missing.dll"), "win-x64") is null, "and nothing is read from a library without that list, from a file that is not a library or from no file at all");

        // A library cut short or damaged anywhere in its headers gives no list and never an exception, which would be the updater's to catch.
        byte[] library = File.ReadAllBytes(Path.Combine(folder, "Toesig.Agent.Core.dll"));
        string damaged = Path.Combine(Path.GetTempPath(), "toesig-damaged-" + Guid.NewGuid().ToString("N") + ".dll");
        bool allNull = true;
        try
        {
            var random = new Random(36);
            for (int round = 0; round < 200; round++)
            {
                byte[] copy = round % 4 == 0 ? library[..random.Next(1, library.Length)] : (byte[])library.Clone();
                if (round % 4 != 0)
                {
                    for (int flips = 0; flips < 8; flips++)
                    {
                        copy[random.Next(0, Math.Min(copy.Length, 4096))] = (byte)random.Next(256);
                    }
                }

                File.WriteAllBytes(damaged, copy);
                allNull &= RuntimeManifest.ReadFrom(damaged, "win-x64") is null or { Files.Count: > 200 };
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            allNull = false;
        }
        finally
        {
            File.Delete(damaged);
        }

        h.Expect(allNull, "a library cut short or damaged in its first pages gives no list, or the whole list, and never an exception");

        h.Expect(WindowsUpdateSteps.FeedPathFor(System.Runtime.InteropServices.Architecture.Arm64).EndsWith("platform=windows-arm64", StringComparison.Ordinal) && WindowsUpdateSteps.FeedPathFor(System.Runtime.InteropServices.Architecture.X64).EndsWith("platform=windows-x64", StringComparison.Ordinal), "the feed is asked for the processor the agent was built for: an Arm64 agent asks for Arm64's build, an x64 one for x64's");
    }

    private static void OnWindows(Harness h)
    {
        h.Section("on Windows: the new agent's version information and signature, and its health check, against the agent the tests build (W35-S15-AC1, AC3)");

#if TOESIG_DEVELOPMENT
        const string Built = "Debug";
#else
        const string Built = "Release";
#endif
        string folder = Path.Combine(Repository.Root(), "src", "Toesig.Agent", "bin", Built, "net10.0-windows");
        string said = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(folder, "Toesig.Agent.exe")).ProductVersion?.Split('+')[0] ?? "";
        Version built = Version.Parse(said);
        // A build of its own: Toesig's three programs and two libraries as the tests build them, each program's settings as a package writes
        // them (carrying its own runtime), and one runtime file and the licence with the list naming them, as a package carries one in its
        // signed library (the real package and its real list are PackageTests').
        string mine = Path.Combine(Path.GetTempPath(), "toesig-built-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(mine);
        try
        {
            foreach (string program in (string[])["Toesig.Agent", "Toesig.Supervisor", "Toesig.Bridge"])
            {
                // The supervisor shows no window, so it builds for plain .NET; the others for Windows.
                string bin = Path.Combine(Repository.Root(), "src", program, "bin", Built, program == "Toesig.Supervisor" ? "net10.0" : "net10.0-windows");
                foreach (string kind in (string[])[".exe", ".dll", ".deps.json"])
                {
                    File.Copy(Path.Combine(bin, program + kind), Path.Combine(mine, program + kind));
                }

                File.WriteAllText(Path.Combine(mine, program + ".runtimeconfig.json"), """{"runtimeOptions":{"tfm":"net10.0","includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"}]}}""");
            }

            File.Copy(Path.Combine(folder, "Toesig.Agent.Core.dll"), Path.Combine(mine, "Toesig.Agent.Core.dll"));
            File.Copy(Path.Combine(folder, "Toesig.Agent.Surfaces.dll"), Path.Combine(mine, "Toesig.Agent.Surfaces.dll"));
            byte[] runtimeBytes = [1, 2, 3, 4, 5], licence = Encoding.UTF8.GetBytes("Apache License, Version 2.0");
            File.WriteAllBytes(Path.Combine(mine, "runtime.dll"), runtimeBytes);
            File.WriteAllBytes(Path.Combine(mine, "LICENSE.txt"), licence);
            RuntimeManifest listed = RuntimeManifest.Parse(RuntimeManifest.Write([new("runtime.dll", Convert.ToHexStringLower(SHA256.HashData(runtimeBytes))), new("LICENSE.txt", Convert.ToHexStringLower(SHA256.HashData(licence)))]))!;
            var askedOf = new List<string>();
            string? Check(Version version, Func<IEnumerable<string>, string> signatures, RuntimeManifest? runtime = null) =>
                WindowsUpdateSteps.SignatureOf(mine, version, signatures, library =>
                {
                    askedOf.Add(library);
                    return runtime ?? listed;
                });

            h.Expect(Check(built, _ => "valid") is null, "a build passes when its own programs are signed and name Toesig and the version offered, its runtime and licence named in its list");
            h.Expect(askedOf.SequenceEqual([Path.Combine(mine, "Toesig.Agent.Core.dll")]), "the list is read from the library whose signature was checked, found by its exact name");
            h.Expect(Check(new Version(9, 9, 9), _ => "valid") is { } other && other.Contains("version information", StringComparison.Ordinal), "one whose agent names another version is refused");
            h.Expect(Check(built, _ => "unsigned") is { } unsigned && unsigned.Contains("unsigned", StringComparison.Ordinal) && Check(built, _ => "unknown") is not null && Check(built, _ => "mismatch") is not null, "and one whose own programs are unsigned, signed by another or unreadable to Windows is refused unconditionally");
            var paths = new List<string>();
            _ = Check(built, given =>
            {
                paths.AddRange(given);
                return "valid";
            });
            h.Expect(paths.Any(path => path.EndsWith("Toesig.Agent.exe", StringComparison.Ordinal)) && paths.Any(path => path.EndsWith("Toesig.Agent.Core.dll", StringComparison.Ordinal)) && paths.All(path => Path.GetFileName(path).StartsWith("Toesig.", StringComparison.Ordinal) && (path.EndsWith(".exe", StringComparison.Ordinal) || path.EndsWith(".dll", StringComparison.Ordinal))), "the signature is asked of Toesig's own programs and libraries, the agent and its libraries among them, and never of the runtime's");
            RuntimeManifest withoutRuntime = RuntimeManifest.Parse(RuntimeManifest.Write([new("LICENSE.txt", Convert.ToHexStringLower(SHA256.HashData(licence))), new("other.dll", new string('0', 64))]))!;
            h.Expect(Check(built, _ => "valid", withoutRuntime) == "it holds a file that is neither Toesig's nor in its runtime list (runtime.dll)", "a file the list does not name is refused, by name");
            h.Expect(WindowsUpdateSteps.SignatureOf(mine, built, _ => "valid", _ => null) == "its library does not carry the runtime list it should", "and a build whose library carries no list at all");
            File.WriteAllBytes(Path.Combine(mine, "runtime.dll"), [1, 2, 3, 4, 6]);
            h.Expect(Check(built, _ => "valid") is { } changed && changed.Contains("is not the runtime's file", StringComparison.Ordinal), "a runtime file whose bytes are not the ones its list names is refused: an older or another Microsoft file cannot be swapped in");
            File.Delete(Path.Combine(mine, "runtime.dll"));
            h.Expect(Check(built, _ => "valid") is { } lacking && lacking.Contains("lacks a file of its runtime", StringComparison.Ordinal), "and one missing a file its list names");
            File.WriteAllBytes(Path.Combine(mine, "runtime.dll"), runtimeBytes);
            Directory.CreateDirectory(Path.Combine(mine, "de"));
            h.Expect(Check(built, _ => "valid") is { } nested && nested.Contains("folder", StringComparison.Ordinal), "and one holding a folder of its own");
            Directory.Delete(Path.Combine(mine, "de"));
            File.WriteAllText(Path.Combine(mine, "Toesig.Agent.DLL.txt"), "x");
            h.Expect(Check(built, _ => "valid") is not null, "and a file that only looks like Toesig's");
            File.Delete(Path.Combine(mine, "Toesig.Agent.DLL.txt"));
            File.WriteAllText(Path.Combine(mine, "Toesig.Agent.pdb"), "symbols nobody signed");
            h.Expect(Check(built, _ => "valid") is { } symbols && symbols.Contains("Toesig.Agent.pdb", StringComparison.Ordinal), "and a loose symbol file, which no signature covers: a program's symbols are inside it");
            File.Delete(Path.Combine(mine, "Toesig.Agent.pdb"));
            File.WriteAllText(Path.Combine(mine, "LICENSE.txt"), "another licence");
            h.Expect(Check(built, _ => "valid") is { } relicensed && relicensed.Contains("LICENSE.txt", StringComparison.Ordinal), "and a licence that is not the one the list names");
            File.WriteAllBytes(Path.Combine(mine, "LICENSE.txt"), licence);
            File.Move(Path.Combine(mine, "Toesig.Supervisor.exe"), Path.Combine(mine, "elsewhere"));
            h.Expect(Check(built, _ => "valid") is { } noSupervisor && noSupervisor.Contains("Toesig.Supervisor.exe", StringComparison.Ordinal), "and a build without its supervisor, which would never start again");
            File.Move(Path.Combine(mine, "elsewhere"), Path.Combine(mine, "Toesig.Supervisor.exe"));
            h.Expect(Check(built, _ => "valid") is null, "while the build put back as it was passes again");
        }
        finally
        {
            ReleasePackage.RemoveQuietly(mine);
        }

        string hooked = Path.Combine(Path.GetTempPath(), "toesig-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hooked);
        try
        {
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"configProperties":{"System.StartupHookProvider.IsSupported":true}}}""");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is { } hook && hook.Contains("outside what was checked", StringComparison.Ordinal), "a build whose runtime configuration turns startup hooks back on is refused: it would load code the signatures never covered");
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"additionalProbingPaths":["C:/elsewhere"]}}""");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is not null, "and so is one adding probing paths");
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"configProperties":{"STARTUP_HOOKS":"evil.dll"}}}""");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is not null, "and one naming a startup hook by the runtime's other spelling: only the options a genuine build writes are let through");
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"additionalProbingPaths":["x"]},"runtimeOptions":{"tfm":"net10.0"}}""");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is not null, "and one saying an option twice, the runtime reading the first and .NET the last");
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is not null, "and one asking for a machine-wide runtime instead of carrying its own, which would find none and leave Windows' dialog on the family's screen");
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"}],"frameworks":[{"name":"Microsoft.WindowsDesktop.App","version":"10.0.0"}]}}""");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is not null, "or asking for one beside the runtime it carries");
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"tfm":"net10.0"}}""");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is not null, "or naming no runtime at all");
            const string Carried = """{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"}],"configProperties":""";
            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), Carried + """{"System.GC.Concurrent":false,"System.Runtime.TieredCompilation":false}}}""");
            h.Equal(WindowsUpdateSteps.Settings(hooked) ?? "taken", "taken", "a build with the two settings that save a family memory is taken (W59-S1-AC1)");
            foreach (string setting in (string[])["System.GC.Concurrent", "System.Runtime.TieredCompilation"])
            {
                File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), Carried + "{\"" + setting + "\":true}}}");
                h.Expect(WindowsUpdateSteps.Settings(hooked) is not null, $"and one that turns {setting} on again is not one built here, and is refused");
            }

            File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.runtimeconfig.json"), """{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"}],"configProperties":{"System.StartupHookProvider.IsSupported":false}}}""");
            string[] reaching = ["""{"libraries":{"x":{"path":"../outside"}}}""", """{"targets":{"t":{"x":{"runtime":{"C:/x/evil.dll":{}}}}}}""", """{"targets":{"t":{"x":{"runtime":{"//attacker/share/evil.dll":{}}}}}}""", "{\"libraries\":{\"x\":{\"path\":\"\\u002e\\u002e/evil\"}}}"];
            bool allRefused = true;
            foreach (string deps in reaching)
            {
                File.WriteAllText(Path.Combine(hooked, "Toesig.Agent.deps.json"), deps);
                allRefused &= WindowsUpdateSteps.Settings(hooked) is { } refusal && refusal.Contains("deps.json", StringComparison.Ordinal);
            }

            h.Expect(allRefused, "and one whose dependency list reaches outside its folder: up and out, to a drive, to another computer, or written with escapes");
            File.Delete(Path.Combine(hooked, "Toesig.Agent.deps.json"));
            File.WriteAllText(Path.Combine(hooked, "appsettings.json"), "{}");
            h.Expect(WindowsUpdateSteps.Settings(hooked) is { } extra && extra.Contains("does not use", StringComparison.Ordinal), "and one holding a settings file the runtime does not use");
            File.Delete(Path.Combine(hooked, "appsettings.json"));
            h.Expect(WindowsUpdateSteps.Settings(hooked) is null, "while a build carrying its runtime with hooks turned off passes");
            h.Expect(WindowsUpdateSteps.Settings(folder) is not null, "and the build the tests make, which asks for the machine's runtime, is not one an update takes");
        }
        finally
        {
            Directory.Delete(hooked, recursive: true);
        }

        var steps = new WindowsUpdateSteps(null!, null!, null!, null!, new Version(0, 0, 0), () => false, () => { }, _ => { });
        h.Expect(steps.HealthyAsync(folder, built).GetAwaiter().GetResult(), "the new agent, run as Toesig.Agent.exe version, says its version: healthy");
        h.Expect(!steps.HealthyAsync(folder, new Version(9, 9, 9)).GetAwaiter().GetResult(), "one that says another version is not");
    }

#if TOESIG_DEVELOPMENT
    private static void Server(Harness h, string root)
    {
        h.Section("the Windows feed asked with the credential, a build that is not a Windows one never taken, and the download bounded (W35-S15-AC1, development build)");

        using var authority = new TestAuthority();
        string answer = "zip";
        byte[] build = File.ReadAllBytes(Zip(root, ("Toesig.Agent.exe", "agent")));
        using var server = new TestHttpsServer(authority.Server, request => (request.Path.Split('?')[0], answer) switch
        {
            ("/api/agent/release", "zip") => new ServedAnswer(200, $$"""{"version":"2.0.0","url":"{{Address(TestAuthority.Host + "/builds/toesig-2.0.0.zip")}}","sha256":"{{_hash}}"}"""),
            ("/api/agent/release", "pkg") => new ServedAnswer(200, $$"""{"version":"2.0.0","url":"{{Address(TestAuthority.Host + "/builds/toesig-2.0.0.pkg")}}","sha256":"{{_hash}}"}"""),
            ("/api/agent/release", "none") => new ServedAnswer(200, """{"version":null}"""),
            ("/api/agent/release", _) => new ServedAnswer(500, "{}"),
            ("/builds/toesig-2.0.0.zip", _) => new ServedAnswer(200, Bytes: build, ContentType: "application/zip"),
            ("/builds/moved.zip", _) => new ServedAnswer(302, Location: Address(TestAuthority.Host + "/builds/toesig-2.0.0.zip")),
            ("/builds/to-plain.zip", _) => new ServedAnswer(302, Location: "http" + "://" + TestAuthority.Host + "/builds/toesig-2.0.0.zip"),
            ("/builds/round.zip", _) => new ServedAnswer(302, Location: Address(TestAuthority.Host + "/builds/round.zip")),
            _ => new ServedAnswer(404),
        });
        string folder = Path.Combine(root, "server");
        Directory.CreateDirectory(folder);
        Toesig.Agent.Core.Configuration.LaunchConfiguration where = Toesig.Agent.Core.Configuration.LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new Toesig.Agent.Core.Enrolment.CredentialStore(Path.Combine(folder, "credential"));
        using var http = new System.Net.Http.HttpClient(Toesig.Agent.Core.Transport.AgentConnections.Handler(where, _ => { }, server.Connect));
        var said = new List<string>();
        var steps = new WindowsUpdateSteps(where, store, http, http, new Version(1, 0, 0), () => false, () => { }, said.Add);

        h.Expect(steps.FeedAsync().GetAwaiter().GetResult() is (true, null) && server.Requests.Count == 0, "with no credential kept, the feed is not asked");
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        (bool read, OfferedRelease? offered) = steps.FeedAsync().GetAwaiter().GetResult();
        h.Expect(read && offered is { Version: { Major: 2 } } && server.Requests[^1].Path == "/" + WindowsUpdateSteps.FeedPath && server.Requests[^1].Headers.ContainsKey("Authorization"), "the Windows feed is asked with the credential, and a Windows build read");
        answer = "pkg";
        h.Expect(steps.FeedAsync().GetAwaiter().GetResult() is (true, null) && said.Count(line => line.Contains("not a Windows one", StringComparison.Ordinal)) == 1, "a build that is not a Windows one (the Mac's, from a server that does not yet tell platforms apart) is never taken, and said once");
        h.Expect(steps.FeedAsync().GetAwaiter().GetResult() is (true, null) && said.Count(line => line.Contains("not a Windows one", StringComparison.Ordinal)) == 1, "not again and again");
        answer = "none";
        h.Expect(steps.FeedAsync().GetAwaiter().GetResult() is (true, null), "no build is none");
        answer = "fault";
        h.Expect(steps.FeedAsync().GetAwaiter().GetResult() is (false, null), "and a feed that fails is a feed not read");

        string downloaded = Path.Combine(folder, "build.zip");
        h.Expect(offered is not null && steps.DownloadAsync(offered, downloaded).GetAwaiter().GetResult() is null && File.ReadAllBytes(downloaded).SequenceEqual(build), "the build is downloaded whole");
        h.Expect(offered is not null && steps.DownloadAsync(offered with { Url = new Uri(Address(TestAuthority.Host + "/builds/missing.zip")) }, Path.Combine(folder, "missing.zip")).GetAwaiter().GetResult() is { } missing && missing.Contains("404", StringComparison.Ordinal), "and one not there is said as not downloaded");

        // Redirects followed by the download step, to https alone (the security review of the whole of W35, L8).
        h.Expect(offered is not null && steps.DownloadAsync(offered with { Url = new Uri(Address(TestAuthority.Host + "/builds/moved.zip")) }, Path.Combine(folder, "moved.zip")).GetAwaiter().GetResult() is null && File.ReadAllBytes(Path.Combine(folder, "moved.zip")).SequenceEqual(build), "a download sent on to another https address is followed, and the build downloaded whole");
        int asked = server.Requests.Count;
        h.Expect(offered is not null && steps.DownloadAsync(offered with { Url = new Uri(Address(TestAuthority.Host + "/builds/to-plain.zip")) }, Path.Combine(folder, "plain.zip")).GetAwaiter().GetResult() is { } plain && plain.Contains("not https", StringComparison.Ordinal) && server.Requests.Count == asked + 1 && !File.Exists(Path.Combine(folder, "plain.zip")), "one sent on to a plain address is refused before that address is asked for, and nothing is saved");
        h.Expect(offered is not null && steps.DownloadAsync(offered with { Url = new Uri(Address(TestAuthority.Host + "/builds/round.zip")) }, Path.Combine(folder, "round.zip")).GetAwaiter().GetResult() is { } round && round.Contains("too many", StringComparison.Ordinal) && server.Requests.Count == asked + 1 + 1 + WindowsUpdateSteps.MostRedirects, "and one sent round and round is given up after five hops");
    }
#endif

    private static bool Throws(Action act)
    {
        try
        {
            act();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private sealed class MadeUpSteps(string root) : IUpdateSteps
    {
        private int _memberChecks;

        public Version Running { get; set; } = new(1, 0, 0);

        public bool ThrowSignature { get; set; }

        public bool ThrowFeed { get; set; }

        public bool CancelDownload { get; set; }

        public bool RefuseRestart { get; set; }

        public bool FeedRead { get; set; } = true;

        public OfferedRelease? Offer { get; set; }

        public bool Member { get; set; }

        public bool MemberAfterHealth { get; set; }

        public bool MemberAfterPoint { get; set; }

        public bool WrongHash { get; set; }

        public bool Unsigned { get; set; }

        public bool Sick { get; set; }

        public int Downloads { get; private set; }

        public int Restarts { get; private set; }

        private bool _healthy;

        private string? _build;

        // Each version offered is one zip, made once, whose SHA-256 the feed carries.
        public void OfferVersion(Version version)
        {
            _build = Zip(root, ("Toesig.Agent.exe", "agent " + version), ("Toesig.Agent.Core.dll", "core"));
            Offer = new OfferedRelease(version, new Uri(Address("releases.example.org/toesig.zip")), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(_build))));
        }

        public bool InMembership()
        {
            _memberChecks++;
            if (MemberAfterHealth && _healthy)
            {
                _healthy = false;
                return true;
            }

            if (MemberAfterPoint && _healthy)
            {
                _healthy = false;
                Member = true;
                return false;
            }

            return Member;
        }

        public Task<(bool Read, OfferedRelease? Release)> FeedAsync() => ThrowFeed ? throw new System.Net.Http.HttpRequestException("the test's feed throws") : Task.FromResult((FeedRead, FeedRead ? Offer : null));

        public Task<string?> DownloadAsync(OfferedRelease release, string path)
        {
            if (CancelDownload)
            {
                throw new OperationCanceledException("the agent is stopping");
            }

            Downloads++;
            File.Copy(_build!, path);
            if (WrongHash)
            {
                File.AppendAllText(path, "tampered");
            }

            return Task.FromResult<string?>(null);
        }

        public string? Signature(string folder, Version version) => ThrowSignature ? throw new CryptographicException("the test's check throws") : Unsigned ? "it is not signed" : null;

        public Task<bool> HealthyAsync(string folder, Version version)
        {
            _healthy = !Sick;
            return Task.FromResult(!Sick);
        }

        public void Restart()
        {
            if (RefuseRestart)
            {
                throw new InvalidOperationException("the test refuses the restart");
            }

            Restarts++;
        }
    }
}
