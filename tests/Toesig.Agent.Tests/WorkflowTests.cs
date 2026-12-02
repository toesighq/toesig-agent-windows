using System.Text.RegularExpressions;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S1-AC2) @ac(W35-S1-AC3) The CI workflow itself: what it runs (a locked restore, a build with every analyser warning an
/// error, a format check, these tests in both builds and the release guard's refusal, on every push to main and every pull request,
/// on a named runner image) and how it is held (a read-only token, every action pinned to a full commit, checkout keeping no
/// credentials). The commands are read as the workflow runs them, comments skipped and each matched from its start, so a command
/// echoed or commented out does not count. Each rule is shown failing on a planted workflow first, so loosening the real one fails
/// this suite. And the build settings the release depends on, which only the root Directory.Build.props may set.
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

        string good = string.Join('\n',
            "on:", "  push:", "    branches: [main]", "  pull_request:",
            "permissions:", "  contents: read",
            "jobs:", "  build:", "    runs-on: windows-2025", "    steps:",
            "      - uses: actions/checkout@" + new string('a', 40) + " # v1", "        with:", "          persist-credentials: false",
            "      - run: dotnet restore Toesig.Agent.slnx --locked-mode",
            "      - run: dotnet build Toesig.Agent.slnx --no-restore --configuration Release",
            "      - run: dotnet format Toesig.Agent.slnx --verify-no-changes --no-restore",
            "      - run: dotnet run --project tests/Toesig.Agent.Tests --configuration Release --no-build",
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
            "      - run: dotnet run --project tests/Toesig.Agent.Tests --configuration Debug --no-build");
        h.Expect(Problems(good).Count == 0, Problems(good).Count == 0 ? "a workflow that keeps every rule passes" : "the planted workflow: " + string.Join("; ", Problems(good)));
        h.Expect(Problems(good.Replace("contents: read", "contents: write")).Count > 0, "a token that can write is refused");
        h.Expect(Problems(good.Replace("@" + new string('a', 40), "@v4")).Count > 0, "an action pinned to a tag is refused");
        h.Expect(Problems(good.Replace("persist-credentials: false", "persist-credentials: true")).Count > 0, "checkout keeping credentials is refused");
        h.Expect(Problems(good.Replace("windows-2025", "windows-latest")).Count > 0, "a moving runner image is refused");
        h.Expect(Problems(good.Replace(" --locked-mode", "")).Count > 0, "a restore that may change the lock files is refused");
        h.Expect(Problems(good.Replace("run: dotnet format", "run: echo skipped # dotnet format")).Count > 0, "a format check echoed instead of run is refused");
        h.Expect(Problems(good.Replace("- run: dotnet run --project tests/Toesig.Agent.Tests --configuration Release", "- run: echo")).Count > 0, "a workflow that never tests the release build is refused");
        h.Expect(Problems(good.Replace("- run: dotnet run --project tests/Toesig.Agent.Tests --configuration Debug", "- run: echo # dotnet run --project tests/Toesig.Agent.Tests --configuration Debug")).Count > 0, "a workflow that never tests the development build is refused");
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
        h.Expect(Commands("run: |\n  a\n  # b\n\n  c\nnext: d\nrun: e # f\n").SequenceEqual(["a", "c", "e # f"]), "commands are read from run blocks and lines, comments and blank lines skipped");

        h.Section("the repository's own CI workflow and build settings");

        string root = Repository.Root();
        string workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"));
        List<string> problems = Problems(workflow);
        h.Expect(problems.Count == 0, problems.Count == 0 ? "ci.yml keeps every rule" : string.Join("; ", problems));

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

        if (!Regex.IsMatch(workflow, @"^\s+push:\s*\n\s+branches:\s*\[main\]", RegexOptions.Multiline) || !Regex.IsMatch(workflow, @"^\s+pull_request:", RegexOptions.Multiline))
        {
            problems.Add("it does not run on every push to main and every pull request");
        }

        return problems;
    }

    [GeneratedRegex(@"uses:\s*(?<action>[A-Za-z0-9._/-]+)@(?<ref>[^\s#]+)")]
    private static partial Regex UsesLine();

    [GeneratedRegex(@"^[0-9a-f]{40}$")]
    private static partial Regex PinnedToCommit();

    [GeneratedRegex(@"^[ \t]*#[ \t]*define[ \t]+TOESIG_DEVELOPMENT\b", RegexOptions.Multiline)]
    private static partial Regex DevelopmentDefine();
}
