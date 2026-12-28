namespace Toesig.Agent.Core.RunModel;

/// <summary>
/// What the run model's end-to-end test may change, in a development build only: where the logs go, the launch configuration and the
/// credential store it opens, the folder for its other files, a scratch key and folder for the browsers' registration, a suffix on the session locks
/// so a test run cannot collide with a real agent or another run, the agent's path, the supervisor's waits shortened, a planted
/// sequence of exit codes for the agent, a file the agent waits for before it stops, a planted crash, a session said to be ending
/// while a file exists (so a planted end-of-session notice is taken as confirmed) and that session going on at the last moment. A
/// release build compiles
/// every one of these to its default and reads no environment variable at all, so nothing set on a family's computer can change how
/// the shipped agent runs; its tests look for the variables' names in the release binaries and find none.
/// </summary>
public static class DevelopmentHooks
{
#if TOESIG_DEVELOPMENT
    // However long a test leaves it, an agent waiting for its release file stops waiting after this.
    private static readonly TimeSpan _longestHold = TimeSpan.FromMinutes(1);

    public static string? LogDirectory => Read("TOESIG_TEST_LOG_DIRECTORY");

    public static string LockSuffix => Read("TOESIG_TEST_LOCK_SUFFIX") ?? "";

    public static string? AgentPath => Read("TOESIG_TEST_AGENT_PATH");

    /// <summary>The launch configuration the agent reads instead of its own, so a test never touches a real one.</summary>
    public static string? ConfigurationPath => Read("TOESIG_TEST_CONFIGURATION");

    /// <summary>The credential store the agent opens instead of its own.</summary>
    public static string? CredentialPath => Read("TOESIG_TEST_CREDENTIAL");

    /// <summary>
    /// The folder for the agent's other files (the school's branding, the encoder's check) instead of its own under %LOCALAPPDATA%, so a
    /// live run writes nothing of its own there.
    /// </summary>
    public static string? DataFolder => Read("TOESIG_TEST_DATA_FOLDER");

    /// <summary>
    /// A key beneath HKCU\Software\ToesigTests in which the agent registers the browser bridge in place of the user's own keys, wherever it
    /// runs from, with <see cref="BrowserHosts"/> (W50-S1-AC4, as the macOS agent's scratch Library since W48's close-out): both, or neither.
    /// </summary>
    public static string? BrowserRegistry => Read("TOESIG_TEST_BROWSER_REGISTRY");

    /// <summary>The folder, a full path, in which the agent writes the browsers' manifests with <see cref="BrowserRegistry"/>.</summary>
    public static string? BrowserHosts => Read("TOESIG_TEST_BROWSER_HOSTS");

    /// <summary>The two browser hooks' names, for the log line that says no browser is connected: a development build's alone.</summary>
    public static string? BrowserHookNames => "TOESIG_TEST_BROWSER_REGISTRY and TOESIG_TEST_BROWSER_HOSTS";

    /// <summary>
    /// What exam mode takes for a microphone (W57, D298): "tone", the program's own, or "real", the computer's. Unset, it lists none and
    /// opens none, whatever is plugged in.
    /// </summary>
    public static string? Microphone => Read("TOESIG_TEST_MICROPHONE");

    /// <summary>Whether the test planted a crash in this program ("agent" or "supervisor").</summary>
    public static bool CrashIn(string program) => Read("TOESIG_TEST_CRASH") == program;

    /// <summary>
    /// The crash of a graphics driver, where the test planted one ("recording", W59-S2-AC6): the processor sent to an address that holds
    /// nothing, outside anything of ours, which no handler here can catch and which ends the process with Windows' own code for it.
    /// </summary>
    public static unsafe void CrashAsADriver()
    {
        if (CrashIn("recording"))
        {
            ((delegate* unmanaged<void>)0x10)();
        }
    }

    /// <summary>
    /// Whether the test says the session is ending: while the file it names exists, so a test can end a session and let it go on
    /// again, and a planted end-of-session notice is taken as confirmed meanwhile.
    /// </summary>
    public static bool SessionEnding => Read("TOESIG_TEST_SESSION_ENDING") is { } file && File.Exists(file);

    /// <summary>
    /// Lets the session go on at the last moment, when the test asks: the agent deletes the file that said the session was ending
    /// just before it exits for the end of the session, as a sign-out cancelled between its exit and the supervisor's question would.
    /// </summary>
    public static void SessionGoesOn()
    {
        if (Read("TOESIG_TEST_SESSION_GOES_ON") is not null && Read("TOESIG_TEST_SESSION_ENDING") is { } file)
        {
            File.Delete(file);
        }
    }

    public static TimeSpan Wait(TimeSpan normal) =>
        int.TryParse(Read("TOESIG_TEST_WAIT_MS"), out int milliseconds) ? TimeSpan.FromMilliseconds(milliseconds) : normal;

    /// <summary>
    /// Holds the agent, before it stops with its planted code, until the test creates the release file it was given (at most a
    /// minute), so a test that needs it running decides when it stops instead of guessing how long a start takes.
    /// </summary>
    public static void WaitForRelease()
    {
        if (Read("TOESIG_TEST_RELEASE_FILE") is not { } release)
        {
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(release) && clock.Elapsed < _longestHold)
        {
            Thread.Sleep(25);
        }
    }

    /// <summary>The exit code for this run of the agent, from a planted list and a file counting the runs, each with the arguments it was started with; null when none.</summary>
    public static int? NextExitCode()
    {
        if (Read("TOESIG_TEST_EXIT_CODES") is not { } list || Read("TOESIG_TEST_COUNTER") is not { } counter)
        {
            return null;
        }

        File.AppendAllText(counter, string.Join(' ', ["run", .. Environment.GetCommandLineArgs().Skip(1)]) + "\n");
        int run = File.ReadAllLines(counter).Length - 1;
        string[] codes = list.Split(',');
        return int.Parse(codes[Math.Min(run, codes.Length - 1)], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string? Read(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
#else
    public static string? LogDirectory => null;

    public static string LockSuffix => "";

    public static string? AgentPath => null;

    public static string? ConfigurationPath => null;

    public static string? CredentialPath => null;

    public static string? DataFolder => null;

    public static string? BrowserRegistry => null;

    public static string? BrowserHosts => null;

    public static string? BrowserHookNames => null;

    public static bool CrashIn(string program) => false;

    public static void CrashAsADriver()
    {
    }

    public static bool SessionEnding => false;

    public static void SessionGoesOn()
    {
    }

    public static TimeSpan Wait(TimeSpan normal) => normal;

    public static void WaitForRelease()
    {
    }

    public static int? NextExitCode() => null;
#endif
}
