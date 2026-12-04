using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S11-AC1) @ac(W35-S11-AC2) The exam notice on Windows, which is also the camera's indicator (ADR-0091, as the Mac's camera
/// indicator): drawn at the bottom centre of the main display's work area in the school's accent, a border and a dot in its words'
/// colour and one sentence in D117's words, at each scale and text size; clicks pass through it; nothing another program has can close,
/// hide, move or drop it below other windows, and the watchdog puts it back; a window over its middle is seen as covering it; a sentence
/// wider than the work area wraps and is never cut; Narrator reads it. On the real window on this computer's screen.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExamNoticeTests
{
    private static readonly ThemeTokens _ridge = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);

    public static void Run(Harness h)
    {
        Design(h);
        Guards(h);
        Words(h);
        Assembled(h);
    }

    private static void Assembled(Harness h)
    {
        h.Section("an exam on this computer, as the agent builds it: the notice says the exam is running with the camera and microphone off, and its end clears it (W35-S11-AC1, AC2)");

        using var ui = new InterfaceThread();
        var none = new NotYetBuilt();
        using var notice = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => 100), () => new Rectangle(0, 0, 1000, 700));
        var exam = new ExamController(notice, none, none, none, () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Ridge High");
        Guid session = Guid.NewGuid(), membership = Guid.NewGuid();
        ExamStarted? started = exam.StartAsync(new ExamStart(session, membership, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership).GetAwaiter().GetResult();
        h.Expect(started is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Unavailable } }, "with no camera, microphone or question built yet, the grant is reported as the computer's: unavailable");
        h.Expect(started is not null && started.Outcome.Applied.SequenceEqual([ExamController.CameraIndicatorShow]) && started.Outcome.Failed.Single().Effect == ExamController.CameraStart, "the notice is shown and acknowledged; the camera's start is reported failed, with its reason");
        h.Expect(notice.IsShowing && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither), "and the notice says the exam is running with the camera and microphone off, in D117's words");
        EffectOutcome ended = exam.End(session, [ExamController.MicStop, ExamController.CameraStop, ExamController.CameraIndicatorClear]);
        h.Expect(ended.Failed.Count == 0 && !notice.IsShowing, "the exam's end clears it, acknowledged");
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

            faults.AddRange(DesignFaults(notice.Drawing(), notice.Picture(), dpi, own, 100).Select(f => $"{dpi} dots per inch: {f}"));
        }

        h.Expect(faults.Count == 0, "at its display's scale, a quarter and a half again and twice it: 34 pixels high, the dot 10 pixels across and 14 in, the words 32 in and 14 short of the right in Segoe UI Semibold at the Mac's 13 pixels, a 2-pixel border, 24 pixels up from the bottom of the work area and centred on it, the dot and border in the words' colour on the school's accent" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(4))));

        faults.Clear();
        foreach (int text in new[] { 150, 225 })
        {
            using var sized = new WindowsExamNotice(ui, () => _ridge, new IndicatorSettings(() => false, () => text), () => area, _ => own);
            _ = sized.Show(line);
            faults.AddRange(DesignFaults(sized.Drawing(), sized.Picture(), own, own, text).Select(f => $"{text}% text: {f}"));
        }

        h.Expect(faults.Count == 0, "and at 150% and 225% text, the words, the notice and the dot grown with them" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(3))));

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
    }

    private static void Guards(Harness h)
    {
        h.Section("nothing another program has can close, hide, move or drop the exam notice, a window over it is seen, and the watchdog puts it back (W35-S11-AC2)");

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

        // A window of another kind over its middle, as a full-screen program's would be: the notice is not seen while it is there.
        Form cover = ui.Run(() =>
        {
            var form = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, TopMost = true, ShowInTaskbar = false, Bounds = new Rectangle(placed.Left + (placed.Width / 2) - 40, placed.Top - 10, 80, placed.Height + 20) };
            form.Show();
            return form;
        });
        _ = SetWindowPos(cover.Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        bool hidden = !notice.IsShowing;
        ui.Run(cover.Close);
        h.Expect(hidden, "a window above it covering its middle is seen as covering it, though clicks pass through the notice and Windows never names it under a point");
        h.Expect(Eventually.Reaches(() => notice.IsShowing ? 1 : 0, 1, TimeSpan.FromSeconds(3)), "and once that window goes, it is seen again");

        notice.Clear();
        h.Expect(!notice.IsShowing && !IsWindowVisible(window), "cleared, it is off the screen");
        h.Expect(notice.Show(line) is null && notice.IsShowing, "and shown again, on it");

        float points = notice.Drawing().FaceSize;
        ui.Run(() => SetupTests.ScaleChanged((Form)Control.FromHandle(window)!, 40));
        ui.Run(() => { });
        h.Expect(Math.Abs(notice.Drawing().FaceSize - points) < 0.01f && notice.IsShowing, "a message saying it is at a scale Windows does not report is ignored: its words keep their size");
    }

    private static void Words(Harness h)
    {
        h.Section("a sentence wider than the work area wraps and is never cut, and Narrator reads the notice (W35-S11-AC1)");

        using var ui = new InterfaceThread();
        Rectangle narrow = new(0, 0, 420, 700);
        using var notice = new WindowsExamNotice(ui, () => _ridge with { DisplayName = new string('W', 60) }, new IndicatorSettings(() => false, () => 100), () => narrow);
        string line = StudentExamCopy.Notice(new string('W', 60), ExamAllowance.CameraAndMic);
        h.Expect(notice.Show(line) is null && notice.IsShowing, "a long school's name on a narrow display: shown, and seen");
        NoticeDrawing drawn = notice.Drawing();
        int dpi = drawn.Dpi;
        h.Expect(drawn.Bounds.Width <= narrow.Width - (2 * Px(20, dpi)) && drawn.Bounds.Height > Px(34, dpi), $"it wraps within the work area, the notice growing up by it ({drawn.Bounds} in {narrow})");
        using var face = new Font("Segoe UI Semibold", drawn.FaceSize);
        h.Expect(new Rectangle(Point.Empty, drawn.Bounds.Size).Contains(drawn.Words) && TextRenderer.MeasureText(line, face, new Size(drawn.Words.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height <= drawn.Words.Height + 1, "and every word is inside it: none is cut");

        AccessibleObject? read = ui.Run(() => Control.FromHandle(notice.Handle)?.AccessibilityObject);
        h.Expect(ui.Run(() => read?.Name) == line && ui.Run(() => read?.Role) == AccessibleRole.StaticText, "Narrator reads its sentence, as the Mac's VoiceOver reads its own");
        string other = StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither);
        _ = notice.Show(other);
        h.Expect(notice.Drawing().Line == other && ui.Run(() => read?.Name) == other, "and when the sentence changes, it is the new one that is drawn and read");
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

        if (drawn.Words.Left != Px(32, dpi) || drawn.Bounds.Width - drawn.Words.Right != Px(14, dpi))
        {
            faults.Add($"words at {drawn.Words.Left} to {drawn.Bounds.Width - drawn.Words.Right} from the right");
        }

        if (drawn.Dot.Left != Px(14, dpi) || Math.Abs(drawn.Dot.Width - grown(10)) > 1 || Math.Abs((drawn.Dot.Top + (drawn.Dot.Height / 2)) - (drawn.Bounds.Height / 2)) > 1)
        {
            faults.Add($"the dot at {drawn.Dot}");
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

        // What is really drawn: the border and the dot in the words' colour, the fill in the accent.
        Color border = picture.GetPixel(0, picture.Height / 2), dot = picture.GetPixel(drawn.Dot.Left + (drawn.Dot.Width / 2), drawn.Dot.Top + (drawn.Dot.Height / 2));
        Color fill = picture.GetPixel(drawn.Dot.Right + ((drawn.Words.Left - drawn.Dot.Right) / 2), Px(5, dpi));
        if (!Near(border, drawn.Fore) || !Near(dot, drawn.Fore) || !Near(fill, drawn.Back))
        {
            faults.Add($"drawn {border} at the border, {dot} at the dot and {fill} on the fill");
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
