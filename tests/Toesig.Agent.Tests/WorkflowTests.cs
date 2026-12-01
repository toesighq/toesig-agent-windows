using System.Text.RegularExpressions;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S1-AC2) @ac(W35-S1-AC3) The CI workflow itself, read as text: what it runs (a locked restore, a build with every
/// analyser warning an error, a format check and these tests, on every push to main and every pull request, on a named runner
/// image) and how it is held (a read-only token, every action pinned to a full commit, checkout keeping no credentials). Each
/// rule is shown failing on a planted workflow first, so loosening the real one fails this suite.
/// </summary>
internal static partial class WorkflowTests
{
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
            "      - run: dotnet build src/Toesig.Agent.Core --no-restore --configuration Release -p:DefineConstants=TOESIG_DEVELOPMENT",
            "      - run: dotnet run --project tests/Toesig.Agent.Tests --configuration Debug --no-build");
        h.Expect(Problems(good).Count == 0, "a workflow that keeps every rule passes");
        h.Expect(Problems(good.Replace("contents: read", "contents: write")).Count > 0, "a token that can write is refused");
        h.Expect(Problems(good.Replace("@" + new string('a', 40), "@v4")).Count > 0, "an action pinned to a tag is refused");
        h.Expect(Problems(good.Replace("persist-credentials: false", "persist-credentials: true")).Count > 0, "checkout keeping credentials is refused");
        h.Expect(Problems(good.Replace("windows-2025", "windows-latest")).Count > 0, "a moving runner image is refused");
        h.Expect(Problems(good.Replace(" --locked-mode", "")).Count > 0, "a restore that may change the lock files is refused");
        h.Expect(Problems(good.Replace("--verify-no-changes", "")).Count > 0, "a workflow without the format check is refused");
        h.Expect(Problems(good.Replace("dotnet run --project tests/Toesig.Agent.Tests", "echo")).Count > 0, "a workflow that does not run the tests is refused");
        h.Expect(Problems(good.Replace("  pull_request:\n", "")).Count > 0, "a workflow that skips pull requests is refused");
        h.Expect(Problems(good.Replace("--configuration Debug --no-build", "--configuration Release --no-build")).Count > 0, "a workflow that never tests the development build is refused");
        h.Expect(Problems(good.Replace(" -p:DefineConstants=TOESIG_DEVELOPMENT", "")).Count > 0, "a workflow that never shows the release guard refusing is refused");

        h.Section("the repository's own CI workflow and build settings");

        string root = Root();
        string workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"));
        List<string> problems = Problems(workflow);
        h.Expect(problems.Count == 0, problems.Count == 0 ? "ci.yml keeps every rule" : string.Join("; ", problems));

        string props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        h.Expect(props.Contains("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", StringComparison.Ordinal), "every analyser warning is an error (Directory.Build.props)");
        h.Expect(props.Contains("<RestoreLockedMode>true</RestoreLockedMode>", StringComparison.Ordinal), "CI's restores are locked (Directory.Build.props)");

        // The build's guard sees only what MSBuild defines; a #define in a source file would get past it, so none may exist.
        h.Expect(DefinesDevelopment("#define " + "TOESIG_DEVELOPMENT\nnamespace X;") && DefinesDevelopment("  # define " + "TOESIG_DEVELOPMENT"), "a source file defining the development constant is found (planted)");
        h.Expect(!DefinesDevelopment("#if " + "TOESIG_DEVELOPMENT"), "and one that only tests for it is not");
        string[] defining = [.. Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => DefinesDevelopment(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(root, f))];
        h.Expect(defining.Length == 0, defining.Length == 0 ? "no source file defines the development constant itself" : "defined in source: " + string.Join(", ", defining));
    }

    private static bool DefinesDevelopment(string source) => DevelopmentDefine().IsMatch(source);

    private static List<string> Problems(string workflow)
    {
        var problems = new List<string>();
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

        if (!workflow.Contains("dotnet restore Toesig.Agent.slnx --locked-mode", StringComparison.Ordinal))
        {
            problems.Add("the restore is not locked");
        }

        if (!workflow.Contains("dotnet build Toesig.Agent.slnx", StringComparison.Ordinal))
        {
            problems.Add("the solution is not built");
        }

        if (!workflow.Contains("--verify-no-changes", StringComparison.Ordinal))
        {
            problems.Add("formatting is not checked");
        }

        if (!workflow.Contains("dotnet run --project tests/Toesig.Agent.Tests", StringComparison.Ordinal))
        {
            problems.Add("the tests are not run");
        }

        if (!workflow.Contains("dotnet run --project tests/Toesig.Agent.Tests --configuration Debug", StringComparison.Ordinal))
        {
            problems.Add("the development build is not tested, so its side of ADR-0076 is unproven");
        }

        if (!workflow.Contains("--configuration Release -p:DefineConstants=TOESIG_DEVELOPMENT", StringComparison.Ordinal))
        {
            problems.Add("a release build carrying the development constant is never shown refused");
        }

        if (!Regex.IsMatch(workflow, @"^\s+push:\s*\n\s+branches:\s*\[main\]", RegexOptions.Multiline) || !Regex.IsMatch(workflow, @"^\s+pull_request:", RegexOptions.Multiline))
        {
            problems.Add("it does not run on every push to main and every pull request");
        }

        return problems;
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Toesig.Agent.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("the repository root (Toesig.Agent.slnx) was not found above the tests");
    }

    [GeneratedRegex(@"uses:\s*(?<action>[A-Za-z0-9._/-]+)@(?<ref>[^\s#]+)")]
    private static partial Regex UsesLine();

    [GeneratedRegex(@"^[0-9a-f]{40}$")]
    private static partial Regex PinnedToCommit();

    [GeneratedRegex(@"^[ \t]*#[ \t]*define[ \t]+TOESIG_DEVELOPMENT\b", RegexOptions.Multiline)]
    private static partial Regex DevelopmentDefine();
}
