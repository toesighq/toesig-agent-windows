using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// What setup does on a real Windows computer (W35-S8): the credential read from its store, the code redeemed and the school asked through
/// the pinned connection, the extension's bridge registered for this user's browsers (under every key the supported browsers read, from the
/// folder the agent was installed to), the school's branding kept where the window and the indicator read it and the startup entry naming
/// the supervisor installed beside the agent, in this user's own hive. Nothing elevated, nothing system-wide, nothing captured. The enrolment
/// code decides the school (W50-S8, D149): the agent's own configuration is written naming the school the server says the code belongs to
/// before the credential is kept, reopened setup takes the server's word on the device's status, and the branding follows the school.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSetupSteps : ISetupSteps
{
    private readonly LaunchConfiguration _where;
    private readonly CredentialStore _store;
    private readonly HttpMessageInvoker _http;
    private readonly EnrolmentClient _enrolment;
    private readonly DeviceClient _device;
    private readonly string _launchPath;
    private readonly SetupBranding _branding;
    private readonly string _programFolder;
    private readonly string _nativeFolder;
    private readonly RegistryKey _user;
    private readonly Action<string> _log;
    private readonly Lock _decided = new();
    private Guid? _school;
    private readonly SetupBrowserFolders? _browsers;

    /// <summary>
    /// Setup for this Windows user with what the installer gave it (<paramref name="where"/>, which may name no school), the agent installed
    /// in <paramref name="programFolder"/> and its own configuration at <paramref name="launchPath"/>, the school's branding kept as
    /// <paramref name="branding"/> has it, which the window and the indicator read.
    /// </summary>
    public WindowsSetupSteps(LaunchConfiguration where, CredentialStore store, HttpMessageInvoker http, string agentVersion, string programFolder, string launchPath, SetupBranding branding, Action<string> log, HandshakeVerdicts? verdicts = null)
        : this(where, store, http, agentVersion, programFolder, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig", "native-messaging"), Registry.CurrentUser, launchPath, branding, log, verdicts)
    {
    }

    /// <summary>
    /// As the public one, with the folders and key the tests give, never the user's real ones; <paramref name="browsers"/> the folders the
    /// computer's browsers are looked for in, this computer's own when none is given.
    /// </summary>
    internal WindowsSetupSteps(LaunchConfiguration where, CredentialStore store, HttpMessageInvoker http, string agentVersion, string programFolder, string nativeFolder, RegistryKey user, string launchPath, SetupBranding branding, Action<string> log, HandshakeVerdicts? verdicts = null, SetupBrowserFolders? browsers = null)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(launchPath);
        ArgumentNullException.ThrowIfNull(branding);
        ArgumentNullException.ThrowIfNull(log);
        _where = where;
        _store = store;
        _http = http;
        _launchPath = launchPath;
        // The same verdicts the handler's check writes, so a connection setup could not make secure is said as the Mac says it (W35-S22-AC11).
        // The agent's configuration naming the code's school is written before the credential is kept (W50-S8).
        _enrolment = new EnrolmentClient(where, store, http, agentVersion, log, verdicts) { KeepJoined = joined => LaunchConfigurationFile.WriteUndoably(launchPath, joined) };
        _device = new DeviceClient(where, store, http, log, verdicts);
        _branding = branding;
        _programFolder = programFolder;
        _nativeFolder = nativeFolder;
        _user = user;
        _log = log;
        _browsers = browsers;

        // Reopened, the branding is the school this computer was set up for, as its code decided; before any code, the school the installer
        // named, if any. The window shows a school's colours only after the code, so this decides nothing before it.
        if ((LaunchConfigurationFile.Read(launchPath).Configuration?.NamedTenant ?? where.NamedTenant) is { } school)
        {
            branding.For(school);
        }
    }

    /// <summary>How long setup waits for the school's branding before it carries on without it (the macOS agent's three seconds).</summary>
    public static readonly TimeSpan BrandingWait = TimeSpan.FromSeconds(3);

    public bool CredentialKept()
    {
        CredentialState state = _store.Load(_where, out _, out byte[]? secret);
        if (secret is not null)
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        return state == CredentialState.Kept;
    }

    /// <summary>The code redeemed; once enrolled, the school it decided is the one setup is for, and its branding the one shown.</summary>
    public async Task<EnrolmentResult> RedeemAsync(string code)
    {
        EnrolmentResult result = await _enrolment.RedeemAsync(code).ConfigureAwait(false);
        if (result is { Outcome: EnrolmentOutcome.Enrolled, School: { } school })
        {
            Decide(school);
        }

        return result;
    }

    /// <summary>
    /// Whether the server still knows this computer; when it names the credential's school (W43-S1), that is the school this computer is
    /// set up for, as the Mac's resume takes it, and the agent's configuration is made to name it if it named another or none.
    /// </summary>
    public async Task<DeviceAnswer> StatusAsync()
    {
        (DeviceAnswer answer, Guid? school) = await _device.StatusAndSchoolAsync().ConfigureAwait(false);
        if (answer == DeviceAnswer.Ok && school is { } named)
        {
            Decide(named);
            LaunchConfiguration agent = _where.WithTenant(named);
            LaunchConfiguration? kept = LaunchConfigurationFile.Read(_launchPath).Configuration;
            if (kept != agent)
            {
                if (kept is not null && kept.Tenant != named)
                {
                    _log($"this computer's configuration named school {kept.Tenant:D}, and the school's server says its credential belongs to school {named:D}: it is set up for the server's");
                }

                try
                {
                    LaunchConfigurationFile.Write(_launchPath, agent);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Said; the step before the startup entry writes it again, or sets nothing to start.
                    _log($"the agent's configuration could not be written for the school the server named ({error.GetType().Name})");
                }
            }
        }

        return answer;
    }

    public Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync() => _device.DisclosureAsync();

    public Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version) => _device.AcceptAsync(name, relationship, version);

    /// <summary>
    /// The school's branding fetched with the credential just kept and written to the cache only by the answer, cancelled at
    /// <see cref="BrandingWait"/> rather than left to finish later, when nothing would expect the cache to change. A cache kept for another
    /// school is never read for this one, so a failure here shows the product's colours, never the old school's name.
    /// </summary>
    public async Task RefreshBrandingAsync()
    {
        // No school known yet: nothing to ask for, and nothing to stamp what came back with (W50-S8, as the Mac's refreshTheme).
        if (_branding.Cache is not { } cache)
        {
            _log("setup does not know this computer's school yet, so the school's branding is not asked for");
            return;
        }

        var client = new ThemeClient(_where, _store, cache, _http, _log) { RequestTimeout = BrandingWait };
        using var bound = new CancellationTokenSource(BrandingWait);
        if (await client.RefreshAsync(bound.Token).ConfigureAwait(false) == ThemeRefresh.Kept)
        {
            _log("setup carries on with the school's branding it already has, or the product's colours; the running agent asks again when it starts");
        }
    }

    /// <summary>
    /// The bridge registered under every supported browser's key (NativeMessagingRegistration, W50-S1) when it is installed beside the agent;
    /// then the browsers Toesig can be added to that are installed on this computer (SetupBrowsers, W50-S9-AC1), each said to be ready for
    /// Toesig's extension only where this registration was written and the browser would find it, as it reads its keys. A registration that
    /// fails is said and every browser reported as not reached. Tor Browser is always reported last, as one Toesig never works in.
    /// </summary>
    public IReadOnlyList<BrowserCoverage> AddToBrowsers()
    {
        string bridge = Path.Combine(_programFolder, "Toesig.Bridge.exe");
        bool registered = false;
        if (File.Exists(bridge))
        {
            try
            {
                _ = NativeMessagingRegistration.Register(_user, _nativeFolder, bridge);
                registered = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            {
                _log($"the bridge could not be registered for this user's browsers ({error.GetType().Name})");
            }
        }
        else
        {
            _log("the bridge is not installed beside the agent, so no browser could be reached");
        }

        IReadOnlyList<SetupBrowser> found = SetupBrowsers.Found(_browsers ?? SetupBrowserFolders.ForThisUser());
        return [.. found.Select(browser => new BrowserCoverage(browser.Name, true, registered && Ready(browser))), new(SetupBrowsers.TorBrowser, false, false)];
    }

    // Whether the browser would find the bridge, read as it reads its keys; a key Windows will not let setup read is said as not reached.
    private bool Ready(SetupBrowser browser)
    {
        try
        {
            return SetupBrowsers.Reached(_user, browser);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _log($"whether {browser.Name} would find the bridge could not be read ({error.GetType().Name}), so it is said as not reached");
            return false;
        }
    }

    public void ForgetCredential() => _store.Delete();

    /// <summary>
    /// The agent's configuration made to name this computer's school, with the server, relay and pins setup was given (W50-S8-AC2): the school
    /// decided in this setup (the code's, or the server's on a resume), else the one already kept, else the one the installer named, as the
    /// Mac's installLaunchAgent takes it. With none, it refuses, writing nothing, so nothing is set to start without a school.
    /// </summary>
    public void KeepConfiguration()
    {
        LaunchConfiguration? kept = LaunchConfigurationFile.Read(_launchPath).Configuration;
        Guid? school;
        lock (_decided)
        {
            school = _school;
        }

        if ((school ?? kept?.NamedTenant ?? _where.NamedTenant) is not { } known)
        {
            throw new IOException("no school is known for this computer, so the agent would have nothing to run for and nothing is set to start");
        }

        LaunchConfiguration agent = _where.WithTenant(known);
        if (kept != agent)
        {
            LaunchConfigurationFile.Write(_launchPath, agent);
        }
    }

    // The school setup is for from now on, and the branding it shows.
    private void Decide(Guid school)
    {
        lock (_decided)
        {
            _school = school;
        }

        _branding.For(school);
    }

    /// <summary>The startup entry naming the supervisor installed beside the agent; refused, and said, when it is not there.</summary>
    public void WriteStartupEntry()
    {
        string supervisor = Path.Combine(_programFolder, "Toesig.Supervisor.exe");
        if (!StartupEntry.Writable(supervisor))
        {
            throw new IOException("the supervisor is not installed beside the agent, so nothing can be set to start");
        }

        StartupEntry.Write(_user, supervisor);
    }
}
