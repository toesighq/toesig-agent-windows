using System.Text.RegularExpressions;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S1-AC2) @ac(W35-S1-AC3) The CI workflow itself: what it runs (a locked restore, a build with every analyser warning an
/// error, a format check, these tests in both builds and the release guard's refusal, on every push to main and every pull request,
/// on a named runner image) and how it is held (a read-only token, every action pinned to a full commit, checkout keeping no
/// credentials). The commands are read as the workflow runs them, comments skipped and each matched from its start, so a command
/// echoed or commented out does not count. Each rule is shown failing on a planted workflow first, so loosening the real one fails
/// this suite. And the build settings the release depends on, which only the root Directory.Build.props may set. @ac(W35-S16-AC3)
/// @ac(W35-S16-AC5) The package built for x64 and Arm64 on every push and checked: an untouched copy accepted, each planted copy refused by
/// its own rule alone; and the package built before the tests and given, with its version, to both test runs. No step may carry on after
/// it fails. @ac(W35-S18-AC7) The packaged x64 agent itself, once built, run as a family runs it: a configuration it can use taken first,
/// then a plain address and a trust anchor each refused by its own reason with its code for no usable configuration, from a Release start;
/// the step kept in the workflow and those asks kept in its script. @ac(W57-S2-AC2) The workflow that asks Windows 11's own encoder, started
/// by hand alone on GitHub's Windows 11 runner, held to exactly the commands it runs, and no workflow here but the three that are known.
/// </summary>
internal static partial class WorkflowTests
{
    private const string GuardBuild = "if out=$(dotnet build src/Toesig.Agent.Core --no-restore --configuration Release -p:DefineConstants=TOESIG_DEVELOPMENT";
    private const string GuardRefusal = "grep -q \"Only a Debug build may define TOESIG_DEVELOPMENT\"";
    private const string ElevationCases = "for manifest in tests/fixtures/elevation/*.manifest; do cases+=(\"ApplicationManifest=../../$manifest\"); done";
    private const string ElevationProperties = "cases+=(\"ApplicationManifest=\" \"NoWin32Manifest=true\" \"Win32Resource=planted.res\" \"Win32Manifest=../../tests/fixtures/elevation/require-administrator.manifest\")";
    private const string ElevationLoop = "for planted in \"${cases[@]}\"; do";
    private const string ElevationBuild = "if out=$(dotnet build src/Toesig.Supervisor --no-restore --no-dependencies --configuration Release \"-p:$planted\"";
    private const string ElevationRefusal = "grep -q \"A shipped executable\"";
    private const string ElevationPathBuild = "if out=$(dotnet build SRC/Toesig.Supervisor --no-restore --no-dependencies --configuration Release -p:ApplicationManifest=../../tests/fixtures/elevation/require-administrator.manifest";

    private const string PackageLoop = "for rid in win-x64 win-arm64; do";
    private const string PackageRun = "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Rid $rid -Out \"$out\" -Tier FAMILY -Version 0.0.1 || { echo \"$rid: the package was refused\"; exit 1; }";
    private const string PackageBase = "base=\"$out/toesig-agent-windows-x64\"";
    private const string PackageCheck = "check() { powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Rid win-x64 -Out \"$out/planted\" -Tier \"${tier:-FAMILY}\" -Version \"${version:-0.0.1}\" -CheckOnly 2>&1; }";
    private const string PositiveControl = "res=$(check) || { echo \"$res\"; echo \"an untouched copy of the package was refused\"; exit 1; }";
    private const string PlantCheck = "if res=$(check); then";
    private const string PlantRefusal = "[ \"$(grep -c '^REFUSED' <<< \"$res\")\" = \"${4:-1}\" ] && grep -qF -- \"REFUSED: $3\" <<< \"$res\" || { echo \"$res\"; echo \"$1: refused, but not by its own rule alone\"; exit 1; }";
    private const string PackagesGiven = "TOESIG_PACKAGES: ${{ runner.temp }}/package\n          TOESIG_PACKAGE_VERSION: 0.0.1";
    private const string ReleaseAgentCheck = "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-release-agent.ps1 -Package \"${{ runner.temp }}/package/toesig-agent-windows-x64\"";

    // @ac(W50-S1-AC4) The positive control's agent, a Release build run from where its package was unpacked rather than from the installed program
    // folder, registers nothing for this user's browsers and says so: asked of the script as its other checks are, so it cannot quietly go.
    private const string RegisteredNothing = "if ($written.Count -eq 0 -and $text.Contains('browsers: no browser is connected and nothing is written for one, because this agent is not running from the installed program folder')) { Pass ";

    // What the packaged agent's check must still ask of it (W35-S18-AC7), each in a line that runs: its code for no usable configuration,
    // a Release build's start, first a configuration it can use taken (so a check refusing everything fails), and only where the agent has
    // never run: on GitHub's runner alone unless told otherwise (CI=true by itself is not enough), never where its folder or the browser
    // bridge's registration already exists. And each refusal by its own reason, inside the cases it runs.
    private static readonly string[] _releaseAgentAsks =
    [
        "if ($process.ExitCode -eq 77) { Pass ",
        "if (Test-ReleaseStart $text) { Pass ",
        "if ((Read-AgentLog).Contains('no connection to the relay: this computer is not enrolled')) { $taken = $true",
        "if (Test-Path -LiteralPath $folder) { throw",
        "if (-not $ThrowawayMachine -and ($env:CI -ne 'true' -or $env:GITHUB_ACTIONS -ne 'true')) { throw ",
        "if ($registeredBefore.Count -gt 0) { Remove-Item -LiteralPath $folder -Recurse -Force; throw ",
        RegisteredNothing,
    ];

    private static readonly string[] _releaseAgentReasons =
    [
        "Reason = 'the server must use https://'",
        "Reason = 'the relay must use wss://'",
        "Reason = 'a release build accepts no trust anchor'",
    ];

    // Each plant exactly as the workflow runs it: what is planted, and the one refusal that must say why. Weakening a plant's command or
    // its expected refusal fails this suite as surely as leaving the plant out.
    private static readonly string[] _plants =
    [
        "plant \"a Windows library\" \"cp /c/Windows/System32/version.dll .\" \"not one of this package's files: version.dll\"",
        "plant \"a hidden file\" \"cp hostfxr.dll notes.dll && attrib +h notes.dll\" \"not one of this package's files: notes.dll\"",
        "plant \"a folder of its own\" \"mkdir de\" \"a folder of its own: de\"",
        "plant \"the symbol reader\" \"cp hostfxr.dll Microsoft.DiaSymReader.Native.amd64.dll\" \"not one of this package's files: Microsoft.DiaSymReader.Native.amd64.dll\"",
        "plant \"a runtime file changed\" \"printf x >> coreclr.dll\" \"coreclr.dll is not the runtime's file this package is built with\"",
        "plant \"a runtime file missing\" \"rm clrjit.dll\" \"missing from the package: clrjit.dll\"",
        "plant \"an Arm64 program in the x64 package\" \"cp '$out/toesig-agent-windows-arm64/Toesig.Bridge.exe' Toesig.Bridge.exe\" \"Toesig.Bridge.exe is built for machine 0xAA64, not x64\"",
        "plant \"a program asking for a machine-wide runtime\" \"sed -i 's/\\\"includedFrameworks\\\"/\\\"framework\\\": {\\\"name\\\": \\\"Microsoft.NETCore.App\\\", \\\"version\\\": \\\"10.0.0\\\"}, \\\"includedFrameworks\\\"/' Toesig.Supervisor.runtimeconfig.json\" \"Toesig.Supervisor would look for a machine-wide .NET runtime\"",
        "plant \"a Toesig library of another product\" \"cp hostfxr.dll Toesig.Bridge.dll\" \"Toesig.Bridge.dll does not name the product Toesig\"",
        "plant \"a library carrying another runtime list\" \"sed -b -i 's/  Accessibility.dll/  Accessibility.dlx/' Toesig.Agent.Core.dll\" \"the agent's library does not carry the runtime list as committed: build again\"",
        "plant \"a program needing a file the package lacks\" \"sed -i 's/\\\"System.Runtime.dll\\\": {/\\\"System.Runtimx.dll\\\": {/' Toesig.Supervisor.deps.json\" \"Toesig.Supervisor needs System.Runtimx.dll, which this package does not hold\"",
        "plant \"a program needing a newer runtime file than the package holds\" \"sed -i '/\\\"System.Runtime.dll\\\": {/{n;s/\\\"assemblyVersion\\\": \\\"10/\\\"assemblyVersion\\\": \\\"99/}' Toesig.Supervisor.deps.json\" \"Toesig.Supervisor needs a later System.Runtime.dll than this package holds\"",
        "tier=IN_PERSON plant \"a package checked as another tier\" \"true\" \"the agent does not carry the tier IN_PERSON\"",
        "version=0.0.2 plant \"a package checked as another version\" \"true\" \"Toesig.Agent.exe is not version 0.0.2\" 8",
    ];

    // A guard shown refusing: the build it must stop, a failed run if that build succeeds, and, right after, a check that the guard
    // stopped it (its own check, not another guard's further on).
    private static bool RefusedAtGuard(List<string> commands, string build, string refusal)
    {
        int at = commands.FindIndex(c => c.StartsWith(build, StringComparison.Ordinal));
        return at >= 0 && at + 1 < commands.Count && commands[at + 1].EndsWith("exit 1", StringComparison.Ordinal)
            && commands.Skip(at + 2).Take(3).Any(c => c.StartsWith(refusal, StringComparison.Ordinal));
    }

    public static void Run(Harness h)
    {
        h.Section("the workflow rules themselves can fail (planted workflows)");

        string packageStep = string.Join('\n',
            "      - name: package",
            "        shell: bash",
            "        run: |",
            "          " + PackageLoop,
            "            " + PackageRun,
            "          done",
            "          " + PackageBase,
            "          " + PackageCheck,
            "          " + PositiveControl,
            "          plant() {",
            "            " + PlantCheck,
            "              echo \"$res\"; echo \"$1: accepted\"; exit 1",
            "            fi",
            "            " + PlantRefusal,
            "          }",
            "          " + string.Join("\n          ", _plants));
        string releaseAgentStep = "      - name: the packaged agent\n        run: " + ReleaseAgentCheck;
        string good = string.Join('\n',
            "on:", "  push:", "    branches: [main]", "  pull_request:",
            "permissions:", "  contents: read",
            "jobs:", "  build:", "    runs-on: windows-2025", "    steps:",
            "      - uses: actions/checkout@" + new string('a', 40) + " # v1", "        with:", "          persist-credentials: false",
            "      - run: dotnet restore Toesig.Agent.slnx --locked-mode",
            "      - run: dotnet build Toesig.Agent.slnx --no-restore --configuration Release",
            "      - run: dotnet format Toesig.Agent.slnx --verify-no-changes --no-restore",
            packageStep,
            releaseAgentStep,
            "      - name: test",
            "        env:",
            "          " + PackagesGiven,
            "        run: dotnet run --project tests/Toesig.Agent.Tests --configuration Release --no-build",
            "      - name: guard",
            "        shell: bash",
            "        run: |",
            "          " + GuardBuild + " 2>&1); then",
            "            echo \"$out\"; exit 1",
            "          fi",
            "          " + GuardRefusal + " <<< \"$out\" || exit 1",
            "      - name: elevation",
            "        shell: bash",
            "        run: |",
            "          cases=()",
            "          " + ElevationCases,
            "          " + ElevationProperties,
            "          " + ElevationLoop,
            "            " + ElevationBuild + " 2>&1); then",
            "              echo \"$out\"; echo built; exit 1",
            "            fi",
            "            " + ElevationRefusal + " <<< \"$out\" || exit 1",
            "          done",
            "          " + ElevationPathBuild + " 2>&1); then",
            "            echo \"$out\"; echo path built; exit 1",
            "          fi",
            "          " + ElevationRefusal + " <<< \"$out\" || exit 1",
            "      - run: dotnet build Toesig.Agent.slnx --no-restore --configuration Debug",
            "      - name: test the development configuration",
            "        env:",
            "          " + PackagesGiven,
            "        run: dotnet run --project tests/Toesig.Agent.Tests --configuration Debug --no-build");
        h.Expect(Problems(good).Count == 0, Problems(good).Count == 0 ? "a workflow that keeps every rule passes" : "the planted workflow: " + string.Join("; ", Problems(good)));
        h.Expect(Problems(good.Replace("contents: read", "contents: write")).Count > 0, "a token that can write is refused");
        h.Expect(Problems(good.Replace("@" + new string('a', 40), "@v4")).Count > 0, "an action pinned to a tag is refused");
        h.Expect(Problems(good.Replace("persist-credentials: false", "persist-credentials: true")).Count > 0, "checkout keeping credentials is refused");
        h.Expect(Problems(good.Replace("windows-2025", "windows-latest")).Count > 0, "a moving runner image is refused");
        h.Expect(Problems(good.Replace(" --locked-mode", "")).Count > 0, "a restore that may change the lock files is refused");
        h.Expect(Problems(good.Replace("run: dotnet format", "run: echo skipped # dotnet format")).Count > 0, "a format check echoed instead of run is refused");
        h.Expect(Problems(good.Replace("run: dotnet run --project tests/Toesig.Agent.Tests --configuration Release", "run: echo")).Count > 0, "a workflow that never tests the release build is refused");
        h.Expect(Problems(good.Replace("run: dotnet run --project tests/Toesig.Agent.Tests --configuration Debug", "run: echo # dotnet run --project tests/Toesig.Agent.Tests --configuration Debug")).Count > 0, "a workflow that never tests the development build is refused");
        h.Expect(Problems(good.Replace("  pull_request:\n", "")).Count > 0, "a workflow that skips pull requests is refused");
        h.Expect(Problems(good.Replace(" -p:DefineConstants=TOESIG_DEVELOPMENT", "")).Count > 0, "a workflow that never asks a release build for the constant is refused");
        h.Expect(Problems(good.Replace("echo \"$out\"; exit 1", "echo \"$out\"; true")).Count > 0, "and one that does not fail when that build succeeds");
        h.Expect(Problems(good.Replace("          " + GuardRefusal, "          # " + GuardRefusal)).Count > 0, "and one that does not check the refusal came from the guard");
        h.Expect(Problems(good.Replace("          " + ElevationCases, "          echo none")).Count > 0, "a workflow that never plants the elevating manifests is refused");
        h.Expect(Problems(good.Replace("          " + ElevationProperties, "          echo none")).Count > 0, "and one that never plants a manifest left out or replaced");
        h.Expect(Problems(good.Replace("          " + ElevationLoop, "          for planted in nothing; do")).Count > 0, "and one that does not build each planted case");
        h.Expect(Problems(good.Replace("          " + ElevationPathBuild, "          if out=$(echo SRC")).Count > 0, "and one that never builds through a path written in another case");
        h.Expect(Problems(good.Replace("echo path built; exit 1\n          fi\n          " + ElevationRefusal, "echo path built; exit 1\n          fi\n          # " + ElevationRefusal)).Count > 0, "and one whose path case leans on another guard's check");
        h.Expect(Problems(good.Replace("echo built; exit 1", "echo built; true")).Count > 0, "and one that does not fail when that build succeeds");
        h.Expect(Problems(good.Replace("          " + ElevationRefusal, "          # " + ElevationRefusal)).Count > 0, "and one that does not check the elevation guard refused it");
        h.Expect(Problems(good.Replace(PackageLoop, "for rid in win-x64; do")).Count > 0, "a workflow that never builds the Arm64 package is refused");
        h.Expect(Problems(good.Replace("            " + PackageRun, "            echo skipped")).Count > 0, "and one that never builds the package at all");
        h.Expect(Problems(good.Replace("echo \"$1: accepted\"; exit 1", "echo \"$1: accepted\"; true")).Count > 0, "and one that does not fail when a planted package is accepted");
        h.Expect(Problems(good.Replace("            " + PlantRefusal, "            # " + PlantRefusal)).Count > 0, "and one that does not check the refusal came from the package's own check");
        h.Expect(Problems(good.Replace("          " + _plants[4], "          # " + _plants[4])).Count > 0, "and one that leaves a plant out");
        h.Expect(Problems(good.Replace("\"a folder of its own: de\"", "\"de\"")).Count > 0, "and one that weakens what a plant's refusal must say");
        h.Expect(Problems(good.Replace("attrib +h notes.dll", "true")).Count > 0, "and one whose planted file is no longer hidden");
        h.Expect(Problems(good.Replace("        env:\n          " + PackagesGiven + "\n        run: dotnet run --project tests/Toesig.Agent.Tests --configuration Release", "        run: dotnet run --project tests/Toesig.Agent.Tests --configuration Release")).Count > 0, "a workflow whose release tests are not given the packages is refused");
        h.Expect(Problems(good.Replace("        env:\n          " + PackagesGiven + "\n        run: dotnet run --project tests/Toesig.Agent.Tests --configuration Debug", "        run: dotnet run --project tests/Toesig.Agent.Tests --configuration Debug")).Count > 0, "and one whose development tests are not");
        h.Expect(Problems(good.Replace(PackagesGiven, "TOESIG_PACKAGES: ${{ runner.temp }}/elsewhere")).Count > 0, "and one that names another folder for them");
        string late = good.Replace(packageStep + "\n", "", StringComparison.Ordinal).Replace("      - run: dotnet build Toesig.Agent.slnx --no-restore --configuration Debug", packageStep + "\n      - run: dotnet build Toesig.Agent.slnx --no-restore --configuration Debug", StringComparison.Ordinal);
        h.Expect(late != good && Problems(late).Count > 0, "and one that tests before the package is built");
        h.Expect(Problems(good.Replace("          " + PositiveControl, "          # " + PositiveControl)).Count > 0, "and one that never shows an untouched copy accepted, so a check refusing everything would pass");
        h.Expect(Problems(good.Replace(PackageBase, "base=\"$out/toesig-agent-windows-arm64\"")).Count > 0, "and one that plants into a copy of another package");
        h.Expect(Problems(good.Replace("        shell: bash\n        run: |\n          " + PackageLoop, "        shell: bash\n        continue-on-error: true\n        run: |\n          " + PackageLoop)).Count > 0, "and one whose step carries on after it fails");
        h.Expect(Problems(good.Replace("        run: " + ReleaseAgentCheck, "        run: echo skipped")).Count > 0, "a workflow that never runs the packaged agent's own check is refused (W35-S18-AC7)");
        h.Expect(Problems(good.Replace(ReleaseAgentCheck, ReleaseAgentCheck.Replace("toesig-agent-windows-x64", "toesig-agent-windows-arm64", StringComparison.Ordinal))).Count > 0, "and one that runs it on a package this runner cannot run");
        string early = good.Replace(releaseAgentStep + "\n", "", StringComparison.Ordinal).Replace(packageStep, releaseAgentStep + "\n" + packageStep, StringComparison.Ordinal);
        h.Expect(early != good && Problems(early).Count > 0, "and one that runs it before the package is built");
        h.Expect(Problems(good.Replace(releaseAgentStep, "      - name: the packaged agent\n        if: false\n        run: " + ReleaseAgentCheck, StringComparison.Ordinal)).Count > 0, "and one whose step may be skipped on a condition");
        h.Expect(Problems(good.Replace(releaseAgentStep, "      - if: false\n        name: the packaged agent\n        run: " + ReleaseAgentCheck, StringComparison.Ordinal)).Count > 0, "and one whose condition is on the step's first line");
        string gate = "if (-not $ThrowawayMachine -and ($env:CI -ne 'true' -or $env:GITHUB_ACTIONS -ne 'true')) { throw 'x' }\n";
        string registered = "if ($registeredBefore.Count -gt 0) { Remove-Item -LiteralPath $folder -Recurse -Force; throw 'x' }\n";
        string nothing = RegisteredNothing + "'x' } else { Fail 'y' }\n";
        string script = gate + "if ($process.ExitCode -eq 77) { Pass 'x' } else { Fail 'y' }\nif (Test-ReleaseStart $text) { Pass 'x' }\nif ((Read-AgentLog).Contains('no connection to the relay: this computer is not enrolled')) { $taken = $true; break }\nif (Test-Path -LiteralPath $folder) { throw 'x' }\n" + registered + nothing + "$cases = @(\n  @{ Reason = 'the server must use https://' },\n  @{ Reason = 'the relay must use wss://' },\n  @{ Reason = 'a release build accepts no trust anchor' }\n)\n";
        h.Expect(DroppedAsks(script).Length == 0, "a check that asks everything passes (planted)");
        h.Expect(DroppedAsks(script.Replace(gate, "# " + gate, StringComparison.Ordinal)).Length == 1, "and one that would run anywhere is refused");
        h.Expect(DroppedAsks(script.Replace(" -or $env:GITHUB_ACTIONS -ne 'true'", "", StringComparison.Ordinal)).Length == 1, "and one that takes CI=true alone for GitHub's runner");
        h.Expect(DroppedAsks(script.Replace(registered, "", StringComparison.Ordinal)).Length == 1, "and one that runs where the browser bridge is already registered");
        h.Expect(DroppedAsks(script.Replace(nothing, "", StringComparison.Ordinal)).Length == 1 && DroppedAsks(script.Replace(nothing, "# " + nothing, StringComparison.Ordinal)).Length == 1, "and one that no longer asks the agent, run from where it was unpacked, to register nothing for the browsers (W50-S1-AC4)");
        h.Expect(DroppedAsks(script.Replace("  @{ Reason = 'the relay", "  # @{ Reason = 'the relay", StringComparison.Ordinal)).Length == 1, "and one whose refusal is commented out is refused");
        h.Expect(DroppedAsks(script.Replace("  @{ Reason = 'the relay must use wss://' },\n", "", StringComparison.Ordinal) + "Write-Output \"Reason = 'the relay must use wss://'\"\n").Length == 1, "and one that names a reason only outside its cases");
        h.Expect(DroppedAsks(script.Replace("if ($process.ExitCode -eq 77)", "# if ($process.ExitCode -eq 77)", StringComparison.Ordinal)).Length == 1, "and one whose code check is commented out");
        h.Expect(DroppedAsks(script.Replace("if ($process.ExitCode -eq 77) { Pass 'x' } else { Fail 'y' }", "if ($process.ExitCode -eq 77) { Fail 'y' } else { Pass 'x' }", StringComparison.Ordinal)).Length == 1, "and one whose code check is turned the other way round");
        h.Expect(DroppedAsks(script.Replace("if (Test-ReleaseStart $text) { Pass 'x' }\n", "<#\nif (Test-ReleaseStart $text) { Pass 'x' }\n#>\n", StringComparison.Ordinal)).Length == 1, "and one whose Release-start check sits in a block comment");
        h.Expect(DroppedAsks(script.Replace("if (Test-ReleaseStart $text) { Pass 'x' }\n", "Write-Output 'if (Test-ReleaseStart $text) { Pass x }'\n", StringComparison.Ordinal)).Length == 1, "and one that only echoes it");
        h.Expect(Commands("run: |\n  a\n  # b\n\n  c\nnext: d\nrun: e # f\n").SequenceEqual(["a", "c", "e # f"]), "commands are read from run blocks and lines, comments and blank lines skipped");

        h.Section("the repository's own CI workflow and build settings");

        string root = Repository.Root();
        string workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"));
        List<string> problems = Problems(workflow);
        h.Expect(problems.Count == 0, problems.Count == 0 ? "ci.yml keeps every rule" : string.Join("; ", problems));

        string sound = File.ReadAllText(Path.Combine(root, ".github", "workflows", "windows-11-sound.yml"));
        List<string> soundProblems = SoundProblems(sound);
        h.Expect(soundProblems.Count == 0, soundProblems.Count == 0 ? "windows-11-sound.yml keeps every rule: by hand alone, read-only, pinned and nothing but its commands (W57-S2-AC2)" : string.Join("; ", soundProblems));
        (string Change, string Into, string Says)[] planted =
        [
            ("  workflow_dispatch:\n", "  workflow_dispatch:\n  push:\n", "one that a push starts"),
            ("  workflow_dispatch:\n", "  schedule:\n    - cron: \"0 3 * * *\"\n", "one that a clock starts"),
            ("contents: read", "contents: write", "a token that can write"),
            ("actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1", "actions/checkout@v7", "an action pinned to a tag"),
            ("persist-credentials: false", "persist-credentials: true", "checkout keeping credentials"),
            ("runs-on: windows-11-arm", "runs-on: windows-2025", "another runner, whose answer would be about no family's Windows"),
            ("-- --tone", "-- --real --tone", "a command that opens a microphone"),
            ("--configuration Debug -- --tone", "--configuration Release -- --tone", "a release build, which has no tone in it and does not build"),
            ("        run: Get-Content -LiteralPath", "        run: ${{ secrets.ANY }} | Get-Content -LiteralPath", "a secret"),
            ("    timeout-minutes: 15\n", "    timeout-minutes: 15\n    continue-on-error: true\n", "a job that carries on after it fails"),
        ];
        foreach ((string change, string into, string says) in planted)
        {
            string unix = sound.Replace("\r\n", "\n", StringComparison.Ordinal);
            h.Expect(unix.Contains(change, StringComparison.Ordinal) && SoundProblems(unix.Replace(change, into, StringComparison.Ordinal)).Count > 0, $"  and with {says} it is refused (planted)");
        }

        string[] workflows = [.. Directory.GetFiles(Path.Combine(root, ".github", "workflows")).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];
        h.Expect(workflows.SequenceEqual(["ci.yml", "release.yml", "windows-11-sound.yml"]), $"and there is no workflow but the three whose rules are held: {string.Join(", ", workflows)}");

        string[] dropped = DroppedAsks(File.ReadAllText(Path.Combine(root, "scripts", "check-release-agent.ps1")));
        h.Expect(dropped.Length == 0, dropped.Length == 0
            ? "the packaged agent's check still asks every refusal by its reason, its code and a Release start, after a positive control (W35-S18-AC7), and that the agent run from where it was unpacked registers nothing (W50-S1-AC4)"
            : "the packaged agent's check no longer asks: " + string.Join("; ", dropped));

        string props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        h.Expect(props.Contains("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", StringComparison.Ordinal), "every analyser warning is an error (Directory.Build.props)");
        h.Expect(props.Contains("<RestoreLockedMode>true</RestoreLockedMode>", StringComparison.Ordinal), "CI's restores are locked (Directory.Build.props)");
        h.Expect(props.Contains("<Target Name=\"RefuseDevelopmentConstantOutsideDebug\"", StringComparison.Ordinal), "the guard on the development constant is in Directory.Build.props");

        List<string>? tracked = Repository.TrackedFiles(root);
        if (tracked is null)
        {
            h.Skip("git could not list the tracked files here");
            return;
        }

        // Only the root's settings may apply: a Directory.Build file deeper down would replace them, guard and analysers together,
        // and a response file could tell MSBuild to skip them.
        h.Expect(Shadowing(["Directory.Build.props", "src/Directory.Build.props", "tests/x/Directory.Build.targets", "Directory.Build.rsp"]).Count == 3, "a Directory.Build file other than the root props is found (planted)");
        List<string> shadowing = Shadowing(tracked);
        h.Expect(shadowing.Count == 0, shadowing.Count == 0 ? "no Directory.Build file but the root props" : "found: " + string.Join(", ", shadowing));

        // The build's guard sees only what MSBuild defines; a #define in a source file would get past it, so no tracked source file,
        // which is every file CI compiles, may hold one.
        h.Expect(DefinesDevelopment("#define " + "TOESIG_DEVELOPMENT\nnamespace X;") && DefinesDevelopment("  # define " + "TOESIG_DEVELOPMENT"), "a source file defining the development constant is found (planted)");
        h.Expect(!DefinesDevelopment("#if " + "TOESIG_DEVELOPMENT"), "and one that only tests for it is not");
        string[] defining = [.. tracked
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(root, f)))
            .Where(f => DefinesDevelopment(File.ReadAllText(Path.Combine(root, f))))];
        h.Expect(defining.Length == 0, defining.Length == 0 ? "no tracked source file defines the development constant itself" : "defined in source: " + string.Join(", ", defining));
    }

    private static bool DefinesDevelopment(string source) => DevelopmentDefine().IsMatch(source);

    // What the packaged agent's check no longer asks, read only from lines that run (comments and blank lines dropped), each reason only from
    // inside the cases it runs.
    private static string[] DroppedAsks(string script)
    {
        // The lines that run: comment lines, <# ... #> blocks and blank lines dropped. Each ask must begin one, with what follows it (a Pass,
        // a throw), so one echoed, quoted, commented out or turned the other way round does not count.
        var lines = new List<string>();
        bool inBlock = false;
        foreach (string raw in script.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = raw.Trim();
            if (inBlock)
            {
                inBlock = !line.Contains("#>", StringComparison.Ordinal);
                continue;
            }

            if (line.StartsWith("<#", StringComparison.Ordinal))
            {
                inBlock = !line.Contains("#>", StringComparison.Ordinal);
                continue;
            }

            if (line.Length > 0 && !line.StartsWith('#'))
            {
                lines.Add(line);
            }
        }

        int open = lines.FindIndex(l => l.StartsWith("$cases = @(", StringComparison.Ordinal));
        int close = open < 0 ? -1 : lines.FindIndex(open + 1, l => l == ")");
        List<string> cases = open >= 0 && close > open ? lines.GetRange(open + 1, close - open - 1) : [];
        return [.. _releaseAgentAsks.Where(ask => !lines.Any(l => l.StartsWith(ask, StringComparison.Ordinal))),
            .. _releaseAgentReasons.Where(reason => !cases.Any(l => l.StartsWith("@{", StringComparison.Ordinal) && l.Contains(reason, StringComparison.Ordinal)))];
    }

    private static List<string> Shadowing(IEnumerable<string> tracked) =>
        [.. tracked.Where(f => Path.GetFileName(f).StartsWith("Directory.Build.", StringComparison.OrdinalIgnoreCase) && f != "Directory.Build.props")];

    /// <summary>
    /// The commands the workflow runs: each <c>run:</c> line's value, and each line of a <c>run: |</c> block, with comment lines and
    /// blank lines skipped. Not a YAML parser; enough that a command must be written where the runner executes it.
    /// </summary>
    private static List<string> Commands(string workflow)
    {
        var commands = new List<string>();
        string[] lines = workflow.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();
            string? value = trimmed.StartsWith("- run:", StringComparison.Ordinal) ? trimmed[6..].Trim()
                : trimmed.StartsWith("run:", StringComparison.Ordinal) ? trimmed[4..].Trim()
                : null;
            if (value is null)
            {
                continue;
            }

            if (value is "|" or "|-" or ">" or ">-")
            {
                int indent = lines[i].Length - trimmed.Length;
                while (i + 1 < lines.Length && (lines[i + 1].Trim().Length == 0 || lines[i + 1].Length - lines[i + 1].TrimStart().Length > indent))
                {
                    string body = lines[++i].Trim();
                    if (body.Length > 0 && !body.StartsWith('#'))
                    {
                        commands.Add(body);
                    }
                }
            }
            else if (value.Length > 0 && !value.StartsWith('#'))
            {
                commands.Add(value);
            }
        }

        return commands;
    }

    // What the Windows 11 workflow runs, all of it: the two tools, neither asked to open a microphone, and what says which Windows it was.
    private static readonly string[] _soundCommands =
    [
        "Get-CimInstance Win32_OperatingSystem | Format-List Caption, Version, OSArchitecture",
        "dotnet run --project tools/aac-probe --configuration Release",
        "dotnet run --project tools/listen-check --configuration Debug",
        "dotnet run --project tools/listen-check --configuration Debug -- --tone \"${{ runner.temp }}/tone.json\"",
        "Get-Content -LiteralPath \"${{ runner.temp }}/tone.json\"",
    ];

    private static List<string> SoundProblems(string workflow)
    {
        var problems = new List<string>();
        if (!Regex.IsMatch(workflow, @"^on:\s*\n\s+workflow_dispatch:\s*\n\s*\n\S", RegexOptions.Multiline))
        {
            problems.Add("something other than a person starts it");
        }

        if (!Regex.IsMatch(workflow, @"^permissions:\s*\n\s+contents:\s*read\s*$", RegexOptions.Multiline) || workflow.Contains(": write", StringComparison.Ordinal) || Regex.Count(workflow, "permissions:") != 1)
        {
            problems.Add("the token is not read-only");
        }

        MatchCollection uses = UsesLine().Matches(workflow);
        if (!uses.Select(used => used.Groups["action"].Value).SequenceEqual(["actions/checkout", "actions/setup-dotnet"]) || uses.Any(used => !PinnedToCommit().IsMatch(used.Groups["ref"].Value)))
        {
            problems.Add("it uses an action other than the two it needs, or one not pinned to a full commit");
        }

        if (!workflow.Contains("persist-credentials: false", StringComparison.Ordinal))
        {
            problems.Add("checkout keeps its credentials");
        }

        if (!Regex.IsMatch(workflow, @"^\s*runs-on:\s*windows-11-arm\s*$", RegexOptions.Multiline))
        {
            problems.Add("the runner is not GitHub's Windows 11");
        }

        if (!Commands(workflow).SequenceEqual(_soundCommands))
        {
            problems.Add("it runs something other than its own five commands");
        }

        if (workflow.Contains("secrets.", StringComparison.Ordinal) || Regex.IsMatch(workflow, @"^\s*(-\s+)?(continue-on-error|if):", RegexOptions.Multiline))
        {
            problems.Add("it is given a secret, or a step may be skipped or may fail unseen");
        }

        return problems;
    }

    private static List<string> Problems(string workflow)
    {
        var problems = new List<string>();
        List<string> commands = Commands(workflow);
        bool Runs(string start) => commands.Any(c => c.StartsWith(start, StringComparison.Ordinal));

        if (!Regex.IsMatch(workflow, @"^permissions:\s*\n\s+contents:\s*read\s*$", RegexOptions.Multiline) || workflow.Contains(": write", StringComparison.Ordinal))
        {
            problems.Add("the token is not read-only");
        }

        foreach (Match uses in UsesLine().Matches(workflow))
        {
            if (!PinnedToCommit().IsMatch(uses.Groups["ref"].Value))
            {
                problems.Add($"{uses.Groups["action"].Value} is not pinned to a full commit");
            }
        }

        if (workflow.Contains("actions/checkout@", StringComparison.Ordinal) && !workflow.Contains("persist-credentials: false", StringComparison.Ordinal))
        {
            problems.Add("checkout keeps its credentials");
        }

        if (!Regex.IsMatch(workflow, @"^\s*runs-on:\s*windows-[0-9]{4}\s*$", RegexOptions.Multiline))
        {
            problems.Add("the runner image is not a named Windows image");
        }

        if (!Runs("dotnet restore Toesig.Agent.slnx --locked-mode"))
        {
            problems.Add("the restore is not locked");
        }

        if (!Runs("dotnet build Toesig.Agent.slnx --no-restore --configuration Release"))
        {
            problems.Add("the release build is not built");
        }

        if (!Runs("dotnet format Toesig.Agent.slnx --verify-no-changes"))
        {
            problems.Add("formatting is not checked");
        }

        if (!Runs("dotnet run --project tests/Toesig.Agent.Tests --configuration Release"))
        {
            problems.Add("the release build is not tested");
        }

        if (!Runs("dotnet build Toesig.Agent.slnx --no-restore --configuration Debug") || !Runs("dotnet run --project tests/Toesig.Agent.Tests --configuration Debug"))
        {
            problems.Add("the development build is not built and tested, so its side of ADR-0076 is unproven");
        }

        // The guard's refusal: a release build asked for the constant, a failed run if that build succeeds, and a check that what
        // stopped it was the guard and not something else.
        if (!RefusedAtGuard(commands, GuardBuild, GuardRefusal))
        {
            problems.Add("a release build carrying the development constant is never shown refused at its guard");
        }

        if (!RefusedAtGuard(commands, ElevationBuild, ElevationRefusal) || !commands.Contains(ElevationCases) || !commands.Contains(ElevationProperties) || !commands.Contains(ElevationLoop))
        {
            problems.Add("an executable asking for elevation is never shown refused at its guard, for every planted manifest and property");
        }

        if (!RefusedAtGuard(commands, ElevationPathBuild, ElevationRefusal))
        {
            problems.Add("an executable reached by a path written in another case is never shown refused at its guard");
        }

        if (!commands.Contains(PackageLoop) || !commands.Contains(PackageRun) || !RefusedAtGuard(commands, PlantCheck, PlantRefusal)
            || !commands.Contains(PlantRefusal) || _plants.Any(plant => !commands.Contains(plant)))
        {
            problems.Add("the package is not built for x64 and Arm64 and checked, with every planted package shown refused at its check, each by its own rule");
        }

        // The tests take the packages built above, so the package comes first and both test runs are given its folder. Without it that
        // check is skipped, which fails a run under CI anyway; this says so before anything is pushed.
        int packaged = commands.IndexOf(PackageRun);
        int tested = commands.FindIndex(c => c.StartsWith("dotnet run --project tests/Toesig.Agent.Tests", StringComparison.Ordinal));
        HashSet<string> given = [.. TestsGivenPackages().Matches(workflow).Select(given => given.Groups["configuration"].Value)];
        if (packaged < 0 || tested < packaged || !given.Contains("Release") || !given.Contains("Debug"))
        {
            problems.Add("the package is not built before the tests, with both test runs given its folder and its version");
        }

        if (!commands.Contains(PackageBase) || !commands.Contains(PackageCheck) || !commands.Contains(PositiveControl))
        {
            problems.Add("the plants do not go into a copy of the x64 package, or an untouched copy is never shown accepted");
        }

        // W35-S18-AC7: the packaged agent itself shown refusing a plain address and a trust anchor, on the x64 package, once it is built.
        int checkedAgent = commands.IndexOf(ReleaseAgentCheck);
        if (checkedAgent < 0 || checkedAgent < packaged)
        {
            problems.Add("the packaged agent itself is never shown refusing a plain address and a trust anchor, after the package is built");
        }

        if (Regex.IsMatch(workflow, @"^\s*continue-on-error:", RegexOptions.Multiline))
        {
            problems.Add("a step carries on after it fails");
        }

        // No step runs only on a condition: one that may be skipped, the packaged agent's check among them, holds nothing.
        if (Regex.IsMatch(workflow, @"^\s*(-\s+)?if:", RegexOptions.Multiline))
        {
            problems.Add("a step runs only on a condition, so it may never run");
        }

        if (!Regex.IsMatch(workflow, @"^\s+push:\s*\n\s+branches:\s*\[main\]", RegexOptions.Multiline) || !Regex.IsMatch(workflow, @"^\s+pull_request:", RegexOptions.Multiline))
        {
            problems.Add("it does not run on every push to main and every pull request");
        }

        return problems;
    }

    [GeneratedRegex(@"^[ \t]+env:[ \t]*\r?\n[ \t]+TOESIG_PACKAGES:[ \t]*\$\{\{ runner\.temp \}\}/package[ \t]*\r?\n[ \t]+TOESIG_PACKAGE_VERSION:[ \t]*0\.0\.1[ \t]*\r?\n[ \t]+run:[ \t]*dotnet run --project tests/Toesig\.Agent\.Tests --configuration (?<configuration>Release|Debug)\b", RegexOptions.Multiline)]
    private static partial Regex TestsGivenPackages();

    [GeneratedRegex(@"uses:\s*(?<action>[A-Za-z0-9._/-]+)@(?<ref>[^\s#]+)")]
    private static partial Regex UsesLine();

    [GeneratedRegex(@"^[0-9a-f]{40}$")]
    private static partial Regex PinnedToCommit();

    [GeneratedRegex(@"^[ \t]*#[ \t]*define[ \t]+TOESIG_DEVELOPMENT\b", RegexOptions.Multiline)]
    private static partial Regex DevelopmentDefine();
}
