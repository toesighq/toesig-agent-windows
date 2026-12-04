using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// Exam mode as the agent builds it (W35-S11): the controller with the exam notice drawn as the Mac's (ADR-0091) and the camera, when
/// one is given (ADR-0092), told when the camera stops itself so the notice is drawn again saying it is off. The microphone and the
/// question asking the student what they allow are not built yet, and each says so; a test may give a question of its own. The agent and
/// its tests both make it here, so the tests drive the wiring the agent runs (the senior review of W35-S11).
/// </summary>
public static class WindowsExamMode
{
    /// <summary>The controller, the notice it draws and the camera it opens, which the agent disposes of when it ends.</summary>
    /// <param name="ui">The interface thread the notice is drawn on.</param>
    /// <param name="theme">The school's branding, read at each use.</param>
    /// <param name="privacy">Windows' own camera and microphone settings, read at each exam.</param>
    /// <param name="camera">Makes the camera, given what the notice allows; none when there is no camera.</param>
    /// <param name="ask">The question asking the student what they allow; none, as in the agent until it is built, and the grant is unavailable.</param>
    public static (ExamController Controller, WindowsExamNotice Notice, ExamCamera? Camera) Make(InterfaceThread ui, Func<ThemeTokens?> theme, Func<(PrivacyState Camera, PrivacyState Microphone)> privacy, Func<Func<NoticeSight>, ExamCamera>? camera = null, IExamAsk? ask = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var none = new NotYetBuilt();
        var notice = new WindowsExamNotice(ui, theme);

        // The camera's own gate (ADR-0092 decision 4): to open, or to send a picture, the notice on the screen, seen and saying the camera
        // is on; while it is drawn but not seen, nothing goes and the camera waits; taken away, or saying the camera is off, the camera stops.
        ExamController? controller = null;
        ExamCamera? made = camera?.Invoke(() => controller is { SaysCameraOn: true } ? notice.Sight() : NoticeSight.Gone);
        controller = new ExamController(notice, (IExamDevice?)made ?? none, none, ask ?? none, privacy, () => theme()?.DisplayName);
        if (made is not null)
        {
            made.StoppedOnItsOwn += controller.CameraStopped;
        }

        return (controller, notice, made);
    }

    /// <summary>
    /// The camera of an agent's session: its pictures framed under the membership the session holds and handed to the session, as this
    /// computer's device. The agent and its tests make it here with their own camera, so they share everything else.
    /// </summary>
    public static Func<Func<NoticeSight>, ExamCamera> SessionCamera(ICameraSource source, Func<AgentSession?> session, RelayConnection connection, TimeProvider time, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(connection);
        return notice => new ExamCamera(source, notice, () => session()?.Held, session, connection.Tenant, () => connection.Device, time, log);
    }
}
