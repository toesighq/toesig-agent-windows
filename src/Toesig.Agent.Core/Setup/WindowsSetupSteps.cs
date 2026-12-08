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
/// the pinned connection, the extension's bridge registered for this user's browsers (Chrome, Edge and Brave, from the folder the agent was
/// installed to), the school's branding kept where the window and the indicator read it and the startup entry naming the supervisor installed
/// beside the agent, in this user's own hive. Nothing elevated, nothing system-wide, nothing captured.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSetupSteps : ISetupSteps
{
    private readonly LaunchConfiguration _where;
    private readonly CredentialStore _store;
    private readonly EnrolmentClient _enrolment;
    private readonly DeviceClient _device;
    private readonly ThemeClient _branding;
    private readonly string _programFolder;
    private readonly string _nativeFolder;
    private readonly RegistryKey _user;
    private readonly Action<string> _log;

    /// <summary>
    /// Setup for this Windows user, the agent installed in <paramref name="programFolder"/>, the school's branding kept in
    /// <paramref name="branding"/>, the cache the window and the indicator read.
    /// </summary>
    public WindowsSetupSteps(LaunchConfiguration where, CredentialStore store, HttpMessageInvoker http, string agentVersion, string programFolder, ThemeCache branding, Action<string> log, HandshakeVerdicts? verdicts = null)
        : this(where, store, http, agentVersion, programFolder, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig", "native-messaging"), Registry.CurrentUser, branding, log, verdicts)
    {
    }

    /// <summary>As the public one, with the folders and key the tests give, never the user's real ones.</summary>
    internal WindowsSetupSteps(LaunchConfiguration where, CredentialStore store, HttpMessageInvoker http, string agentVersion, string programFolder, string nativeFolder, RegistryKey user, ThemeCache branding, Action<string> log, HandshakeVerdicts? verdicts = null)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(branding);
        ArgumentNullException.ThrowIfNull(log);
        _where = where;
        _store = store;
        // The same verdicts the handler's check writes, so a connection setup could not make secure is said as the Mac says it (W35-S22-AC11).
        _enrolment = new EnrolmentClient(where, store, http, agentVersion, log, verdicts);
        _device = new DeviceClient(where, store, http, log, verdicts);
        _branding = new ThemeClient(where, store, branding, http, log) { RequestTimeout = BrandingWait };
        _programFolder = programFolder;
        _nativeFolder = nativeFolder;
        _user = user;
        _log = log;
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

    public Task<EnrolmentResult> RedeemAsync(string code) => _enrolment.RedeemAsync(code);

    public Task<DeviceAnswer> StatusAsync() => _device.StatusAsync();

    public Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync() => _device.DisclosureAsync();

    public Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version) => _device.AcceptAsync(name, relationship, version);

    /// <summary>
    /// The school's branding fetched with the credential just kept and written to the cache only by the answer, cancelled at
    /// <see cref="BrandingWait"/> rather than left to finish later, when nothing would expect the cache to change. A cache kept for another
    /// school is never read for this one, so a failure here shows the product's colours, never the old school's name.
    /// </summary>
    public async Task RefreshBrandingAsync()
    {
        using var bound = new CancellationTokenSource(BrandingWait);
        if (await _branding.RefreshAsync(bound.Token).ConfigureAwait(false) == ThemeRefresh.Kept)
        {
            _log("setup carries on with the school's branding it already has, or the product's colours; the running agent asks again when it starts");
        }
    }

    /// <summary>
    /// The bridge registered for Chrome, Edge and Brave when it is installed beside the agent; a registration that fails is said and the
    /// browsers reported as not reached. Firefox is always reported as one Toesig cannot be added to yet.
    /// </summary>
    public IReadOnlyList<BrowserCoverage> AddToBrowsers()
    {
        string bridge = Path.Combine(_programFolder, "Toesig.Bridge.exe");
        bool added = false;
        if (File.Exists(bridge))
        {
            try
            {
                _ = NativeMessagingRegistration.Register(_user, _nativeFolder, bridge);
                added = true;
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

        return [new("Microsoft Edge", true, added), new("Google Chrome", true, added), new("Brave", true, added), new("Firefox", false, false)];
    }

    public void ForgetCredential() => _store.Delete();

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
