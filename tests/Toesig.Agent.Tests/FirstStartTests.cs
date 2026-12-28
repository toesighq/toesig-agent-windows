using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W61-S12-AC1) @ac(W61-S12-AC2) Toesig starts when setup has ended whole and its window is closed, with nobody signing out: exactly
/// what this user's startup entry holds, once, and never as an administrator. A setup closed before its end starts nothing, and a start
/// that Windows refused is said. The real supervisor is started the way setup starts it in <see cref="RunModelTests"/>. The entry is
/// written to a test's own key, never the user's Run key.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class FirstStartTests
{
    public static void Run(Harness h)
    {
        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        string folder = Path.Combine(Path.GetTempPath(), "toesig-first-start-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string supervisor = Path.Combine(folder, StartupEntry.SupervisorName);
        File.WriteAllBytes(supervisor, [0x4D, 0x5A]);
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(keyName);
            Starts(h, root, supervisor);
            StartsNothing(h, root, folder, supervisor);
            Said(h);
            Wired(h);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Starts(Harness h, RegistryKey root, string supervisor)
    {
        h.Section("setup ended whole: what the startup entry holds is started, once (W61-S12-AC1)");

        StartupEntry.Write(root, supervisor);
        var world = new World();
        h.Expect(world.Start(root, SetupStep.Done, supervisor) == FirstStartOutcome.Started && world.Started.Count == 1, "setup done and closed: one program is started");
        ProcessStartInfo asked = world.Started[0];
        h.Expect(StartupEntry.Read(root) == $"\"{asked.FileName}\"" && asked.Arguments.Length == 0 && asked.ArgumentList.Count == 0, "the one the entry names, with nothing after it, as Windows starts it at a sign-in");
        h.Expect(!asked.UseShellExecute && asked.Verb.Length == 0, "started as this user's own program: nothing is asked of an administrator");
        h.Expect(string.Equals(asked.WorkingDirectory, Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase), "from Windows' own folder, so it holds neither the folder the installer came in nor the program folder, which an uninstall removes");
        h.Expect(world.Shown.Count == 0 && world.Lines.Count == 1 && world.Lines[0].Contains("started", StringComparison.Ordinal), "nothing more is asked of the parent, and the log says that it was started");
    }

    private static void StartsNothing(Harness h, RegistryKey root, string folder, string supervisor)
    {
        h.Section("a setup closed before its end starts nothing, and a start that cannot be is said (W61-S12-AC2)");

        StartupEntry.Write(root, supervisor);
        foreach (SetupStep step in Enum.GetValues<SetupStep>().Where(step => step != SetupStep.Done))
        {
            var early = new World();
            h.Expect(early.Start(root, step, supervisor) == FirstStartOutcome.SetupNotDone && early.Started.Count == 0 && early.Shown.Count == 0, $"closed at {step}: nothing is started, with an entry from an earlier setup there, and nothing more is said");
        }

        var elevated = new World { Elevated = true };
        h.Expect(elevated.Start(root, SetupStep.Done, supervisor) == FirstStartOutcome.NextSignIn && elevated.Started.Count == 0, "setup itself run as an administrator: Toesig is not started from it, since it would run as one until the next sign-in (ADR-0072)");
        h.Expect(elevated.Shown.SequenceEqual([(FirstStart.NotYetTitle, FirstStart.NotYet)]), "and the parent is told that it starts at the next sign-in");

        var ending = new World { Ending = true };
        h.Expect(ending.Start(root, SetupStep.Done, supervisor) == FirstStartOutcome.NextSignIn && ending.Started.Count == 0 && ending.Shown.Count == 0, "setup closed by Windows because the session is ending: nothing is started and no window holds the session up; Toesig starts at the next sign-in");

        var refused = new World { Refuses = true };
        h.Expect(refused.Start(root, SetupStep.Done, supervisor) == FirstStartOutcome.NextSignIn && refused.Shown.SequenceEqual([(FirstStart.NotYetTitle, FirstStart.NotYet)]), "a start that Windows refused is said to the parent, never left for them to find");
        h.Expect(refused.Lines.Any(line => line.Contains("Windows error 5", StringComparison.Ordinal)), "and the log says which error it was");

        string elsewhere = Path.Combine(folder, "elsewhere", StartupEntry.SupervisorName);
        Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        File.WriteAllBytes(elsewhere, [0x4D, 0x5A]);
        StartupEntry.Write(root, elsewhere);
        var another = new World();
        h.Expect(another.Start(root, SetupStep.Done, supervisor) == FirstStartOutcome.NoEntry && another.Started.Count == 0, "an entry that another program changed to start something else: setup does not start that something");
        using (RegistryKey run = root.CreateSubKey(StartupEntry.RunKey))
        {
            run.SetValue(StartupEntry.ValueName, $"\"{supervisor}\" /quiet", RegistryValueKind.String);
        }

        var added = new World();
        h.Expect(added.Start(root, SetupStep.Done, supervisor) == FirstStartOutcome.NoEntry && added.Started.Count == 0, "nor one that something was added to");
        StartupEntry.Remove(root);
        var none = new World();
        h.Expect(none.Start(root, SetupStep.Done, supervisor) == FirstStartOutcome.NoEntry && none.Started.Count == 0 && none.Shown.SequenceEqual([(FirstStart.NoEntryTitle, FirstStart.NoEntry)]), "and with no entry left nothing is started, and the parent is told that Toesig will not start by itself");
    }

    private static void Said(Harness h)
    {
        h.Section("what setup says of the start: nobody is asked to sign out where Toesig starts by itself (W61-S12-AC3)");

        h.Expect(SetupCopy.DoneBody.Contains("when you close this window", StringComparison.Ordinal) && !SetupCopy.DoneBody.Contains("sign out", StringComparison.OrdinalIgnoreCase), "setup's last page says that Toesig starts when its window is closed, and asks for no sign-out");
        h.Expect(SetupCopy.DoneBody.Contains("whenever you sign in to Windows", StringComparison.Ordinal), "and that it starts by itself at every sign-in after that");
        h.Expect(SetupCopy.DoneBody.EndsWith("It captures nothing until your child's teacher admits this computer to a school session.", StringComparison.Ordinal), "and still that nothing is captured before a teacher admits the computer");
        h.Expect(FirstStart.NotYet.Contains("sign in", StringComparison.Ordinal) && !FirstStart.NotYet.Contains("administrator", StringComparison.OrdinalIgnoreCase), "where it could not start, the parent is told when it will, with nothing they cannot act on");
        foreach (string sentence in new[] { FirstStart.NotYetTitle, FirstStart.NotYet, FirstStart.NoEntryTitle, FirstStart.NoEntry })
        {
            h.Expect(!Overclaim.Rule.IsMatch(sentence), $"and claims nothing that is not so: {sentence}");
        }
    }

    // Setup's program starts Toesig through FirstStart alone, after its window has closed, with the real registry, token and session.
    private static void Wired(Harness h)
    {
        h.Section("setup's program makes the start, once its window has closed (W61-S12-AC1)");

        string setup = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "SetupMode.cs"));
        int closed = setup.IndexOf("closed.Wait();", StringComparison.Ordinal);
        int start = setup.IndexOf("FirstStart.ForUser(flow.Step,", StringComparison.Ordinal);
        h.Expect(closed > 0 && start > closed, "SetupMode waits for the window to be closed and then asks FirstStart, with the step setup ended at");
        string install = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "InstallMode.cs"));
        h.Expect(!install.Contains("FirstStart", StringComparison.Ordinal), "and the installer itself starts nothing but setup");
        h.Expect(Elevation.IsFull(2) && !Elevation.IsFull(1) && !Elevation.IsFull(3), "only a program that borrowed an administrator's rights is taken for one: an ordinary account, and one with no such choice, sign in as they are");
    }

    /// <summary>A Windows that starts what it is asked to, refuses, is ending its session or runs setup as an administrator.</summary>
    private sealed class World : ILaunchNotice
    {
        public bool Elevated { get; init; }

        public bool Ending { get; init; }

        public bool Refuses { get; init; }

        public List<ProcessStartInfo> Started { get; } = [];

        public List<(string Title, string Message)> Shown { get; } = [];

        public List<string> Lines { get; } = [];

        public void Show(string title, string message) => Shown.Add((title, message));

        public FirstStartOutcome Start(RegistryKey root, SetupStep ended, string supervisor) =>
            FirstStart.Run(ended, root, supervisor, () => Elevated, () => Ending, start =>
            {
                if (Refuses)
                {
                    throw new Win32Exception(5);
                }

                Started.Add(start);
            }, this, Lines.Add);
    }
}
