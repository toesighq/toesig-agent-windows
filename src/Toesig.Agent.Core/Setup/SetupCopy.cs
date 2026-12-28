using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// What setup says to the parent, in the macOS agent's words where Windows is the same (SetupCopy.swift), and in plain South African
/// English: no promise the agent cannot keep, and nothing called covered that is not.
/// </summary>
public static class SetupCopy
{
    public const string WelcomeTitle = "Set up Toesig on this computer";

    public const string WelcomeBody = "Your child's school uses Toesig to supervise this computer during school sessions only. Setup takes a few minutes: you will need the enrolment code the school gave you.";

    public const string CodeTitle = "Enter the enrolment code";

    public const string CodeBody = "Type the eight-character code from your child's school. It links this computer to your child at that school.";

    // Which school (W61-S10, ADR-0121), in the Mac's words.

    /// <summary>The code's step where nobody gave setup a server, so the school's name in front of the code finds it.</summary>
    public const string CodeBodyWithSchool = "The school emailed a code to the parent or guardian. It begins with a short name for the school, then a dash, then eight characters. It works once. You can copy the whole of it and paste it here.";

    public const string SchoolFieldLabel = "The school's short name";

    public const string SchoolNotFound = "Toesig could not find a school with that short name. It is the first part of the code in the email, before the first dash. Please check it, and that this computer is connected to the internet. If it still does not work, ask the school to send the code again.";

    public const string ServerNotProven = "Toesig found a server for that school, but the server could not prove that it belongs to Toesig, so nothing was sent to it. Your code has not been used. Please check the short name at the front of the code. If it is right, tell the school that Toesig said this, and do not carry on until they answer.";

    public const string CodeForAnotherSchool = "This code is from a different school from the one this computer is being set up for. The code has not been used. Please check that you have the email from the right school. If you have, ask that school how to set Toesig up for them.";

    /// <summary>After a school's server that did not give its card in time: the code never left this computer.</summary>
    public const string CodeNotSent = "Your code has not been sent, so it can be used again.";

    public const string DisclosureTitle = "What Toesig will do on this computer";

    public const string DisclosureBody = "Please read this. You are agreeing on behalf of your child, and as the owner of this computer.";

    public const string NameLabel = "Your name";

    public const string RelationshipLabel = "Your relationship to the student";

    public const string AcceptButton = "I have read this and I agree";

    public const string ScrollToEnd = "Scroll to the end of the notice to continue.";

    /// <summary>Said once, when the accept opens because the notice's end was reached (W18-S6-AC2, the macOS agent's words).</summary>
    public const string AcceptAvailable = "You have reached the end of the notice. You can now accept.";

    /// <summary>
    /// Beside the accept, and on the button for Narrator, whenever a screen reader has opened it with nothing scrolled (W18-S6-AC3, the
    /// macOS agent's words); said aloud once if the screen reader started after the notice was first shown, since one running from the
    /// start finds the accept open, never closed. The sentence above would be false then, and this one tells nobody they may skip the notice.
    /// </summary>
    public const string AcceptAvailableAssistive = "Accept is available. The notice is above. Read it before you accept.";

    /// <summary>The label over the code's cells.</summary>
    public const string CodeFieldLabel = "Enrolment code";

    /// <summary>What Narrator says for the code's cells: drawn as one control, so its one name carries the shape of the thing.</summary>
    public const string CodeEntryName = "Enrolment code, eight characters";

    public const string CodeEntryHelp = "Type the code, or paste it.";

    /// <summary>Why a keystroke was refused: the server's alphabet has no O, 0, I, 1 or L, the characters a person misreads off a phone.</summary>
    public const string CodeExcluded = "Codes never contain O, 0, I, 1 or L.";

    /// <summary>A paste that is not a code, refused whole and never cut to length.</summary>
    public const string CodeTooLong = "That is more than eight characters. A code has eight.";

    /// <summary>A letter or digit the alphabet does not hold, an accent or another script.</summary>
    public static string CodeUnused(string character) => $"Codes never contain the character {character}.";

    /// <summary>"Step 2 of 5": the closing screen is not a step.</summary>
    public static string StepCounter(int number, int total) => $"Step {number} of {total}";

    /// <summary>How many steps there are: every one but the closing screen.</summary>
    public const int TotalSteps = 5;

    /// <summary>
    /// The name of each step's region, for the eyebrow above the title: labels, not sentences (design system section 3), held in sentence
    /// case and set in capitals when drawn, so the name Narrator reads keeps its case.
    /// </summary>
    public static string Region(SetupStep step) => step switch
    {
        SetupStep.Welcome => "Welcome",
        SetupStep.Code => "Enrolment code",
        SetupStep.Disclosure => "Disclosure",
        SetupStep.Browsers => "Browsers",
        SetupStep.Indicator => "Indicator",
        _ => "Setup complete",
    };

    /// <summary>The eyebrow's parts: where the parent is, then what the region is called; the closing screen has no counter.</summary>
    public static IReadOnlyList<string> Eyebrow(SetupStep step) =>
        step == SetupStep.Done ? [Region(step)] : [StepCounter((int)step + 1, TotalSteps), Region(step)];

    /// <summary>What Narrator says for the eyebrow, without the drawn separator.</summary>
    public static string SpokenEyebrow(SetupStep step) => string.Join(", ", Eyebrow(step));

    public const string NoticeNotShown = "The school's notice could not be shown, so nothing was accepted. Please try again.";

    public const string NameAndRelationship = "Please give your name and your relationship to the student.";

    public const string DisclosureChanged = "The school's notice has changed since you opened it. Please read it again.";

    public const string BrowsersTitle = "Add Toesig to the browsers on this computer";

    // The Mac's words (W50-S9-AC1): until W50 the last sentence was "Add it to Microsoft Edge and Google Chrome.", two of the eight browsers
    // Toesig can be added to since W48 (ADR-0108).
    public const string BrowsersBody = "Toesig applies the school's website rules inside each browser it is added to, and it cannot see the browsers it is not in. Adding it to every browser your child uses is what makes the rules mean anything.";

    /// <summary>Which browsers Toesig can be added to on Windows, named from setup's own list (SetupBrowsers), with no serial comma.</summary>
    public static string CanBeAddedTo { get; } = $"Toesig can be added to {Listed([.. SetupBrowsers.Supported.Select(browser => browser.Name)], "and")}.";

    /// <summary>None of the browsers Toesig can be added to was found: said, so the step never leaves the parent to guess.</summary>
    public const string NoneFound = "None of these browsers was found on this computer.";

    /// <summary>
    /// The browsers found on this computer that would find the bridge, named in one sentence as ready for Toesig's extension, never as having
    /// it, since the extension is added in the browser; null when none would. One sentence rather than a line each, so the step still fits
    /// its window at Windows' own text size, as on the Mac.
    /// </summary>
    public static string? FoundAndReady(IReadOnlyList<BrowserCoverage> browsers)
    {
        ArgumentNullException.ThrowIfNull(browsers);
        string[] ready = [.. browsers.Where(b => b.Supported && b.Added).Select(b => b.Name)];
        return ready.Length switch
        {
            0 => null,
            1 => $"{ready[0]} was found on this computer and is ready for Toesig's extension.",
            _ => $"{Listed(ready, "and")} were found on this computer and are ready for Toesig's extension.",
        };
    }

    /// <summary>
    /// Tor Browser, which Toesig never works in, said as plainly as the Mac says Safari and in the Mac's own words for why (the macOS agent's
    /// BrowserIdentity). Said whatever was found, since setup does not look for it: it runs from wherever it was unpacked. Until W50 this
    /// place said "Toesig cannot be added to Firefox yet", which since W48 it can.
    /// </summary>
    public const string TorBrowser = "Toesig does not work in Tor Browser, which is built to keep what is done in it private, so the school's website rules do not apply in it and your child's teacher cannot see its tabs. The teacher is told this, so nobody is told this computer is covered when it is not.";

    /// <summary>
    /// What the browser step says under its lede, a paragraph at a time (W50-S9-AC1): which browsers Toesig can be added to, with those found
    /// on this computer and ready for Toesig's extension, or that none was found; any found and not reached, in the Mac's words; Tor Browser
    /// last, as the Mac says Safari last.
    /// </summary>
    public static IReadOnlyList<string> BrowserParagraphs(IReadOnlyList<BrowserCoverage> browsers)
    {
        ArgumentNullException.ThrowIfNull(browsers);
        string here = !browsers.Any(browser => browser.Supported) ? $" {NoneFound}" : FoundAndReady(browsers) is { } ready ? $" {ready}" : "";
        List<string> said = [CanBeAddedTo + here];
        if (NotAdded(browsers) is { } missed)
        {
            said.Add(missed);
        }

        said.Add(TorBrowser);
        return said;
    }

    // Names one after another, "A", "A or B", "A, B or C", with no serial comma, as the Mac's family lines list browsers.
    private static string Listed(string[] names, string conjunction) =>
        names.Length < 2 ? string.Concat(names) : $"{string.Join(", ", names[..^1])} {conjunction} {names[^1]}";

    public const string IndicatorTitle = "What your child will see";

    // The Mac's words (W18-S8-AC13, W35-S22-AC3): until W35-S22 this said "It is a preview now: nothing is being captured", which setup
    // cannot know, since it can be opened while the agent runs and a student is admitted; the Mac removed the same claim in W20.
    // Until W60-S5 a second sentence said that nothing is watched when the notice is not there, which a banner covered by another window
    // makes untrue (the owner's D318, ADR-0106).
    public const string IndicatorBody = "Whenever a teacher is watching, a notice like this stays on the screen.";

    /// <summary>The first line of the indicator's preview, in the Mac's words: what the picture is, never whether anything is being watched.</summary>
    public const string IndicatorPreviewMarker = "Preview. This is only what the notice will look like.";

    /// <summary>When the preview could not be drawn, so there is nothing for the parent to have seen, in the Mac's words.</summary>
    public const string IndicatorPreviewFailed = "Toesig could not show the notice on your screen, so there is nothing to look at yet. Press the button again. If it still does not appear, tell the school.";

    /// <summary>A close asked for while the school is being asked something, held until it has answered (W35-S22-AC7).</summary>
    public const string ClosingOnceAnswered = "Setup is waiting for the school to answer, and closes as soon as it has.";

    public const string SeenButton = "I have seen it";

    public const string SeeTheIndicator = "Please look at the bar at the top of the screen, then say you have seen it.";

    public const string DoneTitle = "Toesig is set up";

    /// <summary>The last page. Until W61-S12 it said that Toesig starts at a sign-in, which sent a family out of Windows and back.</summary>
    public const string DoneBody = "Toesig starts when you close this window, and by itself whenever you sign in to Windows. It captures nothing until your child's teacher admits this computer to a school session.";

    public const string StartAgain = "Your child's school no longer recognises this computer's enrolment. Please enter a code from the school again.";

    public const string Waiting = "One moment: Toesig is still waiting for the school's answer.";

    public const string ConsentNotOnRecord = "Your child's school no longer has consent recorded for this computer. If consent was withdrawn, please ask the school for a new code; otherwise read the notice again.";

    public const string StartupNotWritten = "Toesig could not set itself to start when you sign in. Please try again.";

    /// <summary>
    /// The browsers found and not reached, in the Mac's words (its browserPartial), named "A, B or C"; none when every one found was. Until W50
    /// it lacked the Mac's "so nobody is told this computer is covered when it is not" (W50-S9-AC1).
    /// </summary>
    public static string? NotAdded(IReadOnlyList<BrowserCoverage> browsers)
    {
        ArgumentNullException.ThrowIfNull(browsers);
        string[] missed = [.. browsers.Where(b => b.Supported && !b.Added).Select(b => b.Name)];
        return missed.Length == 0
            ? null
            : $"Toesig was not added to {Listed(missed, "or")}. Your child's teacher will be told which browsers are covered and which are not, so nobody is told this computer is covered when it is not. You can add it later.";
    }

    // Three sentences for the three ways a connection is not made secure, in the Mac's words (W35-S22-AC11, the Mac's W18-S7-AC2): each
    // sends the parent somewhere different, and none to their internet connection, which is working in all three. Until W35-S22 all three
    // were one sentence that blamed the computer's clock.

    /// <summary>The certificate did not validate, or could not be shown not revoked.</summary>
    public const string CertificateNotAccepted = "This computer reached the school's server but did not accept its certificate, so Toesig stopped. That usually means the certificate has expired, or was issued by someone this computer does not trust. This is not something you can fix. Please tell the school and show them this message.";

    /// <summary>The certificate validated and was not the school's server this copy of Toesig was set up for.</summary>
    public const string ServerNotRecognised = "This computer reached a server that is not the one this copy of Toesig was set up to talk to, so Toesig stopped. The school may have changed its server since this copy was made. This is not something you can fix. Please tell the school and show them this message.";

    /// <summary>The handshake failed below the agent's own check, which refused nothing.</summary>
    public const string ConnectionNotSetUp = "This computer reached the school's server but could not set up the connection Toesig needs, so Toesig stopped. Something between this computer and the server may be in the way, or Windows may have refused the connection. This is not something you can fix by waiting. Please tell the school and show them this message.";

    /// <summary>Said after one of the three while nothing is yet set up: before a code is redeemed, as the Mac says it.</summary>
    public const string NothingSetUpYet = "Nothing has been set up yet.";

    /// <summary>
    /// No answer within the wait, in the Mac's words (W35-S22-AC10, W54-S7-AC6, W55-S2-AC1): whether the server was reached is not known, so
    /// it says only that no answer has come. Told apart from a server that could not be reached, which is known and is about the connection.
    /// </summary>
    public const string ServerTimedOut = "The school's server has not answered in time. It may be busy, or this computer may not be able to reach it just now. Check that this computer is online, wait a few minutes and try again. If it keeps happening, tell the school.";

    /// <summary>After an enrolment that was not answered in time: the server may have taken the code before its answer was lost.</summary>
    public const string CodeMayBeUsed = "If the code is refused when you try again, it may have been used before the answer was lost: please ask the school for a new one.";

    /// <summary>
    /// The school's server took the code and named no school it belongs to, and setup was given none (W50-S8, D149): nothing was kept. It
    /// opens with the Mac's words for a setup that could not finish once its code was accepted (launchAgentFailed), and then, since the code
    /// is used and only the school can put this right, sends the parent to the school with the message, never to try the code again.
    /// </summary>
    public const string NoSchool = "Your code was accepted, but Toesig could not finish installing itself on this computer, so it is not running yet. The school's server did not say which school the code is for. This is not something you can fix. Please tell the school and show them this message. The code has been used, so the school will need to give you a new one.";

    /// <summary>The sentence for a call to the server that did not go as it should.</summary>
    public static string ForAnswer(DeviceAnswer answer) => answer switch
    {
        DeviceAnswer.Unknown => "Your child's school does not recognise this computer's enrolment. Press Begin to check again; if it still does not, you will be asked for a new code from the school.",
        DeviceAnswer.NoCredential => StartAgain,
        DeviceAnswer.SchoolNotReady => "Your child's school has not finished setting up its part of the notice yet. Please try again later, or ask the school.",
        DeviceAnswer.Stale => DisclosureChanged,
        DeviceAnswer.Withdrawn => "Consent for this computer was withdrawn, so it cannot be set up again with this enrolment. Please ask your child's school for a new code.",
        DeviceAnswer.CertificateRefused => CertificateNotAccepted,
        DeviceAnswer.ServerNotRecognised => ServerNotRecognised,
        DeviceAnswer.ConnectionNotSetUp => ConnectionNotSetUp,
        DeviceAnswer.TimedOut => ServerTimedOut,
        DeviceAnswer.Unreachable => "Toesig could not reach your child's school. Please check the internet connection, then try again.",
        _ => "Something went wrong talking to your child's school. Please try again.",
    };

    /// <summary>The sentence for an enrolment that did not go through.</summary>
    public static string ForEnrolment(EnrolmentResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            EnrolmentOutcome.CodeNotValid => "That is not an enrolment code. It is eight letters and numbers, as the school gave it.",
            EnrolmentOutcome.NotAccepted => "That code was not accepted. It may have been used already or have expired: please ask the school for a new one.",
            EnrolmentOutcome.TooManyTries => "Too many tries. Please wait a few minutes, then try again.",
            EnrolmentOutcome.Refused => result.Reason switch
            {
                "machine_already_enrolled" => "This computer is already enrolled with your child's school.",
                "student_has_computer" => "Your child already has a computer enrolled with the school. Please ask the school to release it first.",
                "code_predates_withdrawal" => "That code was issued before consent was withdrawn. Please ask the school for a new one.",
                // The Mac's words (W33-S4, W35-S22-AC4): it is the computer's own student, at the same school, who must be released; until
                // W35-S22 this named "another school", which sent the parent to the wrong place.
                "computer_still_supervised" => "This computer is still being supervised for the student it was set up for. The school has to release that student first, and then this code will work. Please ask the school.",
                "code_for_another_school" => CodeForAnotherSchool,
                _ => "The school's server did not accept this computer. Please ask the school.",
            },
            EnrolmentOutcome.SchoolNotFound => SchoolNotFound,
            EnrolmentOutcome.ServerNotProven => ServerNotProven,
            EnrolmentOutcome.CardNotInTime => $"{ServerTimedOut} {CodeNotSent}",
            // A code not yet redeemed: nothing is set up, and the Mac says so.
            EnrolmentOutcome.CertificateRefused => $"{CertificateNotAccepted} {NothingSetUpYet}",
            EnrolmentOutcome.ServerNotRecognised => $"{ServerNotRecognised} {NothingSetUpYet}",
            EnrolmentOutcome.ConnectionNotSetUp => $"{ConnectionNotSetUp} {NothingSetUpYet}",
            // Never "nothing has been set up yet": the server may have taken the code before its answer was lost (the senior review of
            // W35's fifty-first milestone, M3).
            EnrolmentOutcome.TimedOut => $"{ServerTimedOut} {CodeMayBeUsed}",
            EnrolmentOutcome.Unreachable => ForAnswer(DeviceAnswer.Unreachable),
            EnrolmentOutcome.NoIdentity => "Toesig could not read this computer's identity, so the code was not sent. Please ask the school.",
            EnrolmentOutcome.NotKept => "The school enrolled this computer, but Toesig could not keep its enrolment. Please ask the school for a new code.",
            EnrolmentOutcome.NoSchool => NoSchool,
            _ => ForAnswer(DeviceAnswer.Failed),
        };
    }
}
