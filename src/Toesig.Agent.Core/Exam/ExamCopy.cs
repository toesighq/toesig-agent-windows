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

/// <summary>
/// What the student and the computer allowed for one exam: the camera's state and the microphone's, and why for each one not granted. The
/// two reasons are kept apart (W57-S1): the camera's failed start gives the camera's alone.
/// </summary>
public sealed record ExamGrant(GrantState Camera, GrantState Mic, string? CameraDetail = null, string? MicDetail = null)
{
    /// <summary>
    /// The one reason the wire has room for: the camera's first, since the teacher's page shows it as the camera's, then the microphone's,
    /// and one given for both said once. The wire holds it to the schema's length.
    /// </summary>
    public string? Detail => string.Join("; ", new[] { CameraDetail, MicDetail }.OfType<string>().Distinct(StringComparer.Ordinal)) is { Length: > 0 } both ? both : null;

    /// <summary>One reason for both devices.</summary>
    public static ExamGrant Neither(GrantState state, string why) => new(state, state, why, why);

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

    /// <summary>The same allowance with nobody able to listen, as when the microphone the student allowed has gone (W60-S5-AC5, O33).</summary>
    public static ExamAllowance WithoutMicrophone(ExamAllowance allowance) => allowance switch
    {
        ExamAllowance.CameraAndMic => ExamAllowance.CameraOnly,
        ExamAllowance.MicOnly => ExamAllowance.Neither,
        _ => allowance,
    };

    /// <summary>The same allowance with the microphone there again.</summary>
    public static ExamAllowance WithMicrophone(ExamAllowance allowance) => HasCamera(allowance) ? ExamAllowance.CameraAndMic : ExamAllowance.MicOnly;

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

/// <summary>What a computer has of a device an exam uses, found out before a child is asked about it and opening nothing (W57-S1-AC1).</summary>
public enum ExamDevice
{
    /// <summary>There is one, Windows' settings allow it and, for a microphone, this Windows can make its sound.</summary>
    Usable,

    /// <summary>There is one, and Windows' own privacy settings refuse it to this agent.</summary>
    RefusedByWindows,

    /// <summary>There is none, or none that could be used if the child said yes.</summary>
    None,
}

/// <summary>One question as it is shown: its title, its sentences, the button that allows (none when there is nothing to allow) and the other.</summary>
/// <param name="Title">The title, which Narrator reads as the window's name.</param>
/// <param name="Sentences">Every sentence, in order, each a paragraph.</param>
/// <param name="Allow">The button that allows, or null when Windows refuses what would be asked about and there is nothing to allow.</param>
/// <param name="Refuse">The button that refuses, or closes the window when there is nothing to allow.</param>
/// <param name="Camera">Whether a yes allows the camera.</param>
/// <param name="Microphone">Whether a yes allows the microphone.</param>
public sealed record ExamQuestionWords(string Title, IReadOnlyList<string> Sentences, string? Allow, string Refuse, bool Camera, bool Microphone);

/// <summary>
/// The question asking the student what they allow, on Windows (ADR-0094, W57's D293 and D294): the Mac's grant screen word for word where
/// the computer has a camera and a microphone (StudentExamCopy's grant sentences), the same with the microphone taken out where it has only
/// a camera, and in the builder's words, for the owner to confirm, where it has only a microphone. Each sentence is shown, not summarised,
/// and saying no is offered as the real choice it is. A child is never asked about something the computer cannot do.
/// </summary>
public static class ExamQuestionCopy
{
    /// <summary>The title where the question is about the camera alone.</summary>
    public const string Title = "Your teacher needs your camera for this exam";

    public const string BothTitle = "Your teacher needs your camera and microphone for this exam";

    public const string MicrophoneTitle = "Your teacher needs your microphone for this exam";

    public const string Scope = "Installing Toesig let your school see your screen. Your camera is separate, and it is only used during an exam you have been started into.";

    public const string BothScope = "Installing Toesig let your school see your screen. Your camera and microphone are separate, and they are only used during an exam you have been started into.";

    public const string MicrophoneScope = "Installing Toesig let your school see your screen. Your microphone is separate, and it is only used during an exam you have been started into.";

    public const string OneSession = "This applies to this exam only. You will be asked again for the next one.";

    /// <summary>What a microphone hears, where there is a camera as well: the room and not the desk (ADR-0028, W9-S5-AC10).</summary>
    public const string BothReach = "Your teacher can hear the room you are in, including people the camera cannot see and conversations elsewhere in your home.";

    /// <summary>The same where there is no camera: nobody is seen at all.</summary>
    public const string MicrophoneReach = "Your teacher can hear the room you are in, including people they cannot see and conversations elsewhere in your home.";

    public const string ScanReach = "Before the paper opens you will be asked to move your camera around your workspace. Your teacher watches this live, and it shows your room and may show people in it.";

    public const string Recording = "Your exam is watched live and is not recorded by default. If your teacher sees something they want to keep, they can save the last few minutes.";

    public const string RefusalIsAllowed = "You can say no. Your teacher will be told, and you can talk to them about it.";

    public const string AllowButton = "Allow camera";

    public const string BothAllowButton = "Allow camera and microphone";

    public const string MicrophoneAllowButton = "Allow microphone";

    public const string RefuseButton = "Not now";

    public const string BlockedButton = "OK";

    /// <summary>
    /// The question for what this computer has, or null when nobody is asked because it has neither device. Where Windows refuses the
    /// camera nothing is asked and the child reads that, as on the Mac; where it refuses the microphone the question is about the camera
    /// alone, or, with no camera, nothing is asked. A refusal by Windows is always said with which of its settings it is and where it is
    /// turned on (<paramref name="cameraRefused"/> and <paramref name="microphoneRefused"/>, PrivacySettings' words: W35-S11-AC3).
    /// </summary>
    public static ExamQuestionWords? For(ExamDevice camera, ExamDevice microphone, bool scanRequired, string? cameraRefused = null, string? microphoneRefused = null)
    {
        IEnumerable<string> scan = scanRequired && camera != ExamDevice.None ? [ScanReach] : [];
        IEnumerable<string> cameraAlone = [Scope, OneSession, .. scan, Recording, RefusalIsAllowed];
        IEnumerable<string> microphoneAlone = [MicrophoneScope, OneSession, MicrophoneReach, Recording, RefusalIsAllowed];
        return (camera, microphone) switch
        {
            (ExamDevice.Usable, ExamDevice.Usable) => new(BothTitle, [BothScope, OneSession, BothReach, .. scan, Recording, RefusalIsAllowed], BothAllowButton, RefuseButton, true, true),
            (ExamDevice.Usable, ExamDevice.RefusedByWindows) => new(Title, [.. cameraAlone, StudentExamCopy.MicrophoneBlocked, .. Said(microphoneRefused)], AllowButton, RefuseButton, true, false),
            (ExamDevice.Usable, _) => new(Title, [.. cameraAlone], AllowButton, RefuseButton, true, false),
            (ExamDevice.RefusedByWindows, _) => new(Title, [.. cameraAlone, StudentExamCopy.CameraBlocked, .. Said(cameraRefused)], null, BlockedButton, false, false),
            (_, ExamDevice.Usable) => new(MicrophoneTitle, [.. microphoneAlone], MicrophoneAllowButton, RefuseButton, false, true),
            (_, ExamDevice.RefusedByWindows) => new(MicrophoneTitle, [.. microphoneAlone, StudentExamCopy.MicrophoneBlocked, .. Said(microphoneRefused)], null, BlockedButton, false, false),
            _ => null,
        };
    }

    private static string[] Said(string? words) => words is null ? [] : [words];
}

/// <summary>Why the exam's grant says a camera is unavailable, for the proctor and the trail; the microphone's are MicrophoneCopy's.</summary>
public static class CameraCopy
{
    public const string None = "this computer has no camera";
    public const string Refused = "Windows' privacy settings refuse the camera to this agent";

    /// <summary>The computer had none when the child was asked, by the agent's own record of that exam.</summary>
    public const string NoneThen = "this computer had no camera when the student was asked";

    public static string NotListed(string? why) => $"this computer's cameras could not be listed: {why ?? "no reason was given"}";
}
