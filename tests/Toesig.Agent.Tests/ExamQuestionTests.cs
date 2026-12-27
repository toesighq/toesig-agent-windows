using System.Drawing;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;
#if TOESIG_DEVELOPMENT
using System.Security.Cryptography;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Membership;
#endif

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S11-AC1) @ac(W35-S11-AC3) @ac(W35-S6-AC5) The question asking the student what they allow, on Windows (ADR-0094, as the Mac's grant screen): the
/// camera alone, in the Mac's words with the microphone taken out; a computer with no camera never asked; one whose Windows settings refuse
/// the camera told so and which setting, with one button; never taking the keyboard and announced to Narrator; nothing answering it in its
/// first second; Escape, "Not now" and the student's own close refusing; taken down by its exam's end or a release, answered by nobody, even
/// before it is drawn; and an exam over the wire whose student allows the camera, which then opens. On the real window on this computer's
/// screen; no camera is opened.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExamQuestionTests
{
    private const uint KeyDown = 0x0100;
    private static readonly ThemeTokens _ridge = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);
    private static readonly ExamQuestion _asked = new(PrivacyState.Allowed, PrivacyState.Allowed, false);

    public static void Run(Harness h)
    {
        Words(h);
        Machine(h);
        Window(h);
        Readable(h);
        Answers(h);
        TakenDown(h);
        Settling(h);
        Sizes(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-question-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Words(Harness h)
    {
        h.Section("the question in the Mac's words with the microphone taken out, every sentence shown, saying no offered as a real choice (W35-S11-AC1, ADR-0094 decision 1)");

        h.Expect(CameraAlone(scan: false).Sentences.SequenceEqual([ExamQuestionCopy.Scope, ExamQuestionCopy.OneSession, ExamQuestionCopy.Recording, ExamQuestionCopy.RefusalIsAllowed]), "what the camera is for, that it is for this exam only, what is recorded and that saying no is allowed, in the Mac's order");
        h.Expect(CameraAlone(scan: true).Sentences[2] == ExamQuestionCopy.ScanReach, "an exam that scans the room says so before it happens, where the Mac says it (W9-S2-AC3c)");
        ExamQuestionWords refusedAlone = ExamQuestionCopy.For(ExamDevice.RefusedByWindows, ExamDevice.None, scanRequired: true)!;
        h.Expect(refusedAlone.Sentences[^1] == StudentExamCopy.CameraBlocked, "where Windows refuses the camera, the Mac's sentence saying the computer would not allow it comes last");
        string explained = PrivacySettings.Explained(PrivacyState.BlockedForDesktopApps, "camera")!;
        IReadOnlyList<string> told = ExamQuestionCopy.For(ExamDevice.RefusedByWindows, ExamDevice.None, scanRequired: false, explained)!.Sentences;
        h.Expect(told[^2] == StudentExamCopy.CameraBlocked && told[^1] == explained, "followed by which of Windows' settings refuses it and where it is turned on (W35-S11-AC3, explained to the family)");
        string[] all = [ExamQuestionCopy.Title, .. refusedAlone.Sentences, ExamQuestionCopy.AllowButton, ExamQuestionCopy.RefuseButton, .. new[] { PrivacyState.BlockedForApps, PrivacyState.BlockedForDesktopApps, PrivacyState.BlockedForDevice, PrivacyState.BlockedByPolicy }.Select(state => PrivacySettings.Explained(state, "camera")!)];
        h.Expect(!all.Any(words => words.Contains("microphone", StringComparison.OrdinalIgnoreCase)), "and not a word about a microphone on a computer that has none: no child is asked for something nobody can use (ADR-0091, ADR-0094)");
        h.Expect(ExamQuestionCopy.Title == "Your teacher needs your camera for this exam" && ExamQuestionCopy.AllowButton == "Allow camera" && ExamQuestionCopy.RefuseButton == "Not now", "titled for the camera, with the Mac's two buttons named for it");
    }

    /// <summary>Every question a child can be shown, with a scan and Windows' settings explained, for the checks that read every word.</summary>
    internal static IEnumerable<ExamQuestionWords> EveryQuestion() =>
        from camera in Enum.GetValues<ExamDevice>()
        from microphone in Enum.GetValues<ExamDevice>()
        from question in new[] { ExamQuestionCopy.For(camera, microphone, scanRequired: true, PrivacySettings.Explained(PrivacyState.BlockedForDesktopApps, "camera"), PrivacySettings.Explained(PrivacyState.BlockedForDesktopApps, "microphone")) }.OfType<ExamQuestionWords>()
        select question;

    // The question where there is a camera and no microphone.
    private static ExamQuestionWords CameraAlone(bool scan) => ExamQuestionCopy.For(ExamDevice.Usable, ExamDevice.None, scan)!;

    private static void Machine(Harness h)
    {
        h.Section("the computer asked before the child: one with no camera, or whose cameras cannot be listed, is never shown the question, and the grant says why (ADR-0094 decision 2)");

        using var ui = new InterfaceThread();
        foreach ((string what, CameraLister cameras, string detail) in new (string, CameraLister, string)[]
        {
            ("no camera", Lister(0), "this computer has no camera"),
            ("cameras that cannot be listed", Lister(null, "Media Foundation is not on this computer"), "this computer's cameras could not be listed: Media Foundation is not on this computer"),
            ("cameras that cannot be listed, for no reason given", Lister(null), "this computer's cameras could not be listed: no reason was given"),
            ("a list that fails", (out string? why) => throw new InvalidOperationException("the list failed"), "this computer's cameras could not be listed: the list failed (InvalidOperationException)"),
        })
        {
            using var question = Question(ui, cameras);
            Task<ExamGrant?> asked = question.AskAsync(_asked, CancellationToken.None);
            ExamGrant? grant = asked.Wait(TimeSpan.FromSeconds(5)) ? asked.Result : null;
            h.Expect(grant == new ExamGrant(GrantState.Unavailable, GrantState.Unavailable, detail, MicrophoneCopy.None) && grant.Detail == $"{detail}; {MicrophoneCopy.None}" && question.Drawing() is null, $"{what}: the camera reported as the computer's and unavailable, saying why; no question drawn");
        }

        int listed = 0;
        using var ended = Question(ui, (out string? why) =>
        {
            why = null;
            listed++;
            return 1;
        });
        Task<ExamGrant?> already = ended.AskAsync(_asked, new CancellationToken(canceled: true));
        h.Expect(already.Wait(TimeSpan.FromSeconds(5)) && already.Result is null && listed == 0 && ended.Drawing() is null, "a question whose exam already ended: nothing listed, nothing drawn, nothing answered");

        CameraLister counted = WindowsExamMode.CountOf((out string? why) =>
        {
            why = null;
            return ["one", "two"];
        });
        CameraLister refused = WindowsExamMode.CountOf((out string? why) =>
        {
            why = "Media Foundation would not start (0x80004005)";
            return null;
        });
        string? noReason, reason;
        h.Expect(counted(out noReason) == 2 && noReason is null && refused(out reason) is null && reason == "Media Foundation would not start (0x80004005)", "the agent's list of cameras counts the names Windows gives and passes on the reason when it gives none, so the proctor is told why");
        int? here = WindowsExamMode.CameraList(out string? whyHere);
        h.Expect(here is >= 0 ? whyHere is null : whyHere is { Length: > 0 }, $"and the list the agent asks lists this computer's cameras through Media Foundation, opening none, or says why it cannot ({here?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? whyHere})");
    }

    private static void Window(Harness h)
    {
        h.Section("the question drawn as the Mac's alert: the title, each sentence a paragraph, \"Not now\" with the keyboard and \"Allow camera\" filled at the foot; above other windows without taking the keyboard, and told to Narrator (ADR-0094 decision 3)");

        using var ui = new InterfaceThread();
        using var alerts = new AccessibilityTests.AlertListener();
        using var question = Question(ui, Lister(1));
        Task<ExamGrant?> asked = question.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, ScanRequired: true), CancellationToken.None);
        QuestionDrawing? drawn = Drawn(question);
        h.Expect(drawn is not null && drawn.Title == ExamQuestionCopy.Title && drawn.Sentences.SequenceEqual(CameraAlone(scan: true).Sentences), "the title and every sentence, the scan's among them, in order");
        h.Expect(drawn is not null && drawn.Buttons.SequenceEqual([ExamQuestionCopy.RefuseButton, ExamQuestionCopy.AllowButton]) && drawn.Focused == ExamQuestionCopy.RefuseButton, "\"Not now\" then \"Allow camera\" at the foot, \"Not now\" holding the keyboard for when the student comes to it");
        h.Expect(drawn is not null && drawn.TopMost && drawn.Area.Contains(drawn.Bounds), "above other windows, so it is seen over an exam paper, and wholly inside the work area");
        h.Expect(drawn is not null && !drawn.Active, "shown without taking the keyboard from whatever the student is typing in: a key meant for another window never reaches it");
        h.Expect(alerts.WaitFor(question.Handle, 1), "and Narrator told it is there, since it does not take the keyboard to be read");
        h.Expect(Alive(ui, question.Handle), "every part of it drawn in a face still alive: a face equal to one a part already has is never disposed of under it");
        h.Expect(Inked(ui, question.Handle), "the title and each sentence drawn as the layout measured them, by Windows' own text drawing: their words end where it ends them, never a band left empty under them nor a line cut off");
        h.Expect(drawn is not null && Laid(drawn, scrolled: false), "laid out as the Mac's alert: the title, each sentence whole below the last with none scrolled away, then \"Not now\" and \"Allow camera\" side by side at the foot, \"Allow camera\" on the right, all inside the window");
        h.Expect(drawn is not null && drawn.Read.Contains((ExamQuestionCopy.Title, AccessibleRole.Dialog)) && CameraAlone(scan: true).Sentences.All(sentence => drawn.Read.Contains((sentence, AccessibleRole.StaticText))), "Narrator reads it as a dialog named for its title, and each sentence as its words");
        question.Press(ExamQuestionCopy.AllowButton);
        h.Expect(asked.Wait(TimeSpan.FromSeconds(5)) && asked.Result == new ExamGrant(GrantState.Granted, GrantState.Unavailable, null, MicrophoneCopy.None) && question.Drawing() is null, "\"Allow camera\" pressed: the camera granted and the question gone; the microphone unavailable, since this computer has none");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Readable(Harness h)
    {
        h.Section("every word on the question read at 4.5:1 or more against what it is drawn on, the school's accent never a word's colour and a school's unreadable colours never worn, and its buttons at least 44 pixels tall (W35-S6-AC5, ADR-0086 decision 6)");

        using var ui = new InterfaceThread();
        foreach ((string school, ThemeTokens tokens) in new (string, ThemeTokens)[] { ("in the school's colours", _ridge), ("with colours a word could not be read on", new ThemeTokens("Pale School", "#ffff99", "#ffffff", false, 1, null, null)) })
        {
            using var question = new WindowsExamQuestion(ui, () => tokens, Lister(1), () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 100), null, TimeSpan.Zero);
            Task<ExamGrant?> asked = question.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, ScanRequired: true), CancellationToken.None);
            _ = Drawn(question);
            (bool readable, bool accentIsText, int measured, bool tall) = ui.Run(() =>
            {
                var form = (Form)Control.FromHandle(question.Handle)!;
                bool every = true, accent = false;
                int count = 0;
                foreach (Control part in Parts(form))
                {
                    (Color Foreground, Color Background)? pair = part is IDeclaresContrast declares ? declares.DeclaredContrast : part is Label label && label.Text.Length > 0 ? (label.ForeColor, label.BackColor) : null;
                    if (pair is { } p)
                    {
                        count++;
                        every &= ToesigPalette.Contrast(p.Foreground, p.Background) >= 4.5;
                        accent |= part is not ToesigButton && p.Foreground.ToArgb() == ToesigPalette.Parse(tokens.AccentColour)!.Value.ToArgb();
                    }
                }

                int least = (int)Math.Round(SetupLayout.ControlHeight * form.DeviceDpi / 96.0);
                return (every, accent, count, Parts(form).OfType<ToesigButton>().Where(button => button.Visible).All(button => button.Height >= least && button.Width >= least));
            });
            h.Expect(readable && !accentIsText && measured >= 7 && tall, $"{school}: every word on the question reads at 4.5:1 or more, none is in the accent and both buttons are at least 44 pixels on a side ({measured} measured)");
            question.Dispose();
            _ = asked.Wait(TimeSpan.FromSeconds(5));
        }
    }

    private static void Answers(Harness h)
    {
        h.Section("consent given, never inferred: \"Not now\", Escape, Enter on \"Not now\" and the student's own close each refuse; a close by anything else, the session's end or the arrow keys answer nothing; Windows refusing is the computer's (ADR-0094 decisions 2 and 4)");

        using var ui = new InterfaceThread();
        using var question = Question(ui, Lister(1));
        var refused = new ExamGrant(GrantState.Refused, GrantState.Unavailable, null, MicrophoneCopy.None);
        foreach ((string what, Action<IntPtr> answer) in new (string, Action<IntPtr>)[]
        {
            ("\"Not now\" pressed", _ => question.Press(ExamQuestionCopy.RefuseButton)),
            ("Escape", window => Posted(ui, window, KeyDown, 0x1B)),
            ("Enter, with \"Not now\" holding the keyboard", window => Posted(ui, Focused(ui, window), KeyDown, 0x0D)),
            ("its close box", window => Posted(ui, window, 0x0112, 0xF060)),
        })
        {
            Task<ExamGrant?> asked = question.AskAsync(_asked, CancellationToken.None);
            _ = Drawn(question);
            answer(question.Handle);
            h.Expect(asked.Wait(TimeSpan.FromSeconds(5)) && asked.Result == refused, $"{what}: the camera refused as the student's own answer and the question gone");
        }

        Task<ExamGrant?> closed = question.AskAsync(_asked, CancellationToken.None);
        _ = Drawn(question);
        Posted(ui, question.Handle, WindowMessages.Close, 0);
        h.Expect(closed.Wait(TimeSpan.FromSeconds(5)) && closed.Result is null, "closed by another program rather than by the student: taken down, nobody's answer, never a refusal in the student's name");

        Task<ExamGrant?> ending = question.AskAsync(_asked, CancellationToken.None);
        _ = Drawn(question);
        nint? endAnswer = WindowMessages.Send(question.Handle, 0x0011, 0, 0, 3000);
        _ = WindowMessages.Send(question.Handle, 0x0016, 1, 0, 3000);
        h.Expect(endAnswer == 1 && !ending.IsCompleted && question.Drawing() is not null, "the session's end asked about: answered yes and left to the agent, which ends with it, never counted as the student's answer");
        bool stayed = true;
        foreach (int key in new[] { 0x27, 0x28, 0x25, 0x26, 0x23, 0x24 })
        {
            Posted(ui, Focused(ui, question.Handle), KeyDown, key);
            stayed &= question.Drawing() is { Focused: ExamQuestionCopy.RefuseButton };
        }

        h.Expect(stayed && !ending.IsCompleted, "the arrow keys, Home and End never move the keyboard to \"Allow camera\", each looked at as it is pressed: only Tab or the mouse reaches it");
        question.Press(ExamQuestionCopy.RefuseButton);
        h.Expect(ending.Wait(TimeSpan.FromSeconds(5)) && ending.Result == refused, "and the student's own answer still counts after");

        Task<ExamGrant?> earlier = question.AskAsync(_asked, CancellationToken.None);
        _ = Drawn(question);
        Task<ExamGrant?> later = question.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, ScanRequired: true), CancellationToken.None);
        bool replaced = earlier.Wait(TimeSpan.FromSeconds(5)) && earlier.Result is null && Drawn(question) is { } shownLater && shownLater.Sentences.Contains(ExamQuestionCopy.ScanReach);
        question.Press(ExamQuestionCopy.RefuseButton);
        h.Expect(replaced && later.Wait(TimeSpan.FromSeconds(5)) && later.Result == refused, "one question at a time: a second takes the first down unanswered and is answered itself");

        Task<ExamGrant?> blocked = question.AskAsync(new ExamQuestion(PrivacyState.BlockedForDesktopApps, PrivacyState.Allowed, false), CancellationToken.None);
        QuestionDrawing? told = Drawn(question);
        h.Expect(told is not null && told.Buttons.SequenceEqual([ExamQuestionCopy.BlockedButton]) && Laid(told, scrolled: false) && told.Sentences[^2] == StudentExamCopy.CameraBlocked && told.Sentences[^1] == PrivacySettings.Explained(PrivacyState.BlockedForDesktopApps, "camera"), "Windows refusing the camera: the student is told the computer would not allow it and which setting to turn on, with one button and nothing to allow");
        question.Press(ExamQuestionCopy.BlockedButton);
        h.Expect(blocked.Wait(TimeSpan.FromSeconds(5)) && blocked.Result is { Camera: GrantState.Unavailable } said && said.Detail!.Contains("Windows", StringComparison.Ordinal), "and the camera is the computer's, unavailable, never the student's refusal");

        WindowsExamQuestion closing = Question(ui, Lister(1));
        Task<ExamGrant?> open = closing.AskAsync(_asked, CancellationToken.None);
        _ = Drawn(closing);
        closing.Dispose();
        h.Expect(open.Wait(TimeSpan.FromSeconds(5)) && open.Result is null && closing.Drawing() is null, "a question still open when the agent stops: taken down, answered by nobody");

        WindowsExamQuestion gone = Question(ui, Lister(1));
        gone.Dispose();
        Task<ExamGrant?> late = gone.AskAsync(_asked, CancellationToken.None);
        h.Expect(late.Wait(TimeSpan.FromSeconds(5)) && late.Result is null && gone.Drawing() is null, "asked after it is disposed of, as the agent stops: no question drawn and nothing reported as the student's answer");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    // Each asked from a thread of its own, as the agent asks from its exam work while an end or a release comes on the connection's: asked on
    // the test's thread, the listing and the drawing would hold it, and the take-down would come only after them.
    private static void TakenDown(Harness h)
    {
        h.Section("taken down by its exam's end or a release, answered by nobody, whenever it comes: on the screen, while the cameras are listed or while the interface is busy; never drawn late for an asker who gave up (ADR-0094 decision 5, both reviews)");

        using var ui = new InterfaceThread();
        using var question = Question(ui, Lister(1));
        using (var end = new CancellationTokenSource())
        {
            Task<ExamGrant?> shown = question.AskAsync(_asked, end.Token);
            _ = Drawn(question);
            end.Cancel();
            h.Expect(shown.Wait(TimeSpan.FromSeconds(5)) && shown.Result is null && question.Drawing() is null, "on the screen: taken down, so nothing is reported as the student's answer");
        }

        using var listing = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        using var slow = Question(ui, (out string? why) =>
        {
            why = null;
            listing.Set();
            _ = proceed.Wait(TimeSpan.FromSeconds(10));
            return 1;
        });
        using (var release = new CancellationTokenSource())
        {
            int shows = slow.Shows;
            Task<ExamGrant?> early = Task.Run(() => slow.AskAsync(_asked, release.Token));
            bool wasListing = listing.Wait(TimeSpan.FromSeconds(5));
            release.Cancel();
            proceed.Set();
            h.Expect(wasListing && early.Wait(TimeSpan.FromSeconds(5)) && early.Result is null && NeverDrawn(slow, shows), "a release while the cameras are still being listed: the question is never drawn on a released student's screen");
        }

        using var listingNone = new ManualResetEventSlim();
        using var proceedNone = new ManualResetEventSlim();
        using var none = Question(ui, (out string? why) =>
        {
            why = null;
            listingNone.Set();
            _ = proceedNone.Wait(TimeSpan.FromSeconds(10));
            return 0;
        });
        using (var release = new CancellationTokenSource())
        {
            Task<ExamGrant?> noCamera = Task.Run(() => none.AskAsync(_asked, release.Token));
            bool wasListingNone = listingNone.Wait(TimeSpan.FromSeconds(5));
            release.Cancel();
            proceedNone.Set();
            h.Expect(wasListingNone && noCamera.Wait(TimeSpan.FromSeconds(5)) && noCamera.Result is null, "a release while a computer with no camera is listing its cameras: nothing reported, the exam being over");
        }

        using var holding = new ManualResetEventSlim();
        using var busy = new ManualResetEventSlim();
        using (var end = new CancellationTokenSource())
        {
            int shows = question.Shows;
            Task stuck = Task.Run(() => ui.Run(() =>
            {
                busy.Set();
                _ = holding.Wait(TimeSpan.FromSeconds(4));
            }));
            _ = busy.Wait(TimeSpan.FromSeconds(5));
            Task<ExamGrant?> queued = Task.Run(() => question.AskAsync(_asked, end.Token));
            Thread.Sleep(200);
            end.Cancel();
            holding.Set();
            _ = stuck.Wait(TimeSpan.FromSeconds(5));
            h.Expect(queued.Wait(TimeSpan.FromSeconds(5)) && queued.Result is null && NeverDrawn(question, shows), "an end while the interface is still busy and the question waits its turn there: never drawn");
        }

        using var released = new ManualResetEventSlim();
        int before = question.Shows;
        Task blocking = Task.Run(() =>
        {
            try
            {
                ui.Run(() => released.Wait(TimeSpan.FromSeconds(8)));
            }
            catch (TimeoutException)
            {
                // This holder's own wait gives up after five seconds as any does; the interface stays busy until it is released.
            }
        });
        Thread.Sleep(200);
        Task<ExamGrant?> abandoned = Task.Run(() => question.AskAsync(_asked, CancellationToken.None));
        bool gaveUp = abandoned.Wait(TimeSpan.FromSeconds(8)) && abandoned.Result is null;
        released.Set();
        _ = blocking.Wait(TimeSpan.FromSeconds(5));
        h.Expect(gaveUp && NeverDrawn(question, before), "an interface that does not draw it in time: the computer could not ask, and the question is never drawn late for an answer nobody waits for");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");

        using var failing = new InterfaceThread();
        using var broken = new WindowsExamQuestion(failing, () => _ridge, Lister(1), () => throw new InvalidOperationException("planted"), new IndicatorSettings(() => false, () => 100), null, TimeSpan.Zero);
        Task<ExamGrant?> failed = broken.AskAsync(_asked, CancellationToken.None);
        h.Expect(failed.Wait(TimeSpan.FromSeconds(5)) && failed.Result is null && broken.Drawing() is null && failing.Faults == 1, $"a question that fails while it is being made: nothing left on the screen, its asker not left waiting and the interface counting the failure ({failing.Faults})");
    }

    private static void Settling(Harness h)
    {
        h.Section("nothing answers the question in the first second after it appears or the student comes back to it, so a key or a click meant for another window never does (the security review)");

        using var ui = new InterfaceThread();
        using var question = new WindowsExamQuestion(ui, () => _ridge, Lister(1), () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 100), null, WindowsExamQuestion.Settling);
        Task<ExamGrant?> asked = question.AskAsync(_asked, CancellationToken.None);
        _ = Drawn(question);
        h.Expect(TaskbarPictures.AreToesigs(ui), "in the taskbar it has Toesig's picture");
        question.Press(ExamQuestionCopy.AllowButton);
        question.Press(ExamQuestionCopy.RefuseButton);
        Posted(ui, question.Handle, KeyDown, 0x1B);
        Posted(ui, question.Handle, 0x0112, 0xF060);
        h.Expect(question.Drawing() is not null && !asked.IsCompleted, "in its first second, a press on either button, Escape and its close box are not taken");
        Thread.Sleep(WindowsExamQuestion.Settling + TimeSpan.FromMilliseconds(300));
        Posted(ui, Focused(ui, question.Handle), KeyDown, 0x09);
        bool tabbed = question.Drawing() is { Focused: ExamQuestionCopy.AllowButton };
        question.ComeBack();
        question.Press(ExamQuestionCopy.AllowButton);
        h.Expect(tabbed && question.Drawing() is { Focused: ExamQuestionCopy.RefuseButton } && !asked.IsCompleted, "Tab reaches \"Allow camera\"; come back to, \"Not now\" has the keyboard again and a press in the next second is not taken either");
        Thread.Sleep(WindowsExamQuestion.Settling + TimeSpan.FromMilliseconds(300));
        question.Press(ExamQuestionCopy.AllowButton);
        h.Expect(asked.Wait(TimeSpan.FromSeconds(5)) && asked.Result is { Camera: GrantState.Granted }, "after it, a press is the student's answer");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Sizes(Harness h)
    {
        h.Section("the question laid out whole at Windows' largest text size on small displays, its words scrolling rather than pushing the buttons off the screen, kept where it is put and in Windows' colours with high contrast on (ADR-0094 decision 3)");

        using var ui = new InterfaceThread();
        Rectangle small = new(0, 0, 800, 480);
        using var large = new WindowsExamQuestion(ui, () => _ridge, Lister(1), () => null, new IndicatorSettings(() => false, () => 225), () => small, TimeSpan.Zero);
        Task<ExamGrant?> asked = large.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, ScanRequired: true), CancellationToken.None);
        QuestionDrawing? drawn = Drawn(large);
        h.Expect(Alive(ui, large.Handle), "at 225% text, every part of it drawn in a face still alive");
        h.Expect(drawn is not null && drawn.Area.Contains(drawn.Bounds) && drawn.Scrolls && Laid(drawn, scrolled: true), $"at 225% text on a display 480 high: the window inside the work area, its words scrolling, its buttons whole ({drawn?.Bounds} in {small})");
        Posted(ui, Focused(ui, large.Handle), KeyDown, 0x28);
        int down = large.Drawing()?.Scrolled ?? -1;
        Posted(ui, Focused(ui, large.Handle), KeyDown, 0x23);
        int end = large.Drawing()?.Scrolled ?? -1;
        Posted(ui, Focused(ui, large.Handle), KeyDown, 0x24);
        QuestionDrawing? home = large.Drawing();
        h.Expect(down > 0 && end > down && home is { Scrolled: 0, Focused: ExamQuestionCopy.RefuseButton }, $"the words scrolled from the keyboard: Down a line, End to the last, Home to the top, \"Not now\" keeping the keyboard throughout ({down}, {end}, {home?.Scrolled})");
        large.Dispose();
        _ = asked.Wait(TimeSpan.FromSeconds(5));

        foreach ((string display, Rectangle area) in new (string, Rectangle)[] { ("1920 by 1080 at 200%", new(0, 0, 960, 500)), ("1366 by 768 at 125%", new(0, 0, 1093, 574)) })
        {
            using var faced = new WindowsExamQuestion(ui, () => _ridge, Lister(1), () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 225), () => area, TimeSpan.Zero);
            Task<ExamGrant?> big = faced.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, ScanRequired: true), CancellationToken.None);
            QuestionDrawing? shown = Drawn(faced);
            h.Expect(shown is not null && shown.Area.Contains(shown.Bounds) && Laid(shown, scrolled: shown.Scrolls) && shown.Body.Height >= 2 * shown.Line, $"at 225% text in the agent's own faces on {display}: the window inside the work area, its buttons whole and at least two lines of its words showing ({shown?.Bounds} in {area}, words {shown?.Body.Height} high, a line {shown?.Line})");
            faced.Dispose();
            _ = big.Wait(TimeSpan.FromSeconds(5));
        }

        Rectangle narrow = new(0, 0, 480, 900);
        using var slim = new WindowsExamQuestion(ui, () => _ridge, Lister(1), () => null, new IndicatorSettings(() => false, () => 100), () => narrow, TimeSpan.Zero);
        Task<ExamGrant?> thin = slim.AskAsync(_asked, CancellationToken.None);
        QuestionDrawing? fitted = Drawn(slim);
        h.Expect(fitted is not null && fitted.Area.Contains(fitted.Bounds) && fitted.Bounds.Width == narrow.Width && Laid(fitted, scrolled: false), $"on a display narrower than the question: the window as wide as the display and laid out whole inside it ({fitted?.Bounds} in {narrow})");
        bool scaled = drawn is not null && fitted is not null && drawn.Points.Zip(fitted.Points).All(pair => Math.Abs((pair.First / pair.Second) - 2.25f) < 0.01f);
        h.Expect(scaled, $"its words at the student's text size: at 225% the title, the sentences and the buttons each two and a quarter times their size at 100% ({string.Join(", ", drawn?.Points ?? [])} against {string.Join(", ", fitted?.Points ?? [])})");
        slim.Dispose();
        _ = thin.Wait(TimeSpan.FromSeconds(5));

        Rectangle wide = new(0, 0, 1600, 900);
        using var moved = new WindowsExamQuestion(ui, () => _ridge, Lister(1), () => null, new IndicatorSettings(() => false, () => 100), () => wide, TimeSpan.Zero);
        Task<ExamGrant?> placed = moved.AskAsync(_asked, CancellationToken.None);
        Rectangle centred = Drawn(moved)?.Bounds ?? Rectangle.Empty;
        ui.Run(() => Control.FromHandle(moved.Handle)!.Location = new Point(40, 30));
        moved.LayOutAgain();
        Point kept = moved.Drawing()?.Bounds.Location ?? Point.Empty;
        ui.Run(() => Control.FromHandle(moved.Handle)!.Location = new Point(wide.Right - 100, wide.Bottom - 50));
        moved.LayOutAgain();
        Rectangle pulled = moved.Drawing()?.Bounds ?? Rectangle.Empty;
        h.Expect(centred.X == (wide.Width - centred.Width) / 2 && kept == new Point(40, 30) && wide.Contains(pulled), $"centred when it first appears, then kept where the student moved it when laid out again, only drawn back inside the work area ({centred}, {kept}, {pulled})");
        moved.Dispose();
        _ = placed.Wait(TimeSpan.FromSeconds(5));

        using var contrast = new WindowsExamQuestion(ui, () => _ridge, Lister(1), () => null, new IndicatorSettings(() => true, () => 100), null, TimeSpan.Zero);
        Task<ExamGrant?> plain = contrast.AskAsync(_asked, CancellationToken.None);
        _ = Drawn(contrast);
        Color ground = ui.Run(() => Control.FromHandle(contrast.Handle)?.BackColor ?? Color.Empty);
        (Rectangle before, Rectangle after) = ui.Run(() =>
        {
            var form = (Form)Control.FromHandle(contrast.Handle)!;
            Rectangle was = form.Bounds;
            SetupTests.ScaleChanged(form, 40);
            return (was, form.Bounds);
        });
        h.Expect(after == before, $"a message saying it is at a scale Windows does not report is ignored: the question keeps its size ({before} to {after})");
        contrast.Dispose();
        _ = plain.Wait(TimeSpan.FromSeconds(5));
        h.Expect(ground.ToArgb() == SystemColors.Window.ToArgb(), "with high contrast on, Windows' own colours, which the student chose");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

#if TOESIG_DEVELOPMENT
    private static readonly Guid _member = Guid.Parse("ccddeeff-0011-4223-8445-566778899aab");

    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("an exam over the wire, as the agent builds exam mode with the real question: the student allows the camera, the grant says so and the camera opens; an exam that ends, or a release that comes, before the student answers takes the question down (W35-S11-AC1, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        string admit = LiveVideoTests.Admit(_member).Replace("SUPERVISED_STUDY", "ASSESSMENT", StringComparison.Ordinal);
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => LiveVideoTests.Field(text, "type") == "hello" ? admit : null);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        using var ui = new InterfaceThread();
        var source = new OneFrameCamera();
        AgentSession? session = null;
        using var listing = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim(initialState: true);
        using var question = new WindowsExamQuestion(ui, () => _ridge, (out string? why) =>
        {
            why = null;
            listing.Set();
            _ = proceed.Wait(TimeSpan.FromSeconds(10));
            return 1;
        }, () => null, IndicatorSettings.Windows, null, TimeSpan.Zero);
        (ExamController exam, WindowsExamNotice made, ExamCamera? madeCamera) = WindowsExamMode.Make(ui, () => _ridge, () => (PrivacyState.Allowed, PrivacyState.Allowed), WindowsExamMode.SessionCamera(source, () => session, connection, TimeProvider.System, _ => { }), question);
        using WindowsExamNotice notice = made;
        using ExamCamera camera = madeCamera ?? throw new InvalidOperationException("no camera was made");
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var built = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, exam: exam);
        session = built;
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "admitted to an assessment room");

        Guid first = Guid.NewGuid();
        relay.Send(Begin(first));
        h.Expect(Drawn(question) is { Title: ExamQuestionCopy.Title }, "the relay's start: the question on the screen, asking about the camera");
        question.Press(ExamQuestionCopy.AllowButton);
        string? grant = LiveVideoTests.Until(relay, "examGrant");
        h.Expect(grant is not null && LiveVideoTests.Field(grant, "camera") == "GRANTED" && LiveVideoTests.Field(grant, "mic") == "UNAVAILABLE" && LiveVideoTests.Field(grant, "detail") == MicrophoneCopy.None, "the student allows it: the grant says the camera is granted and the microphone unavailable, with why");
        h.Expect(LiveVideoTests.Until(relay, "examStartAck") is not null && Eventually.Reaches(() => camera.IsOn ? 1 : 0, 1, TimeSpan.FromSeconds(5)) && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.CameraOnly), "and the camera opens, under the notice saying it is on");
        relay.Send(Finish(first));
        h.Expect(LiveVideoTests.Until(relay, "examEndAck") is not null && !camera.IsOn, "the exam's end closes it");

        Guid scanned = Guid.NewGuid();
        relay.Send(Begin(scanned).Replace("\"scanRequired\":false", "\"scanRequired\":true", StringComparison.Ordinal));
        h.Expect(Drawn(question) is { } scanning && scanning.Sentences.Contains(ExamQuestionCopy.ScanReach), "an exam that scans the room: the question says so before it happens, the session having passed it on");
        question.Press(ExamQuestionCopy.RefuseButton);
        h.Expect(LiveVideoTests.Until(relay, "examStartAck") is not null && !camera.IsOn, "and refused, nothing opens");
        relay.Send(Finish(scanned));
        _ = LiveVideoTests.Until(relay, "examEndAck");

        Guid second = Guid.NewGuid();
        relay.Send(Begin(second));
        _ = Drawn(question);
        relay.Send(Finish(second));
        List<string> heard = Heard(relay, "examStartAck");
        string? unanswered = heard.Count > 0 && LiveVideoTests.Field(heard[^1], "type") == "examStartAck" ? heard[^1] : null;
        h.Expect(!heard.Exists(message => LiveVideoTests.Field(message, "type") == "examGrant"), "and no grant is sent for a question nobody answered");
        h.Expect(unanswered is not null && unanswered.Contains("before the student answered", StringComparison.Ordinal) && Eventually.Reaches(() => question.Drawing() is null ? 1 : 0, 1, TimeSpan.FromSeconds(5)) && !camera.IsOn, "an exam that ends while its question is open takes the question down, opens nothing and reports no answer as the student's");
        _ = LiveVideoTests.Until(relay, "examEndAck");

        // @ac(W52-S15-AC1) The next exam's start takes the last exam's open question down at once, as that exam's own end does (the Mac's
        // W52-S14-AC1): one exam runs at a time, the relay sends an end again until it is confirmed, and a proctor can start the next exam
        // first. The start waits its turn behind the question, so until W52-S15 the child was left with a question for an exam that was over,
        // and answering it opened the camera for that exam.
        Guid earlier = Guid.NewGuid();
        relay.Send(Begin(earlier));
        int before = Drawn(question) is not null ? question.Shows : -1;
        Guid next = Guid.NewGuid();
        relay.Send(Begin(next));
        List<string> overtaken = Heard(relay, "examStartAck");
        string? earlierAck = overtaken.Count > 0 && LiveVideoTests.Field(overtaken[^1], "type") == "examStartAck" ? overtaken[^1] : null;
        h.Expect(earlierAck is not null && LiveVideoTests.Field(earlierAck, "examSessionId") == earlier.ToString("D") && earlierAck.Contains("another exam started", StringComparison.Ordinal) && !overtaken.Exists(message => LiveVideoTests.Field(message, "type") == "examGrant"), "the next exam's start, with no end for the last: the last exam's question comes down with nobody answering it, its start acknowledged with nothing started and no answer reported as the student's");
        h.Expect(Eventually.Reaches(() => question.Shows, before + 1, TimeSpan.FromSeconds(5)) && Drawn(question) is { Title: ExamQuestionCopy.Title } && !camera.IsOn, "and the next exam's own question is put on the screen in its place, nothing opened for the last");
        question.Press(ExamQuestionCopy.AllowButton);
        string? nextGrant = LiveVideoTests.Until(relay, "examGrant");
        h.Expect(nextGrant is not null && LiveVideoTests.Field(nextGrant, "examSessionId") == next.ToString("D") && LiveVideoTests.Field(nextGrant, "camera") == "GRANTED" && LiveVideoTests.Until(relay, "examStartAck") is not null && Eventually.Reaches(() => camera.IsOn ? 1 : 0, 1, TimeSpan.FromSeconds(5)), "the answer given is the next exam's, and its camera opens under its notice");
        relay.Send(Finish(earlier));
        string? lateEnd = LiveVideoTests.Until(relay, "examEndAck");
        h.Expect(lateEnd is not null && LiveVideoTests.Field(lateEnd, "examSessionId") == earlier.ToString("D") && camera.IsOn, "the last exam's end, arriving after, is acknowledged and leaves the next exam's camera alone");
        relay.Send(Finish(next));
        h.Expect(LiveVideoTests.Until(relay, "examEndAck") is not null && Eventually.Reaches(() => camera.IsOn ? 0 : 1, 1, TimeSpan.FromSeconds(5)), "and the next exam's own end closes its camera");

        // @ac(W52-S15-AC1) Only a start for the membership this computer holds takes a question down: another membership's is not this
        // computer's to answer, and leaves the held exam's question where it is (the senior review of W53, finding 3).
        Guid held = Guid.NewGuid();
        relay.Send(Begin(held));
        int heldShows = Drawn(question) is not null ? question.Shows : -1;
        relay.Send(Begin(Guid.NewGuid()).Replace(_member.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal));
        // A negative: a fixed wait, then the question is still the held exam's.
        Thread.Sleep(TimeSpan.FromMilliseconds(1500));
        h.Expect(question.Shows == heldShows && Drawn(question) is not null, "a start for a membership this computer does not hold leaves the held exam's question on the screen");
        question.Press(ExamQuestionCopy.RefuseButton);
        string? heldAck = LiveVideoTests.Until(relay, "examStartAck");
        h.Expect(heldAck is not null && LiveVideoTests.Field(heldAck, "examSessionId") == held.ToString("D") && !camera.IsOn, "and the held exam is answered as the student answered it, its own start acknowledged");
        relay.Send(Finish(held));
        _ = LiveVideoTests.Until(relay, "examEndAck");

        Guid third = Guid.NewGuid();
        int shown = question.Shows;
        listing.Reset();
        proceed.Reset();
        relay.Send(Begin(third));
        bool wasListing = listing.Wait(TimeSpan.FromSeconds(5));
        relay.Send($$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T05:40:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        string? releasedAck = LiveVideoTests.Until(relay, "releaseAck");
        proceed.Set();
        h.Expect(wasListing && releasedAck is not null && !releasedAck.Contains("\"failed\":[{", StringComparison.Ordinal) && NeverDrawn(question, shown) && !camera.IsOn, "a release that comes while the question is still being made: confirmed with nothing failed, and the question never appears on the released student's screen");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)) && ui.Faults == 0, "and the connection ends when the agent stops, nothing on the interface thread having failed");
    }

    // What the relay heard up to and including the first message of the type given.
    private static List<string> Heard(TestRelay relay, string until)
    {
        var heard = new List<string>();
        for (int i = 0; i < 30; i++)
        {
            if (relay.Next() is not { } text)
            {
                break;
            }

            heard.Add(text);
            if (LiveVideoTests.Field(text, "type") == until)
            {
                break;
            }
        }

        return heard;
    }

    private static string Begin(Guid examSession) =>
        $$"""{"type":"examStart","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","startedAt":"2026-12-04T05:00:00.000Z","windowEndsAt":"2026-12-04T06:00:00.000Z","effects":["CAMERA_INDICATOR_SHOW","CAMERA_START"],"scanRequired":false,"grantAlreadyGiven":false}""";

    private static string Finish(Guid examSession) =>
        $$"""{"type":"examEnd","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","endedAt":"2026-12-04T05:30:00.000Z","reason":"ENDED_BY_PROCTOR","effects":["MIC_STOP","CAMERA_STOP","CAMERA_INDICATOR_CLEAR"]}""";

    // A camera that gives one small picture, for the wire test: never the real one.
    private sealed class OneFrameCamera : ICameraSource
    {
        public bool IsOpen { get; private set; }

        public string Name => "a stand-in camera";

        public string? Open()
        {
            IsOpen = true;
            return null;
        }

        public byte[]? Grab(int maxWidth, int quality) => [0xFF, 0xD8, 0xFF, 0x00];

        public void Close() => IsOpen = false;
    }
#endif

    // A list of cameras as Windows would give it: how many, or none with why.
    private static CameraLister Lister(int? count, string? reason = null) => (out string? why) =>
    {
        why = reason;
        return count;
    };

    // The question with the agent's own faces, as the agent draws it, and no settling time, so a test's press is taken at once.
    private static WindowsExamQuestion Question(InterfaceThread ui, CameraLister cameras) =>
        new(ui, () => _ridge, cameras, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 100), null, TimeSpan.Zero);

    // The question once it is on the screen, waiting a few seconds for it.
    internal static QuestionDrawing? Drawn(WindowsExamQuestion question)
    {
        QuestionDrawing? drawn = null;
        _ = Eventually.Reaches(() => (drawn = question.Drawing()) is not null ? 1 : 0, 1, TimeSpan.FromSeconds(5));
        return drawn;
    }

    // Never drawn: none seen in the second after, the time a late draw would take, and none counted, so one drawn and taken down at once is
    // caught too.
    internal static bool NeverDrawn(WindowsExamQuestion question, int shows) => !Eventually.Reaches(() => question.Drawing() is not null ? 1 : 0, 1, TimeSpan.FromSeconds(1)) && question.Shows == shows;

    // Laid out as the Mac's alert: the words at the top and the buttons below them, side by side at the foot, the filled one last, all inside
    // the window; unscrolled, the title then every sentence whole below the last.
    internal static bool Laid(QuestionDrawing drawn, bool scrolled)
    {
        var client = new Rectangle(Point.Empty, drawn.Client);
        IReadOnlyList<Rectangle> sentences = drawn.SentenceBounds, buttons = drawn.ButtonBounds;
        bool frame = drawn.Scrolls == scrolled && client.Contains(drawn.Body) && buttons.Count == drawn.Buttons.Count
            && buttons.All(button => client.Contains(button) && button.Top >= drawn.Body.Bottom && button.Top == buttons[0].Top)
            && buttons.Zip(buttons.Skip(1)).All(pair => pair.First.Right <= pair.Second.Left);
        return frame && (scrolled || (drawn.Body.Contains(drawn.TitleBounds) && sentences.Count == drawn.Sentences.Count
            && sentences.All(sentence => sentence.Height > 0 && sentence.Top >= drawn.TitleBounds.Bottom && drawn.Body.Contains(sentence))
            && sentences.Zip(sentences.Skip(1)).All(pair => pair.First.Bottom <= pair.Second.Top)));
    }

    // Whether each block of the window's words is drawn as the layout measured it: its ink ends where Windows' own text drawing, which the
    // layout measures with, ends the same words in the same box, so its lines are the lines the layout counted.
    internal static bool Inked(InterfaceThread ui, IntPtr window) => ui.Run(() =>
    {
        if (Control.FromHandle(window) is not Form form)
        {
            return false;
        }

        static int Lowest(Bitmap picture, Color ground)
        {
            for (int y = picture.Height - 1; y >= 0; y--)
            {
                for (int x = 0; x < picture.Width; x++)
                {
                    if (picture.GetPixel(x, y).ToArgb() != ground.ToArgb())
                    {
                        return y;
                    }
                }
            }

            return -1;
        }

        List<Label> words = [.. Parts(form).OfType<Label>()];
        return words.Count > 1 && words.All(label =>
        {
            using var drawn = new Bitmap(label.Width, label.Height);
            label.DrawToBitmap(drawn, new Rectangle(Point.Empty, label.Size));
            using var measured = new Bitmap(label.Width, label.Height);
            using (Graphics g = Graphics.FromImage(measured))
            {
                g.Clear(label.BackColor);
                TextRenderer.DrawText(g, label.Text, label.Font, new Rectangle(Point.Empty, label.Size), label.ForeColor, label.BackColor, TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }

            int ends = Lowest(drawn, label.BackColor);
            return ends >= 0 && Math.Abs(ends - Lowest(measured, label.BackColor)) <= 1;
        });
    });

    // Whether every part of the window is drawn in a face that is still alive: a face disposed of under a part that still draws with it
    // cannot say how tall it is.
    internal static bool Alive(InterfaceThread ui, IntPtr window) => ui.Run(() =>
    {
        if (Control.FromHandle(window) is not Form form)
        {
            return false;
        }

        List<Control> parts = [.. Parts(form)];
        try
        {
            return parts.Count > 3 && parts.All(part => part.Font.Height > 0);
        }
        catch (ArgumentException)
        {
            return false;
        }
    });

    private static IEnumerable<Control> Parts(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control below in Parts(child))
            {
                yield return below;
            }
        }
    }

    // A message posted as Windows or another program would post it, and handled before anything is read back: work run on the interface
    // thread can overtake a posted message (Windows Forms runs every call queued while it is running one before it returns to the window's
    // messages), so the window's messages are let through first.
    private static void Posted(InterfaceThread ui, IntPtr window, uint message, nint wParam)
    {
        _ = WindowMessages.Post(window, message, wParam, 0);
        ui.Run(Application.DoEvents);
    }

    // The window of the control that has the keyboard in the question.
    private static IntPtr Focused(InterfaceThread ui, IntPtr window) => ui.Run(() => Control.FromHandle(window) is Form form && form.ActiveControl is { } active ? active.Handle : window);
}
