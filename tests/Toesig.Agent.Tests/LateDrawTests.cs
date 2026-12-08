using System.Drawing;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S22-AC10) A show that timed out is never drawn after a later clear (W28-S2-AC2): every surface does its work on the one
/// interface thread in the order it was asked, so a show still waiting when the agent gave up on it runs before the clear asked after it,
/// and the surface ends cleared. Shown for the indicator, the exam's notice and the chat panel together, the thread held as a stuck one
/// would be while each is shown and then cleared.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class LateDrawTests
{
    private static readonly ThemeTokens _ridge = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);

    public static void Run(Harness h)
    {
        h.Section("a show that timed out on a stuck interface never draws after the clear asked after it: the indicator, the exam's notice and the chat panel each end cleared (W35-S22-AC10, as W28-S2-AC2)");

        using var ui = new InterfaceThread();
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        using var indicator = new WindowsIndicator(ui);
        using var notice = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => 100), () => area);
        using var panel = new WindowsChatPanel(ui, _ => true);
        ChatEntry[] said = [new("m1", ChatAuthor.Teacher, "Ms Dube", "Open page 4", false, true)];

        // The thread held for longer than the agent waits on it, so each show and each clear below gives up waiting, and each is left in
        // the thread's queue in the order it was asked: the shows first, then the clears.
        Task held = Task.Run(() =>
        {
            try
            {
                ui.Run(() => Thread.Sleep(InterfaceThread.Patience + TimeSpan.FromSeconds(1.5)));
            }
            catch (TimeoutException)
            {
                // The hold's own call gave up waiting, as it should; the thread is free once the sleep ends.
            }
        });
        Thread.Sleep(300);
        var asked = new List<Task>();
        void Ask(Action work)
        {
            asked.Add(Task.Run(() =>
            {
                try
                {
                    work();
                }
                catch (Exception problem) when (problem is IndicatorException or ChatSurfaceException)
                {
                    // Gave up waiting, as the agent does, saying the surface may or may not be on the screen.
                }
            }));
            Thread.Sleep(150);
        }

        Ask(() => indicator.Show(new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9 Mathematics", "Ms Dube is watching")));
        Ask(() => _ = notice.Show("Your camera is on for this exam."));
        Ask(() => _ = panel.Present(said, null, false));
        Ask(indicator.Clear);
        Ask(() => _ = notice.Clear());
        Ask(panel.Hide);
        Task.WaitAll([held, .. asked], TimeSpan.FromSeconds(30));
        h.Expect(Eventually.Reaches(() => ui.Run(() => 1), 1, TimeSpan.FromSeconds(10)), "the interface answers again once it is free");
        h.Expect(!indicator.IsShowing, "the indicator, shown and then cleared while the interface was stuck, ends cleared: the late show never drew over the clear");
        h.Expect(!notice.IsShowing, "and so does the exam's notice");
        h.Expect(!panel.IsShowing, "and so does the chat panel");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }
}
