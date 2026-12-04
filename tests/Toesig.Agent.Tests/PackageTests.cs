using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Toesig.Agent.Core.Install;
using Toesig.Agent.Core.Update;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S16-AC3) @ac(W35-S16-AC4) @ac(W35-S16-AC5) @ac(W35-S15-AC1) The package and what the README says about it, from which the install
/// page will be written. The build settings it rests on (both processors restored, English only, the runtime's closed-source symbol reader
/// taken out where the runtime is listed); the words a family will read (everything in it open source, no third-party installer tool, x64
/// alone until Arm64 has run on Arm hardware; and what Windows itself may say or refuse, never answered with an exclusion or by turning a
/// protection off). Then the packages CI has just built, each taken as the updater takes a download and as the installer takes the unpacked
/// folder: unpacked; Toesig's own programs naming the version CI built and, past their SignPath signature, which CI cannot make, every other
/// file held to the list the package's own library carries, shown refusing a runtime file changed; its settings; its agent answering the
/// health check, and a build whose runtime cannot start said unhealthy at once, never by a dialog; and installed whole. Outside CI there are
/// no packages and that part is skipped; under CI a skip fails the run, so the workflow cannot stop handing them over unnoticed.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class PackageTests
{
    /// <summary>The folder CI builds the packages into, given to both test runs.</summary>
    public const string PackagesVariable = "TOESIG_PACKAGES";

    /// <summary>The version CI built them as.</summary>
    public const string VersionVariable = "TOESIG_PACKAGE_VERSION";

    public static void Run(Harness h)
    {
        h.Section("the package's build settings and what the README says for the install page (W35-S16-AC3, AC4, AC5)");

        string root = Repository.Root();
        string props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        h.Expect(props.Contains("<RuntimeIdentifiers>win-x64;win-arm64</RuntimeIdentifiers>", StringComparison.Ordinal), "both processors are named, so a restore resolves both");
        h.Expect(props.Contains("<SatelliteResourceLanguages>en</SatelliteResourceLanguages>", StringComparison.Ordinal), "English only, as everything the agent says is");
        h.Expect(props.Contains("<Target Name=\"LeaveOutClosedSource\" AfterTargets=\"ResolveRuntimePackAssets\">", StringComparison.Ordinal) && props.Contains("<Target Name=\"LeaveOutClosedSourceFile\" AfterTargets=\"ComputeResolvedFilesToPublishList\">", StringComparison.Ordinal), "the runtime's closed-source symbol reader is taken out of the runtime's list and of what is copied");
        foreach (string processor in (string[])["win-x64", "win-arm64"])
        {
            h.Expect(RuntimeManifest.Compiled(processor) is { Files.Count: > 200 } list && list.Files.Keys.Any(name => name == "coreclr.dll") && !list.Files.Keys.Any(name => name.StartsWith("Microsoft.DiaSymReader", StringComparison.Ordinal)), $"{processor}'s runtime list is compiled in, the runtime itself in it and the symbol reader not");
        }

        string readme = File.ReadAllText(Path.Combine(root, "README.md"));
        h.Expect(readme.Contains("Everything in it is open source", StringComparison.Ordinal) && readme.Contains("No third-party installer tool", StringComparison.Ordinal), "the README says everything in the package is open source, with no third-party installer tool");
        h.Expect(readme.Contains("Only the x64 package is offered for now", StringComparison.Ordinal) && readme.Contains("offered only once it\nhas run on Arm hardware", StringComparison.Ordinal), "it offers x64 alone until Arm64 has run on Arm hardware");
        h.Expect(readme.Contains("**Windows in S mode**", StringComparison.Ordinal) && readme.Contains("**Smart App Control**", StringComparison.Ordinal) && readme.Contains("**Microsoft Defender SmartScreen**", StringComparison.Ordinal), "it says what Windows itself may say or refuse: S mode, Smart App Control, SmartScreen");
        h.Expect(readme.Contains("treated as a finding about that build", StringComparison.Ordinal) && readme.Contains("never\n  asks anyone to add an exclusion", StringComparison.Ordinal), "and a warning or detection is a finding, never answered with an exclusion");

        Built(h, Environment.GetEnvironmentVariable(PackagesVariable), Environment.GetEnvironmentVariable(VersionVariable));
    }

    private static void Built(Harness h, string? built, string? said)
    {
        h.Section("the packages CI built, taken as the updater and the installer take them (W35-S16-AC3, W35-S15-AC1)");
        if (string.IsNullOrWhiteSpace(built))
        {
            h.Skip($"no package was built for this run: CI builds them and names the folder in {PackagesVariable}");
            return;
        }

        if (!Version.TryParse(said, out Version? version) || version.Build < 0 || version.Revision >= 0)
        {
            h.Expect(false, $"CI names the version it built the packages as, of three parts, in {VersionVariable} ({said ?? "nothing"})");
            return;
        }

        foreach ((string arch, string processor, ushort machine) in new[] { ("x64", "win-x64", (ushort)0x8664), ("arm64", "win-arm64", (ushort)0xAA64) })
        {
            string zip = Path.Combine(built, $"toesig-agent-windows-{arch}.zip");
            if (!File.Exists(zip))
            {
                h.Expect(false, $"{arch}: the package is where CI built it ({zip})");
                continue;
            }

            h.Expect(new FileInfo(zip).Length <= ReleasePackage.LargestDownload, $"{arch}: it is within what the updater downloads ({new FileInfo(zip).Length / (1024 * 1024)} MB of {ReleasePackage.LargestDownload / (1024 * 1024)})");
            string work = Path.Combine(Path.GetTempPath(), "toesig-package-" + Guid.NewGuid().ToString("N"));
            string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
            try
            {
                string unpacked = Path.Combine(work, "unpacked");
                string? refused = ReleasePackage.Unpack(zip, unpacked);
                h.Expect(refused is null, refused is null ? $"{arch}: the updater unpacks it" : $"{arch}: the updater refuses to unpack it: {refused}");
                if (refused is not null)
                {
                    continue;
                }

                string agent = Path.Combine(unpacked, Installation.AgentProgram);
                string? stamped = FileVersionInfo.GetVersionInfo(agent).ProductVersion?.Split('+')[0];
                h.Expect(stamped == version.ToString(3), $"{arch}: its agent is the version CI built, {version} ({stamped ?? "none"})");

                // The real check, the real list read from the package's own library, and every runtime file hashed: only the SignPath
                // signature on Toesig's own files is assumed, and the stand-in refuses if it is ever asked about anything else.
                string library = Path.Combine(unpacked, "Toesig.Agent.Core.dll");
                RuntimeManifest? carried = RuntimeManifest.ReadFrom(library, processor);
                h.Expect(carried is not null && RuntimeManifest.Compiled(processor) is { } committed && carried.Files.Count == committed.Files.Count && carried.Files.All(file => committed.Files.TryGetValue(file.Key, out string? hash) && hash == file.Value), $"{arch}: its library carries the committed runtime list, read without loading it");
                string Signatures(IEnumerable<string> paths) => paths.All(path => Path.GetFileName(path).StartsWith("Toesig.", StringComparison.Ordinal)) ? "valid" : "mismatch";
                string? Check() => WindowsUpdateSteps.SignatureOf(unpacked, version, Signatures, library => RuntimeManifest.ReadFrom(library, processor));
                string? taken = Check();
                h.Expect(taken is null, taken is null
                    ? $"{arch}: the updater takes it: Toesig's programs name Toesig and {version}, and all {carried?.Files.Count} runtime files are the ones its list names"
                    : $"{arch}: the updater refuses it: {taken}");
                string coreclr = Path.Combine(unpacked, "coreclr.dll");
                byte[] original = File.ReadAllBytes(coreclr);
                File.AppendAllText(coreclr, "x");
                h.Expect(Check() is { } changed && changed.Contains("coreclr.dll", StringComparison.Ordinal), $"{arch}: and refuses it with one runtime file changed");
                File.WriteAllBytes(coreclr, original);

                // What it holds, read from it: one folder of files, English only, the closed-source symbol reader nowhere, the licences in.
                string[] names = [.. Directory.EnumerateFiles(unpacked).Select(Path.GetFileName).OfType<string>()];
                h.Expect(!Directory.EnumerateDirectories(unpacked).Any(), $"{arch}: it holds no folder, so no language but English");
                h.Expect(!names.Any(name => name.StartsWith("Microsoft.DiaSymReader", StringComparison.OrdinalIgnoreCase)) && Directory.EnumerateFiles(unpacked, "*.deps.json").All(deps => !File.ReadAllText(deps).Contains("DiaSymReader", StringComparison.Ordinal)), $"{arch}: the symbol reader is neither in it nor named in a program's dependency list");
                h.Expect(((string[])["LICENSE.txt", "dotnet-runtime-LICENSE.txt", "dotnet-runtime-THIRD-PARTY-NOTICES.txt", "dotnet-windowsdesktop-LICENSE.txt", "OFL-Plus-Jakarta-Sans.txt", "OFL-JetBrains-Mono.txt"]).All(names.Contains), $"{arch}: Toesig's licence, the runtime's licences and notices and the typefaces' licences are in it");

                // The health check the updater runs on a new build, on a processor that can start it.
                if (RuntimeInformation.OSArchitecture == Architecture.Arm64 || arch == "x64")
                {
                    h.Expect(WindowsUpdateSteps.HealthyAt(unpacked, version).GetAwaiter().GetResult(), $"{arch}: its agent, run as Toesig.Agent.exe version, says {version}: healthy");

                    // A build whose runtime cannot start: the health check hears it from the program's exit at once, where Windows would
                    // otherwise hold a dialog on the family's screen until the check gave up thirty seconds later.
                    string settings = Path.Combine(unpacked, "Toesig.Agent.runtimeconfig.json");
                    string genuine = File.ReadAllText(settings);
                    File.WriteAllText(settings, genuine.Replace("\"includedFrameworks\"", "\"frameworks\"", StringComparison.Ordinal));
                    var timer = Stopwatch.StartNew();
                    bool healthy = WindowsUpdateSteps.HealthyAt(unpacked, version).GetAwaiter().GetResult();
                    timer.Stop();
                    File.WriteAllText(settings, genuine);
                    h.Expect(!healthy && timer.Elapsed < TimeSpan.FromSeconds(15), $"{arch}: and one whose runtime cannot start is unhealthy, said by its exit within {timer.Elapsed.TotalSeconds:N0} seconds, never by a dialog left waiting");
                }
                else
                {
                    h.Expect(Machine(agent) == machine, $"{arch}: its agent is built for Arm64, which this computer cannot start: it is started only on Arm hardware");
                }

                using RegistryKey user = Registry.CurrentUser.CreateSubKey(keyName);
                var places = new InstallPlaces(Path.Combine(work, "Programs", "Toesig"), Path.Combine(work, "Data", "Toesig"), user);
                try
                {
                    string installed = Installation.Install(unpacked, places, version.ToString(3));
                    int count = Directory.EnumerateFiles(places.Programs).Count();
                    h.Expect(File.Exists(installed) && count == names.Length, $"{arch}: and the installer takes it whole ({count} of {names.Length} files)");
                }
                catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
                {
                    h.Expect(false, $"{arch}: the installer refuses it: {error.Message}");
                }
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
                ReleasePackage.RemoveQuietly(work);
            }
        }
    }

    // The processor a program is built for, from its own header.
    private static ushort Machine(string program)
    {
        byte[] bytes = File.ReadAllBytes(program);
        return BitConverter.ToUInt16(bytes, BitConverter.ToInt32(bytes, 0x3C) + 4);
    }
}
