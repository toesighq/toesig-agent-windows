using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// Exam mode as the agent builds it (W35-S11): the controller with the exam notice drawn as the Mac's (ADR-0091). With it go the camera when
/// one is given (ADR-0092), told when it stops itself so the notice is drawn again saying it is off and the relay is told why (ADR-0093,
/// through the session that holds the controller), and the question asking the student what
/// they allow when one is given (ADR-0094; the agent gives WindowsExamQuestion, a test may give its own), and the microphone a teacher may
/// listen through when one is given (W57), told when it stops itself. The agent and its tests both make it here, so the tests drive the
/// wiring the agent runs (the senior review of W35-S11).
/// </summary>
public static class WindowsExamMode
{
    /// <summary>The controller, the notice it draws and the camera it opens, which the agent disposes of when it ends.</summary>
    /// <param name="ui">The interface thread the notice is drawn on.</param>
    /// <param name="theme">The school's branding, read at each use.</param>
    /// <param name="privacy">Windows' own camera and microphone settings, read at each exam.</param>
    /// <param name="camera">Makes the camera, given what the notice allows; none when there is no camera.</param>
    /// <param name="ask">The question asking the student what they allow; none, and the grant is the computer's, unavailable.</param>
    /// <param name="log">The agent's log, for a question that could not be taken down.</param>
    /// <param name="microphone">Makes the microphone, given what the notice allows; none when there is none to open. The one who gives it
    /// disposes of it.</param>
    /// <param name="answers">Where the child's answer is kept for the exam it was given in; none, and an agent that starts again asks as for
    /// a new exam, whatever the server says was answered (D322).</param>
    public static (ExamController Controller, WindowsExamNotice Notice, ExamCamera? Camera) Make(InterfaceThread ui, Func<ThemeTokens?> theme, Func<(PrivacyState Camera, PrivacyState Microphone)> privacy, Func<Func<NoticeSight>, ExamCamera>? camera = null, IExamAsk? ask = null, Action<string>? log = null, Func<Func<NoticeSight>, ExamMicrophone>? microphone = null, ExamAnswers? answers = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var none = new NotYetBuilt();
        var notice = new WindowsExamNotice(ui, theme);

        // The camera's own gate (ADR-0092 decision 4): to open, or to send a picture, the notice on the screen, seen and saying the camera
        // is on; while it is drawn but not seen, nothing goes and the camera waits; taken away, or saying the camera is off, the camera stops.
        ExamController? controller = null;
        ExamCamera? made = camera?.Invoke(() => controller is { SaysCameraOn: true } ? notice.Sight() : NoticeSight.Gone);

        // The microphone's gate likewise (W57-S3-AC1): the notice on the screen, seen and saying that a teacher can listen.
        ExamMicrophone? hears = microphone?.Invoke(() => controller is { SaysMayListen: true } ? notice.Sight() : NoticeSight.Gone);
        controller = new ExamController(notice, (IExamDevice?)made ?? none, (IExamMicrophone?)hears ?? none, ask ?? none, privacy, () => theme()?.DisplayName, log, answers);
        if (made is not null)
        {
            made.StoppedOnItsOwn += controller.CameraStopped;
        }

        if (hears is not null)
        {
            hears.StoppedOnItsOwn += controller.MicrophoneStopped;
            hears.Heard += controller.MicrophoneHeard;
        }

        return (controller, notice, made);
    }

    /// <summary>
    /// The camera of an agent's session: its pictures framed under the membership the session holds and handed to the session, as this
    /// computer's device, and none taken or sent while <paramref name="screenLock"/> says the screen is locked (W50-S7-AC1, D168). The
    /// agent and its tests make it here with their own camera, so they share everything else.
    /// </summary>
    public static Func<Func<NoticeSight>, ExamCamera> SessionCamera(ICameraSource source, Func<AgentSession?> session, RelayConnection connection, TimeProvider time, Action<string> log, Core.Capture.IScreenLock? screenLock = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(connection);
        return notice => new ExamCamera(source, notice, () => session()?.Held, session, connection.Tenant, () => connection.Device, time, log, screenLock);
    }

    /// <summary>
    /// The microphone of an agent's session (W57-S3): what it hears framed as sound under the membership the session holds and handed to the
    /// session, as this computer's device. The agent and its tests make it here with their own source, so they share everything else.
    /// </summary>
    public static Func<Func<NoticeSight>, ExamMicrophone> SessionMicrophone(Func<IMicrophoneSource> source, SoundEncoderMaker encoder, Func<PrivacyState> privacy, Func<AgentSession?> session, RelayConnection connection, TimeProvider time, Action<string> log, Core.Capture.IScreenLock? screenLock = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(connection);
        return notice => new ExamMicrophone(source, encoder, notice, () => session()?.Held, session, connection.Tenant, () => connection.Device, privacy, time, log, screenLock);
    }

    /// <summary>How many cameras this computer lists through Media Foundation, opening none, or why they cannot be listed: what the agent's
    /// question asks before the child is asked (ADR-0094 decision 2).</summary>
    public static readonly CameraLister CameraList = CountOf(Core.Exam.Windows.MediaFoundationCamera.Cameras);

    /// <summary>How many microphones this computer lists, opening none, or why they cannot be listed (W57-S1-AC1).</summary>
    public static readonly MicrophoneLister MicrophoneList = Core.Exam.Windows.ThisComputersMicrophone.Count;

    /// <summary>A list of cameras' names counted, and the reason one cannot be given passed on, for the question to give the proctor.</summary>
    internal static CameraLister CountOf(CameraNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return (out string? why) => names(out why)?.Count;
    }
}

/// <summary>
/// Looks every five seconds at whether this computer still has a microphone, while an exam whose student allowed one is held and it is not
/// open (W60-S5-AC5, O33): a headset pulled out left the notice and the icon saying that a teacher can listen. It counts Windows' list and
/// opens nothing. A list that cannot be read changes nothing, since it says nothing about the microphone.
/// </summary>
public sealed class MicrophoneWatch : IDisposable
{
    /// <summary>How often it looks.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);

    private readonly ExamController _exam;
    private readonly MicrophoneLister _microphones;
    private readonly ITimer _timer;
    private int _looking;

    public MicrophoneWatch(ExamController exam, MicrophoneLister microphones, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _exam = exam ?? throw new ArgumentNullException(nameof(exam));
        _microphones = microphones ?? throw new ArgumentNullException(nameof(microphones));
        _timer = time.CreateTimer(_ => Look(), null, Every, Every);
    }

    public void Dispose() => _timer.Dispose();

    // One look at a time: a driver slow to answer is never asked again beside itself.
    private void Look()
    {
        if (Interlocked.Exchange(ref _looking, 1) == 1)
        {
            return;
        }

        try
        {
            if (_exam.MicrophoneMatters && _microphones(out _) is { } listed)
            {
                _exam.MicrophoneListed(listed > 0);
            }
        }
#pragma warning disable CA1031 // A list or a notice that fails in a way nobody foresaw is looked at again in five seconds, and never ends the agent from a timer's thread.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Looked at again at the next turn.
        }
        finally
        {
            Volatile.Write(ref _looking, 0);
        }
    }
}

/// <summary>The names of the cameras Windows lists, opening none; null, with why, when they cannot be listed.</summary>
public delegate IReadOnlyList<string>? CameraNames(out string? why);
