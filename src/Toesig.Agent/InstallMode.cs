using System.Diagnostics;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.Install;

/// <summary>
/// The agent's install and uninstall modes (W35-S16-AC1, AC2, ADR-0072). <c>install</c>, run from the unpacked package, stops any Toesig
/// already running from the program folder, copies the package into it, writes the per-user uninstall entry and opens setup with the
/// installer's own arguments; no administrator prompt, no startup entry. <c>uninstall</c>, which Windows' Settings runs, asks the parent
/// first, stops this user's Toesig programs, removes everything Toesig wrote (writing nothing to its log after its data has gone), says
/// anything it could not remove, and then removes its program folder once it has exited.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class InstallMode
{
    private const int Done = 0;
    private const int NotDone = 1;

    /// <summary>Whether the command line asks to install or uninstall.</summary>
    public static bool Asked(string[] args) =>
        args.Length > 0 && (string.Equals(args[0], "install", StringComparison.OrdinalIgnoreCase) || string.Equals(args[0], "uninstall", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args, AgentLog log, string version)
    {
        InstallPlaces places;
        try
        {
            places = InstallPlaces.ForUser();
        }
        catch (InvalidOperationException)
        {
            log.Write("this user's local application data folder is not a full path on this computer, so Toesig neither installs nor removes itself here");
            Tell("Toesig cannot be installed or removed for this Windows user: their local application data folder is not on this computer.");
            return NotDone;
        }

        return string.Equals(args[0], "install", StringComparison.OrdinalIgnoreCase) ? Install(args, log, version, places) : Uninstall(log, places);
    }

    private static int Install(string[] args, AgentLog log, string version, InstallPlaces places)
    {
        string agent;
        try
        {
            StopToesig(places);
            agent = Installation.Install(AppContext.BaseDirectory, places, version);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            log.Write($"Toesig could not be installed ({error.GetType().Name})");
            Tell(error is ArgumentException ? "Toesig could not be installed from here. Run the installer from the folder it came in, on its own." : "Toesig could not be installed. Please restart the computer, then try again.");
            return NotDone;
        }

        log.Write("Toesig was installed for this Windows user; setup opens next");
        var setup = new ProcessStartInfo(agent) { UseShellExecute = false, WorkingDirectory = places.Programs };
        setup.ArgumentList.Add("setup");
        foreach (string given in args.Skip(1))
        {
            setup.ArgumentList.Add(given);
        }

        try
        {
            using Process? started = Process.Start(setup);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            log.Write($"setup could not be opened ({error.NativeErrorCode})");
            Tell("Toesig was installed, but setup could not be opened. Open Toesig from the Start menu's installed apps to set it up.");
            return NotDone;
        }

        return Done;
    }

    private static int Uninstall(AgentLog log, InstallPlaces places)
    {
        // Until W35-S22 this question said the school "will see that this computer is no longer supervised", which nothing made true.
        if (!Ask(UninstallCopy.Ask))
        {
            return Done;
        }

        // Said before the data goes: the log lives in it, and writing to it afterwards would make it again. The school is told before the
        // credential it needs is removed with the data, and the removal never waits long on it.
        log.Write("removing Toesig for this Windows user");
        UninstallNotice told = TellSchool(log);
        IReadOnlyList<string> left = Installation.RemoveAllButPrograms(places, () => StopToesig(places));
        // Said before the program folder's removal starts, so however long the parent leaves this open, the removal waits for it to close.
        Tell(UninstallCopy.Done(left, told));
        try
        {
            Installation.RemoveProgramsAfterExit(places, TimeSpan.FromSeconds(2));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return NotDone;
        }

        return left.Count == 0 ? Done : NotDone;
    }

    // The school told of the uninstall with this user's credential, over the pinned connection, before the credential goes (W35-S22-AC8).
    private static UninstallNotice TellSchool(AgentLog log)
    {
        string launch = Toesig.Agent.Core.Configuration.LaunchConfigurationFile.DefaultPath;
        if (Toesig.Agent.Core.Configuration.LaunchConfigurationFile.Read(launch).Configuration is not { } where)
        {
            // No launch configuration at all: never set up with a school. One there that cannot be used: set up, and the school could not be
            // told (the independent review, W35-S18-AC6, R7-4).
            UninstallNotice notice = SchoolNotice.WithoutConfiguration(File.Exists(launch), File.Exists(Toesig.Agent.Core.Enrolment.CredentialStore.DefaultPath));
            log.Write(notice == UninstallNotice.NotTold ? "the school could not be told of the uninstall: this computer's launch configuration could not be used" : "the school was not told of the uninstall: this computer has no launch configuration");
            return notice;
        }

        using var pinned = new System.Net.Http.HttpMessageInvoker(Toesig.Agent.Core.Transport.AgentConnections.Handler(where, log.Write));
        var store = new Toesig.Agent.Core.Enrolment.CredentialStore(Toesig.Agent.Core.Enrolment.CredentialStore.DefaultPath, log.Write);
        return SchoolNotice.TellAsync(where, store, pinned, log.Write).GetAwaiter().GetResult();
    }

    // This user's Toesig programs running from the program folder: the supervisor first, so it starts nothing again, then the agent and the
    // browsers' bridge. Never one run from anywhere else (a development build, or the installer itself), and never this process.
    private static void StopToesig(InstallPlaces places)
    {
        int session = Process.GetCurrentProcess().SessionId;
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(places.Programs)) + Path.DirectorySeparatorChar;
        foreach (string name in new[] { "Toesig.Supervisor", "Toesig.Agent", "Toesig.Bridge" })
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == Environment.ProcessId || process.SessionId != session
                            || process.MainModule?.FileName is not { } file || !file.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        process.Kill();
                        _ = process.WaitForExit(TimeSpan.FromSeconds(5));
                    }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // Ended already, or not this user's to end: what it holds is said as not removed.
                    }
                }
            }
        }
    }

    // The parent's dialogs, each on a thread of its own for as long as the parent takes to read it, never under a time limit.
    private static T OnItsOwnThread<T>(Func<T> show)
    {
        T answer = default!;
        var thread = new Thread(() =>
        {
            try
            {
                answer = show();
            }
#pragma warning disable CA1031 // A dialog Windows cannot show (no desktop to show it on) is taken as unanswered, never a crash.
            catch (Exception)
#pragma warning restore CA1031
            {
                answer = default!;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return answer;
    }

    private static bool Ask(string question) =>
        OnItsOwnThread(() => MessageBox.Show(question, "Toesig", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes);

    private static void Tell(string text) =>
        OnItsOwnThread(() => MessageBox.Show(text, "Toesig", MessageBoxButtons.OK, MessageBoxIcon.Information));
}
