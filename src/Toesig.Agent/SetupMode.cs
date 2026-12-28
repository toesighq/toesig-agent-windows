using System.Net.Http;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Core.Transport;
using Toesig.Agent.Surfaces;

/// <summary>
/// The agent's setup mode (W35-S8, ADR-0012, ADR-0072, ADR-0076): <c>Toesig.Agent.exe setup</c>, opened by the installer with the school's
/// server, relay and pins, and the school if the installer names it (never the enrolment code, which the parent types in the window), or by
/// the parent again with nothing, when the configuration already kept is used, or, in an agent that holds a key a server's card can be
/// checked with, the school's short name in front of the code finds the server (W61-S10, ADR-0121). The enrolment code decides the school (W50-S8, D149): the
/// agent's configuration names the one the server says the code belongs to, written before the agent first runs. One setup at a time in a
/// session, by its own lock. It keeps the installer's configuration first, then opens setup's window, which asks the school where setup is;
/// it starts no relay connection and captures nothing. Ended whole, it starts Toesig when its window is closed (FirstStart, W61-S12).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SetupMode
{
    // Setup's own codes, none of them the supervisor's: nought when setup finished or the parent closed it (both their choice, never a
    // failure for the installer), and one each for a configuration refused and a setup already open.
    private const int Finished = 0;
    private const int ConfigurationRefused = 2;
    private const int AlreadyOpen = 3;

    /// <summary>Runs setup, returning the process's exit code: nought once setup is done.</summary>
    public static int Run(string[] args, AgentLog log, string version) => Run(args, log, version, LaunchNotice.Windows);

    /// <summary>Runs setup, with what tells the parent a launch cannot go on given (a window, or the tests' record of one).</summary>
    internal static int Run(string[] args, AgentLog log, string version, ILaunchNotice notice)
    {
        LockAttempt attempt = SessionLock.Take(SessionLocks.Setup);
        if (attempt.Lock is not { } mutex)
        {
            SetupStart.AlreadyOpen(notice, log.Write);
            return AlreadyOpen;
        }

        using (mutex)
        {
            try
            {
                return Within(args, log, version, notice);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private static int Within(string[] args, AgentLog log, string version, ILaunchNotice notice)
    {
        // Every refusal of a launch is said in a window as well as the log (SetupStart, W35-S22-AC6); a check over this file holds it.
        if (SetupStart.Place(args, LaunchConfigurationFile.DefaultPath, ServerCard.TrustedKeys, new CredentialStore(CredentialStore.DefaultPath, log.Write).IsKept, notice, log.Write) is not { } place)
        {
            return ConfigurationRefused;
        }

        // The school's branding: setup's steps write it once the code is redeemed (and on a resume), for the school the code decided, and the
        // window and the indicator's preview read it, as the running agent's indicator will (ADR-0086 decision 6, W50-S8).
        var branding = new SetupBranding(ThemeCache.DefaultFolder);
        // The steps for one server, pinned to its keys: the one setup was given, or each one it finds (W61-S10). Its connection lasts as long
        // as setup's process, which ends with setup.
        ISetupSteps For(LaunchConfiguration where)
        {
            // The handler's check writes down why it refused a certificate, so setup can say which of three things went wrong (W35-S22-AC11).
            var verdicts = new HandshakeVerdicts();
            // A plain invoker, as the running agent's: HttpClient reads a whole answer into memory before it returns, so the clients' own limits
            // on what they read would come after it (the independent review, W35-S18-AC6, R1-1). Each client bounds its own time.
            var http = new HttpMessageInvoker(AgentConnections.Handler(where, log.Write, verdicts));
            return new WindowsSetupSteps(where, new CredentialStore(CredentialStore.DefaultPath, log.Write), http, version, AppContext.BaseDirectory, LaunchConfigurationFile.DefaultPath, branding, log.Write, verdicts);
        }

        string record = LaunchConfigurationFile.SetupPathBeside(LaunchConfigurationFile.DefaultPath);
        var flow = new SetupFlow(place is { FindsServer: false, Where: { } given }
            ? For(given)
            : new FindingSteps(new SchoolFinder(log.Write), place.Where, place.School, For, (where, school) => LaunchConfigurationFile.WriteFoundUndoably(record, where, school), log.Write));
        using var ui = new InterfaceThread();
        using var indicator = new WindowsIndicator(ui);
        using var closed = new ManualResetEventSlim();

        // The preview, on the window's own thread and in its order, in the school's branding as kept by then (the step comes after the code),
        // or Toesig's own saying the school's is unavailable, as the real bar would; whatever showing or taking it down meets is said and
        // never ends setup.
        // Says whether the preview is on the screen once shown, so the window never asks the parent about a notice that did not appear; its
        // first line says what it is, in the Mac's words, and nothing about whether anything is being watched (W35-S22-AC3).
        bool Preview(bool show)
        {
            try
            {
                if (show && !indicator.IsShowing)
                {
                    indicator.Show(IndicatorContent.ForSchool(branding.Read(), SetupCopy.IndicatorPreviewMarker));
                }
                else if (!show)
                {
                    indicator.Clear();
                }

                return !show || indicator.IsShowing;
            }
#pragma warning disable CA1031 // A preview that cannot be shown leaves setup running; the window says so in place of asking about it.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log.Write($"the indicator's preview could not be {(show ? "shown" : "taken down")} ({error.GetType().Name})");
                return !show;
            }
        }

        ui.Run(() =>
        {
            // In the website's typefaces, and after the code in the school's colours from the cache the indicator draws from (ADR-0086).
            var window = new SetupWindow(flow, Preview, branding.Read, log.Write);
            window.FormClosed += (_, _) => closed.Set();
            window.Show();
        });
        closed.Wait();
        // Set up whole, Toesig starts now, as the startup entry will at every sign-in; closed before its end, nothing does (W61-S12).
        _ = FirstStart.ForUser(flow.Step, AppContext.BaseDirectory, notice, log.Write);
        return Finished;
    }
}

/// <summary>Setup's launch that cannot go on, said in a window of Windows' own, on a thread of its own as the install mode's dialogs are.</summary>
[SupportedOSPlatform("windows")]
internal sealed class LaunchNotice : ILaunchNotice
{
    public static LaunchNotice Windows { get; } = new();

    public void Show(string title, string message)
    {
        var thread = new Thread(() => System.Windows.Forms.MessageBox.Show(message, title, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }
}
