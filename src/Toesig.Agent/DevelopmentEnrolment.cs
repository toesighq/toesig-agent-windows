#if TOESIG_DEVELOPMENT
using System.Net.Http;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Core.Transport;

/// <summary>
/// Setup's steps without its window, in a development build only, for the live runs against the dev stack (W35-S2-AC5):
/// <c>Toesig.Agent.exe dev-enrol --server ... --relay ... [--tenant ...] --pin ... [--trust-anchor ...]</c>, the enrolment code on standard
/// input and never on the command line (W35-S3-AC2). The school is optional, as setup's (W50-S8, D149): the code's is written into the
/// configuration once the code is redeemed, a school given is written at the start as before, and a configuration naming none is never
/// written. It writes the configuration and the credential only to the test paths a live run names (TOESIG_TEST_CONFIGURATION and
/// TOESIG_TEST_CREDENTIAL) and refuses to run without both, so it never writes the agent's own configuration or credential; it registers no
/// browser and writes no startup entry, so nothing of Windows' own changes. The server's notice is accepted in a test parent's name as read
/// to its end, so the server records consent as setup's window would have it record. It says where it stopped and never the code or the
/// credential. A release build has no such mode.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DevelopmentEnrolment
{
    private const int Enrolled = 0;
    private const int ConfigurationRefused = 2;
    private const int NoTestPaths = 4;
    private const int NotEnrolled = 5;

    /// <summary>The test parent's name and relationship, recorded with the consent on the dev stack and nowhere else.</summary>
    internal const string TestParent = "A parent in a live test";

    internal const string TestRelationship = "Parent";

    public static bool Asked(IReadOnlyList<string> args) => args.Count > 0 && string.Equals(args[0], "dev-enrol", StringComparison.Ordinal);

    public static int Run(string[] args, AgentLog log, string version)
    {
        if (DevelopmentHooks.ConfigurationPath is not { } configuration || DevelopmentHooks.CredentialPath is not { } credential)
        {
            Console.Error.WriteLine("dev-enrol needs TOESIG_TEST_CONFIGURATION and TOESIG_TEST_CREDENTIAL, so that it never writes the agent's own folder");
            return NoTestPaths;
        }

        if (SetupArguments.Parse(args) is not { } given || given.Configuration is not { } where)
        {
            Console.Error.WriteLine("dev-enrol was given no configuration it can use: " + string.Join("; ", SetupArguments.Parse(args)?.Problems ?? ["none was given"]));
            return ConfigurationRefused;
        }

        // As setup's start: a school given is written as before, one already kept stays, and with neither nothing is written until the code
        // decides it (W50-S8).
        SetupStart.FollowInstaller(configuration, where, log.Write);
        string code = Console.In.ReadLine()?.Trim() ?? "";
        // Wired as setup's program wires it, the check's verdicts given to its steps, so what a live run reads is what a parent would
        // (W35-S22-AC11).
        var verdicts = new HandshakeVerdicts();
        // A plain invoker, as setup's (the independent review, W35-S18-AC6, R1-1).
        using var http = new HttpMessageInvoker(AgentConnections.Handler(where, log.Write, verdicts));
        var steps = new NothingOfWindows(
            new WindowsSetupSteps(where, new CredentialStore(credential, log.Write), http, version, AppContext.BaseDirectory, configuration, new SetupBranding(DevelopmentHooks.DataFolder ?? ThemeCache.DefaultFolder), log.Write, verdicts),
            log.Write);
        var flow = new SetupFlow(steps);
        string? stopped = DriveAsync(flow, code).GetAwaiter().GetResult();
        if (stopped is not null)
        {
            Console.Out.WriteLine($"not enrolled: setup stopped at {flow.Step}: {stopped}");
            log.Write($"a development enrolment stopped at {flow.Step}");
            return NotEnrolled;
        }

        Console.Out.WriteLine("enrolled: setup reached its end, consent recorded");
        log.Write("a development enrolment reached setup's end; no browser was registered and no startup entry written");
        return Enrolled;
    }

    // The window's order: where setup is, asked of the credential and the server; the code; the notice, accepted as read to its end; the
    // browsers, covering none; and the indicator, confirmed, which asks the credential and the server again. Null once setup is done,
    // otherwise the sentence the parent would have been shown.
    private static async Task<string?> DriveAsync(SetupFlow flow, string code)
    {
        if (await flow.ResumeAsync().ConfigureAwait(false) is { } notAsked)
        {
            return notAsked;
        }

        if (flow.Step == SetupStep.Welcome && !flow.Begin())
        {
            return "setup could not begin: a credential is kept, and the server could not say where setup is";
        }

        if (flow.Step == SetupStep.Code && await flow.SubmitCodeAsync(code).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (flow.Step == SetupStep.Disclosure)
        {
            if (flow.Shown is null && await flow.LoadDisclosureAsync().ConfigureAwait(false) is { } unread)
            {
                return unread;
            }

            if (await flow.AcceptAsync(TestParent, TestRelationship, flow.Shown?.Version).ConfigureAwait(false) is { } notAccepted)
            {
                return notAccepted;
            }
        }

        if (flow.Step == SetupStep.Browsers)
        {
            flow.AddToBrowsers();
            flow.BrowsersDone();
        }

        if (flow.Step == SetupStep.Indicator && await flow.ConfirmIndicatorAsync(seen: true).ConfigureAwait(false) is { } notConfirmed)
        {
            return notConfirmed;
        }

        return flow.Step == SetupStep.Done ? null : "setup did not reach its end";
    }

    // Setup's own steps, but for the two that change Windows: no browser is registered and no startup entry is written.
    private sealed class NothingOfWindows(ISetupSteps steps, Action<string> log) : ISetupSteps
    {
        public bool CredentialKept() => steps.CredentialKept();

        public Task<EnrolmentResult> RedeemAsync(string code) => steps.RedeemAsync(code);

        public Task<DeviceAnswer> StatusAsync() => steps.StatusAsync();

        public Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync() => steps.DisclosureAsync();

        public Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version) => steps.AcceptAsync(name, relationship, version);

        public IReadOnlyList<BrowserCoverage> AddToBrowsers()
        {
            log("a development enrolment registers no browser");
            return [];
        }

        public void KeepConfiguration() => steps.KeepConfiguration();

        public void WriteStartupEntry() => log("a development enrolment writes no startup entry");

        public void ForgetCredential() => steps.ForgetCredential();

        public Task RefreshBrandingAsync() => steps.RefreshBrandingAsync();
    }
}
#endif
