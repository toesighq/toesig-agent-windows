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
/// server, relay, tenant and pins (never the enrolment code, which the parent types in the window), or by the parent again with nothing,
/// when the configuration already written is used. One setup at a time in a session, by its own lock. It writes the configuration first,
/// then opens setup's window, which asks the school where setup is; it starts no relay connection and captures nothing.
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
    public static int Run(string[] args, AgentLog log, string version)
    {
        LockAttempt attempt = SessionLock.Take(SessionLocks.Setup);
        if (attempt.Lock is not { } mutex)
        {
            log.Write("setup is already open in this session, so this one stops");
            return AlreadyOpen;
        }

        using (mutex)
        {
            try
            {
                return Within(args, log, version);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private static int Within(string[] args, AgentLog log, string version)
    {
        string configuration = LaunchConfigurationFile.DefaultPath;
        if (SetupArguments.Parse(args) is { } given)
        {
            if (given.Configuration is not { } written)
            {
                log.Write($"setup was given a configuration it cannot use: {string.Join("; ", given.Problems)}");
                return ConfigurationRefused;
            }

            LaunchConfigurationFile.Write(configuration, written);
        }

        if (LaunchConfigurationFile.Read(configuration).Configuration is not { } where)
        {
            log.Write("setup has no usable configuration: the installer gives it, so setup is opened again from the installer");
            return ConfigurationRefused;
        }

        using var http = new HttpClient(AgentConnections.Handler(where, log.Write));

        // One cache for the school's branding: setup's steps write it once the code is redeemed (and on a resume), and the window and the
        // indicator's preview read it, as the running agent's indicator will (ADR-0086 decision 6).
        var branding = new ThemeCache(ThemeCache.DefaultFolder, where.Tenant);
        var steps = new WindowsSetupSteps(where, new CredentialStore(CredentialStore.DefaultPath, log.Write), http, version, AppContext.BaseDirectory, branding, log.Write);
        var flow = new SetupFlow(steps);
        using var ui = new InterfaceThread();
        using var indicator = new WindowsIndicator(ui);
        using var closed = new ManualResetEventSlim();

        // The preview, on the window's own thread and in its order, in the school's branding as kept by then (the step comes after the code),
        // or Toesig's own saying the school's is unavailable, as the real bar would; whatever showing or taking it down meets is said and
        // never ends setup.
        void Preview(bool show)
        {
            try
            {
                if (show && !indicator.IsShowing)
                {
                    indicator.Show(IndicatorContent.ForSchool(branding.Read(), "Preview: nothing is being captured"));
                }
                else if (!show)
                {
                    indicator.Clear();
                }
            }
#pragma warning disable CA1031 // A preview that cannot be shown leaves setup running; the parent still sees the step's words.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log.Write($"the indicator's preview could not be {(show ? "shown" : "taken down")} ({error.GetType().Name})");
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
        log.Write(flow.Step == SetupStep.Done ? "setup finished: the agent starts at the next sign-in" : $"setup was closed at {flow.Step}; reopened, it resumes from the credential and the server");
        return Finished;
    }
}
