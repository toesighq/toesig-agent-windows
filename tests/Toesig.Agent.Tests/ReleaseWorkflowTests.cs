namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S18-AC1) The release workflow: a version tag alone, and only for a commit CI passed as a push to main, builds the release
/// package from that commit as CI builds it, checks it with CI's package and release-agent checks, hashes it where it was built, keeps it as
/// the run's artefact and makes a draft release with it, holding the same hash. Nothing is published by the workflow: a release is published
/// by the maintainer, by hand. While releases are unsigned, the package is the in-person tier's (ADR-0021), never a family's. Held as CI is
/// held: a read-only token but for the one job that writes the draft, which checks nothing out; every action pinned to a full commit;
/// checkout keeping no credentials; and GitHub's own runners on named images, as a code signing service asks of an open-source project's
/// build. Each rule is shown refusing a planted workflow, by that rule, so loosening the real one fails this suite. And the two pages every
/// release's notes link to are there: the README's code signing policy, naming the roles and linking the privacy policy and the releases,
/// and the privacy policy itself.
/// </summary>
internal static class ReleaseWorkflowTests
{
    private const string Trigger = "tags: ['v[0-9]+.[0-9]+.[0-9]+']";
    // Whether CI passed is read from the runs returned, never from GitHub's filter on a run's result, which found nothing for a run that had
    // passed minutes before (the tag v0.1.0's run, 2026-12-09).
    private const string CiPassed = "passed=$(gh api \"repos/${GITHUB_REPOSITORY}/actions/workflows/ci.yml/runs?head_sha=${GITHUB_SHA}&branch=main&event=push\" --jq '[.workflow_runs[] | select(.head_sha == $ENV.GITHUB_SHA and .head_branch == \"main\" and .event == \"push\" and .status == \"completed\" and .conclusion == \"success\")] | length')";
    private const string CiRefusal = "[ \"${passed:-0}\" -ge 1 ] || {";
    private const string VersionFromTag = "version=\"${GITHUB_REF_NAME#v}\"";
    private const string VersionCheck = "[[ \"$version\" =~ ^[0-9]+\\.[0-9]+\\.[0-9]+$ ]] || {";
    private const string VersionGiven = "VERSION: ${{ steps.version.outputs.version }}";
    private const string Package = "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Rid win-x64 -Out \"$RUNNER_TEMP/package\" -Tier IN_PERSON -Version \"$VERSION\"";
    private const string ReleaseAgentCheck = "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-release-agent.ps1 -Package \"${{ runner.temp }}/package/toesig-agent-windows-x64\"";
    private const string HashBuilt = "sha=$(sha256sum < \"$RUNNER_TEMP/package/toesig-agent-windows-x64.zip\" | cut -d' ' -f1)";
    private const string HashOutput = "sha256: ${{ steps.hash.outputs.sha256 }}";
    private const string ArtefactName = "name: toesig-agent-windows-x64";
    private const string Artefact = "path: ${{ runner.temp }}/package/toesig-agent-windows-x64.zip";
    private const string DownloadPath = "path: release";
    private const string HashGiven = "BUILT: ${{ needs.package.outputs.sha256 }}";
    private const string HashDownloaded = "sha=$(sha256sum < release/toesig-agent-windows-x64.zip | cut -d' ' -f1)";
    private const string HashCompare = "[[ \"$BUILT\" =~ ^[0-9a-f]{64}$ ]] && [ \"$sha\" = \"$BUILT\" ] || {";
    private const string Draft = "gh release create \"$GITHUB_REF_NAME\" release/toesig-agent-windows-x64.zip --repo \"$GITHUB_REPOSITORY\" --draft --prerelease --verify-tag";
    private const string Unsigned = "This build is unsigned and is not for families to install.";
    private const string PolicyLink = "${page}/README.md#code-signing-policy";
    private const string PrivacyLink = "${page}/PRIVACY.md";

    // Each rule's own words, as Problems reports it, so a planted workflow is shown refused by the rule it breaks and not by another.
    private const string TagAlone = "it must run on a version tag alone";
    private const string Jobs = "the jobs must be gate, package and draft, in that order";
    private const string ReadOnly = "the token must be read-only, but for contents: write in the draft job alone";
    private const string Pinned = "every action must be pinned to a full commit";
    private const string NoCredentials = "a checkout must keep no credentials";
    private const string NothingCheckedOut = "the draft job, which may write, must check nothing out";
    private const string Runners = "each job must run on GitHub's own runner, on a named image";
    private const string Gate = "the first job must refuse a commit CI has not passed as a push to main, and the build must wait for it";
    private const string Version = "the version must be the tag's own, checked as three numbers";
    private const string InPerson = "the package must be built as the in-person tier at the tag's version, never a family's while releases are unsigned";
    private const string AgentRun = "the packaged agent must be run once the package is built";
    private const string Hash = "the package must be hashed from standard input where it was built, and the draft must hold the same hash";
    private const string Kept = "the package must be kept as the run's artefact under one name and never empty; the draft must take it from there";
    private const string DraftOnly = "the draft job must wait for the package and make a draft of the tag that exists";
    private const string NeverPublish = "nothing in the workflow may publish a release";
    private const string Expressions = "the workflow may use no expression of GitHub's context but the token";
    private const string Notes = "the notes must say the build is unsigned and not for families, name and link the code signing policy, link the privacy policy and give the package's SHA-256";

    public static void Run(Harness h)
    {
        h.Section("the release workflow's rules themselves can fail (planted workflows)");

        string pin = "@" + new string('a', 40) + " # v1";
        string good = Planted(pin);
        List<string> none = Problems(good);
        h.Expect(none.Count == 0, none.Count == 0 ? "a release workflow that keeps every rule passes" : "the planted workflow: " + string.Join("; ", none));
        string agentStep = "      - name: release agent\n        run: " + ReleaseAgentCheck + "\n";
        Refused(h, good, good.Replace(Trigger, "branches: [main]", StringComparison.Ordinal), "a release made by a push to a branch, not a version tag", TagAlone);
        Refused(h, good, good.Replace("    " + Trigger, "    " + Trigger + "\n  workflow_dispatch:", StringComparison.Ordinal), "a release that can be started by hand from any commit", TagAlone);
        Refused(h, good, good + "\n  extra:\n    runs-on: ubuntu-24.04", "a job of its own beside the three", Jobs);
        Refused(h, good, good.Replace("permissions:\n  contents: read", "permissions:\n  contents: write", StringComparison.Ordinal), "a token that can write for every job", ReadOnly);
        Refused(h, good, good.Replace("      contents: write\n", "", StringComparison.Ordinal).Replace("  package:\n", "  package:\n    permissions:\n      contents: write\n", StringComparison.Ordinal), "the write permission given to the job that builds, not the one that drafts", ReadOnly);
        Refused(h, good, good.Replace("      contents: write\n", "      contents: write\n      id-token: write\n", StringComparison.Ordinal), "a write permission the draft does not need", ReadOnly);
        Refused(h, good, good.Replace("@" + new string('a', 40), "@v7", StringComparison.Ordinal), "an action pinned to a tag", Pinned);
        Refused(h, good, good.Replace("          persist-credentials: false\n", "", StringComparison.Ordinal), "a checkout that keeps its credentials", NoCredentials);
        Refused(h, good, good.Replace("    steps:\n      - name: download", "    steps:\n      - uses: actions/checkout" + pin + "\n        with:\n          persist-credentials: false\n      - name: download", StringComparison.Ordinal), "the source checked out in the job that may write", NothingCheckedOut);
        Refused(h, good, good.Replace("runs-on: windows-2025", "runs-on: windows-latest", StringComparison.Ordinal), "a runner image that can change unannounced", Runners);
        Refused(h, good, good.Replace("runs-on: ubuntu-24.04", "runs-on: self-hosted", StringComparison.Ordinal), "a runner that is not GitHub's own", Runners);
        Refused(h, good, good.Replace(CiRefusal, "true || {", StringComparison.Ordinal), "a build whether or not CI passed on the commit", Gate);
        Refused(h, good, good.Replace("&branch=main&event=push", "", StringComparison.Ordinal), "CI counted as passed on a run that was not a push to main", Gate);
        Refused(h, good, good.Replace(" and .status == \"completed\" and .conclusion == \"success\"", "", StringComparison.Ordinal), "a run of CI counted whatever its result", Gate);
        Refused(h, good, good.Replace("&event=push\" --jq", "&event=push&status=success\" --jq", StringComparison.Ordinal), "the result asked of GitHub's filter, which can find nothing for a run just passed", Gate);
        Refused(h, good, good.Replace("    needs: gate\n", "", StringComparison.Ordinal), "a build that does not wait for CI's check", Gate);
        Refused(h, good, good.Replace(VersionCheck, "true || {", StringComparison.Ordinal), "a version taken from the tag unchecked", Version);
        Refused(h, good, good.Replace("-Tier IN_PERSON", "-Tier FAMILY", StringComparison.Ordinal), "an unsigned release built as a family's", InPerson);
        Refused(h, good, good.Replace(VersionGiven, "VERSION: 0.0.1", StringComparison.Ordinal), "a package step given a version that is not the tag's", InPerson);
        Refused(h, good, good.Replace("-Version \"$VERSION\"", "-Version 0.0.1", StringComparison.Ordinal), "a package built as a version of its own", InPerson);
        Refused(h, good, good.Replace(agentStep, "", StringComparison.Ordinal), "a release whose packaged agent is never run", AgentRun);
        Refused(h, good, MoveBefore(good, agentStep, "      - name: package\n"), "the packaged agent run before the package is built", AgentRun);
        Refused(h, good, good.Replace("sha256sum < \"$RUNNER_TEMP", "sha256sum \"$RUNNER_TEMP", StringComparison.Ordinal), "the package hashed by its Windows path, which sha256sum marks with a backslash", Hash);
        Refused(h, good, good.Replace(HashCompare + " echo no; exit 1; }", "true", StringComparison.Ordinal), "a draft that does not check it holds the package built", Hash);
        Refused(h, good, good.Replace("          if-no-files-found: error\n", "", StringComparison.Ordinal), "an artefact that may be empty without failing", Kept);
        Refused(h, good, good.Replace("          " + ArtefactName + "\n          " + DownloadPath, "          name: another\n          " + DownloadPath, StringComparison.Ordinal), "a draft that downloads another artefact", Kept);
        Refused(h, good, good.Replace("    needs: package\n", "", StringComparison.Ordinal), "a draft that does not wait for the package", DraftOnly);
        Refused(h, good, good.Replace(" --verify-tag", "", StringComparison.Ordinal), "a draft that may make its own tag", DraftOnly);
        Refused(h, good, good.Replace(" --draft --prerelease", " --prerelease", StringComparison.Ordinal), "a release published by the workflow, not drafted", DraftOnly);
        Refused(h, good, good + "\n          gh release edit \"$GITHUB_REF_NAME\" --draft=false", "a draft the workflow then publishes", NeverPublish);
        Refused(h, good, good.Replace("          " + VersionFromTag, "          echo \"${{ github.ref_name }}\"\n          " + VersionFromTag, StringComparison.Ordinal), "a tag's name written into a script by an expression", Expressions);
        Refused(h, good, good.Replace(Unsigned, "", StringComparison.Ordinal), "notes that do not say the build is unsigned and not for families", Notes);
        Refused(h, good, good.Replace("Code signing policy", "Signing", StringComparison.Ordinal), "notes that do not name the code signing policy", Notes);
        Refused(h, good, good.Replace(PolicyLink, "", StringComparison.Ordinal), "notes that do not link the code signing policy", Notes);
        Refused(h, good, good.Replace(PrivacyLink, "", StringComparison.Ordinal), "notes that do not link the privacy policy", Notes);
        Refused(h, good, good.Replace(" --notes-file notes.md", "", StringComparison.Ordinal), "a draft made without its notes", Notes);

        h.Section("the release workflow (W35-S18-AC1)");
        string root = Repository.Root();
        string path = Path.Combine(root, ".github", "workflows", "release.yml");
        string workflow = File.Exists(path) ? File.ReadAllText(path) : "";
        List<string> problems = Problems(workflow);
        h.Expect(problems.Count == 0, problems.Count == 0 ? "release.yml keeps every rule" : "release.yml: " + string.Join("; ", problems));

        h.Section("the pages every release's notes link to (W35-S18-AC1)");
        string readme = File.ReadAllText(Path.Combine(root, "README.md"));
        string policy = Section(readme, "## Code signing policy");
        h.Expect(policy.Length > 0, "the README has a section headed Code signing policy, where the notes' link to it lands");
        h.Expect(policy.Contains("(PRIVACY.md)", StringComparison.Ordinal) && policy.Contains("https://github.com/toesighq/toesig-agent-windows/releases", StringComparison.Ordinal), "it links the privacy policy and the releases");
        h.Expect(policy.Contains("Committers", StringComparison.Ordinal) && policy.Contains("Reviewers", StringComparison.Ordinal) && policy.Contains("Approvers", StringComparison.Ordinal), "and it names who commits, who reviews and who approves each release");
        string privacy = Path.Combine(root, "PRIVACY.md");
        string text = File.Exists(privacy) ? File.ReadAllText(privacy) : "";
        string[] headings = ["## Where it sends what it collects", "## What it collects, and when", "## What it never does", "## What it keeps on the computer", "## Questions"];
        string[] missing = [.. headings.Where(heading => !text.Contains("\n" + heading + "\n", StringComparison.Ordinal))];
        h.Expect(missing.Length == 0, missing.Length == 0 ? "PRIVACY.md says where what it collects goes, what it collects and when, what it never does, what it keeps and whom to ask" : "PRIVACY.md lacks: " + string.Join(", ", missing));
        h.Expect(text.Contains("Toesig (Pty) Ltd", StringComparison.Ordinal) && text.Contains("https://www.toesig.co.za", StringComparison.Ordinal), "and names who publishes it and where to reach them");
    }

    // A planted workflow refused, and by the rule it breaks: a rule loosened cannot hide behind another that happens to refuse the same text.
    private static void Refused(Harness h, string good, string planted, string what, string rule)
    {
        List<string> problems = Problems(planted);
        bool own = planted != good && problems.Any(problem => problem.StartsWith(rule, StringComparison.Ordinal));
        h.Expect(own, own ? what + ": refused" : what + ": not refused by its own rule (" + (planted == good ? "the planted text is the good one" : string.Join("; ", problems)) + ")");
    }

    // The text moved to just before the anchor, as a planted workflow that runs a step out of its order. With no anchor the workflow comes back
    // unchanged, which Refused reports rather than counts.
    private static string MoveBefore(string workflow, string text, string anchor)
    {
        string without = workflow.Replace(text, "", StringComparison.Ordinal);
        int at = without.IndexOf(anchor, StringComparison.Ordinal);
        return at < 0 ? workflow : without.Insert(at, text);
    }

    // A section of a Markdown page: from its heading to the next heading of the same level.
    private static string Section(string page, string heading)
    {
        int start = page.IndexOf("\n" + heading + "\n", StringComparison.Ordinal);
        if (start < 0)
        {
            return "";
        }

        int end = page.IndexOf("\n## ", start + heading.Length + 2, StringComparison.Ordinal);
        return end < 0 ? page[start..] : page[start..end];
    }

    /// <summary>What a release workflow breaks of the rules above, each starting with its rule's own words; none when it keeps them all.</summary>
    internal static List<string> Problems(string workflow)
    {
        var problems = new List<string>();
        string[] lines = [.. workflow.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(line => !line.TrimStart().StartsWith('#'))];
        string text = string.Join('\n', lines);

        // A version tag alone: no branch, pull request, schedule or hand.
        int on = Array.IndexOf(lines, "on:");
        string[] trigger = on < 0 ? [] : [.. lines.Skip(on + 1).TakeWhile(line => line.Length == 0 || line.StartsWith(' ')).Select(line => line.Trim()).Where(line => line.Length > 0)];
        if (!trigger.SequenceEqual(["push:", Trigger]))
        {
            problems.Add(TagAlone + " (" + string.Join(" ", trigger) + ")");
        }

        // Three jobs, in order: the gate, the package and the draft. Each rule below reads its own job's lines.
        int jobsAt = Array.IndexOf(lines, "jobs:");
        string[] jobs = jobsAt < 0 ? [] : [.. lines.Skip(jobsAt + 1).Where(line => System.Text.RegularExpressions.Regex.IsMatch(line, "^  [A-Za-z0-9_-]+:$"))];
        int gate = Array.IndexOf(lines, "  gate:"), package = Array.IndexOf(lines, "  package:"), draft = Array.IndexOf(lines, "  draft:");
        if (!jobs.SequenceEqual(["  gate:", "  package:", "  draft:"]) || !(gate < package && package < draft))
        {
            problems.Add(Jobs + " (" + string.Join(" ", jobs.Select(job => job.Trim())) + ")");
            return problems;
        }

        int In(string what, int from, int to) => Array.FindIndex(lines, from, to - from, line => line.Contains(what, StringComparison.Ordinal));
        int InGate(string what) => In(what, gate, package);
        int InPackage(string what) => In(what, package, draft);
        int InDraft(string what) => In(what, draft, lines.Length);

        // A read-only token, and write for the draft job alone: contents, to make the draft, and nothing else.
        int[] writes = [.. Enumerable.Range(0, lines.Length).Where(i => System.Text.RegularExpressions.Regex.IsMatch(lines[i].Trim(), "^[a-z-]+: write$"))];
        if (!text.Contains("\npermissions:\n  contents: read\n", StringComparison.Ordinal) || writes.Length != 1 || writes[0] < draft || lines[writes[0]].Trim() != "contents: write"
            || text.Contains("write-all", StringComparison.Ordinal))
        {
            problems.Add(ReadOnly);
        }

        // Every action pinned to a full commit; every checkout without its credentials; nothing checked out where the token can write.
        if (lines.Where(line => line.Contains("uses:", StringComparison.Ordinal)).Any(line => !System.Text.RegularExpressions.Regex.IsMatch(line, @"uses: [A-Za-z0-9_./-]+@[0-9a-f]{40}( #.*)?$")))
        {
            problems.Add(Pinned);
        }

        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains("uses: actions/checkout@", StringComparison.Ordinal) && !lines.Skip(i + 1).Take(3).Any(line => line.Trim() == "persist-credentials: false"))
            {
                problems.Add(NoCredentials);
            }
        }

        if (InDraft("uses: actions/checkout@") >= 0)
        {
            problems.Add(NothingCheckedOut);
        }

        // GitHub's own runners, on named images.
        string[] runners = [.. lines.Where(line => line.Trim().StartsWith("runs-on:", StringComparison.Ordinal)).Select(line => line.Trim()["runs-on:".Length..].Trim())];
        if (runners.Length != 3 || runners.Any(runner => runner is not ("windows-2025" or "ubuntu-24.04")))
        {
            problems.Add(Runners + " (" + string.Join(", ", runners) + ")");
        }

        // The gate: CI passed on this commit as a push to main, or nothing is built; and the build waits for it.
        int ci = InGate(CiPassed), refusal = InGate(CiRefusal);
        if (ci < 0 || refusal < ci || InPackage("    needs: gate") < 0)
        {
            problems.Add(Gate);
        }

        // The version is the tag's, checked; the package is the in-person tier's at that version, and its agent is run once it is built.
        if (InPackage(VersionFromTag) < 0 || InPackage(VersionCheck) < 0)
        {
            problems.Add(Version);
        }

        int built = InPackage(Package);
        if (built < 0 || InPackage(VersionGiven) < 0 || text.Contains("-Tier FAMILY", StringComparison.Ordinal))
        {
            problems.Add(InPerson);
        }

        int agent = InPackage(ReleaseAgentCheck);
        if (agent < 0 || agent < built)
        {
            problems.Add(AgentRun);
        }

        // Hashed from standard input where it was built, and the same hash held by the draft before it is made.
        int hashed = InPackage(HashBuilt), downloaded = InDraft(HashDownloaded), compared = InDraft(HashCompare), drafted = InDraft(Draft);
        if (hashed < 0 || hashed < built || InPackage(HashOutput) < 0 || InDraft(HashGiven) < 0 || downloaded < 0 || compared < downloaded || (drafted >= 0 && compared > drafted))
        {
            problems.Add(Hash);
        }

        // Kept under one name and never empty; taken from there by the draft.
        if (InPackage(Artefact) < built || InPackage("if-no-files-found: error") < 0 || InPackage(ArtefactName) < 0 || InDraft(ArtefactName) < 0 || InDraft(DownloadPath) < 0)
        {
            problems.Add(Kept);
        }

        // A draft of the tag that exists, once the package is built, and nothing published.
        if (InDraft("    needs: package") < 0 || drafted < 0)
        {
            problems.Add(DraftOnly);
        }

        if (text.Contains("--draft=false", StringComparison.Ordinal) || text.Contains("gh release edit", StringComparison.Ordinal) || text.Contains("gh release upload", StringComparison.Ordinal))
        {
            problems.Add(NeverPublish);
        }

        // Nothing from the event (a tag's name, a ref) written into a script by an expression: those reach a script through its environment.
        if (System.Text.RegularExpressions.Regex.Matches(text, @"\$\{\{\s*github\.([A-Za-z0-9_.]+)\s*\}\}").Any(match => match.Groups[1].Value != "token"))
        {
            problems.Add(Expressions);
        }

        if (InDraft(Unsigned) < 0 || InDraft("Code signing policy") < 0 || InDraft(PolicyLink) < 0 || InDraft(PrivacyLink) < 0 || InDraft("SHA-256") < 0
            || InDraft("cat > notes.md <<EOF") < 0 || InDraft("--notes-file notes.md") < 0)
        {
            problems.Add(Notes);
        }

        return problems;
    }

    // A release workflow that keeps every rule, as the planted ones change it.
    private static string Planted(string pin) =>
        string.Join('\n',
            "on:", "  push:", "    " + Trigger,
            "permissions:", "  contents: read",
            "jobs:",
            "  gate:", "    runs-on: ubuntu-24.04", "    permissions:", "      actions: read", "    steps:",
            "      - name: ci passed", "        env:", "          GH_TOKEN: ${{ github.token }}", "        run: |",
            "          " + CiPassed, "          " + CiRefusal + " echo no; exit 1; }",
            "  package:", "    needs: gate", "    runs-on: windows-2025", "    outputs:", "      version: ${{ steps.version.outputs.version }}", "      " + HashOutput, "    steps:",
            "      - uses: actions/checkout" + pin, "        with:", "          persist-credentials: false",
            "      - name: version", "        id: version", "        shell: bash", "        run: |",
            "          " + VersionFromTag, "          " + VersionCheck + " echo no; exit 1; }",
            "      - name: package", "        shell: bash", "        env:", "          " + VersionGiven, "        run: " + Package,
            "      - name: release agent", "        run: " + ReleaseAgentCheck,
            "      - name: hash", "        id: hash", "        shell: bash", "        run: |", "          " + HashBuilt,
            "      - name: artefact", "        uses: actions/upload-artifact" + pin, "        with:", "          " + ArtefactName, "          " + Artefact, "          if-no-files-found: error",
            "  draft:", "    needs: package", "    runs-on: ubuntu-24.04", "    permissions:", "      contents: write", "    steps:",
            "      - name: download", "        uses: actions/download-artifact" + pin, "        with:", "          " + ArtefactName, "          " + DownloadPath,
            "      - name: draft", "        env:", "          " + HashGiven, "        run: |",
            "          " + HashDownloaded, "          " + HashCompare + " echo no; exit 1; }",
            "          cat > notes.md <<EOF", "          " + Unsigned + " Code signing policy: " + PolicyLink + " Privacy: " + PrivacyLink + " SHA-256: x", "          EOF",
            "          " + Draft + " --notes-file notes.md");
}
