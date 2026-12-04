using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// Exam mode as the agent builds it (W35-S11): the controller with the exam notice drawn as the Mac's (ADR-0091) and, until they are built,
/// no camera, microphone or question asking the student what they allow, each saying so. The agent and its tests both make it here, so the
/// tests drive the wiring the agent runs (the senior review of W35-S11).
/// </summary>
public static class WindowsExamMode
{
    /// <summary>The controller, and the notice it draws, which the agent disposes of when it ends.</summary>
    public static (ExamController Controller, WindowsExamNotice Notice) Make(InterfaceThread ui, Func<ThemeTokens?> theme, Func<(PrivacyState Camera, PrivacyState Microphone)> privacy)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var none = new NotYetBuilt();
        var notice = new WindowsExamNotice(ui, theme);
        return (new ExamController(notice, none, none, none, privacy, () => theme()?.DisplayName), notice);
    }
}
