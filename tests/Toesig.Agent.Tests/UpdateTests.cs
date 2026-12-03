using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Update;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S15-AC1) @ac(W35-S15-AC2) @ac(W35-S15-AC3) The Windows agent's updates (ADR-0085, as W2-S5 on macOS): the feed read as the
/// protocol says, its download address https only; a build checked against the feed's SHA-256, unpacked into its version's folder only if
/// it holds nothing else, signed, and healthy before the pointer the supervisor follows names it; never a downgrade; never during a
/// membership, asked before the download, before the pointer changes and before the restart; a refused or failed build never installed, said,
/// and not tried again for a day. Shown on folders of the test's own with a feed and a download the test stands in for.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class UpdateTests
{
    private static readonly string _hash = new('a', 64);

    public static void Run(Harness h)
    {
        Feed(h);
        string root = Path.Combine(Path.GetTempPath(), "toesig-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Package(h, root);
            Pointer(h, root);
            Updating(h, root);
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
