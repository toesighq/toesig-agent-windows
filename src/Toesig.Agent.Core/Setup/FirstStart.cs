using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Core.Setup;

/// <summary>What became of starting Toesig once setup's window had closed.</summary>
public enum FirstStartOutcome
{
    /// <summary>The program the startup entry names was started.</summary>
    Started,

    /// <summary>Setup was closed before its end, so nothing is to run yet.</summary>
    SetupNotDone,

    /// <summary>Not started now; the startup entry is there, so Windows starts it at the next sign-in.</summary>
    NextSignIn,

    /// <summary>There is no startup entry of this copy's, so nothing was started and nothing will be.</summary>
    NoEntry,
}

/// <summary>
/// Toesig started when setup has ended whole and its window is closed, so nobody has to sign out of Windows (W61-S12, the owner's; ADR-0072).
/// What is started is what this user's startup entry holds, read back from the registry and only in the form setup writes for this copy, so
/// what runs now is what runs at the next sign-in. The supervisor's own lock keeps it to one: a second stops at once. Never from a setup
/// that was itself run as an administrator, since Toesig would run as one until the next sign-in, and never into a session that is ending.
/// </summary>
[SupportedOSPlatform("windows")]
public static class FirstStart
{
    public const string NotYetTitle = "Toesig has not started yet";

    /// <summary>Said when Toesig is set up and could not be started now, for whatever reason: the parent needs the same thing in each.</summary>
    public const string NotYet = "Toesig is set up on this computer, but it could not be started just now. It starts by itself the next time you sign in to Windows. To start it now, sign out of Windows and sign in again.";

    public const string NoEntryTitle = "Toesig will not start by itself";

    /// <summary>Said when the startup entry setup wrote is no longer there, or no longer starts this copy: something else changed it.</summary>
    public const string NoEntry = "Toesig was set up on this computer, but something has changed what starts when you sign in to Windows, so Toesig was not started. Please ask your child's school for help.";

    /// <summary>Starts it for this Windows user, <paramref name="ended"/> being the step setup's window was closed at.</summary>
    public static FirstStartOutcome ForUser(SetupStep ended, string programFolder, ILaunchNotice notice, Action<string> log) =>
        Run(ended, Registry.CurrentUser, Path.Combine(programFolder, StartupEntry.SupervisorName), Elevation.Now, EndOfSession.SessionIsEnding, start => Process.Start(start)?.Dispose(), notice, log);

    /// <summary>As <see cref="ForUser"/>, with the key, the questions put to Windows and the start itself given (the tests' own).</summary>
    internal static FirstStartOutcome Run(SetupStep ended, RegistryKey root, string supervisor, Func<bool> elevated, Func<bool> ending, Action<ProcessStartInfo> start, ILaunchNotice notice, Action<string> log)
    {
        if (ended != SetupStep.Done)
        {
            log($"setup was closed at {ended}, so Toesig is not started; reopened, setup resumes from the credential and the server");
            return FirstStartOutcome.SetupNotDone;
        }

        if (ending())
        {
            log("setup finished while the session was ending, so Toesig starts at the next sign-in");
            return FirstStartOutcome.NextSignIn;
        }

        if (StartupEntry.ProgramStarted(root, supervisor) is not { } program)
        {
            notice.Say(NoEntryTitle, NoEntry, "setup finished and this user's startup entry is not the one it wrote, so nothing was started", log);
            return FirstStartOutcome.NoEntry;
        }

        if (elevated())
        {
            notice.Say(NotYetTitle, NotYet, "setup was run as an administrator, and Toesig never is, so it starts at the next sign-in", log);
            return FirstStartOutcome.NextSignIn;
        }

        try
        {
            start(StartOf(program));
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            string why = error is Win32Exception refused ? $"Windows error {refused.NativeErrorCode}" : error.GetType().Name;
            notice.Say(NotYetTitle, NotYet, $"setup finished and Windows did not start Toesig ({why}), so it starts at the next sign-in", log);
            return FirstStartOutcome.NextSignIn;
        }

        log("setup finished and Toesig was started, as this user's startup entry will at every sign-in");
        return FirstStartOutcome.Started;
    }

    /// <summary>
    /// How it is started: the entry's program and nothing after it, never through the shell, which could ask the parent about a program or
    /// for an administrator, and from Windows' own folder, so that it holds no folder an uninstall or the parent wants to delete.
    /// </summary>
    internal static ProcessStartInfo StartOf(string program) => new(program) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
}
