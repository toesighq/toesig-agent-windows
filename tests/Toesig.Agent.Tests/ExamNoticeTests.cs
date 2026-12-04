using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;
#if TOESIG_DEVELOPMENT
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
#endif

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S11-AC1) @ac(W35-S11-AC2) The exam notice on Windows, which is also the camera's indicator (ADR-0091, as the Mac's camera
/// indicator): drawn at the bottom centre of the main display's work area in the school's accent, a border and a dot in its words'
/// colour and one sentence in D117's words, at each scale and text size; clicks pass through it; nothing another program has can close,
/// hide, move or drop it below other windows, a session's end included, and the watchdog puts it back; a window over any of its words or
/// its dot is seen as covering it; a sentence wider than the work area wraps and is never cut; Narrator reads it and is told when it
/// changes. On the real window on this computer's screen.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExamNoticeTests
{
    private static readonly ThemeTokens _ridge = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);

    private const TextFormatFlags Wrapping = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    public static void Run(Harness h)
    {
        Design(h);
        Guards(h);
        Covering(h);
        Words(h);
        Assembled(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-exam-" + Guid.NewGuid().ToString("N"));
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

#if TOESIG_DEVELOPMENT
    private static readonly Guid _examMembership = Guid.Parse("ccddeeff-0011-4223-8445-566778899aab");

    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("an exam over the wire, as the agent builds it: the relay's start shows the real notice and is acknowledged in the schema's words, and the exam's end and a release take it away (W35-S11-AC1, AC2, AC5, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        string admit = LiveVideoTests.Admit(_examMembership).Replace("SUPERVISED_STUDY", "ASSESSMENT", StringComparison.Ordinal);
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => LiveVideoTests.Field(text, "type") == "hello" ? admit : null);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        using var ui = new InterfaceThread();
        (ExamController exam, WindowsExamNotice made, _) = WindowsExamMode.Make(ui, () => _ridge, () => (PrivacyState.Allowed, PrivacyState.Allowed));
        using WindowsExamNotice notice = made;
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, exam: exam);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "admitted to an assessment room, as a student is before an exam");

        Guid first = Guid.NewGuid();
        relay.Send(Begin(first));
        string? grant = LiveVideoTests.Until(relay, "examGrant");
        string? started = LiveVideoTests.Until(relay, "examStartAck");
        h.Expect(grant is not null && LiveVideoTests.Field(grant, "camera") == "UNAVAILABLE" && LiveVideoTests.Field(grant, "mic") == "UNAVAILABLE" && ExamWire.Problem(Encoding.UTF8.GetBytes(grant), "ExamGrantReport") is null, "the relay's start: the grant reported as the computer's, unavailable, in a message that meets the schema");
        h.Expect(started is not null && Effects(started, "applied").SequenceEqual([ExamController.CameraIndicatorShow]) && Effects(started, "failed").SequenceEqual([ExamController.CameraStart]) && ExamWire.Problem(Encoding.UTF8.GetBytes(started), "ExamStartAck") is null, "and the start acknowledged: the notice applied, the camera's start failed with its reason, in a message that meets the schema");
        h.Expect(notice.IsShowing && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither), "the real notice is on the screen, saying the exam is running with the camera and microphone off" + (notice.IsShowing ? "" : $" (not seen: {notice.Why()})"));

        relay.Send(Finish(first));
        string? ended = LiveVideoTests.Until(relay, "examEndAck");
        bool offAtEnd = !notice.IsShowing;
        h.Expect(ended is not null && offAtEnd && Effects(ended, "failed").Count == 0 && ExamWire.Problem(Encoding.UTF8.GetBytes(ended), "ExamEndAck") is null, "the exam's end: the notice cleared before the end is acknowledged, nothing failed");

        relay.Send(Begin(Guid.NewGuid()));
        h.Expect(LiveVideoTests.Until(relay, "examStartAck") is not null && notice.IsShowing, "another exam: the notice back on the screen");
        relay.Send($$"""{"type":"release","membershipId":"{{_examMembership:D}}","releasedAt":"2026-12-04T05:10:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        string? released = LiveVideoTests.Until(relay, "releaseAck");
        bool offAtRelease = !notice.IsShowing;
        h.Expect(released is not null && offAtRelease && !released.Contains("\"failed\":[{", StringComparison.Ordinal), "a release takes the notice away before it is acknowledged, with nothing failed");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static string Begin(Guid examSession) =>
        $$"""{"type":"examStart","examSessionId":"{{examSession:D}}","membershipId":"{{_examMembership:D}}","startedAt":"2026-12-04T05:00:00.000Z","windowEndsAt":"2026-12-04T06:00:00.000Z","effects":["CAMERA_INDICATOR_SHOW","CAMERA_START"],"scanRequired":false,"grantAlreadyGiven":false}""";

    private static string Finish(Guid examSession) =>
        $$"""{"type":"examEnd","examSessionId":"{{examSession:D}}","membershipId":"{{_examMembership:D}}","endedAt":"2026-12-04T05:30:00.000Z","reason":"ENDED_BY_PROCTOR","effects":["MIC_STOP","CAMERA_STOP","CAMERA_INDICATOR_CLEAR"]}""";

    // The effects an acknowledgement lists as applied, or as failed.
    private static List<string> Effects(string acknowledgement, string which)
    {
        using JsonDocument document = JsonDocument.Parse(acknowledgement);
        return [.. document.RootElement.GetProperty(which).EnumerateArray().Select(entry => (entry.ValueKind == JsonValueKind.Object ? entry.GetProperty("effect").GetString() : entry.GetString()) ?? "")];
    }
#endif

    private static void Assembled(Harness h)
    {
        h.Section("an exam on this computer, as the agent builds it: the notice says the exam is running with the camera and microphone off, and its end clears it (W35-S11-AC1, AC2)");

        // The controller and the notice made where the agent makes them, on this computer's own screen, scale and settings.
        using var ui = new InterfaceThread();
        (ExamController exam, WindowsExamNotice made, _) = WindowsExamMode.Make(ui, () => _ridge, () => (PrivacyState.Allowed, PrivacyState.Allowed));
        using WindowsExamNotice notice = made;
        Guid session = Guid.NewGuid(), membership = Guid.NewGuid();
        ExamStarted? started = exam.StartAsync(new ExamStart(session, membership, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership).GetAwaiter().GetResult();
        h.Expect(started is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Unavailable } }, "with no camera, microphone or question built yet, the grant is reported as the computer's: unavailable");
        h.Expect(started is not null && started.Outcome.Applied.SequenceEqual([ExamController.CameraIndicatorShow]) && started.Outcome.Failed.Single().Effect == ExamController.CameraStart, "the notice is shown and acknowledged; the camera's start is reported failed, with its reason");
        h.Expect(notice.IsShowing && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither), "and the notice says the exam is running with the camera and microphone off, in D117's words" + (notice.IsShowing ? "" : $" (not seen: {notice.Why()})"));
        EffectOutcome ended = exam.End(session, [ExamController.MicStop, ExamController.CameraStop, ExamController.CameraIndicatorClear]);
        h.Expect(ended.Failed.Count == 0 && !notice.IsShowing, "the exam's end clears it, acknowledged");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Design(Harness h)
    {
        h.Section("the exam notice drawn as the Mac's camera indicator: the accent as the fill, a border and a dot in the words' colour, one semibold line at the bottom centre (W35-S11-AC1, AC2, ADR-0091)");

        using var ui = new InterfaceThread();
        Rectangle area = new(0, 0, 1000, 700);
        int own = ui.Run(() =>
        {
            using var probe = new Form();
            return probe.DeviceDpi;
        });
        // A line short enough to stay one line at twice the scale, for the measures; wrapping is tried below on its own.
        string line = "Ridge High: your camera is on";
        var faults = new List<string>();
        foreach (int dpi in new[] { own, own * 5 / 4, own * 3 / 2, own * 2 })
        {
            using var notice = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => 100), () => area, _ => dpi);
            string? why = notice.Show(line);
            if (why is not null)
            {
                faults.Add($"{dpi}: not shown ({why})");
                continue;
            }

            using Bitmap picture = notice.Picture();
            faults.AddRange(DesignFaults(notice.Drawing(), picture, dpi, own, 100).Select(f => $"{dpi} dots per inch: {f}"));
        }

        h.Expect(faults.Count == 0, "at its display's scale, a quarter and a half again and twice it: 34 pixels high, the dot 10 pixels across and 14 in, the words 8 past the dot and 24 short of the right in Segoe UI Semibold at the Mac's 13 pixels, a 2-pixel border on all four edges, 24 pixels up from the bottom of the work area and centred on it, the dot and border in the words' colour on the school's accent" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(4))));

        faults.Clear();
        foreach (int text in new[] { 150, 225 })
        {
            using var sized = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => text), () => area, _ => own);
            _ = sized.Show(line);
            using Bitmap picture = sized.Picture();
            faults.AddRange(DesignFaults(sized.Drawing(), picture, own, own, text).Select(f => $"{text}% text: {f}"));
        }

        h.Expect(faults.Count == 0, "and at 150% and 225% text, the words, the notice, the dot and the space around the words grown with them" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(3))));

        using (var notice = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => 100), () => area, _ => own))
        {
            _ = notice.Show(line);
            long style = GetWindowLongPtrW(notice.Handle, -20).ToInt64();
            Rectangle bounds = notice.Drawing().Bounds;
            nint under = WindowFromPoint(new NativePoint(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2)));
            h.Expect((style & 0x00080000) != 0 && (style & 0x00000020) != 0 && GetAncestor(under, 2) != notice.Handle, "clicks pass through it to whatever is beneath, as through the Mac's: Windows never names it as the window under a point");
            h.Expect((style & 0x00000008) != 0 && (style & 0x08000000) != 0 && (style & 0x00000080) != 0, "above other windows, never activated and out of the taskbar");
            h.Expect((GetClassLongPtrW(notice.Handle, -26).ToInt64() & 0x00020000) != 0, "with Windows' drop shadow, so it is not lost over the exam paper");
        }

        (Color back, Color fore) = WindowsExamNotice.Palette(new ThemeTokens("Pale School", "#bbbbbb", "#cccccc", false, 1, null, null), highContrast: false);
        h.Expect(back.ToArgb() == ColorTranslator.FromHtml(IndicatorContent.DefaultAccent).ToArgb() && fore.ToArgb() == ColorTranslator.FromHtml(IndicatorContent.DefaultForeground).ToArgb(), "a school's colours that cannot be read on each other give way to Toesig's own");
        (Color noBack, Color noFore) = WindowsExamNotice.Palette(null, highContrast: false);
        h.Expect(noBack.ToArgb() == back.ToArgb() && noFore.ToArgb() == fore.ToArgb(), "and with no branding kept, Toesig's own");
        h.Expect(WindowsExamNotice.Palette(_ridge, highContrast: true) == (SystemColors.Highlight, SystemColors.HighlightText), "with a high-contrast theme on, Windows' highlight colours");

        using (var contrast = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => true, () => 100), () => area, _ => own))
        {
            string? shown = contrast.Show(line);
            NoticeDrawing drawn = contrast.Drawing();
            using Bitmap picture = contrast.Picture();
            Color fill = picture.GetPixel(drawn.Dot.Right + ((drawn.Words.Left - drawn.Dot.Right) / 2), Px(5, own)), edge = picture.GetPixel(0, picture.Height / 2);
            h.Expect(shown is null && drawn.Back.ToArgb() == SystemColors.Highlight.ToArgb() && drawn.Fore.ToArgb() == SystemColors.HighlightText.ToArgb() && Near(fill, SystemColors.Highlight) && Near(edge, SystemColors.HighlightText), $"and the real window, with a high-contrast theme on, is drawn in them ({fill} on the fill, {edge} at the border)");
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Guards(Harness h)
    {
        h.Section("nothing another program has can close, hide, move or drop the exam notice, a session's end included, and the watchdog puts it back (W35-S11-AC2)");

        using var ui = new InterfaceThread();
        Rectangle area = new(0, 0, 1000, 700);
        using var notice = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => 100), () => area);
        string line = StudentExamCopy.Notice("Ridge High", ExamAllowance.CameraAndMic);
        h.Expect(notice.Show(line) is null && notice.IsShowing, "shown, it is on the screen");
        nint window = notice.Handle;
        Rectangle placed = notice.Drawing().Bounds;

        _ = WindowMessages.Send(window, WindowMessages.Close, 0, 0, 2000);
        _ = WindowMessages.Send(window, 0x0112, 0xF060, 0, 2000);
        h.Expect(notice.IsShowing, "a close sent by another program, by message or from the system menu, is refused");
        nint? asked = WindowMessages.Send(window, 0x0011, 0, 0, 2000);
        _ = WindowMessages.Send(window, WindowMessages.Close, 0, 0, 2000);
        _ = WindowMessages.Send(window, 0x0016, 1, 0, 2000);
        _ = WindowMessages.Send(window, WindowMessages.Close, 0, 0, 2000);
        h.Expect(asked == 1 && notice.IsShowing && notice.Handle == window, "a session's end claimed by another program, Windows' question and its notice each followed by a close, is answered yes and closes nothing: the session is never held back, and only the agent's own end-of-session window ends the agent (the security review of W35-S11)");

        _ = ShowWindow(window, 0);
        h.Expect(Eventually.Reaches(() => notice.IsShowing ? 1 : 0, 1, TimeSpan.FromSeconds(3)), "hidden by another program, it is on the screen again");
        _ = SetWindowPos(window, 0, placed.Left + 200, placed.Top - 200, 0, 0, 0x0001 | 0x0004 | 0x0010);
        h.Expect(notice.Drawing().Bounds.Location == placed.Location, "moved by another program, it stays where the agent put it");
        _ = SetWindowPos(window, 1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        h.Expect((GetWindowLongPtrW(window, -20).ToInt64() & 0x00000008) != 0 && notice.IsShowing, "dropped below other windows by another program, it stays above them");
        _ = SetWindowLongPtrW(window, -20, new IntPtr(GetWindowLongPtrW(window, -20).ToInt64() & ~(0x00000008L | 0x00000020L)));
        long kept = GetWindowLongPtrW(window, -20).ToInt64();
        h.Expect((kept & 0x00000008) != 0 && (kept & 0x00000020) != 0, "its style changed by another program, it keeps being above others and letting clicks through");

        _ = SetLayeredWindowAttributes(window, 0, 60, 0x2);
        bool faint = !notice.IsShowing;
        h.Expect(faint && Eventually.Reaches(() => notice.IsShowing ? 1 : 0, 1, TimeSpan.FromSeconds(3)), "made see-through by another program, it is not counted as seen, and the watchdog makes it whole again");

        int before = notice.Restorations;
        _ = ShowWindow(window, 6);
        h.Expect(Eventually.Reaches(() => notice.IsShowing ? 1 : 0, 1, TimeSpan.FromSeconds(3)) && notice.Restorations > before, "minimised by another program, the watchdog puts it back and counts it");

        h.Expect(notice.Clear() is null && !notice.IsShowing && !IsWindowVisible(window), "cleared, it is off the screen, and says so");
        _ = WindowMessages.Send(window, WindowMessages.Close, 0, 0, 2000);
        h.Expect(notice.Show(line) is null && notice.IsShowing && notice.Handle == window, "and shown again, on it, in the same window: a close sent while it was off closed nothing either");

        // The message, and what the window is straight after it, in one turn of the interface thread: a message let through would resize the
        // window as it arrived, which the watchdog's next layout would hide.
        (Rectangle bounds, Rectangle afterBounds, float points, float afterPoints) = ui.Run(() =>
        {
            NoticeDrawing was = notice.Drawing();
            SetupTests.ScaleChanged((Form)Control.FromHandle(window)!, 40);
            NoticeDrawing now = notice.Drawing();
            return (was.Bounds, now.Bounds, was.FaceSize, now.FaceSize);
        });
        h.Expect(afterBounds == bounds && Math.Abs(afterPoints - points) < 0.01f && notice.IsShowing, $"a message saying it is at a scale Windows does not report is ignored as it arrives: the window keeps its size and its words theirs ({bounds} to {afterBounds})");

        // The interface held up, as a stuck one would be: clearing says the notice may still be on, never that it is off, though asking
        // whether it shows would then say no.
        Task held = Task.Run(() => ui.Run(() => Thread.Sleep(InterfaceThread.Patience + TimeSpan.FromSeconds(1.5))));
        Thread.Sleep(200);
        string? unsure = notice.Clear();
        try
        {
            held.Wait();
        }
        catch (AggregateException waited) when (waited.InnerException is TimeoutException)
        {
            // The hold's own call gave up waiting, as it should; the interface is free again once the sleep ends.
        }

        _ = Eventually.Reaches(() => ui.Run(() => 1), 1, TimeSpan.FromSeconds(5));
        h.Expect(unsure is { } stuck && stuck.Contains("may still be on the screen", StringComparison.Ordinal), $"an interface that does not answer: clearing says the notice may still be on the screen, never that it is off (the senior review of W35-S11; {unsure ?? "said nothing"})");

        using (var gone = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => 100), () => area))
        {
            _ = gone.Show(line);
            ui.Run(() => Control.FromHandle(gone.Handle)!.Dispose());
            h.Expect(gone.Show(line) is null && gone.IsShowing, "a window something destroyed is replaced at the next show, never kept");
            gone.Dispose();
            h.Expect(gone.Show(line) is { } why && why.Contains("closed for good", StringComparison.Ordinal) && !gone.IsShowing, "and once the agent has disposed of it, it is never shown again, and says why");
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Covering(Harness h)
    {
        h.Section("a window over any of the exam notice's words or its dot is seen as covering it, though clicks pass through the notice and Windows never names it under a point; one beside it is not (W35-S11-AC2)");

        using var ui = new InterfaceThread();
        Rectangle area = new(0, 0, 1000, 700);
        using var notice = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => 100), () => area);
        h.Expect(notice.Show(StudentExamCopy.Notice("Ridge High", ExamAllowance.CameraAndMic)) is null && notice.IsShowing, "shown, it is on the screen");
        NoticeDrawing drawn = notice.Drawing();
        Rectangle placed = drawn.Bounds;
        Rectangle words = new(placed.Left + drawn.Words.Left, placed.Top + drawn.Words.Top, drawn.Words.Width, drawn.Words.Height);
        Rectangle dot = new(placed.Left + drawn.Dot.Left, placed.Top + drawn.Dot.Top, drawn.Dot.Width, drawn.Dot.Height);

        // Windows of another kind, as a full-screen program's would be, each placed and asked about in one turn of the interface thread, so
        // the watchdog cannot put the notice back above them in between. Each is let be smaller than Windows' smallest window by default, so
        // it covers only what it is meant to.
        (string? Why, NoticeSight Sight) Seen(params Rectangle[] covers) => ui.Run(() =>
        {
            List<Form> forms = [.. covers.Select(bounds => new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, TopMost = true, ShowInTaskbar = false, MinimumSize = new Size(1, 1), Bounds = bounds })];
            try
            {
                foreach (Form form in forms)
                {
                    form.Show();
                    _ = SetWindowPos(form.Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                }

                return forms.Find(form => form.Bounds != covers[forms.IndexOf(form)]) is { } misplaced ? ($"a covering window misplaced at {misplaced.Bounds}", NoticeSight.Gone) : (notice.Why(), notice.Sight());
            }
            finally
            {
                foreach (Form form in forms)
                {
                    form.Close();
                    form.Dispose();
                }
            }
        });

        string? Under(params Rectangle[] covers) => Seen(covers).Why;
        (string? middle, NoticeSight middleSight) = Seen(new Rectangle(placed.Left + (placed.Width / 2) - 40, placed.Top - 10, 80, placed.Height + 20));
        h.Equal(middle, "covered by another window over its words", "a window over its middle covers it");
        h.Equal(middleSight, NoticeSight.Unseen, "and the camera is told the notice is drawn but not seen, so it holds its pictures back rather than stopping (ADR-0092 decision 4)");
        int third = words.Width / 3;
        string? sides = Under(new Rectangle(words.Left - 5, placed.Top - 10, third + 5, placed.Height + 20), new Rectangle(words.Right - third, placed.Top - 10, third + 5, placed.Height + 20));
        h.Equal(sides, "covered by another window over its words", "two windows over the two ends of its words, the middle left clear, cover it: any of its words hidden is enough");
        // Over the dot and a little round it, never as far as the words, 8 pixels on; at least 16 each way, Windows' smallest here.
        string? overDot = Under(new Rectangle(dot.Left - 4, dot.Top - 4, dot.Width + 6, dot.Height + 8));
        h.Equal(overDot, "covered by another window over its dot", "a window over its dot alone covers it");
        string? beside = Under(new Rectangle(placed.Left, placed.Top - 60, placed.Width, 50));
        h.Equal(beside, null, "a window just above it, touching none of it, does not");
        h.Expect(Eventually.Reaches(() => notice.IsShowing ? 1 : 0, 1, TimeSpan.FromSeconds(3)) && notice.Sight() == NoticeSight.Seen, "and with those windows gone, it is seen again, and the camera is told so");
        _ = notice.Clear();
        h.Equal(notice.Sight(), NoticeSight.Gone, "cleared, the camera is told it is gone");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Words(Harness h)
    {
        h.Section("a sentence wider than the work area wraps and is never cut, and Narrator reads the notice and is told when it changes (W35-S11-AC1)");

        using var alerts = new AccessibilityTests.AlertListener();
        using var ui = new InterfaceThread();
        Rectangle narrow = new(0, 0, 420, 700);
        using var notice = new WindowsExamNotice(ui, () => _ridge with { DisplayName = new string('W', 60) }, new IndicatorSettings(() => false, () => 100), () => narrow);
        string line = StudentExamCopy.Notice(new string('W', 60), ExamAllowance.CameraAndMic);
        h.Expect(notice.Show(line) is null && notice.IsShowing, "a long school's name on a narrow display: shown, and seen");
        NoticeDrawing drawn = notice.Drawing();
        int dpi = drawn.Dpi;
        h.Expect(drawn.Bounds.Width <= narrow.Width - (2 * Px(20, dpi)) && drawn.Bounds.Height > Px(34, dpi), $"it wraps within the work area, the notice growing up by it ({drawn.Bounds} in {narrow})");
        using var face = new Font("Segoe UI Semibold", drawn.FaceSize);
        Size needed = TextRenderer.MeasureText(line, face, new Size(drawn.Words.Width, int.MaxValue), Wrapping);
        h.Expect(new Rectangle(Point.Empty, drawn.Bounds.Size).Contains(drawn.Words) && needed.Width <= drawn.Words.Width && needed.Height <= drawn.Words.Height + 1, $"and every word is inside it, its widest line within the words' width: none is cut ({needed} in {drawn.Words.Size})");

        nint window = notice.Handle;
        AccessibleObject? read = ui.Run(() => Control.FromHandle(window)?.AccessibilityObject);
        h.Expect(ui.Run(() => read?.Name) == line && ui.Run(() => read?.Role) == AccessibleRole.Alert, "Narrator reads its sentence, as the Mac's VoiceOver reads its own, and it is an alert, as the banner is");
        h.Expect(alerts.WaitFor(window, 1), "shown: Windows is told of an alert from it, which Narrator reads by its name");
        _ = notice.Show(line);
        h.Expect(!alerts.WaitFor(window, 2, TimeSpan.FromMilliseconds(500)), "shown again saying the same, it is not announced again");
        string other = StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither);
        _ = notice.Show(other);
        h.Expect(notice.Drawing().Line == other && ui.Run(() => read?.Name) == other && alerts.WaitFor(window, 2), "when the sentence changes, it is the new one that is drawn, read and announced");
        _ = notice.Clear();
        _ = notice.Show(other);
        h.Expect(alerts.WaitFor(window, 3), "cleared and shown again, it is announced again, though the words are the same");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    // Each way the notice can differ from the Mac's at a scale and text size.
    private static List<string> DesignFaults(NoticeDrawing drawn, Bitmap picture, int dpi, int own, int text)
    {
        var faults = new List<string>();
        int grown(int logical) => Px(logical, dpi) * text / 100;
        if (drawn.Dpi != dpi)
        {
            faults.Add($"laid out at {drawn.Dpi}, not {dpi}");
        }

        if (Math.Abs(drawn.Bounds.Height - grown(34)) > 1)
        {
            faults.Add($"{drawn.Bounds.Height} high, not {grown(34)}");
        }

        if (drawn.Dot.Left != Px(14, dpi) || drawn.Dot.Width != grown(10) || drawn.Dot.Height != grown(10) || Math.Abs((drawn.Dot.Top + (drawn.Dot.Height / 2)) - (drawn.Bounds.Height / 2)) > 1)
        {
            faults.Add($"the dot at {drawn.Dot}, not {grown(10)} across, {Px(14, dpi)} in and centred");
        }

        if (drawn.Words.Left - drawn.Dot.Right != grown(8) || drawn.Bounds.Width - drawn.Words.Right != grown(24))
        {
            faults.Add($"words {drawn.Words.Left - drawn.Dot.Right} past the dot and {drawn.Bounds.Width - drawn.Words.Right} from the right, not {grown(8)} and {grown(24)}");
        }

        if (drawn.Border != Px(2, dpi))
        {
            faults.Add($"a {drawn.Border}-pixel border");
        }

        float points = 9.75f * text / 100f * dpi / own;
        if (Math.Abs(drawn.FaceSize - points) > 0.06f)
        {
            faults.Add($"words at {drawn.FaceSize} points, not {points}");
        }

        if (drawn.Bounds.Bottom != drawn.Area.Bottom - Px(24, dpi) || Math.Abs(drawn.Bounds.Left - (drawn.Area.Left + ((drawn.Area.Width - drawn.Bounds.Width) / 2))) > 1)
        {
            faults.Add($"at {drawn.Bounds} in {drawn.Area}, not 24 up and centred");
        }

        if (drawn.Back.ToArgb() != ColorTranslator.FromHtml("#1a4d8f").ToArgb() || drawn.Fore.ToArgb() != Color.White.ToArgb())
        {
            faults.Add($"in {drawn.Back} and {drawn.Fore}");
        }

        // What is really drawn: the border on all four edges and the dot in the words' colour, the fill in the accent.
        Color left = picture.GetPixel(0, picture.Height / 2), right = picture.GetPixel(picture.Width - 1, picture.Height / 2);
        Color top = picture.GetPixel(picture.Width / 2, 0), bottom = picture.GetPixel(picture.Width / 2, picture.Height - 1);
        if (!Near(left, drawn.Fore) || !Near(right, drawn.Fore) || !Near(top, drawn.Fore) || !Near(bottom, drawn.Fore))
        {
            faults.Add($"the border drawn {left} left, {right} right, {top} at the top and {bottom} at the bottom");
        }

        Color dot = picture.GetPixel(drawn.Dot.Left + (drawn.Dot.Width / 2), drawn.Dot.Top + (drawn.Dot.Height / 2));
        Color fill = picture.GetPixel(drawn.Dot.Right + ((drawn.Words.Left - drawn.Dot.Right) / 2), Px(5, dpi));
        if (!Near(dot, drawn.Fore) || !Near(fill, drawn.Back))
        {
            faults.Add($"drawn {dot} at the dot and {fill} on the fill");
        }

        return faults;
    }

    private static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) <= 24;

    private static int Px(int logical, int dpi) => (int)Math.Round(logical * dpi / 96.0, MidpointRounding.AwayFromZero);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrW(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtrW(nint window, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern IntPtr GetClassLongPtrW(nint window, int index);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
