using System.Drawing;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S22-AC1) What a consent withdrawal shows the household on Windows (W12-S7-AC3): the server's headline and body, then Windows' own
/// steps for removing Toesig in place of the server's for a Mac, with one button; above other windows without taking the keyboard, told to
/// Narrator, staying until closed, and laid out whole however large the text. On the real window on this computer's screen.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WithdrawalNoticeTests
{
    private static readonly ThemeTokens _ridge = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);
    private const string Headline = "Supervision has stopped on this computer";
    private static readonly string[] _body = ["Example School has recorded that consent to supervise this computer was withdrawn. Toesig has stopped watching the screen and will not start again."];

    public static void Run(Harness h)
    {
        Words(h);
        BrowserStep(h);
        Window(h);
        Sizes(h);
    }

    private static void Words(Harness h)
    {
        h.Section("the withdrawal's words: the server's headline and body as it wrote them, and Windows' own steps for removing Toesig, never a Mac's (W35-S22-AC1)");

        (string headline, IReadOnlyList<string> body) = WithdrawalCopy.FromServer("Supervision has stopped\u200B on this computer\u202E", "One paragraph.\n\nAnother, with a\u0007 bell.");
        h.Equal(headline, "Supervision has stopped on this computer", "the headline one plain line, its invisible and direction characters taken out");
        h.Expect(body.SequenceEqual(["One paragraph.", "Another, with a bell."]), "the body's paragraphs kept, their control characters taken out");
        h.Equal(WithdrawalCopy.FromServer("\u200B\u202E", null).Headline, WithdrawalCopy.Headline, "a headline with nothing left once cleaned is the protocol's own");
        h.Expect(WithdrawalCopy.HowToRemove.Contains("Settings", StringComparison.Ordinal) && WithdrawalCopy.HowToRemove.Contains("Apps", StringComparison.Ordinal) && WithdrawalCopy.HowToRemove.Contains("Uninstall", StringComparison.Ordinal), "the steps are Windows': Settings, Apps, Uninstall");
        h.Expect(!WithdrawalCopy.HowToRemove.Contains("Finder", StringComparison.Ordinal) && !WithdrawalCopy.HowToRemove.Contains("Bin", StringComparison.Ordinal), "and name nothing a Windows computer does not have");
        h.Expect(WithdrawalCopy.HowToRemove.Contains("Extensions or Add-ons page", StringComparison.Ordinal) && !WithdrawalCopy.HowToRemove.Contains("Nothing else needs uninstalling", StringComparison.Ordinal), "and name the browser extension, which the uninstall leaves in each browser, never saying nothing else needs removing");

        // ADR-0022's self-disable decides one sentence: only when this copy's startup entry is there and could not be removed is the household
        // told Toesig will start again, since then the server's "will not start again" is not so here (the senior review of W35's fifty-first
        // milestone, M1).
        string[] server = ["The school recorded the withdrawal.", "Toesig has stopped watching the screen and will not start again."];
        h.Expect(WithdrawalCopy.ForHousehold(server, SelfDisable.NotRemoved).SequenceEqual([.. server, WithdrawalCopy.NotSwitchedOff]), "an entry that could not be removed: the household is told Toesig will start again until it is removed");
        h.Expect(WithdrawalCopy.ForHousehold(server, SelfDisable.Removed).SequenceEqual(server) && WithdrawalCopy.ForHousehold(server, SelfDisable.NoneOfThisCopys).SequenceEqual(server), "removed, or none of this copy's there: the server's words alone, which are then true");
        string[] overclaims = [.. WithdrawalCopy.All.Where(text => Overclaim.Rule.IsMatch(text))];
        h.Expect(overclaims.Length == 0, overclaims.Length == 0 ? "no word of the notice's own claims more than is true" : "overclaims: " + string.Join(" / ", overclaims));
        h.Expect(WithdrawalCopy.All.All(text => !text.Contains('\u2014', StringComparison.Ordinal) && !text.Contains('\u2013', StringComparison.Ordinal)), "and none uses a dash the house style refuses");
    }

    // @ac(W50-S9-AC2) The step for the browser's half, since Toesig can be added to eight browsers (W48, ADR-0108): D183's words, the
    // protocol's Windows step, word for word, in place of naming Edge and Chrome alone; Firefox's page is called Add-ons.
    private static void BrowserStep(Harness h)
    {
        h.Section("the withdrawal's step for the browser's half says any browser, in the words of D183 and the protocol's Windows step, never Edge and Chrome alone (W50-S9-AC2)");

        h.Equal(WithdrawalCopy.BrowserStep, "If Toesig was added to a browser, open that browser's Extensions or Add-ons page and choose Remove beside Toesig.", "the step is D183's, word for word");
        h.Equal(WithdrawalCopy.HowToRemove, "You can now remove Toesig from this computer: open Settings, go to Apps, find Toesig in the list of installed apps and choose Uninstall. If Toesig was added to a browser, open that browser's Extensions or Add-ons page and choose Remove beside Toesig.", "and the notice's steps end with it, word for word, after Windows' own steps for the program");
        h.Expect(!WithdrawalCopy.HowToRemove.Contains("Microsoft Edge", StringComparison.Ordinal) && !WithdrawalCopy.HowToRemove.Contains("Google Chrome", StringComparison.Ordinal) && !WithdrawalCopy.HowToRemove.Contains("Chrome or Edge", StringComparison.Ordinal), "naming no browser alone, so a family with Toesig in Firefox, Brave or another is told too");
        h.Expect(WithdrawalCopy.All.Contains(WithdrawalCopy.HowToRemove), "and it is among the words the honesty check walks");
    }

    private static void Window(Harness h)
    {
        h.Section("the notice drawn as the agent's alerts are: the headline, each paragraph, the steps, one \"Close\"; above other windows without taking the keyboard, told to Narrator, closed only by the household (W35-S22-AC1)");

        using var ui = new InterfaceThread();
        using var alerts = new AccessibilityTests.AlertListener();
        using var notice = new WindowsWithdrawalNotice(ui, () => _ridge, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 100));
        Task read = notice.ShowAsync(Headline, _body);
        WithdrawalDrawing? drawn = Drawn(notice);
        h.Expect(drawn is not null && drawn.Title == Headline && drawn.Sentences.SequenceEqual([.. _body, WithdrawalCopy.HowToRemove]) && drawn.Button == WithdrawalCopy.Close, "the headline, the body, then Windows' steps, and one \"Close\"");
        h.Expect(drawn is not null && drawn.TopMost && drawn.Area.Contains(drawn.Bounds), "above other windows and wholly inside the work area");
        h.Expect(drawn is not null && !drawn.Active, "shown without taking the keyboard from whatever the family is typing in");
        h.Expect(TaskbarPictures.AreToesigs(ui), "in the taskbar it has Toesig's picture, not the one Windows Forms gives every window");
        h.Expect(alerts.WaitFor(notice.Handle, 1), "and Narrator told it is there");
        h.Expect(drawn is not null && drawn.Read.Contains((Headline, AccessibleRole.Dialog)) && drawn.Read.Contains((WithdrawalCopy.HowToRemove, AccessibleRole.StaticText)), "Narrator reads it as a dialog named for its headline, and the steps as their words");
        Thread.Sleep(1_500);
        h.Expect(!read.IsCompleted && notice.Drawing() is not null, "it stays: nothing takes it down but the household, unlike the Mac's banner, which fades in eight seconds");
        notice.Press();
        h.Expect(read.Wait(TimeSpan.FromSeconds(5)) && notice.Drawing() is null, "\"Close\" pressed: the notice gone and what waited on it told");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");

        // A notice that cannot be drawn never keeps the agent waiting on it.
        using var failing = new InterfaceThread();
        using var broken = new WindowsWithdrawalNotice(failing, () => _ridge, () => throw new InvalidOperationException("planted"), new IndicatorSettings(() => false, () => 100));
        Task never = broken.ShowAsync(Headline, _body);
        h.Expect(never.Wait(TimeSpan.FromSeconds(5)) && broken.Drawing() is null, "a notice that cannot be drawn is said in the log and waited on by nobody");
    }

    private static void Sizes(Harness h)
    {
        h.Section("laid out whole at Windows' largest text size on a small display: its words scrolling rather than pushing \"Close\" off the screen");

        using var ui = new InterfaceThread();
        var small = new Rectangle(0, 0, 640, 360);
        using var notice = new WindowsWithdrawalNotice(ui, () => _ridge, () => null, new IndicatorSettings(() => false, () => 225), () => small);
        string[] longBody = [.. Enumerable.Repeat(_body[0], 6)];
        Task read = notice.ShowAsync(Headline, longBody);
        WithdrawalDrawing? drawn = Drawn(notice);
        h.Expect(drawn is not null && small.Contains(drawn.Bounds), "the whole window inside the small work area");
        h.Expect(drawn is not null && drawn.Scrolls && new Rectangle(Point.Empty, drawn.Client).Contains(drawn.ButtonBounds), "the words scrolling, and \"Close\" inside the window, on the screen");
        notice.Press();
        h.Expect(read.Wait(TimeSpan.FromSeconds(5)), "and closed by it");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed");
    }

    private static WithdrawalDrawing? Drawn(WindowsWithdrawalNotice notice)
    {
        for (int i = 0; i < 50; i++)
        {
            if (notice.Drawing() is { } drawn)
            {
                return drawn;
            }

            Thread.Sleep(100);
        }

        return null;
    }
}
