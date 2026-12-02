using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.RunModel;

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

    private const string NoDpi = "no per-monitor DPI awareness";

    private static readonly string[] _shipped = ["Toesig.Agent", "Toesig.Supervisor"];

    // The planted manifests CI builds against the guard: each is the real manifest with one way of asking for more.
    private static readonly string[] _planted = ["encoded-level", "highest-available", "no-level", "older-namespace", "require-administrator", "second-level-bare", "two-levels", "ui-access"];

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

            string output = Path.Combine(root, "src", project, "bin", built, "net10.0");
            byte[] image = ReadOrEmpty(Path.Combine(output, project + ".exe"));
            h.Equal(Subsystem(image), WindowsGuiSubsystem, $"{project}.exe, as built, is a Windows program, not a console one");
            List<string> carried = ManifestProblems(EmbeddedManifest(image));
            h.Expect(carried.Count == 0, $"{project}.exe carries that manifest, read from its resources as XML{Listed(carried)}");
            h.Expect(StartupHooksRefused(Path.Combine(output, project + ".runtimeconfig.json")), $"{project} refuses .NET's startup hooks, so an environment variable cannot load code into it");
        }

        h.Section("the build's guard, and every planted manifest it is shown refusing");

        string tests = File.ReadAllText(Path.Combine(root, "tests", "Toesig.Agent.Tests", "Toesig.Agent.Tests.csproj"));
        h.Expect(_shipped.All(project => tests.Contains($"<ProjectReference Include=\"..\\..\\src\\{project}\\{project}.csproj\" ReferenceOutputAssembly=\"false\"", StringComparison.Ordinal)), "building the tests builds both programs, so a test never starts a stale one");

        string props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        h.Expect(props.Contains("<Target Name=\"RefuseElevation\"", StringComparison.Ordinal) && props.Contains("$(MSBuildProjectDirectory.StartsWith('$(MSBuildThisFileDirectory)src\\'))", StringComparison.Ordinal), "the guard against elevation is in Directory.Build.props, applied by where a project is, not by a property");
        string fixtures = Path.Combine(root, "tests", "fixtures", "elevation");
        string[] present = Directory.Exists(fixtures) ? [.. Directory.GetFiles(fixtures, "*.manifest").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal)] : [];
        h.Expect(present.SequenceEqual(_planted), $"the planted manifests are all there for CI to build against it ({string.Join(", ", present)})");
        foreach (string name in present)
        {
            List<string> problems = ManifestProblems(File.ReadAllText(Path.Combine(fixtures, name + ".manifest")));
            h.Expect(problems.Count > 0 && !problems.Contains(NoDpi), $"{name}.manifest asks for more than the user's own rights, by the rule the built executables are read by{Listed(problems)}");
        }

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
        h.Expect((Crashes.ErrorMode() & Crashes.QuietErrorMode) == Crashes.QuietErrorMode, "Windows shows no box for a critical error or a missing file, so nothing waits on the student");
        h.Expect(reporting && Crashes.ReportingShowsNothing(), "and Windows Error Reporting shows no dialog, so a crash ends the process for the supervisor to restart");
        string described = Crashes.Describe(Caught(() => throw new InvalidOperationException(@"C:\Users\someone\AppData\Local\Toesig")));
        h.Expect(described.StartsWith("InvalidOperationException in ", StringComparison.Ordinal) && !described.Contains("someone", StringComparison.Ordinal), $"a crash is described by its kind and where it was thrown, never its message ({described})");

#if TOESIG_DEVELOPMENT
        RunOnThisComputer(h, root, built);
#else
        h.Section("a release build reads none of the development hooks, and its binaries do not name them");

        string[] hooks = ["TOESIG_TEST_LOG_DIRECTORY", "TOESIG_TEST_LOCK_SUFFIX", "TOESIG_TEST_AGENT_PATH", "TOESIG_TEST_WAIT_MS", "TOESIG_TEST_RELEASE_FILE", "TOESIG_TEST_EXIT_CODES", "TOESIG_TEST_COUNTER", "TOESIG_TEST_CRASH"];
        try
        {
            foreach (string hook in hooks)
            {
                Environment.SetEnvironmentVariable(hook, hook.EndsWith("_MS", StringComparison.Ordinal) ? "1" : "set");
            }

            h.Expect(DevelopmentHooks.LogDirectory is null && DevelopmentHooks.LockSuffix.Length == 0 && DevelopmentHooks.AgentPath is null
                && DevelopmentHooks.Wait(TimeSpan.FromSeconds(10)) == TimeSpan.FromSeconds(10) && !DevelopmentHooks.Crash
                && DevelopmentHooks.NextExitCode() is null, "even with every hook set, a release build reads none of them");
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
        foreach (string project in _shipped)
        {
            string output = Path.Combine(root, "src", project, "bin", built, "net10.0");
            string[] binaries = Directory.Exists(output) ? [.. Directory.GetFiles(output).Where(f => f.EndsWith(".dll", StringComparison.Ordinal) || f.EndsWith(".exe", StringComparison.Ordinal))] : [];
            string[] naming = [.. binaries.Where(f => File.ReadAllBytes(f) is var bytes && (bytes.AsSpan().IndexOf(utf8) >= 0 || bytes.AsSpan().IndexOf(utf16) >= 0)).Select(f => Path.GetFileName(f))];
            h.Expect(binaries.Length >= 3 && naming.Length == 0, $"{project}'s release binaries ({binaries.Length}) name no development hook{(naming.Length == 0 ? "" : ": " + string.Join(", ", naming))}");
        }
#endif
    }

#if TOESIG_DEVELOPMENT
    private static void RunOnThisComputer(Harness h, string root, string built)
    {
        h.Section("on this computer: restarts, a held lock, a second supervisor, a crash, a squatted name and a failed start, with the real executables");

        string supervisor = Path.Combine(root, "src", "Toesig.Supervisor", "bin", built, "net10.0", "Toesig.Supervisor.exe");
        string agent = Path.Combine(root, "src", "Toesig.Agent", "bin", built, "net10.0", "Toesig.Agent.exe");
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
        var job = new KillOnClose();
        var started = new List<Process>();

        string Counted(string name) => Path.Combine(directory, name);

        Dictionary<string, string> With(string agentPath, string counter, string codes, string? release = null, string? logs = null)
        {
            var hooks = new Dictionary<string, string>
            {
                ["TOESIG_TEST_LOG_DIRECTORY"] = logs ?? directory,
                ["TOESIG_TEST_LOCK_SUFFIX"] = suffix,
                ["TOESIG_TEST_AGENT_PATH"] = agentPath,
                ["TOESIG_TEST_WAIT_MS"] = "100",
                ["TOESIG_TEST_EXIT_CODES"] = codes,
                ["TOESIG_TEST_COUNTER"] = Counted(counter),
            };
            if (release is not null)
            {
                hooks["TOESIG_TEST_RELEASE_FILE"] = Counted(release);
            }

            return hooks;
        }

        Process Start(string path, Dictionary<string, string> environment)
        {
            var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
            foreach ((string name, string value) in environment)
            {
                start.Environment[name] = value;
            }

            Process process = Process.Start(start) ?? throw new InvalidOperationException($"{Path.GetFileName(path)} did not start");
            started.Add(process);
            job.Add(process);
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

            // A crash: logged by its kind and where, never its message, and the process ends at once with a crash's code.
            string crashLogs = Counted("crash");
            Dictionary<string, string> crashing = With(agent, "crash.count", "0", logs: crashLogs);
            crashing["TOESIG_TEST_CRASH"] = "1";
            Process crashed = Start(agent, crashing);
            h.Expect(Ended(crashed, 15_000) && crashed.ExitCode is not ExitCodes.Clean and not ExitCodes.LockHeld, "an agent that crashes ends at once, with a crash's code, for the supervisor to restart");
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

            using (var squatter = new Semaphore(0, 1, SessionLocks.Supervisor + suffix))
            {
                Process squatted = Start(supervisor, With(agent, "squatted-supervisor.count", "0"));
                h.Expect(Ended(squatted, 10_000) && squatted.ExitCode == ExitCodes.Clean && Lines(Counted("squatted-supervisor.count")) == 0, "a supervisor whose lock's name is held that way stops cleanly, its agent not started");
                h.Expect(Shared(supervisorLog).Contains("supervisor lock could not be opened (WaitHandleCannotBeOpenedException)", StringComparison.Ordinal), "and the supervisor says why in its log");
            }

            // An agent the supervisor cannot start (no such file): it says so in its log and keeps trying. It is left running, for the
            // closing of the job to end.
            Process trying = Start(supervisor, With(Counted("no-such-agent.exe"), "never.count", "0"));
            bool kept = WaitFor(() => Occurrences(Shared(supervisorLog), "could not be started (Windows error 2)") >= 2, TimeSpan.FromSeconds(15));
            h.Expect(kept && !trying.HasExited, "a supervisor whose agent cannot be started keeps trying, with a line in its log for each attempt, and does not end");
        }
        finally
        {
            // Closing the job ends everything still running in it, a supervisor's agents included; then nothing may be left.
            job.Dispose();
            h.Expect(started.All(p => p.WaitForExit(10_000)), "nothing the run started outlives it");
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
        }

        if (!document.Descendants().Any(e => e.Name.LocalName == "dpiAwareness" && e.Value.Split(',')[0].Trim() == "PerMonitorV2"))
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

    // The built program's runtime configuration: System.StartupHookProvider.IsSupported set to false.
    private static bool StartupHooksRefused(string runtimeConfig)
    {
        if (!File.Exists(runtimeConfig))
        {
            return false;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(runtimeConfig));
        return document.RootElement.TryGetProperty("runtimeOptions", out JsonElement options)
            && options.TryGetProperty("configProperties", out JsonElement properties)
            && properties.TryGetProperty("System.StartupHookProvider.IsSupported", out JsonElement supported)
            && supported.ValueKind == JsonValueKind.False;
    }
}
