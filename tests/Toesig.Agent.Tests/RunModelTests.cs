using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC6) The run model's executables (ADR-0072). The agent and the supervisor run in the Windows subsystem, so no console
/// appears at sign-in; the manifest each built executable carries, read from its resources as XML, asks for nothing but the
/// signed-in user's own rights and declares per-monitor DPI awareness; the build refuses every planted manifest that asks for more,
/// by the same rule; and .NET's startup hooks are refused. A session lock whose holder died is taken over, and a lock's name held by
/// something else is answered as a held lock. A crash shows no error box and is logged by its kind, never its message. In a
/// development build the real executables are run on this computer: two crashes are each restarted and a clean stop ends it, a held
/// lock is answered with its own code and retried, a second supervisor stops cleanly, a crash is logged, a startup hook in the
/// environment is ignored, a squatted name is answered, and an agent that cannot be started is retried. Everything the run starts is
/// in a Windows job that ends it with the test. A release build compiles the test hooks to nothing, and its binaries do not name them.
/// </summary>
internal static class RunModelTests
{
    private const int WindowsGuiSubsystem = 2;

    private const int WindowsConsoleSubsystem = 3;

    // The exit code of a .NET program ended by an exception nothing caught (0xE0434352): the crash itself, at once, not a dialog.
    private const int UnhandledCrash = unchecked((int)0xE0434352);

    private const string NoDpi = "no per-monitor DPI awareness";

    private static readonly string[] _shipped = ["Toesig.Agent", "Toesig.Supervisor"];

    // The planted manifests CI builds against the guard: each is the real manifest with one way of asking for more, and the one
    // problem the rule must find in it, so a fixture refused for some other reason (not XML, say) is caught here and not only in CI.
    private static readonly Dictionary<string, string> _planted = new()
    {
        ["attribute-case"] = "an attribute other than level and uiAccess: uiaccess",
        ["encoded-level"] = "the level requireAdministrator, not asInvoker",
        ["highest-available"] = "the level highestAvailable, not asInvoker",
        ["no-level"] = "0 requestedExecutionLevel elements, not one",
        ["older-namespace"] = "the level requireAdministrator, not asInvoker",
        ["require-administrator"] = "the level requireAdministrator, not asInvoker",
        ["second-level-bare"] = "2 requestedExecutionLevel elements, not one",
        ["two-levels"] = "2 requestedExecutionLevel elements, not one",
        ["ui-access"] = "UI access asked for",
    };

    public static void Run(Harness h)
    {
        string root = Repository.Root();
        string built = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;

        h.Section("both executables: the Windows subsystem, never elevated, aware of each monitor's DPI, no startup hooks");

        foreach (string project in _shipped)
        {
            string csproj = File.ReadAllText(Path.Combine(root, "src", project, project + ".csproj"));
            h.Expect(csproj.Contains("<OutputType>WinExe</OutputType>", StringComparison.Ordinal) && csproj.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", StringComparison.Ordinal), $"{project} runs in the Windows subsystem, so no console appears at sign-in, with its own manifest");
            List<string> source = ManifestProblems(File.ReadAllText(Path.Combine(root, "src", project, "app.manifest")));
            h.Expect(source.Count == 0, $"{project}'s manifest asks for nothing but the signed-in user's own rights and declares per-monitor DPI awareness{Listed(source)}");

            string output = Path.Combine(root, "src", project, "bin", built, Framework(project));
            byte[] image = ReadOrEmpty(Path.Combine(output, project + ".exe"));
            h.Equal(Subsystem(image), WindowsGuiSubsystem, $"{project}.exe, as built, is a Windows program, not a console one");
            List<string> carried = ManifestProblems(EmbeddedManifest(image));
            h.Expect(carried.Count == 0, $"{project}.exe carries that manifest, read from its resources as XML{Listed(carried)}");
            h.Expect(SwitchedOff(Path.Combine(output, project + ".runtimeconfig.json"), StartupHooks), $"{project} refuses .NET's startup hooks, so the variable that names them cannot load code into it");

            // @ac(W59-S1-AC1) With the five minutes held, the bench stood over the budget until both were off.
            h.Expect(SavesMemory(Path.Combine(output, project + ".runtimeconfig.json")), $"{project} runs with no second collector thread and each method compiled once, which is the family's memory");

            // @ac(W55-S3-AC1) @ac(W55-S3-AC2) What Windows shows for a program is its icon and its own description: Settings' list of
            // applications, a SmartScreen prompt, the taskbar and the list of what starts at sign-in all read them from the file.
            string program = Path.Combine(output, project + ".exe");
            h.Expect(ExtractIconExW(program, -1, 0, 0, 0) == 1 && CarriesIcon(image, File.ReadAllBytes(Path.Combine(root, "src", "Toesig.ico"))), $"{project}.exe carries one icon, by Windows' own count, and it is Toesig's, every size of it");
            string? itself = File.Exists(program) ? FileVersionInfo.GetVersionInfo(program).FileDescription : null;
            h.Equal(itself ?? "none", "Toesig", $"{project}.exe describes itself to Windows as Toesig");

            // @ac(W60-S5-AC1) And who made it, which Windows' Startup list and Task Manager say under its name (F43).
            h.Equal(File.Exists(program) ? FileVersionInfo.GetVersionInfo(program).CompanyName ?? "none" : "not built", "Toesig", $"{project}.exe names Toesig as its maker");
        }

        h.Section("the bridge: a console program, as native messaging needs, never elevated, no startup hooks (W35-S14-AC5)");

        string bridgeProject = File.ReadAllText(Path.Combine(root, "src", "Toesig.Bridge", "Toesig.Bridge.csproj"));
        h.Expect(bridgeProject.Contains("<OutputType>Exe</OutputType>", StringComparison.Ordinal) && bridgeProject.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", StringComparison.Ordinal), "Toesig.Bridge is a console program, which the browser starts hidden, with its own manifest");
        List<string> bridgeSource = ManifestProblems(File.ReadAllText(Path.Combine(root, "src", "Toesig.Bridge", "app.manifest")));
        h.Expect(bridgeSource.Count == 0, $"its manifest asks for nothing but the signed-in user's own rights{Listed(bridgeSource)}");
        string bridgeOutput = Path.Combine(root, "src", "Toesig.Bridge", "bin", built, Framework("Toesig.Bridge"));
        byte[] bridgeImage = ReadOrEmpty(Path.Combine(bridgeOutput, "Toesig.Bridge.exe"));
        h.Equal(Subsystem(bridgeImage), WindowsConsoleSubsystem, "Toesig.Bridge.exe, as built, is a console program, so its standard input and output are the browser's");
        List<string> bridgeCarried = ManifestProblems(EmbeddedManifest(bridgeImage));
        h.Expect(bridgeCarried.Count == 0, $"Toesig.Bridge.exe carries that manifest{Listed(bridgeCarried)}");
        h.Expect(SwitchedOff(Path.Combine(bridgeOutput, "Toesig.Bridge.runtimeconfig.json"), StartupHooks), "and refuses .NET's startup hooks");
        h.Expect(SavesMemory(Path.Combine(bridgeOutput, "Toesig.Bridge.runtimeconfig.json")), "and runs with the same two settings that save memory");

        h.Section("the build's guard, and every planted manifest it is shown refusing");

        string tests = File.ReadAllText(Path.Combine(root, "tests", "Toesig.Agent.Tests", "Toesig.Agent.Tests.csproj"));
        h.Expect(_shipped.All(project => tests.Contains($"<ProjectReference Include=\"..\\..\\src\\{project}\\{project}.csproj\" ReferenceOutputAssembly=\"false\"", StringComparison.Ordinal)), "building the tests builds both programs, so a test never starts a stale one");

        string props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        h.Expect(props.Contains("<Target Name=\"RefuseElevation\"", StringComparison.Ordinal) && props.Contains("!$(MSBuildProjectDirectory.StartsWith('$(MSBuildThisFileDirectory)tests\\'))", StringComparison.Ordinal), "the guard against elevation is in Directory.Build.props, sparing only the tests, so no property or way of writing a path turns it off");
        string fixtures = Path.Combine(root, "tests", "fixtures", "elevation");
        string[] present = Directory.Exists(fixtures) ? [.. Directory.GetFiles(fixtures, "*.manifest").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal)] : [];
        h.Expect(present.SequenceEqual(_planted.Keys.Order(StringComparer.Ordinal)), $"the planted manifests are all there for CI to build against it ({string.Join(", ", present)})");
        foreach (string name in present)
        {
            List<string> problems = ManifestProblems(File.ReadAllText(Path.Combine(fixtures, name + ".manifest")));
            h.Expect(_planted.TryGetValue(name, out string? expected) && problems.SequenceEqual([expected]), $"{name}.manifest is refused for exactly what it plants, by the rule the built executables are read by{Listed(problems)}");
        }

        string real = File.ReadAllText(Path.Combine(root, "src", "Toesig.Agent", "app.manifest"));
        h.Expect(ManifestProblems(real.Replace("http://schemas.microsoft.com/SMI/2016/WindowsSettings", "urn:not-windows", StringComparison.Ordinal)).SequenceEqual([NoDpi]), "and a DPI setting in a namespace Windows does not read does not count (planted)");

        h.Section("a session lock: taken, held, abandoned by a holder that died, or its name held by something that is not a lock");

        using (var abandoned = new Mutex(initiallyOwned: false))
        {
            // A thread that takes the lock and ends without releasing it: Windows marks it abandoned and hands it to the next taker.
            var dies = new Thread(() => abandoned.WaitOne());
            dies.Start();
            dies.Join();
            h.Expect(SessionLock.TryTake(abandoned), "a lock abandoned by a holder that died is taken, as Windows hands it on");
            abandoned.ReleaseMutex();
        }

        string named = @"Local\Toesig.Test." + Guid.NewGuid().ToString("N");
        using (var taken = new ManualResetEventSlim())
        using (var finished = new ManualResetEventSlim())
        {
            LockAttempt first = default;
            var holder = new Thread(() =>
            {
                first = SessionLock.Take(named);
                taken.Set();
                finished.Wait();
                first.Lock?.ReleaseMutex();
                first.Lock?.Dispose();
            });
            holder.Start();
            taken.Wait();
            LockAttempt second = SessionLock.Take(named);
            h.Expect(first.State == LockState.Taken && first.Lock is not null, "a lock no one holds is taken");
            h.Expect(second.State == LockState.Held && second.Lock is null, "and one a live holder has is not, with nothing to release");
            finished.Set();
            holder.Join();
        }

        string squattedName = @"Local\Toesig.Test." + Guid.NewGuid().ToString("N");
        using (var squatter = new Semaphore(0, 1, squattedName))
        {
            LockAttempt attempt = default;
            string? threw = null;
            try
            {
                attempt = SessionLock.Take(squattedName);
            }
            catch (Exception error) when (error is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
            {
                threw = error.GetType().Name;
            }

            h.Expect(threw is null && attempt.State == LockState.Unavailable && attempt.Lock is null && attempt.Why == nameof(WaitHandleCannotBeOpenedException), $"a lock's name held by something that is not a lock is reported by its kind, never thrown{(threw is null ? "" : $" (it threw {threw})")}");
        }

        h.Section("a crash: no error box on the student's screen, and logged by its kind, never its message");

        bool reporting = Crashes.Quietly(new AgentLog(Path.Combine(Path.GetTempPath(), "toesig-crash-" + Guid.NewGuid().ToString("N") + ".log")), "the test");
        h.Expect((Crashes.ErrorMode() & 0x8003) == 0x8003, "Windows shows no box for a critical error or a missing file, so nothing waits on the student, and begins no report of a crash, which could hold a child's screen (W59-S2-AC1)");
        h.Expect(reporting && Crashes.ReportingShowsNothing(), "and Windows Error Reporting shows no dialog and would hold no heap, so a crash ends the process for the supervisor to restart");
        string described = Crashes.Describe(Caught(() => throw new InvalidOperationException(@"C:\Users\someone\AppData\Local\Toesig")));
        h.Expect(described.StartsWith("InvalidOperationException in ", StringComparison.Ordinal) && !described.Contains("someone", StringComparison.Ordinal), $"a crash is described by its kind and where it was thrown, never its message ({described})");

#if TOESIG_DEVELOPMENT
        RunOnThisComputer(h, root, built);
#else
        h.Section("a release build reads none of the development hooks, and its binaries do not name them");

        string[] hooks = ["TOESIG_TEST_LOG_DIRECTORY", "TOESIG_TEST_LOCK_SUFFIX", "TOESIG_TEST_AGENT_PATH", "TOESIG_TEST_WAIT_MS", "TOESIG_TEST_RELEASE_FILE", "TOESIG_TEST_EXIT_CODES", "TOESIG_TEST_COUNTER", "TOESIG_TEST_CRASH", "TOESIG_TEST_SESSION_ENDING", "TOESIG_TEST_SESSION_GOES_ON", "TOESIG_TEST_CONFIGURATION", "TOESIG_TEST_CREDENTIAL", "TOESIG_TEST_DATA_FOLDER"];
        try
        {
            foreach (string hook in hooks)
            {
                Environment.SetEnvironmentVariable(hook, hook.EndsWith("_MS", StringComparison.Ordinal) ? "1" : hook == "TOESIG_TEST_CRASH" ? "agent" : "set");
            }

            h.Expect(DevelopmentHooks.LogDirectory is null && DevelopmentHooks.LockSuffix.Length == 0 && DevelopmentHooks.AgentPath is null
                && DevelopmentHooks.Wait(TimeSpan.FromSeconds(10)) == TimeSpan.FromSeconds(10) && !DevelopmentHooks.CrashIn("agent") && !DevelopmentHooks.SessionEnding
                && DevelopmentHooks.NextExitCode() is null && DevelopmentHooks.ConfigurationPath is null && DevelopmentHooks.CredentialPath is null
                && DevelopmentHooks.DataFolder is null, "even with every hook set, a release build reads none of them");
        }
        finally
        {
            foreach (string hook in hooks)
            {
                Environment.SetEnvironmentVariable(hook, null);
            }
        }

        byte[] utf8 = Encoding.UTF8.GetBytes("TOESIG_TEST");
        byte[] utf16 = Encoding.Unicode.GetBytes("TOESIG_TEST");
        // The bridge is shipped beside them and reads one hook of its own in a development build (W49-S4); it is its own two files.
        foreach ((string project, int files) in _shipped.Select(project => (project, 3)).Append(("Toesig.Bridge", 2)))
        {
            string output = Path.Combine(root, "src", project, "bin", built, Framework(project));
            string[] binaries = Directory.Exists(output) ? [.. Directory.GetFiles(output).Where(f => f.EndsWith(".dll", StringComparison.Ordinal) || f.EndsWith(".exe", StringComparison.Ordinal))] : [];
            string[] naming = [.. binaries.Where(f => File.ReadAllBytes(f) is var bytes && (bytes.AsSpan().IndexOf(utf8) >= 0 || bytes.AsSpan().IndexOf(utf16) >= 0)).Select(f => Path.GetFileName(f))];
            h.Expect(binaries.Length >= files && naming.Length == 0, $"{project}'s release binaries ({binaries.Length}) name no development hook{(naming.Length == 0 ? "" : ": " + string.Join(", ", naming))}");
        }
#endif
    }

#if TOESIG_DEVELOPMENT
    private static void RunOnThisComputer(Harness h, string root, string built)
    {
        h.Section("on this computer: restarts, a held lock, a second supervisor, a crash, a squatted name and a failed start, with the real executables");

        string supervisor = Path.Combine(root, "src", "Toesig.Supervisor", "bin", built, "net10.0", "Toesig.Supervisor.exe");
        string agent = Path.Combine(root, "src", "Toesig.Agent", "bin", built, Framework("Toesig.Agent"), "Toesig.Agent.exe");
        if (!File.Exists(supervisor) || !File.Exists(agent))
        {
            h.Expect(false, $"the executables are built beside the tests ({built})");
            return;
        }

        // The run's programs take locks of their own (the suffix hook), never the session's real ones, which this test holds while
        // the run lasts: a program that ignored the suffix would find its lock held.
        LockAttempt realAgent = SessionLock.Take(SessionLocks.Agent);
        LockAttempt realSupervisor = SessionLock.Take(SessionLocks.Supervisor);
        string id = Guid.NewGuid().ToString("N");
        string suffix = "." + id;
        string directory = Path.Combine(Path.GetTempPath(), "toesig-run-" + id);
        string supervisorLog = Path.Combine(directory, "supervisor.log");
        string agentLog = Path.Combine(directory, "agent.log");
        Directory.CreateDirectory(directory);
        // Every agent the run starts reads this configuration and an empty credential store beside it, so one that runs on is a computer
        // not yet enrolled, sending nothing (ADR-0072 item 4); the pin is random, since nothing is ever connected to.
        string launch = Path.Combine(directory, "launch.json");
        LaunchConfigurationFile.Write(launch, LaunchConfiguration.Create("https://api.example.invalid", "wss://api.example.invalid/ws", Guid.NewGuid().ToString("D"), [Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))], null).Configuration
            ?? throw new InvalidOperationException("the run's configuration is refused"));
        var job = new KillOnClose();
        var started = new List<Process>();
        var outsideJob = new List<string>();

        string Counted(string name) => Path.Combine(directory, name);

        // No codes means an agent that waits as the shipped one does, for Windows' end-of-session notice.
        Dictionary<string, string> With(string agentPath, string counter, string? codes, string? release = null, string? logs = null)
        {
            var hooks = new Dictionary<string, string>
            {
                ["TOESIG_TEST_LOG_DIRECTORY"] = logs ?? directory,
                ["TOESIG_TEST_LOCK_SUFFIX"] = suffix,
                ["TOESIG_TEST_AGENT_PATH"] = agentPath,
                ["TOESIG_TEST_WAIT_MS"] = "100",
                ["TOESIG_TEST_CONFIGURATION"] = launch,
                ["TOESIG_TEST_CREDENTIAL"] = Counted("credential"),
            };
            if (codes is not null)
            {
                hooks["TOESIG_TEST_EXIT_CODES"] = codes;
                hooks["TOESIG_TEST_COUNTER"] = Counted(counter);
            }

            if (release is not null)
            {
                hooks["TOESIG_TEST_RELEASE_FILE"] = Counted(release);
            }

            return hooks;
        }

        Process Start(string path, Dictionary<string, string> environment) =>
            StartAs(new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true }, environment);

        Process StartAs(ProcessStartInfo start, Dictionary<string, string> environment)
        {
            foreach ((string name, string value) in environment)
            {
                start.Environment[name] = value;
            }

            Process process = Process.Start(start) ?? throw new InvalidOperationException($"{Path.GetFileName(start.FileName)} did not start");
            started.Add(process);

            // Put in the job the moment it starts. A .NET program takes tens of milliseconds to reach its first line, so nothing it
            // starts can get out first; one that could not be put in, and is still running, is a failed check at the end.
            if (!job.Add(process) && !process.HasExited)
            {
                outsideJob.Add(Path.GetFileName(start.FileName));
            }

            return process;
        }

        try
        {
            if (realAgent.Lock is null || realSupervisor.Lock is null)
            {
                h.Skip("a real agent or supervisor runs in this session, so the run would share its locks");
                return;
            }

            // Two crashes, then a clean stop.
            Process restarting = Start(supervisor, With(agent, "restarts.count", "1,1,0"));
            h.Expect(Ended(restarting, 30_000) && restarting.ExitCode == ExitCodes.Clean, "the supervisor stops cleanly after the agent's clean exit");
            h.Equal(Lines(Counted("restarts.count")), 3, "the agent was started three times: two crashes, each restarted, then the clean stop");
            h.Equal(string.Join(", ", File.ReadAllLines(Counted("restarts.count"))), "run, run after 1, run after 1", "and each one but the first was told how the one before it ended (W59-S2-AC6)");
            string written = Shared(supervisorLog);
            h.Expect(Occurrences(written, "exited with code 1") == 2 && written.Contains("stopped cleanly", StringComparison.Ordinal), "with a line in the supervisor's log for every exit");
            h.Expect(!written.Contains("unexpected error", StringComparison.Ordinal), "and no unexpected error in it");
            h.Expect(written.Contains("started, version", StringComparison.Ordinal) && written.Contains("a development build", StringComparison.Ordinal), "the supervisor's log says at its start that it is a development build");
            h.Expect(Occurrences(Shared(agentLog), "a development build") == 3, "and the agent's own log says so at each of its three starts");

            // An agent already holding the session's lock: a second one stops with its own code. The first holds it until let go.
            Process holder = Start(agent, With(agent, "held.count", "0", release: "held.release"));
            bool holding = WaitFor(() => File.Exists(Counted("held.count")), TimeSpan.FromSeconds(10));
            Process second = Start(agent, With(agent, "second.count", "0"));
            h.Expect(holding && Ended(second, 10_000) && second.ExitCode == ExitCodes.LockHeld, "a second agent in the session stops with the lock-held code, not a clean one");
            h.Expect(Shared(agentLog).Contains("another agent holds this session's lock", StringComparison.Ordinal), "and says so in its log");
            File.WriteAllText(Counted("held.release"), "");
            h.Expect(Ended(holder, 15_000) && holder.ExitCode == ExitCodes.Clean, "while the first holds the lock until it is let go");

            // An agent that died holding the lock leaves it abandoned, and the next one takes it rather than waiting a minute for nothing.
            // A lock is abandoned only while something else still has it open: with no other handle, Windows destroys it with its
            // holder, and the next agent would make a new one. This test keeps it open, as a second agent starting at that moment would.
            using (var openHere = new Mutex(initiallyOwned: false, SessionLocks.Agent + suffix))
            {
                Process dying = Start(agent, With(agent, "killed.count", "0", release: "never.release"));
                bool dyingHeld = WaitFor(() => File.Exists(Counted("killed.count")), TimeSpan.FromSeconds(10));
                dying.Kill();
                dying.WaitForExit(10_000);
                Process next = Start(agent, With(agent, "next.count", "0"));
                h.Expect(dyingHeld && Ended(next, 10_000) && next.ExitCode == ExitCodes.Clean, "an agent whose predecessor died holding the lock takes it over");
            }

            // A second supervisor in the session stops cleanly and leaves the first in charge.
            Process chief = Start(supervisor, With(agent, "once.count", "0", release: "once.release"));
            bool running = WaitFor(() => File.Exists(Counted("once.count")), TimeSpan.FromSeconds(10));
            Process another = Start(supervisor, With(agent, "once.count", "0"));
            h.Expect(running && Ended(another, 10_000) && another.ExitCode == ExitCodes.Clean, "a second supervisor stops cleanly at once");
            h.Expect(Shared(supervisorLog).Contains("another supervisor is already running", StringComparison.Ordinal), "saying why in its log");
            File.WriteAllText(Counted("once.release"), "");
            h.Expect(Ended(chief, 15_000) && Lines(Counted("once.count")) == 1, "and the first goes on, its agent started once");

            // @ac(W61-S12-AC1) Setup's own start of Toesig, with the entry in a key of this run's: the real supervisor starts from what the
            // entry holds and starts its agent; and a second start, as a sign-in or setup run again would make, leaves one.
            string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
            try
            {
                using RegistryKey entry = Registry.CurrentUser.CreateSubKey(keyName);
                StartupEntry.Write(entry, supervisor);
                Dictionary<string, string> first = With(agent, "first-start.count", "0", release: "first-start.release", logs: Counted("first-start"));
                var made = new List<Process>();
                var startLines = new List<string>();
                var clock = Stopwatch.StartNew();
                FirstStartOutcome AfterSetup() => FirstStart.Run(SetupStep.Done, entry, supervisor, Elevation.Now, EndOfSession.SessionIsEnding, start => made.Add(StartAs(start, first)), new NothingShown(startLines), startLines.Add);

                FirstStartOutcome outcome = AfterSetup();
                bool agentRuns = WaitFor(() => Lines(Counted("first-start.count")) == 1, TimeSpan.FromSeconds(10));
                h.Expect(outcome == FirstStartOutcome.Started && agentRuns, $"setup finished: the program its startup entry names runs, and the agent with it, {clock.Elapsed.TotalSeconds:0.0} seconds later with nobody signing out");
                h.Expect(AfterSetup() == FirstStartOutcome.Started && Ended(made[^1], 10_000) && made[^1].ExitCode == ExitCodes.Clean && !made[0].HasExited && Lines(Counted("first-start.count")) == 1, "and started once more, as at a sign-in, the second stops at once: one supervisor and one agent");
                File.WriteAllText(Counted("first-start.release"), "");
                h.Expect(Ended(made[0], 15_000), "the one that ran until it was let go");
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            }

            // The lock-held code answered by the supervisor's slow retry, end to end (the wait shortened by the hook).
            Process retrying = Start(supervisor, With(agent, "retried.count", "75,0"));
            h.Expect(Ended(retrying, 30_000) && Lines(Counted("retried.count")) == 2, "an agent that found the lock held is started again by the supervisor");
            h.Expect(Shared(supervisorLog).Contains("another agent holds this session's lock", StringComparison.Ordinal), "and the retry is in the supervisor's log");

            // A startup hook in the environment, naming an assembly that is not even there: refused hooks change nothing (allowed ones
            // would stop the agent from starting at all).
            Dictionary<string, string> hooked = With(agent, "hooked.count", "0");
            hooked["DOTNET_STARTUP_HOOKS"] = Counted("planted-hook.dll");
            Process withHook = Start(agent, hooked);
            h.Expect(Ended(withHook, 15_000) && withHook.ExitCode == ExitCodes.Clean && Lines(Counted("hooked.count")) == 1, "a startup hook named in the environment is ignored: the agent runs as it would without it");

            // An agent with no launch configuration: it stops with a code of its own, which the supervisor answers once a minute.
            Dictionary<string, string> unconfigured = With(agent, "unconfigured.count", null);
            unconfigured["TOESIG_TEST_CONFIGURATION"] = Counted("missing-launch.json");
            Process lost = Start(agent, unconfigured);
            h.Expect(Ended(lost, 15_000) && lost.ExitCode == ExitCodes.NotConfigured, "an agent with no launch configuration stops with a code of its own, for the supervisor to try again in a minute");
            h.Expect(Shared(agentLog).Contains("no usable launch configuration (there is no launch configuration)", StringComparison.Ordinal), "and says why in its log, naming no value");

            // A crash: logged by its kind and where, never its message, and the process ends at once with a crash's code.
            string crashLogs = Counted("crash");
            Dictionary<string, string> crashing = With(agent, "crash.count", "0", logs: crashLogs);
            crashing["TOESIG_TEST_CRASH"] = "agent";
            Process crashed = Start(agent, crashing);
            h.Expect(Ended(crashed, 15_000) && crashed.ExitCode == UnhandledCrash, $"an agent that crashes ends at once, with .NET's crash code, for the supervisor to restart (it ended with {(crashed.HasExited ? crashed.ExitCode : 0):x8})");
            string said = Shared(Path.Combine(crashLogs, "agent.log"));
            h.Expect(said.Contains("the agent stopped on an unexpected error: InvalidOperationException in ", StringComparison.Ordinal) && !said.Contains("planted by", StringComparison.Ordinal), "and its log says what kind of error stopped it and where, never its message");

            // A lock's name held by something that is not a lock: the agent answers with the lock-held code and a line of its own,
            // and a supervisor stops cleanly and says why, rather than either failing with nothing said.
            using (var squatter = new Semaphore(0, 1, SessionLocks.Agent + suffix))
            {
                Process squatted = Start(agent, With(agent, "squatted.count", "0"));
                h.Expect(Ended(squatted, 10_000) && squatted.ExitCode == ExitCodes.LockHeld, "an agent whose lock's name is held by something that is not a lock stops with the lock-held code");
                h.Expect(Shared(agentLog).Contains("this session's lock could not be opened (WaitHandleCannotBeOpenedException)", StringComparison.Ordinal), "and the agent says why in its log, by the error's kind");
            }

            // A supervisor's name held that way: it tries again once a minute (shortened here), saying why each time, starts no agent
            // while the name is held, and takes its lock and starts the agent once the name is free.
            Process waiting;
            using (var squatter = new Semaphore(0, 1, SessionLocks.Supervisor + suffix))
            {
                waiting = Start(supervisor, With(agent, "squatted-supervisor.count", "0"));
                bool triedAgain = WaitFor(() => Occurrences(Shared(supervisorLog), "supervisor lock could not be opened (WaitHandleCannotBeOpenedException)") >= 2, TimeSpan.FromSeconds(15));
                h.Expect(triedAgain && !waiting.HasExited && Lines(Counted("squatted-supervisor.count")) == 0, "a supervisor whose lock's name is held that way tries again, the supervisor saying why in its log each time, and starts no agent meanwhile");
            }

            h.Expect(Ended(waiting, 15_000) && waiting.ExitCode == ExitCodes.Clean && Lines(Counted("squatted-supervisor.count")) == 1, "and once the name is free it takes its lock and starts the agent");

            // A crash in the supervisor: logged by its kind and where, never its message, and it ends at once with .NET's crash code.
            string supervisorCrashLogs = Counted("supervisor-crash");
            Dictionary<string, string> crashingSupervisor = With(agent, "supervisor-crash.count", "0", logs: supervisorCrashLogs);
            crashingSupervisor["TOESIG_TEST_CRASH"] = "supervisor";
            Process supervisorCrashed = Start(supervisor, crashingSupervisor);
            h.Expect(Ended(supervisorCrashed, 15_000) && supervisorCrashed.ExitCode == UnhandledCrash, "a supervisor that crashes ends at once, with .NET's crash code");
            string supervisorSaid = Shared(Path.Combine(supervisorCrashLogs, "supervisor.log"));
            h.Expect(supervisorSaid.Contains("the supervisor stopped on an unexpected error: InvalidOperationException in ", StringComparison.Ordinal) && !supervisorSaid.Contains("planted by", StringComparison.Ordinal) && Lines(Counted("supervisor-crash.count")) == 0, "and the supervisor's log says what kind of error stopped it and where, never its message");

            // Windows' end-of-session notice (ADR-0072 item 6), planted as Windows sends it: to the agent's hidden top-level window. A
            // development build takes the session as ending while the file the test names exists; otherwise the programs see Windows'
            // real answer, that this session is not ending.
            string agentClass = "Toesig.EndOfSession.agent" + suffix;
            string supervisorClass = "Toesig.EndOfSession.supervisor" + suffix;
            string endingFile = Counted("session.ending");

            File.WriteAllText(endingFile, "");
            string confirmedLogs = Counted("ending-confirmed");
            Dictionary<string, string> confirming = With(agent, "unused", codes: null, logs: confirmedLogs);
            confirming["TOESIG_TEST_SESSION_ENDING"] = endingFile;
            Process listening = Start(agent, confirming);
            nint agentWindow = WaitForWindow(agentClass);
            h.Expect(WindowMessages.TopLevelAndHidden(agentWindow), "the agent keeps a hidden top-level window to hear Windows' end-of-session notice");
            h.Equal(WindowMessages.Send(agentWindow, EndOfSession.QueryEndSession, 0, EndOfSession.LogOff, 5_000), (nint?)1, "and answers Windows' question at once, never refusing it");
            _ = WindowMessages.Send(agentWindow, EndOfSession.EndSession, 1, EndOfSession.LogOff, 10_000);
            h.Expect(Ended(listening, 10_000) && listening.ExitCode == ExitCodes.SessionEnded, "an agent that hears a notice Windows confirms ends itself, with the code that says it stopped for the end of the session, while Windows is still held back");
            h.Expect(Shared(Path.Combine(confirmedLogs, "agent.log")).Contains("(Windows' notice, confirmed)", StringComparison.Ordinal), "saying so in its log");
            File.Delete(endingFile);

            string forgedLogs = Counted("ending-forged");
            Process doubting = Start(agent, With(agent, "unused", codes: null, logs: forgedLogs));
            nint doubtingWindow = WaitForWindow(agentClass);
            _ = WindowMessages.Send(doubtingWindow, EndOfSession.EndSession, 1, EndOfSession.LogOff, 5_000);
            h.Expect(doubtingWindow != 0 && !doubting.WaitForExit(1_000) && Shared(Path.Combine(forgedLogs, "agent.log")).Contains("so it is ignored", StringComparison.Ordinal), "an agent sent a notice Windows does not confirm, as any program could send, goes on, and logs it as ignored");
            Ended(doubting, 0);

            // A sign-out held up and then cancelled, with a notice forged meanwhile, which the flag makes the agent believe: the
            // supervisor starts nothing while the session is said to be ending, and starts the agent again once it goes on. The session
            // begins to end once the agent is running, as a sign-out begins.
            string heldLogs = Counted("ending-held");
            string heldSupervisorLog = Path.Combine(heldLogs, "supervisor.log");
            Dictionary<string, string> held = With(agent, "unused", codes: null, logs: heldLogs);
            held["TOESIG_TEST_SESSION_ENDING"] = endingFile;
            Process chiefHeld = Start(supervisor, held);
            nint heldAgentWindow = WaitForWindow(agentClass);
            h.Expect(heldAgentWindow != 0 && WindowMessages.Find(supervisorClass) == 0, "the supervisor keeps no window, so no notice, forged or real, can stop it");
            File.WriteAllText(endingFile, "");
            _ = WindowMessages.Send(heldAgentWindow, EndOfSession.EndSession, 1, EndOfSession.LogOff, 10_000);
            bool holdingOff = WaitFor(() => Shared(heldSupervisorLog).Contains("the session is ending, so the agent is not started while it does", StringComparison.Ordinal), TimeSpan.FromSeconds(15));
            h.Expect(holdingOff && WaitFor(() => WindowMessages.Find(agentClass) == 0, TimeSpan.FromSeconds(10)) && !chiefHeld.HasExited, "while the session is said to be ending, the agent has stopped, and the supervisor starts nothing and does not stop either");
            File.Delete(endingFile);
            // The agent makes its window before it logs its start, so it is the start that is waited for.
            bool startedAgain = WaitFor(() => Shared(heldSupervisorLog).Contains("the session went on, so the agent is started", StringComparison.Ordinal) && Occurrences(Shared(Path.Combine(heldLogs, "agent.log")), "started, version") == 2, TimeSpan.FromSeconds(15));
            h.Expect(startedAgain && WaitForWindow(agentClass) != 0, "and once the session goes on it starts the agent again, so a notice forged during a sign-out that is cancelled costs a pause, not the agent");
            Ended(chiefHeld, 0);

            // The race the second look found: a sign-out cancelled between the agent's exit and the supervisor's question. The agent
            // deletes the file that said the session was ending just before it exits; the supervisor, seeing an exit for the end of a
            // session with the session going on, starts it again.
            string racedLogs = Counted("ending-raced");
            Dictionary<string, string> racing = With(agent, "unused", codes: null, logs: racedLogs);
            racing["TOESIG_TEST_SESSION_ENDING"] = endingFile;
            racing["TOESIG_TEST_SESSION_GOES_ON"] = "1";
            Process chiefRaced = Start(supervisor, racing);
            nint racedWindow = WaitForWindow(agentClass);
            File.WriteAllText(endingFile, "");
            _ = WindowMessages.Send(racedWindow, EndOfSession.EndSession, 1, EndOfSession.LogOff, 10_000);
            bool racedBack = WaitFor(() => Occurrences(Shared(Path.Combine(racedLogs, "agent.log")), "started, version") == 2, TimeSpan.FromSeconds(15));
            h.Expect(racedWindow != 0 && racedBack && !File.Exists(endingFile) && Shared(Path.Combine(racedLogs, "supervisor.log")).Contains("the agent stopped for the end of the session, so it is started again once the session goes on", StringComparison.Ordinal), "a sign-out cancelled between the agent's exit and the supervisor's question still gets the agent back: its exit says it stopped for the end of a session, never on purpose");
            Ended(chiefRaced, 0);

            // An agent that crashes while the session is ending: not started while it does, and started again once it goes on, its next
            // exit judged as any other.
            // The agent is held until the session has begun to end, then crashes.
            string askingLogs = Counted("ending-crash");
            Dictionary<string, string> crashingWhileEnding = With(agent, "ending-crash.count", codes: "1,0", release: "ending-crash.release", logs: askingLogs);
            crashingWhileEnding["TOESIG_TEST_SESSION_ENDING"] = endingFile;
            Process asking = Start(supervisor, crashingWhileEnding);
            bool runningUntilEnding = WaitFor(() => Lines(Counted("ending-crash.count")) == 1, TimeSpan.FromSeconds(10));
            File.WriteAllText(endingFile, "");
            File.WriteAllText(Counted("ending-crash.release"), "");
            bool heldOff = runningUntilEnding && WaitFor(() => Shared(Path.Combine(askingLogs, "supervisor.log")).Contains("the session is ending, so the agent is not started while it does", StringComparison.Ordinal), TimeSpan.FromSeconds(15));
            h.Expect(heldOff && !asking.HasExited && Lines(Counted("ending-crash.count")) == 1, "an agent that crashes while the session ends is not started while it does: the supervisor asks Windows before every start");
            File.Delete(endingFile);
            h.Expect(Ended(asking, 15_000) && asking.ExitCode == ExitCodes.Clean && Lines(Counted("ending-crash.count")) == 2, "and is started again once the session goes on, its next exit, a clean one, ending the supervisor as usual");

            // An agent the supervisor cannot start (no such file): it says so in its log and keeps trying. It is left running, for the
            // closing of the job to end.
            Process trying = Start(supervisor, With(Counted("no-such-agent.exe"), "never.count", "0"));
            bool kept = WaitFor(() => Occurrences(Shared(supervisorLog), "could not be started (Windows error 2)") >= 2, TimeSpan.FromSeconds(15));
            h.Expect(kept && !trying.HasExited, "a supervisor whose agent cannot be started keeps trying, with a line in its log for each attempt, and does not end");
        }
        finally
        {
            // Closing the job ends everything still running in it, a supervisor's agents included; then nothing may be left. What is
            // in it is opened first, so an id that Windows gives to another program afterwards cannot pass for one of the run's.
            int[]? inJob = job.ProcessIds();
            List<Process> left = [.. (inJob ?? []).Select(Opened).OfType<Process>()];
            job.Dispose();
            h.Expect(outsideJob.Count == 0, $"every program the run started went into its job{(outsideJob.Count == 0 ? "" : ": not " + string.Join(", ", outsideJob))}");
            h.Expect(inJob is not null && started.All(p => p.WaitForExit(10_000)) && left.All(p => p.WaitForExit(10_000)), $"nothing the run started outlives it, the supervisors' agents included ({left.Count} still running in its job at the end)");
            foreach (Process process in left)
            {
                process.Dispose();
            }

            foreach (Process process in started)
            {
                Ended(process, 0);
                process.Dispose();
            }

            realAgent.Lock?.ReleaseMutex();
            realAgent.Lock?.Dispose();
            realSupervisor.Lock?.ReleaseMutex();
            realSupervisor.Lock?.Dispose();
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A file still briefly held: the folder is left in the temporary folder, and the checks above stand.
            }
        }
    }

    // Nothing is to be shown by a start that went well; anything that is would be a line of its own in the record.
    private sealed class NothingShown(List<string> said) : ILaunchNotice
    {
        public void Show(string title, string message) => said.Add("shown: " + title);
    }

    // Whether the process ended within the limit. One still running then is ended here, with everything it started, so a failing
    // check cannot leave a supervisor restarting agents into the checks after it.
    private static bool Ended(Process process, int milliseconds)
    {
        if (process.WaitForExit(milliseconds))
        {
            return true;
        }

        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10_000);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended between the wait and the kill.
        }

        return false;
    }

    // The running process with this id, or null when it has already gone.
    private static Process? Opened(int id)
    {
        try
        {
            return Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // The hidden window of this class once the program has made it, or zero after ten seconds.
    private static nint WaitForWindow(string className)
    {
        nint window = 0;
        WaitFor(() => (window = WindowMessages.Find(className)) != 0, TimeSpan.FromSeconds(10));
        return window;
    }

    private static bool WaitFor(Func<bool> condition, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > limit)
            {
                return false;
            }

            Thread.Sleep(50);
        }

        return true;
    }

    // The logs are read while the programs may still write them, so with the sharing the log itself uses.
    private static string Shared(string path)
    {
        if (!File.Exists(path))
        {
            return "";
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static int Lines(string path) => File.Exists(path) ? File.ReadAllLines(path).Length : 0;

    private static int Occurrences(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // A Windows job that ends every process in it when it is closed, or when the test process ends however it ends: the run's
    // programs are put in it as they start, and what they start goes in with them, so nothing outlives the test.
    private sealed class KillOnClose : IDisposable
    {
        private const int BasicProcessIdList = 3;
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        private readonly JobHandle _job;

        public KillOnClose()
        {
            _job = CreateJobObjectW(0, null);
            var limits = new ExtendedLimits { LimitFlags = KillOnJobClose };
            if (_job.IsInvalid || !SetInformationJobObject(_job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()))
            {
                throw new InvalidOperationException($"the test's job could not be made (Windows error {Marshal.GetLastPInvokeError()})");
            }
        }

        // False for a process that has already ended, which needs no job.
        public bool Add(Process process) => AssignProcessToJobObject(_job, process.Handle);

        // The ids of every process in the job, what the run's programs started included; null when Windows will not say.
        // JOBOBJECT_BASIC_PROCESS_ID_LIST: two counts, then the ids, each the size of a pointer.
        public int[]? ProcessIds()
        {
            const int capacity = 512;
            int length = 8 + (capacity * IntPtr.Size);
            nint buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (!QueryInformationJobObject(_job, BasicProcessIdList, buffer, length, out _))
                {
                    return null;
                }

                int listed = Marshal.ReadInt32(buffer, 4);
                var ids = new int[listed];
                for (int i = 0; i < listed; i++)
                {
                    ids[i] = (int)Marshal.ReadIntPtr(buffer, 8 + (i * IntPtr.Size));
                }

                return ids;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void Dispose() => _job.Dispose();

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern JobHandle CreateJobObjectW(nint attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(JobHandle job, int informationClass, ref ExtendedLimits information, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(JobHandle job, nint process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObject(JobHandle job, int informationClass, nint information, int length, out int returned);

        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION: the basic limits, the I/O counters and four sizes.
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }
    }

    private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public JobHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);
    }
#endif

    private static string Listed(List<string> problems) => problems.Count == 0 ? "" : " (" + string.Join("; ", problems) + ")";

    private static byte[] ReadOrEmpty(string path) => File.Exists(path) ? File.ReadAllBytes(path) : [];

    // An icon file holds a count and, for each size, a length and a place; a program carries each size's bytes as they are in the file.
    private static bool CarriesIcon(byte[] program, byte[] icon)
    {
        int sizes = BitConverter.ToUInt16(icon, 4);
        bool all = sizes >= 4;
        for (int i = 0; i < sizes; i++)
        {
            int entry = 6 + (16 * i);
            all &= program.AsSpan().IndexOf(icon.AsSpan(BitConverter.ToInt32(icon, entry + 12), BitConverter.ToInt32(icon, entry + 8))) > 0;
        }

        return all;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ExtractIconExW(string file, int index, nint large, nint small, uint count);

    private static InvalidOperationException Caught(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException error)
        {
            return error;
        }

        return new InvalidOperationException("nothing was thrown");
    }

    // The rule every shipped manifest keeps, the same the build's guard keeps: one requestedExecutionLevel, in any namespace,
    // exactly asInvoker, with uiAccess absent or exactly false; and per-monitor DPI awareness first in its list.
    private static List<string> ManifestProblems(string? manifest)
    {
        if (manifest is null)
        {
            return ["no manifest"];
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(manifest);
        }
        catch (XmlException)
        {
            return ["not XML"];
        }

        var problems = new List<string>();
        List<XElement> levels = [.. document.Descendants().Where(e => e.Name.LocalName == "requestedExecutionLevel")];
        if (levels.Count != 1)
        {
            problems.Add($"{levels.Count} requestedExecutionLevel elements, not one");
        }
        else
        {
            if ((string?)levels[0].Attribute("level") != "asInvoker")
            {
                problems.Add($"the level {(string?)levels[0].Attribute("level") ?? "missing"}, not asInvoker");
            }

            if ((string?)levels[0].Attribute("uiAccess") is { } ui && ui != "false")
            {
                problems.Add("UI access asked for");
            }

            // Any other attribute (uiaccess beside uiAccess, say) is a question of how Windows reads it, which the rule does not guess.
            foreach (XAttribute odd in levels[0].Attributes().Where(a => a.Name != "level" && a.Name != "uiAccess" && !a.IsNamespaceDeclaration))
            {
                problems.Add($"an attribute other than level and uiAccess: {odd.Name.LocalName}");
            }
        }

        // DPI awareness counts only in the namespace Windows reads it in.
        XNamespace settings = "http://schemas.microsoft.com/SMI/2016/WindowsSettings";
        if (!document.Descendants(settings + "dpiAwareness").Any(e => e.Value.Split(',')[0].Trim() == "PerMonitorV2"))
        {
            problems.Add(NoDpi);
        }

        return problems;
    }

    // The subsystem field of a Windows executable's header: the PE header's offset at 0x3C, its optional header 24 bytes on, and
    // the field 68 bytes into that, in both 32- and 64-bit images. -1 for anything that is not an executable.
    private static int Subsystem(byte[] image)
    {
        int header = PeHeader(image);
        return header > 0 && header + 24 + 70 <= image.Length ? BitConverter.ToUInt16(image, header + 24 + 68) : -1;
    }

    private static int PeHeader(byte[] image)
    {
        if (image.Length < 0x40 || image[0] != 'M' || image[1] != 'Z')
        {
            return -1;
        }

        int header = BitConverter.ToInt32(image, 0x3C);
        return header > 0 && header + 24 <= image.Length && image[header] == 'P' && image[header + 1] == 'E' ? header : -1;
    }

    // The manifest Windows reads when it starts an executable: resource type 24 (RT_MANIFEST), name 1, found through the resource
    // directory the PE header points to. Null when there is none, when there is more than one, or when the file is not one this reads.
    private static string? EmbeddedManifest(byte[] image)
    {
        int header = PeHeader(image);
        if (header < 0)
        {
            return null;
        }

        int sections = BitConverter.ToUInt16(image, header + 6);
        int optional = header + 24;
        int optionalSize = BitConverter.ToUInt16(image, header + 20);
        int directories = optional + (BitConverter.ToUInt16(image, optional) == 0x20B ? 112 : 96);
        int resources = BitConverter.ToInt32(image, directories + (2 * 8));
        int table = optional + optionalSize;

        int Offset(int rva)
        {
            for (int s = 0; s < sections; s++)
            {
                int at = table + (s * 40);
                int address = BitConverter.ToInt32(image, at + 12);
                int size = Math.Max(BitConverter.ToInt32(image, at + 8), BitConverter.ToInt32(image, at + 16));
                if (rva >= address && rva < address + size)
                {
                    return BitConverter.ToInt32(image, at + 20) + (rva - address);
                }
            }

            return -1;
        }

        // The entries of a resource directory at this offset from the root: its name or id, the offset of what it points to, and
        // whether that is another directory.
        List<(int Id, int Target, bool Directory)> Entries(int root, int directory)
        {
            int at = root + directory;
            int count = BitConverter.ToUInt16(image, at + 12) + BitConverter.ToUInt16(image, at + 14);
            var entries = new List<(int, int, bool)>();
            for (int e = 0; e < count; e++)
            {
                int name = BitConverter.ToInt32(image, at + 16 + (e * 8));
                int target = BitConverter.ToInt32(image, at + 20 + (e * 8));
                entries.Add((name, target & 0x7FFFFFFF, target < 0));
            }

            return entries;
        }

        int root = resources == 0 ? -1 : Offset(resources);
        if (root < 0)
        {
            return null;
        }

        List<(int Id, int Target, bool Directory)> types = [.. Entries(root, 0).Where(e => e.Id == 24 && e.Directory)];
        if (types.Count != 1)
        {
            return null;
        }

        List<(int Id, int Target, bool Directory)> names = Entries(root, types[0].Target);
        if (names.Count != 1 || names[0].Id != 1 || !names[0].Directory)
        {
            return null;
        }

        List<(int Id, int Target, bool Directory)> languages = Entries(root, names[0].Target);
        if (languages.Count != 1 || languages[0].Directory)
        {
            return null;
        }

        int entry = root + languages[0].Target;
        int data = Offset(BitConverter.ToInt32(image, entry));
        int length = BitConverter.ToInt32(image, entry + 4);
        return data < 0 || length <= 0 || data + length > image.Length ? null : Encoding.UTF8.GetString(image, data, length).TrimStart((char)0xFEFF);
    }

    private static bool SavesMemory(string runtimeConfig) => SwitchedOff(runtimeConfig, "System.GC.Concurrent") && SwitchedOff(runtimeConfig, "System.Runtime.TieredCompilation");

    private const string StartupHooks = "System.StartupHookProvider.IsSupported";

    // The built program's runtime configuration has this setting, and it is false.
    private static bool SwitchedOff(string runtimeConfig, string setting)
    {
        if (!File.Exists(runtimeConfig))
        {
            return false;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(runtimeConfig));
        return document.RootElement.TryGetProperty("runtimeOptions", out JsonElement options)
            && options.TryGetProperty("configProperties", out JsonElement properties)
            && properties.TryGetProperty(setting, out JsonElement supported)
            && supported.ValueKind == JsonValueKind.False;
    }

    // The agent draws the indicator with Windows Forms, so it builds for Windows' own target; the supervisor needs no window.
    private static string Framework(string project) => project is "Toesig.Agent" or "Toesig.Bridge" ? "net10.0-windows" : "net10.0";

}
