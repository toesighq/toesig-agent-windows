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

    public const string DisclosureTitle = "What Toesig will do on this computer";

    public const string DisclosureBody = "Please read this. You are agreeing on behalf of your child, and as the owner of this computer.";

    public const string NameLabel = "Your name";

    public const string RelationshipLabel = "Your relationship to the student";

    public const string AcceptButton = "I have read this and I agree";

    public const string ScrollToEnd = "Scroll to the end of the notice to continue.";

    public const string NoticeNotShown = "The school's notice could not be shown, so nothing was accepted. Please try again.";

    public const string NameAndRelationship = "Please give your name and your relationship to the student.";

    public const string DisclosureChanged = "The school's notice has changed since you opened it. Please read it again.";

    public const string BrowsersTitle = "Add Toesig to the browsers on this computer";

    public const string BrowsersBody = "Toesig applies the school's website rules inside each browser it is added to, and it cannot see the browsers it is not in. Add it to Microsoft Edge and Google Chrome.";

    /// <summary>Firefox, which the extension cannot yet be added to on Windows, said as plainly as the Mac says Safari.</summary>
    public const string Firefox = "Toesig cannot be added to Firefox yet, so the school's website rules do not apply in it and your child's teacher cannot see its tabs. The teacher is told this, so nobody is told this computer is covered when it is not.";

    public const string IndicatorTitle = "What your child will see";

    public const string IndicatorBody = "While a school session is supervised, this bar is shown at the top of the screen, naming the room and the school. It is a preview now: nothing is being captured.";

    public const string SeenButton = "I have seen it";

    public const string SeeTheIndicator = "Please look at the bar at the top of the screen, then say you have seen it.";

    public const string DoneTitle = "Toesig is set up";

    public const string DoneBody = "Toesig will start when you sign in to Windows. It captures nothing until your child's teacher admits this computer to a school session.";

    public const string StartAgain = "Your child's school no longer recognises this computer's enrolment. Please enter a code from the school again.";

    public const string Waiting = "One moment: Toesig is still waiting for the school's answer.";

    public const string ConsentNotOnRecord = "Your child's school no longer has consent recorded for this computer. If consent was withdrawn, please ask the school for a new code; otherwise read the notice again.";

    public const string StartupNotWritten = "Toesig could not set itself to start when you sign in. Please try again.";

    /// <summary>The browsers that were not reached, said as the Mac says them; none when every supported browser was.</summary>
    public static string? NotAdded(IReadOnlyList<BrowserCoverage> browsers)
    {
        ArgumentNullException.ThrowIfNull(browsers);
        string[] missed = [.. browsers.Where(b => b.Supported && !b.Added).Select(b => b.Name)];
        return missed.Length == 0
            ? null
            : $"Toesig was not added to {string.Join(" or ", missed)}. Your child's teacher will be told which browsers are covered and which are not. You can add it later.";
    }

    /// <summary>The sentence for a call to the server that did not go as it should.</summary>
    public static string ForAnswer(DeviceAnswer answer) => answer switch
    {
        DeviceAnswer.Unknown => "Your child's school does not recognise this computer's enrolment. Press Begin to check again; if it still does not, you will be asked for a new code from the school.",
        DeviceAnswer.NoCredential => StartAgain,
        DeviceAnswer.SchoolNotReady => "Your child's school has not finished setting up its part of the notice yet. Please try again later, or ask the school.",
        DeviceAnswer.Stale => DisclosureChanged,
        DeviceAnswer.Withdrawn => "Consent for this computer was withdrawn, so it cannot be set up again with this enrolment. Please ask your child's school for a new code.",
        DeviceAnswer.CertificateRefused => "Toesig could not confirm it was talking to your child's school, so it stopped. Please check this computer's date and time, then try again.",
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
                "computer_still_supervised" => "This computer is still supervised by another school. Please ask that school to release it first.",
                _ => "The school's server did not accept this computer. Please ask the school.",
            },
            EnrolmentOutcome.CertificateRefused => ForAnswer(DeviceAnswer.CertificateRefused),
            EnrolmentOutcome.Unreachable => ForAnswer(DeviceAnswer.Unreachable),
            EnrolmentOutcome.NoIdentity => "Toesig could not read this computer's identity, so the code was not sent. Please ask the school.",
            EnrolmentOutcome.NotKept => "The school enrolled this computer, but Toesig could not keep its enrolment. Please ask the school for a new code.",
            _ => ForAnswer(DeviceAnswer.Failed),
        };
    }
}
