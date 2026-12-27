namespace Toesig.Agent.Core.Exam;

/// <summary>A grant's state for the camera or the microphone, as the protocol's examGrant names them.</summary>
public enum GrantState
{
    NotRequested,
    Requested,
    Granted,
    Refused,
    Revoked,
    Unavailable,
}

/// <summary>What the student and the computer allowed for one exam: the camera's state and the microphone's, and why when not granted.</summary>
public sealed record ExamGrant(GrantState Camera, GrantState Mic, string? Detail = null)
{
    /// <summary>The wire's name for a state.</summary>
    public static string Wire(GrantState state) => state switch
    {
        GrantState.NotRequested => "NOT_REQUESTED",
        GrantState.Requested => "REQUESTED",
        GrantState.Granted => "GRANTED",
        GrantState.Refused => "REFUSED",
        GrantState.Revoked => "REVOKED",
        _ => "UNAVAILABLE",
    };
}

/// <summary>What the exam notice says is allowed (D117): the camera and the microphone, each on or off for this exam.</summary>
public enum ExamAllowance
{
    CameraAndMic,
    CameraOnly,
    MicOnly,
    Neither,
}

/// <summary>
/// The exam notice's words (W35-S11-AC1, D117, as the macOS agent's StudentExamCopy): one sentence for what the grant allowed, never
/// for whether anyone is listening now, after the school's name; and what the family is told when the computer will not allow a device.
/// </summary>
public static class StudentExamCopy
{
    /// <summary>The allowance a grant gives.</summary>
    public static ExamAllowance Allowance(ExamGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        bool camera = grant.Camera == GrantState.Granted, mic = grant.Mic == GrantState.Granted;
        return (camera, mic) switch
        {
            (true, true) => ExamAllowance.CameraAndMic,
            (true, false) => ExamAllowance.CameraOnly,
            (false, true) => ExamAllowance.MicOnly,
            _ => ExamAllowance.Neither,
        };
    }

    /// <summary>The same allowance with the camera off, as when it was granted but would not open.</summary>
    public static ExamAllowance WithoutCamera(ExamAllowance allowance) => allowance switch
    {
        ExamAllowance.CameraAndMic => ExamAllowance.MicOnly,
        ExamAllowance.CameraOnly => ExamAllowance.Neither,
        _ => allowance,
    };

    /// <summary>Whether <paramref name="allowance"/> says the camera is on.</summary>
    public static bool HasCamera(ExamAllowance allowance) => allowance is ExamAllowance.CameraAndMic or ExamAllowance.CameraOnly;

    /// <summary>Whether <paramref name="allowance"/> says a teacher can listen.</summary>
    public static bool HasMicrophone(ExamAllowance allowance) => allowance is ExamAllowance.CameraAndMic or ExamAllowance.MicOnly;

    /// <summary>D117's sentences, one for each allowance.</summary>
    public static string Sentence(ExamAllowance allowance) => allowance switch
    {
        ExamAllowance.CameraAndMic => "your camera is on for this exam, and your teacher can listen at any time",
        ExamAllowance.CameraOnly => "your camera is on for this exam, and your microphone is off",
        ExamAllowance.MicOnly => "your camera is off for this exam, and your teacher can listen at any time",
        _ => "this exam is running, and your camera and microphone are off",
    };

    /// <summary>
    /// The notice's line: the school's name and the sentence, or, when the school's branding is not kept, the banner's words for that and the
    /// sentence, as the Mac's notice says it: a blank or generic-looking notice would look deliberate.
    /// </summary>
    public static string Notice(string? school, ExamAllowance allowance) =>
        string.IsNullOrWhiteSpace(school) ? $"{Surfaces.IndicatorContent.BrandingUnavailable} - {Sentence(allowance)}" : $"{school.Trim()}: {Sentence(allowance)}";

    /// <summary>What the student is told when this computer will not allow the camera (the Mac's words).</summary>
    public const string CameraBlocked = "This computer would not allow the camera. Your teacher has been told, and you can ask them what to do next.";

    /// <summary>What the student is told when this computer will not allow the microphone.</summary>
    public const string MicrophoneBlocked = "This computer would not allow the microphone. Your teacher has been told, and you can ask them what to do next.";
}

/// <summary>
/// The question asking the student what they allow, on Windows (ADR-0094, the builder's words for the owner to confirm): the Mac's grant
/// screen (StudentExamCopy's grant sentences) with the microphone taken out, since this agent has none to open; the day it has, the Mac's
/// words replace these unchanged. Each sentence is shown, not summarised, and saying no is offered as the real choice it is.
/// </summary>
public static class ExamQuestionCopy
{
    public const string Title = "Your teacher needs your camera for this exam";

    public const string Scope = "Installing Toesig let your school see your screen. Your camera is separate, and it is only used during an exam you have been started into.";

    public const string OneSession = "This applies to this exam only. You will be asked again for the next one.";

    public const string ScanReach = "Before the paper opens you will be asked to move your camera around your workspace. Your teacher watches this live, and it shows your room and may show people in it.";

    public const string Recording = "Your exam is watched live and is not recorded by default. If your teacher sees something they want to keep, they can save the last few minutes.";

    public const string RefusalIsAllowed = "You can say no. Your teacher will be told, and you can talk to them about it.";

    public const string BlockedByComputer = "This computer would not allow the camera. Your teacher has been told, and you can ask them what to do next.";

    public const string AllowButton = "Allow camera";

    public const string RefuseButton = "Not now";

    public const string BlockedButton = "OK";

    /// <summary>The grant's word for the microphone this agent does not have.</summary>
    public const string MicrophoneNotBuilt = "the microphone is not built into this Windows agent yet";

    /// <summary>The question's sentences in the Mac's order: the scan said before it happens when the exam asks for one, and, where Windows
    /// refuses the camera, the sentence saying the computer would not allow it, then which of Windows' settings refuses it and where it is
    /// turned on (<paramref name="explained"/>, PrivacySettings' words: W35-S11-AC3's explanation to the family).</summary>
    public static IReadOnlyList<string> Clauses(bool scanRequired, bool blocked, string? explained = null)
    {
        var clauses = new List<string> { Scope, OneSession };
        if (scanRequired)
        {
            clauses.Add(ScanReach);
        }

        clauses.Add(Recording);
        clauses.Add(RefusalIsAllowed);
        if (blocked)
        {
            clauses.Add(BlockedByComputer);
            if (explained is not null)
            {
                clauses.Add(explained);
            }
        }

        return clauses;
    }
}

