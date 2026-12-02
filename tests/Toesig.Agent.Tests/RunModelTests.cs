using System.Diagnostics;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC6) The run model's executables (ADR-0072): the agent and the supervisor run in the Windows subsystem, so no console
/// appears at sign-in, ask for nothing but the signed-in user's own rights and declare per-monitor DPI awareness; the build refuses
/// one that asks for elevation. In a development build, the real executables are run on this computer: two crashes are each
/// restarted and a clean stop ends it, a held lock is answered with its own code and retried, a second supervisor stops cleanly, and
/// a supervisor whose agent cannot be started keeps trying with a line in its log each time. Nothing the test starts outlives it.
/// The development build's test hooks shorten the waits and choose the agent's exit codes; a release build reads none of them.
/// </summary>
internal static class RunModelTests
{
    private static readonly string[] _shipped = ["Toesig.Agent", "Toesig.Supervisor"];

    // IMAGE_SUBSYSTEM_WINDOWS_GUI: Windows starts the program with no console window.
    private const int WindowsGuiSubsystem = 2;

    // The subsystem field of a Windows executable's header: the PE header's offset at 0x3C, its optional header 24 bytes on, and
    // the field 68 bytes into that, in both 32- and 64-bit images. -1 for anything that is not an executable.
    private static int Subsystem(byte[] image)
    {
        if (image.Length < 0x40 || image[0] != 'M' || image[1] != 'Z')
        {
            return -1;
        }

        int header = BitConverter.ToInt32(image, 0x3C);
        return header > 0 && header + 24 + 70 <= image.Length && image[header] == 'P' && image[header + 1] == 'E'
            ? BitConverter.ToUInt16(image, header + 24 + 68)
            : -1;
    }

    public static void Run(Harness h)
    {
        h.Section("both executables: the Windows subsystem, never elevated, aware of each monitor's DPI");

        string root = Repository.Root();
        foreach (string project in _shipped)
        {
            string csproj = File.ReadAllText(Path.Combine(root, "src", project, project + ".csproj"));
            string manifest = File.ReadAllText(Path.Combine(root, "src", project, "app.manifest"));
            h.Expect(csproj.Contains("<OutputType>WinExe</OutputType>", StringComparison.Ordinal) && csproj.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", StringComparison.Ordinal) && csproj.Contains("<ToesigShipped>true</ToesigShipped>", StringComparison.Ordinal), $"{project} runs in the Windows subsystem, so no console appears at sign-in, with its own manifest");
            h.Expect(manifest.Contains("level=\"asInvoker\"", StringComparison.Ordinal) && !manifest.Contains("requireAdministrator", StringComparison.Ordinal) && !manifest.Contains("highestAvailable", StringComparison.Ordinal), $"{project} asks for nothing but the signed-in user's own rights");
            h.Expect(manifest.Contains(">PerMonitorV2</dpiAwareness>", StringComparison.Ordinal), $"{project} declares per-monitor DPI awareness");
        }

        h.Section("the built executables themselves: the Windows subsystem, and the manifest as their projects say");

        string built = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        foreach (string project in _shipped)
        {
            string exe = Path.Combine(root, "src", project, "bin", built, "net10.0", project + ".exe");
            byte[] image = File.Exists(exe) ? File.ReadAllBytes(exe) : [];
            h.Equal(Subsystem(image), WindowsGuiSubsystem, $"{project}.exe, as built, is a Windows program, not a console one");
            string text = System.Text.Encoding.UTF8.GetString(image);
            h.Expect(text.Contains("level=\"asInvoker\"", StringComparison.Ordinal) && text.Contains(">PerMonitorV2</dpiAwareness>", StringComparison.Ordinal)
                && !text.Contains("requireAdministrator", StringComparison.Ordinal) && !text.Contains("highestAvailable", StringComparison.Ordinal), $"{project}.exe carries its manifest: the user's own rights, per-monitor DPI, no elevation");
        }

        h.Section("a session lock whose holder died holding it is taken over; one a live holder has is not");

        using (var abandoned = new Mutex(initiallyOwned: false))
        {
            // A thread that takes the lock and ends without releasing it: Windows marks it abandoned and hands it to the next taker.
            var dies = new Thread(() => abandoned.WaitOne());
            dies.Start();
            dies.Join();
            h.Expect(SessionLock.TryTake(abandoned), "a lock abandoned by a holder that died is taken, as Windows hands it on");
            abandoned.ReleaseMutex();
        }

        using (var held = new Mutex(initiallyOwned: false))
        using (var taken = new ManualResetEventSlim())
        using (var finished = new ManualResetEventSlim())
        {
            var holder = new Thread(() =>
            {
                held.WaitOne();
                taken.Set();
                finished.Wait();
                held.ReleaseMutex();
            });
            holder.Start();
            taken.Wait();
            h.Expect(!SessionLock.TryTake(held), "a lock a live holder has is not taken");
            finished.Set();
            holder.Join();
        }

        string props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        h.Expect(props.Contains("<Target Name=\"RefuseElevation\"", StringComparison.Ordinal) && File.ReadAllText(Path.Combine(root, "tests", "fixtures", "elevated.manifest")).Contains("requireAdministrator", StringComparison.Ordinal), "the build's guard against elevation is in Directory.Build.props, with a planted manifest for CI to show it refusing");

#if TOESIG_DEVELOPMENT
        h.Section("on this computer: restarts, a held lock and a second supervisor, with the real executables");

        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string supervisor = Path.Combine(root, "src", "Toesig.Supervisor", "bin", configuration, "net10.0", "Toesig.Supervisor.exe");
        string agent = Path.Combine(root, "src", "Toesig.Agent", "bin", configuration, "net10.0", "Toesig.Agent.exe");
        if (!File.Exists(supervisor) || !File.Exists(agent))
        {
            h.Expect(false, $"the executables are built beside the tests ({configuration})");
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "toesig-run-" + Guid.NewGuid().ToString("N"));
        string supervisorLog = Path.Combine(directory, "supervisor.log");
        Directory.CreateDirectory(directory);
        var started = new List<Process>();
        try
        {
            // Two crashes, then a clean stop.
            string counter = Path.Combine(directory, "restarts.count");
            Process run = Start(started, supervisor, Hooks(directory, agent, counter, codes: "1,1,0"));
            h.Expect(Ended(run, 30_000) && run.ExitCode == ExitCodes.Clean, "the supervisor stops cleanly after the agent's clean exit");
            h.Equal(Lines(counter), 3, "the agent was started three times: two crashes, each restarted, then the clean stop");
            string written = Shared(supervisorLog);
            h.Expect(Occurrences(written, "exited with code 1") == 2 && written.Contains("stopped cleanly", StringComparison.Ordinal), "with a line in the supervisor's log for every exit");
            h.Expect(Occurrences(Shared(Path.Combine(directory, "agent.log")), "a development build") == 3, "and the agent's own log says at each of its three starts that it is a development build");

            // An agent already holding the session's lock: a second one stops with its own code.
            string held = Path.Combine(directory, "held.count");
            Process holder = Start(started, agent, Hooks(directory, agent, held, codes: "0", holdMs: 4_000));
            bool holding = WaitFor(() => File.Exists(held), TimeSpan.FromSeconds(10));
            Process second = Start(started, agent, Hooks(directory, agent, Path.Combine(directory, "second.count"), codes: "0"));
            h.Expect(holding && Ended(second, 10_000) && second.ExitCode == ExitCodes.LockHeld, "a second agent in the session stops with the lock-held code, not a clean one");
            h.Expect(Ended(holder, 15_000) && holder.ExitCode == ExitCodes.Clean, "while the first holds the lock to its own end");

            // An agent that died holding the lock leaves it abandoned, and the next one takes it rather than waiting a minute for nothing.
            // A lock is abandoned only while something else still has it open: with no other handle, Windows destroys it with its
            // holder, and the next agent would make a new one. This test keeps it open, as a second agent starting at that moment would.
            string killed = Path.Combine(directory, "killed.count");
            using (var openHere = new Mutex(initiallyOwned: false, SessionLocks.Agent + "." + Path.GetFileName(directory)))
            {
                Process dying = Start(started, agent, Hooks(directory, agent, killed, codes: "0", holdMs: 30_000));
                bool dyingHeld = WaitFor(() => File.Exists(killed), TimeSpan.FromSeconds(10));
                dying.Kill();
                dying.WaitForExit(10_000);
                Process next = Start(started, agent, Hooks(directory, agent, Path.Combine(directory, "next.count"), codes: "0"));
                h.Expect(dyingHeld && Ended(next, 10_000) && next.ExitCode == ExitCodes.Clean, "an agent whose predecessor died holding the lock takes it over");
            }

            // A second supervisor in the session stops cleanly and leaves the first in charge.
            string once = Path.Combine(directory, "once.count");
            Process first = Start(started, supervisor, Hooks(directory, agent, once, codes: "0", holdMs: 4_000));
            bool running = WaitFor(() => File.Exists(once), TimeSpan.FromSeconds(10));
            Process another = Start(started, supervisor, Hooks(directory, agent, once, codes: "0"));
            h.Expect(running && Ended(another, 10_000) && another.ExitCode == ExitCodes.Clean, "a second supervisor stops cleanly at once");
            h.Expect(Ended(first, 15_000) && Lines(once) == 1, "and the first goes on, its agent started once");

            // The lock-held code answered by the supervisor's slow retry, end to end (the wait shortened by the hook).
            string retried = Path.Combine(directory, "retried.count");
            Process retrying = Start(started, supervisor, Hooks(directory, agent, retried, codes: "75,0"));
            h.Expect(Ended(retrying, 30_000) && Lines(retried) == 2, "an agent that found the lock held is started again by the supervisor");
            h.Expect(Shared(supervisorLog).Contains("another agent holds this session's lock", StringComparison.Ordinal), "and the retry is in the supervisor's log");

            // An agent the supervisor cannot start (no such file): it says so in its log and keeps trying, until this test ends it.
            Process trying = Start(started, supervisor, Hooks(directory, Path.Combine(directory, "no-such-agent.exe"), Path.Combine(directory, "never.count"), codes: "0"));
            bool kept = WaitFor(() => Occurrences(Shared(supervisorLog), "could not be started (Windows error 2)") >= 2, TimeSpan.FromSeconds(15));
            h.Expect(kept && !trying.HasExited, "a supervisor whose agent cannot be started keeps trying, with a line in its log for each attempt, and does not end");
        }
        finally
        {
            // Nothing this test started may outlive it: a failed check must not leave a supervisor restarting agents behind it.
            foreach (Process process in started)
            {
                Ended(process, 0);
                process.Dispose();
            }

            Directory.Delete(directory, recursive: true);
        }
#else
        h.Section("a release build reads none of the development hooks");

        string[] hooks = ["TOESIG_TEST_LOG_DIRECTORY", "TOESIG_TEST_LOCK_SUFFIX", "TOESIG_TEST_AGENT_PATH", "TOESIG_TEST_WAIT_MS", "TOESIG_TEST_HOLD_MS", "TOESIG_TEST_EXIT_CODES", "TOESIG_TEST_COUNTER"];
        try
        {
            foreach (string hook in hooks)
            {
                Environment.SetEnvironmentVariable(hook, hook.EndsWith("_MS", StringComparison.Ordinal) ? "1" : "set");
            }

            h.Expect(DevelopmentHooks.LogDirectory is null && DevelopmentHooks.LockSuffix.Length == 0 && DevelopmentHooks.AgentPath is null
                && DevelopmentHooks.Wait(TimeSpan.FromSeconds(10)) == TimeSpan.FromSeconds(10) && DevelopmentHooks.Hold == TimeSpan.Zero
                && DevelopmentHooks.NextExitCode() is null, "even with every hook set, a release build reads none of them");
        }
        finally
        {
            foreach (string hook in hooks)
            {
                Environment.SetEnvironmentVariable(hook, null);
            }
        }
#endif
    }

#if TOESIG_DEVELOPMENT
    private static Dictionary<string, string> Hooks(string directory, string agent, string counter, string codes, int holdMs = 0) => new()
    {
        ["TOESIG_TEST_LOG_DIRECTORY"] = directory,
        ["TOESIG_TEST_LOCK_SUFFIX"] = "." + Path.GetFileName(directory),
        ["TOESIG_TEST_AGENT_PATH"] = agent,
        ["TOESIG_TEST_WAIT_MS"] = "100",
        ["TOESIG_TEST_HOLD_MS"] = holdMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["TOESIG_TEST_EXIT_CODES"] = codes,
        ["TOESIG_TEST_COUNTER"] = counter,
    };

    private static Process Start(List<Process> started, string path, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        Process process = Process.Start(start) ?? throw new InvalidOperationException($"{Path.GetFileName(path)} did not start");
        started.Add(process);
        return process;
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

    private static int Occurrences(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
#endif
}
