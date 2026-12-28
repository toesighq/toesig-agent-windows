using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Core.Setup;

/// <summary>Setup's steps, in their order (as the macOS agent's SetupFlow, less its screen-recording step, which Windows does not have).</summary>
public enum SetupStep
{
    Welcome,
    Code,
    Disclosure,
    Browsers,
    Indicator,
    Done,
}

/// <summary>Whether Toesig's extension can be added to a browser on this computer, and was.</summary>
public sealed record BrowserCoverage(string Name, bool Supported, bool Added);

/// <summary>What setup does outside itself, given so the tests can stand in for every part.</summary>
public interface ISetupSteps
{
    /// <summary>Whether nobody gave setup a server, so the parent is asked for their school's short name and it is found (W61-S10).</summary>
    bool FindsServer => false;

    /// <summary>The school's short name where setup finds the server and knows which, from an earlier setup or this one.</summary>
    string? School => null;

    /// <summary>Whether a credential for this school's server is kept now, read afresh.</summary>
    bool CredentialKept();

    Task<EnrolmentResult> RedeemAsync(string code);

    Task<DeviceAnswer> StatusAsync();

    Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync();

    Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version);

    /// <summary>Registers the extension's bridge for this user's browsers, and says which browsers it covers.</summary>
    IReadOnlyList<BrowserCoverage> AddToBrowsers();

    /// <summary>
    /// Makes the configuration the agent reads at its start name the school this computer is set up for, with the server setup was given
    /// (W50-S8-AC2, D149); throws, as the startup entry does, when it cannot, which it cannot when no school is known.
    /// </summary>
    void KeepConfiguration();

    /// <summary>Writes the startup entry (ADR-0072 item 2).</summary>
    void WriteStartupEntry();

    /// <summary>Forgets the credential the server no longer knows, so a new code can be entered.</summary>
    void ForgetCredential();

    /// <summary>
    /// Asks the school for its branding with the credential just kept, waiting a few seconds at most, and keeps it where the window and the
    /// indicator read it. Best effort: the window has the product's colours to fall back on, and the running agent asks again when it starts.
    /// </summary>
    Task RefreshBrandingAsync();
}

/// <summary>
/// Setup's flow (W35-S8-AC1, AC2, AC3, as the macOS agent's SetupFlow and SetupRunner): the code, the disclosure straight after it (the
/// credential is what picks the school whose text is shown), the browsers, then the indicator, and the startup entry written last, only once
/// the credential is read again as kept and the server says again that the disclosure is accepted. Nothing of setup's progress is stored:
/// reopened, it asks the credential and the server where it is, lands on the first step not yet true, and never past the browsers (so the
/// parent always sees the browsers and the indicator again). The disclosure is the server's current one, accepted only once it has been read
/// to its end, with the version that was shown. Setup captures nothing; the server refuses any room until consent is recorded.
/// </summary>
public sealed class SetupFlow(ISetupSteps steps)
{
    private readonly ISetupSteps _steps = steps ?? throw new ArgumentNullException(nameof(steps));
    private int _sending;
    private int _unknownAnswers;

    /// <summary>Where setup is.</summary>
    public SetupStep Step { get; private set; } = SetupStep.Welcome;

    /// <summary>Whether the code's step asks which school it is, because nobody gave setup a server (W61-S10).</summary>
    public bool FindsServer => _steps.FindsServer;

    /// <summary>The school's short name, where setup finds the server and already knows which.</summary>
    public string? School => _steps.School;

    /// <summary>The disclosure being shown, as the server holds it now.</summary>
    public Disclosure? Shown { get; private set; }

    /// <summary>Which browsers the extension covers, once the browser step has run.</summary>
    public IReadOnlyList<BrowserCoverage> Browsers { get; private set; } = [];

    /// <summary>
    /// Where setup is, asked of the credential and the server rather than of anything stored: no credential, or one the server does not
    /// know, starts at the welcome; a known one goes to the disclosure unless it is accepted, and then to the browsers. Nothing changes
    /// unless every read succeeded. Null, or the sentence for the parent when the server could not be asked.
    /// </summary>
    public async Task<string?> ResumeAsync()
    {
        if (!_steps.CredentialKept())
        {
            Go(SetupStep.Welcome);
            return null;
        }

        DeviceAnswer status = await _steps.StatusAsync().ConfigureAwait(false);
        if (status is DeviceAnswer.NoCredential)
        {
            _ = Said(status);
            return null;
        }

        if (status == DeviceAnswer.Unknown)
        {
            return Said(status);
        }

        if (status != DeviceAnswer.Ok)
        {
            return Said(status);
        }

        (DeviceAnswer answer, Disclosure? disclosure) = await _steps.DisclosureAsync().ConfigureAwait(false);
        if (disclosure is null)
        {
            return Said(answer);
        }

        Shown = disclosure;
        Go(disclosure.Accepted ? SetupStep.Browsers : SetupStep.Disclosure);

        // As after a code: the window wears the school's colours from here when the school answers in time.
        await BrandingAsync().ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// The welcome read: on to the code, unless a credential is kept (setup could not ask the server where it is), when a code would spend a
    /// fresh one or be refused; then setup stays, for the parent to try again once the server can be reached. True when it went on.
    /// </summary>
    public bool Begin()
    {
        if (Step != SetupStep.Welcome || _steps.CredentialKept())
        {
            return false;
        }

        Go(SetupStep.Code);
        return true;
    }

    /// <summary>The code the parent typed, redeemed; on to the disclosure. Null, or the sentence for the parent.</summary>
    public async Task<string?> SubmitCodeAsync(string code)
    {
        if (Step != SetupStep.Code)
        {
            return null;
        }

        // One code at a time: a second press while the first is with the server sends nothing.
        if (Interlocked.Exchange(ref _sending, 1) == 1)
        {
            return SetupCopy.Waiting;
        }

        EnrolmentResult result;
        try
        {
            result = await _steps.RedeemAsync(code ?? "").ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _sending, 0);
        }

        if (result.Outcome != EnrolmentOutcome.Enrolled)
        {
            return SetupCopy.ForEnrolment(result);
        }

        Go(SetupStep.Disclosure);

        // Only once a code is redeemed, since a code refused leaves no credential to ask with; before the notice is drawn, so the step after
        // the code is the first in the school's colours (ADR-0086 decision 6).
        await BrandingAsync().ConfigureAwait(false);
        return await LoadDisclosureAsync().ConfigureAwait(false);
    }

    // The school's branding, never an error: whatever the asking meets costs the parent the school's colours and nothing else.
    private async Task BrandingAsync()
    {
        try
        {
            await _steps.RefreshBrandingAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // The steps say why in the log; setup carries on in the product's colours.
        }
    }

    /// <summary>The disclosure read again from the server. Null, or the sentence for the parent.</summary>
    public async Task<string?> LoadDisclosureAsync()
    {
        (DeviceAnswer answer, Disclosure? disclosure) = await _steps.DisclosureAsync().ConfigureAwait(false);
        if (disclosure is null)
        {
            // A notice that could not be read again leaves the one already shown, if any, where it was.
            return Said(answer);
        }

        Shown = disclosure;
        return null;
    }

    /// <summary>
    /// The parent's acceptance of the disclosure shown, by name and relationship, only once the version shown has been read to its end
    /// (<paramref name="readToEnd"/> names the version the parent scrolled to the end of, so a notice changed meanwhile must be read again);
    /// sent with that version. Null only when it was accepted; otherwise the sentence for the parent.
    /// </summary>
    public async Task<string?> AcceptAsync(string name, string relationship, int? readToEnd)
    {
        // Already accepted (setup has gone past the notice): nothing more to send, and nothing to say.
        if (Step is SetupStep.Browsers or SetupStep.Indicator or SetupStep.Done)
        {
            return null;
        }

        if (Step != SetupStep.Disclosure || Shown is not { } shown)
        {
            return SetupCopy.NoticeNotShown;
        }

        if (readToEnd != shown.Version)
        {
            return SetupCopy.ScrollToEnd;
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(relationship))
        {
            return SetupCopy.NameAndRelationship;
        }

        // One acceptance at a time: a second press while the first is with the server sends nothing, so one consent is recorded.
        if (Interlocked.Exchange(ref _sending, 1) == 1)
        {
            return SetupCopy.Waiting;
        }

        DeviceAnswer answer;
        try
        {
            answer = await _steps.AcceptAsync(name, relationship, shown.Version).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _sending, 0);
        }

        if (answer == DeviceAnswer.Stale)
        {
            return await LoadDisclosureAsync().ConfigureAwait(false) ?? SetupCopy.DisclosureChanged;
        }

        if (answer != DeviceAnswer.Ok)
        {
            return Said(answer);
        }

        Go(SetupStep.Browsers);
        return null;
    }

    /// <summary>The browsers step: the extension's bridge registered, and which browsers it covers kept to be said. It never blocks.</summary>
    public void AddToBrowsers()
    {
        if (Step != SetupStep.Browsers)
        {
            return;
        }

        Browsers = _steps.AddToBrowsers();
    }

    /// <summary>On from the browsers to the indicator, whatever they cover: a browser not covered is a gap the teacher is told of, not a failure.</summary>
    public void BrowsersDone()
    {
        if (Step == SetupStep.Browsers)
        {
            Go(SetupStep.Indicator);
        }
    }

    /// <summary>
    /// The parent has seen the indicator: the credential read again and the server asked again whether the disclosure is accepted, and only
    /// when both are true is the startup entry written, last. Null, or the sentence for the parent, setup going back where it must.
    /// </summary>
    public async Task<string?> ConfirmIndicatorAsync(bool seen)
    {
        if (Step != SetupStep.Indicator)
        {
            return null;
        }

        if (!seen)
        {
            return SetupCopy.SeeTheIndicator;
        }

        if (!_steps.CredentialKept())
        {
            Shown = null;
            Go(SetupStep.Welcome);
            return SetupCopy.StartAgain;
        }

        (DeviceAnswer answer, Disclosure? disclosure) = await _steps.DisclosureAsync().ConfigureAwait(false);
        if (disclosure is null)
        {
            return Said(answer);
        }

        // A new version never takes an acceptance back (D106), so a notice no longer accepted here is a consent withdrawn, or a student unlinked.
        if (!disclosure.Accepted)
        {
            Shown = disclosure;
            Go(SetupStep.Disclosure);
            return SetupCopy.ConsentNotOnRecord;
        }

        try
        {
            // The startup entry is what starts the agent, which reads its configuration then: kept naming its school first, or nothing is
            // set to start (W50-S8-AC2).
            _steps.KeepConfiguration();
            _steps.WriteStartupEntry();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return SetupCopy.StartupNotWritten;
        }

        Go(SetupStep.Done);
        return null;
    }

    private void Go(SetupStep step) => Step = step;

    // The sentence for a call that did not go as it should; one the server no longer knows the computer by, or a consent withdrawn, takes
    // setup back to the start wherever it was, so the parent is never told to enter a code with no code to enter.
    private string Said(DeviceAnswer answer)
    {
        if (answer is DeviceAnswer.Unknown or DeviceAnswer.NoCredential or DeviceAnswer.Withdrawn)
        {
            // A credential whose consent the server says was withdrawn, or that it has said twice, on two separate asks, it does not know,
            // is forgotten: kept, it would stop the parent ever entering the new code the school gives. One answer of not known is not
            // enough, so a server's passing mistake never wipes a working credential; the parent pressing on asks again.
            if (answer == DeviceAnswer.Withdrawn || (answer == DeviceAnswer.Unknown && ++_unknownAnswers >= 2))
            {
                _steps.ForgetCredential();
                _unknownAnswers = 0;
            }

            Shown = null;
            Go(SetupStep.Welcome);
        }

        return SetupCopy.ForAnswer(answer);
    }
}
