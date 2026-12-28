using System.Runtime.Versioning;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// The steps of a setup that has to find its server (W61-S10, ADR-0121, as the macOS agent's SetupAssembly.finding). The first code that
/// names a school finds that school's server, which proves itself with its card, and the steps for that server are made from the card: the
/// same ones a setup with a given address runs on. From then on every step is theirs. A code that names another school finds that one.
/// <para>
/// The server is remembered before the code is used, so a setup opened again goes on with it, and what was remembered before is put back when
/// the code is refused. A setup opened again with the server known and its credential kept asks for no card; one with no credential asks again
/// before any code is sent, since the keys on the card may have changed meanwhile.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class FindingSteps : ISetupSteps
{
    private readonly SchoolFinder _finder;
    private readonly Func<LaunchConfiguration, ISetupSteps> _live;
    private readonly Func<LaunchConfiguration, string, Action> _remember;
    private readonly Func<ServerCard, LaunchConfiguration?> _configured;
    private readonly Action<string> _log;
    private volatile Found? _found;

    /// <param name="finder">Asks a school's server for its card.</param>
    /// <param name="known">The server an earlier setup found, or null.</param>
    /// <param name="school">Its school's short name.</param>
    /// <param name="live">The steps for a server.</param>
    /// <param name="remember">Keeps the server and its school's short name for a setup opened again, and returns what puts back what was kept before.</param>
    /// <param name="log">The agent's log.</param>
    public FindingSteps(SchoolFinder finder, LaunchConfiguration? known, string? school, Func<LaunchConfiguration, ISetupSteps> live, Func<LaunchConfiguration, string, Action> remember, Action<string> log)
        : this(finder, known, school, live, remember, log, card => card.Configuration())
    {
    }

    /// <summary>As the public one, with what a card's configuration is given: the tests' has their own server's root in it.</summary>
    internal FindingSteps(SchoolFinder finder, LaunchConfiguration? known, string? school, Func<LaunchConfiguration, ISetupSteps> live, Func<LaunchConfiguration, string, Action> remember, Action<string> log, Func<ServerCard, LaunchConfiguration?> configured)
    {
        ArgumentNullException.ThrowIfNull(finder);
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(remember);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(configured);
        _finder = finder;
        _live = live;
        _remember = remember;
        _log = log;
        _configured = configured;
        if (known is not null && school is not null)
        {
            _found = new Found(school, known, live(known), Proven: false);
        }
    }

    public bool FindsServer => true;

    public string? School => _found?.School;

    public bool CredentialKept() => _found?.Steps.CredentialKept() ?? false;

    /// <summary>
    /// The school's server found by the name in front of the code, then the code redeemed with it. Nothing is asked of anybody for a code
    /// that names no school or holds a character no code has, and nothing is sent to a server whose card is not good.
    /// </summary>
    public async Task<EnrolmentResult> RedeemAsync(string code)
    {
        if (!NamedCode.TryRead(code, out NamedCode? named))
        {
            return new EnrolmentResult(EnrolmentOutcome.SchoolNotFound);
        }

        if (!named.Code.All(EnrolmentClient.Alphabet.Contains))
        {
            return new EnrolmentResult(EnrolmentOutcome.CodeNotValid);
        }

        if (_found is not { Proven: true } at || at.School != named.School)
        {
            (ServerCard? card, EnrolmentOutcome refused) = await _finder.FindAsync(named.School).ConfigureAwait(false);
            if (card is null)
            {
                return new EnrolmentResult(refused);
            }

            if (_configured(card) is not { } where)
            {
                _log("setup: the school's card gives a configuration this agent does not take, so nothing was sent to its server");
                return new EnrolmentResult(EnrolmentOutcome.ServerNotProven);
            }

            at = new Found(named.School, where, _live(where), Proven: true);
            _found = at;
        }

        Action? forget = Remember(at);
        bool enrolled = false;
        try
        {
            EnrolmentResult result = await at.Steps.RedeemAsync(named.Text).ConfigureAwait(false);
            enrolled = result.Outcome == EnrolmentOutcome.Enrolled;
            return result;
        }
        finally
        {
            if (!enrolled)
            {
                Forget(forget);
            }
        }
    }

    public Task<DeviceAnswer> StatusAsync() => _found?.Steps.StatusAsync() ?? Task.FromResult(DeviceAnswer.NoCredential);

    public Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync() =>
        _found?.Steps.DisclosureAsync() ?? Task.FromResult<(DeviceAnswer, Disclosure?)>((DeviceAnswer.NoCredential, null));

    public Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version) =>
        _found?.Steps.AcceptAsync(name, relationship, version) ?? Task.FromResult(DeviceAnswer.NoCredential);

    public IReadOnlyList<BrowserCoverage> AddToBrowsers() => Known().AddToBrowsers();

    public void KeepConfiguration() => Known().KeepConfiguration();

    public void WriteStartupEntry() => Known().WriteStartupEntry();

    public void ForgetCredential() => _found?.Steps.ForgetCredential();

    public Task RefreshBrandingAsync() => _found?.Steps.RefreshBrandingAsync() ?? Task.CompletedTask;

    // The steps of the server found: setup's flow reaches none of these before a code was redeemed there.
    private ISetupSteps Known() => _found?.Steps ?? throw new IOException("no school's server has been found yet, so there is nothing to set up");

    // Best effort, as the Mac's: a computer set up whole has its server in the agent's own configuration as well.
    private Action? Remember(Found at)
    {
        try
        {
            return _remember(at.Where, at.School);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _log($"setup: the school's server could not be kept for a setup opened again ({error.GetType().Name})");
            return null;
        }
    }

    private void Forget(Action? forget)
    {
        try
        {
            forget?.Invoke();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _log($"setup: the server of a refused code could not be forgotten ({error.GetType().Name})");
        }
    }

    private sealed record Found(string School, LaunchConfiguration Where, ISetupSteps Steps, bool Proven);
}
