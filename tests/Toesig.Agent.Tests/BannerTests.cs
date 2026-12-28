using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S10-AC1) @ac(W35-S10-AC2) The banner (as W24-S8 and W30 on macOS, ADR-0035 as amended): it says what supervision is happening in
/// the owner's words, "enhanced screen view" among them (D105), wraps, can be made smaller by the student and moved by the student's own
/// mouse, and nothing a student or another program has can close or hide it; smaller, it still names the school and says it can see this
/// screen; moved, it stays wholly inside a display's work area; each admission starts it full at the top centre; and a release clears it.
/// On the real window on this computer's screen.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class BannerTests
{
    public static void Run(Harness h)
    {
        Layout(h);
        Window(h);
        Design(h);
        Render(h);
    }

    // @ac(W35-S22-AC16) The banner as the agent draws it, written as pictures for the owner to see beside the Mac's (W30-S8-AC2), as the
    // Mac's tests write theirs, and only when TOESIG_RENDER_DIR names a folder: an ordinary school full and made smaller, and a long name
    // and room in a wide work area and a narrow one.
    private static void Render(Harness h)
    {
        string? folder = Environment.GetEnvironmentVariable("TOESIG_RENDER_DIR");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        h.Section("the banner as the agent draws it, written as pictures for the owner (W35-S22-AC16, as W30-S8-AC2)");
        Directory.CreateDirectory(folder);
        using var ui = new InterfaceThread();
        var ordinary = new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9 Mathematics", "Ms Dube is watching");
        var lengthy = new IndicatorContent("Sunnyside Combined Primary and High School of the Eastern Cape", "#7a2e8f", "#ffffff", false, null, "Grade 11 Physical Sciences, Paper 2 (Chemistry), Supervised Assessment", "Ms Dube, Mr Naidoo and Mrs van der Merwe are watching");
        var written = new List<string>();
        void Write(string name, IndicatorContent content, Rectangle area, bool smaller)
        {
            using var indicator = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 100), () => area, _ => 96);
            indicator.Show(content);
            if (smaller)
            {
                indicator.PressSize();
            }

            using Bitmap picture = indicator.Picture();
            string path = Path.Combine(folder, $"windows-banner-{name}.png");
            picture.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            written.Add($"{name} {picture.Width}x{picture.Height}");
            indicator.Clear();
        }

        Write("ordinary-full", ordinary, new Rectangle(0, 0, 1280, 700), smaller: false);
        Write("ordinary-smaller", ordinary, new Rectangle(0, 0, 1280, 700), smaller: true);
        Write("long-1024", lengthy, new Rectangle(0, 0, 1024, 700), smaller: false);
        Write("long-640", lengthy, new Rectangle(0, 0, 640, 700), smaller: false);
        h.Expect(written.Count == 4 && Directory.EnumerateFiles(folder, "windows-banner-*.png").Count() >= 4, $"four pictures written to {folder}: {string.Join(", ", written)}");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed");
    }

    private static void Design(Harness h)
    {
        h.Section("the banner drawn as the Mac's: the school's accent as the fill, centred lines in Windows' faces, the Mac's measures at each scale, a borderless size control, the window's shadow (ADR-0087)");

        using var ui = new InterfaceThread();

        // A working area inside any display the tests run on, and the scale Windows reports for the banner's window given too, so a scale
        // can be tried as Windows makes one: the scale reported, then its message.
        Rectangle area = new(0, 0, 1000, 700);
        var content = new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9 Mathematics", "Ms Dube is watching");
        int scale = 96;
        using (var indicator = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 100), () => area, _ => scale))
        {
            indicator.Show(content);
            int own = ui.Run(() => Control.FromHandle(indicator.Handle)!.DeviceDpi);
            var faults = new List<string>();
            foreach (int dpi in new[] { own, own * 5 / 4, own * 3 / 2, own * 2 })
            {
                scale = dpi;
                ui.Run(() => SetupTests.ScaleChanged((Form)Control.FromHandle(indicator.Handle)!, dpi));
                ui.Run(() => { });
                faults.AddRange(DesignFaults(indicator.Drawing(), indicator.Picture(), dpi, own, plus: false).Select(f => $"{dpi} dots per inch: {f}"));
            }

            scale = own;
            ui.Run(() => SetupTests.ScaleChanged((Form)Control.FromHandle(indicator.Handle)!, own));
            ui.Run(() => { });
            h.Expect(faults.Count == 0, "at its display's scale, a quarter and a half again and twice it: 16 pixels at the side and 7 above and below, each line that does not wrap 18 from the next, the room's line in Segoe UI Semibold and the rest in Segoe UI at the Mac's 13 pixels, every line's ink centred in it, and the size control 26 pixels square, 8 in from the right and 5 down, borderless, its minus in the words' colour on the school's accent" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(4))));

            // At Windows' larger text sizes, everything grown with the words, the size control too.
            foreach (int text in new[] { 150, 225 })
            {
                using var sized = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => text), () => area, _ => own);
                sized.Show(content);
                faults.AddRange(DesignFaults(sized.Drawing(), sized.Picture(), own, own, plus: false, text).Select(f => $"{text}% text: {f}"));
            }

            h.Expect(faults.Count == 0, "and at 150% and 225% text, the words, their lines and the size control grown with them" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(3))));

            indicator.PressSize();
            BannerDrawing small = indicator.Drawing();
            h.Expect(small.Plus && DesignFaults(small, indicator.Picture(), own, own, plus: true).Count == 0, "made smaller, its one line centred and its control a plus, drawn as the Mac's");
            indicator.PressSize();

            BannerDrawing drawn = indicator.Drawing();
            Rectangle window = ui.Run(() => Control.FromHandle(indicator.Handle)!.Bounds);
            h.Expect((drawn.ClassStyle & 0x00020000) != 0, "with Windows' drop shadow, so the bar is not lost over whatever the student has open");
            h.Expect(window.Top == area.Top + Px(16, own) && Math.Abs(window.Left - (area.Left + ((area.Width - window.Width) / 2))) <= 1, $"opened at the top centre of the display, 16 pixels down ({window})");

            // A message saying the window is at a scale Windows does not report: another program's, ignored.
            float points = drawn.Lines[0].Points;
            ui.Run(() => SetupTests.ScaleChanged((Form)Control.FromHandle(indicator.Handle)!, 40));
            ui.Run(() => { });
            BannerDrawing faked = indicator.Drawing();
            h.Expect(Math.Abs(faked.Lines[0].Points - points) < 0.01f && faked.Unseen is null && indicator.IsShowing, $"told by a message it is at 40 dots per inch while Windows says {own}, its words keep their size ({faked.Lines[0].Points} points) and it is still seen");
        }

        // The school's logo, at the left of the words, 16 pixels in, the words 12 beyond it.
        var branded = content with { HasLogo = true, Logo = Png(64, 32) };
        using (var logo = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 100), () => area))
        {
            logo.Show(branded);
            BannerDrawing drawn = logo.Drawing();
            int dpi = drawn.Dpi;
            h.Expect(drawn.Logo.Left == Px(16, dpi) && drawn.Logo.Height == Px(32, dpi) && drawn.Words.Left == drawn.Logo.Right + Px(12, dpi) && drawn.Logo.Top >= 0 && drawn.Logo.Bottom <= drawn.Client.Height, $"the school's logo at the left, 16 pixels in, and the words 12 pixels beyond it ({drawn.Logo}, words {drawn.Words})");
        }

        // A school name of 120 characters, the most the server accepts, on a narrow display: the sentence wraps and is whole.
        string school = string.Join(" ", Enumerable.Repeat("Riverside Community", 8))[..120];
        var named = new IndicatorContent(school, "#1a4d8f", "#ffffff", false, null, null, null);
        using (var narrow = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 100), () => new Rectangle(0, 0, 600, 500)))
        {
            string refused = Shown(narrow, named);
            BannerDrawing drawn = narrow.Drawing();
            BannerLineDrawn? sentence = drawn.Lines.FirstOrDefault(l => l.Text.EndsWith("is supervising this computer", StringComparison.Ordinal));
            h.Expect(sentence is not null && sentence.Text == named.Lines.Single(l => l.StartsWith(school, StringComparison.Ordinal)) && sentence.Bounds.Height > Px(18, drawn.Dpi) && drawn.Client.Width <= 600 && drawn.Lines.All(l => new Rectangle(Point.Empty, drawn.Client).Contains(l.Bounds)) && refused.Length == 0, $"a 120-character school name wraps on a narrow display and the sentence is whole, never cut ({sentence?.Bounds} in {drawn.Client}{refused})");
        }

        // Every field at its protocol bound at Windows' largest text size on a short display: smaller, then smaller text, never a line cut
        // away; and on a display too small for any of it, capture refused.
        var vast = new IndicatorContent(new string('S', 120), "#1a4d8f", "#ffffff", false, null, string.Join(" ", Enumerable.Repeat("Room", 40)), string.Join(" ", Enumerable.Repeat("Watcher", 37)), LiveVideo: true);
        using (var shortDisplay = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 225), () => new Rectangle(0, 0, 911, 300)))
        {
            string refused = Shown(shortDisplay, vast);
            BannerDrawing drawn = shortDisplay.Drawing();
            var client = new Rectangle(Point.Empty, drawn.Client);
            h.Expect(drawn.Size == IndicatorSize.Compact && drawn.Unseen is null && drawn.Client.Height <= 150 && drawn.Lines.All(l => client.Contains(l.Bounds)) && shortDisplay.IsShowing && refused.Length == 0, $"every field at its bound at 225% text on a display 300 pixels high: drawn smaller rather than over half the display, every line whole inside it, and still seen ({drawn.Size}, {drawn.Client}{refused})");
        }

        using (var shorter = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 225), () => new Rectangle(0, 0, 911, 200)))
        {
            string refused = Shown(shorter, vast);
            BannerDrawing drawn = shorter.Drawing();
            var client = new Rectangle(Point.Empty, drawn.Client);
            h.Expect(drawn.Size == IndicatorSize.Compact && drawn.Lines.All(l => l.Points < 9.75f * 2.25f - 0.05f) && drawn.Unseen is null && drawn.Lines.All(l => client.Contains(l.Bounds)) && refused.Length == 0, $"and on one 200 pixels high, where not even the smaller banner fits at 225%, its words in a smaller text until it does, every line whole ({string.Join(", ", drawn.Lines.Select(l => l.Points))} points{refused})");
        }

        using (var tiny = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 100), () => new Rectangle(0, 0, 150, 60)))
        {
            bool refused = false;
            try
            {
                tiny.Show(vast);
            }
            catch (IndicatorException)
            {
                refused = true;
            }

            h.Expect(refused && !tiny.IsShowing && tiny.Drawing().Unseen == "its words do not fit the display's work area at any size", $"on a work area too small for its words at any size, it says so and capture is refused, rather than a line cut away ({tiny.Drawing().Unseen})");
        }

        // Made in a session at another scale from its display's, as when a person signs in at 150% and the display is at 100%: the faces
        // scaled once, and each line's words fit the line drawn, before and after its words change.
        foreach (int session in new[] { 144, 64 })
        {
            string fault = SetupTests.AtDpi(session, () =>
            {
                using var other = new WindowsIndicator(ui, new IndicatorSettings(() => false, () => 100));
                other.Show(content);
                string first = SessionFault(other.Drawing(), session);
                other.Show(content with { Watchers = "Ms Dube and Mr Naidoo are watching" });
                return first + SessionFault(other.Drawing(), session);
            });
            h.Expect(fault.Length == 0, $"made in a session at {session} dots per inch on its display's own scale: each face scaled once, to the display, and each line's words fit the line drawn, before and after its words change{fault}");
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    // What differs from the Mac's banner in what was drawn, at a scale: the measures exact, the faces, and in the picture each line's ink
    // centred in it and the control's ink a bar or a cross clear of its edges, in the words' colour, on the fill.
    private static List<string> DesignFaults(BannerDrawing drawn, Bitmap picture, int dpi, int own, bool plus, int text = 100)
    {
        var faults = new List<string>();
        using (picture)
        {
            float points = 9.75f * text / 100 * dpi / own;
            using var face = new Font("Segoe UI", points);
            int line = Math.Max(Px(18 * text / 100, dpi), TextRenderer.MeasureText("Ag", face, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height);
            if (drawn.Words.Left != Px(16, dpi) || drawn.Words.Top != Px(7, dpi) || drawn.Lines.Any(l => l.Bounds.Height != line))
            {
                faults.Add($"the words at {drawn.Words} with lines {string.Join(", ", drawn.Lines.Select(l => l.Bounds.Height))}, where 16 and 7 in and lines {line} apart were wanted");
            }

            int side = Px(26 * text / 100, dpi);
            if (drawn.Client.Height != Math.Max((2 * Px(7, dpi)) + drawn.Lines.Sum(l => l.Bounds.Height), side + Px(10, dpi)) || drawn.Control != new Rectangle(drawn.Client.Width - side - Px(8, dpi), Px(5, dpi), side, side) || drawn.Control.IntersectsWith(drawn.Words))
            {
                faults.Add($"the control at {drawn.Control} in {drawn.Client}");
            }

            bool roomFirst = drawn.Lines.Count > 1;
            if (drawn.Lines.Select((l, i) => (l, i)).Any(x => Math.Abs(x.l.Points - points) > 0.05f || (x.i == 0 && roomFirst ? !(x.l.Face == "Segoe UI Semibold" || x.l.Bold) : x.l.Face != "Segoe UI" || x.l.Bold)))
            {
                faults.Add($"the faces {string.Join(", ", drawn.Lines.Select(l => $"{l.Face} {l.Points}"))}");
            }

            foreach (BannerLineDrawn l in drawn.Lines)
            {
                Rectangle? ink = Ink(picture, l.Bounds, drawn.Fill);
                if (ink is not { } i || Math.Abs((i.Left + i.Right) - (l.Bounds.Left + l.Bounds.Right)) > Px(4, dpi))
                {
                    faults.Add($"{l.Text}'s ink at {ink} is not centred in {l.Bounds}");
                }
            }

            Rectangle? mark = Ink(picture, drawn.Control, drawn.Fill);
            int length = Math.Max(4, drawn.Control.Width * 2 / 5), thick = Math.Max(2, drawn.Control.Width / 13);
            bool shaped = mark is { } m && m.Left > drawn.Control.Left && m.Right < drawn.Control.Right && m.Top > drawn.Control.Top && m.Bottom < drawn.Control.Bottom
                && Math.Abs(m.Width - length) <= 1 && Math.Abs(m.Height - (plus ? length : thick)) <= 1;
            if (!shaped || drawn.ControlBack != drawn.Fill || picture.GetPixel(drawn.Control.Left + 1, drawn.Control.Top + 1).ToArgb() != drawn.Fill.ToArgb() || drawn.Plus != plus)
            {
                faults.Add($"the control's ink at {mark} in {drawn.Control}, not a borderless {(plus ? "plus" : "minus")} {length} by {(plus ? length : thick)}");
            }
        }

        return faults;
    }

    // Each face scaled once from the session's scale to the display's, and each line's words, measured in the face drawn, fitting it.
    private static string SessionFault(BannerDrawing drawn, int session)
    {
        float wanted = 9.75f * drawn.Dpi / session;
        string faults = "";
        foreach (BannerLineDrawn l in drawn.Lines)
        {
            using var face = new Font(l.Face, l.Points, l.Bold ? FontStyle.Bold : FontStyle.Regular);
            int needed = TextRenderer.MeasureText(l.Text, face, new Size(l.Bounds.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl).Height;
            if (Math.Abs(l.Points - wanted) > 0.05f || needed > l.Bounds.Height)
            {
                faults += $"; {l.Text} at {l.Points} points where {wanted} were wanted, needing {needed} of {l.Bounds.Height}";
            }
        }

        return faults;
    }

    // The smallest rectangle holding every pixel in box that is not the fill, or nothing.
    private static Rectangle? Ink(Bitmap picture, Rectangle box, Color fill)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = Math.Max(0, box.Top); y < Math.Min(picture.Height, box.Bottom); y++)
        {
            for (int x = Math.Max(0, box.Left); x < Math.Min(picture.Width, box.Right); x++)
            {
                Color c = picture.GetPixel(x, y);
                if (Math.Abs(c.R - fill.R) + Math.Abs(c.G - fill.G) + Math.Abs(c.B - fill.B) > 60)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return right < 0 ? null : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }

    // The banner shown, or why it refused to be, as words for a failing check's message rather than a suite cut short.
    private static string Shown(WindowsIndicator indicator, IndicatorContent content)
    {
        try
        {
            indicator.Show(content);
            return "";
        }
        catch (IndicatorException refusal)
        {
            return $"; refused: {refusal.Message}";
        }
    }

    private static int Px(int logical, int dpi) => (int)Math.Round(logical * dpi / 96.0, MidpointRounding.AwayFromZero);

    private static byte[] Png(int width, int height)
    {
        using var picture = new Bitmap(width, height);
        using (Graphics g = Graphics.FromImage(picture))
        {
            g.Clear(Color.Orange);
        }

        using var stream = new MemoryStream();
        picture.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    private static void Layout(Harness h)
    {
        h.Section("the banner's two sizes and its place, as the macOS agent's (W35-S10-AC1)");

        var content = new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9 Mathematics", "Ms Dube is watching", LiveVideo: true);
        h.Expect(IndicatorLayout.Lines(content, IndicatorSize.Full).Contains(IndicatorContent.LiveVideoLine) && IndicatorContent.LiveVideoLine == "Enhanced screen view is on", "full, it says what supervision is happening, enhanced screen view by the words the owner approved (D105)");
        h.Equal(IndicatorLayout.Lines(content with { LiveVideo = false }, IndicatorSize.Compact).Single(), "Ridge High can see this screen", "smaller, one line that still names the school and says it can see this screen: never less");
        h.Equal(IndicatorLayout.Lines(content, IndicatorSize.Compact).Single(), "Ridge High can see this screen. Enhanced screen view is on", "and while enhanced screen view is on, smaller still says so (W35-S12)");
        h.Equal(IndicatorLayout.CompactLine(IndicatorContent.Unbranded("Grade 9")), "Toesig can see this screen. School branding unavailable", "and without the school's branding, smaller still says so");
        h.Expect(IndicatorLayout.ControlLabel(IndicatorSize.Full) == "Make the banner smaller" && IndicatorLayout.ControlLabel(IndicatorSize.Compact) == "Make the banner larger", "its one control is named for which way it goes");
        var area = new Rectangle(0, 0, 1000, 700);
        h.Expect(IndicatorLayout.Clamp(new Point(-50, -50), new Size(200, 40), area) == new Point(0, 0) && IndicatorLayout.Clamp(new Point(950, 690), new Size(200, 40), area) == new Point(800, 660), "a place off the screen is brought back so the whole banner is inside the work area");
        h.Expect(IndicatorLayout.Clamp(new Point(300, 300), new Size(1200, 40), area) == new Point(0, 300), "and one wider than the area is pinned to its left, keeping the part that names who is supervising");
    }

    private static void Window(Harness h)
    {
        h.Section("the real banner: made smaller, moved by the student's mouse, never closed (W35-S10-AC1, AC2)");

        using var ui = new InterfaceThread();
        using var indicator = new WindowsIndicator(ui);
        var content = new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9 Mathematics", "Ms Dube is watching", LiveVideo: true);
        indicator.Show(content);
        IntPtr window = indicator.Handle;
        NativeMethods.GetWindowRect(window, out Rect full);
        Rectangle area = Screen(window);
        h.Expect(indicator.CurrentSize == IndicatorSize.Full && Math.Abs(((full.Left + full.Right) / 2) - ((area.Left + area.Right) / 2)) <= 2, "it starts full, at the top centre");

        indicator.PressSize();
        NativeMethods.GetWindowRect(window, out Rect small);
        h.Expect(indicator.CurrentSize == IndicatorSize.Compact && small.Bottom - small.Top < full.Bottom - full.Top && indicator.IsShowing, "the student's press makes it smaller, and it is still on the screen");
        h.Expect(indicator.SizeControl().Name == "Make the banner larger", "the control now says it makes the banner larger");
        indicator.PressSize();
        h.Expect(indicator.CurrentSize == IndicatorSize.Full && indicator.SizeControl().Name == "Make the banner smaller", "and larger again");

        NativeMethods.GetWindowRect(window, out Rect before);
        indicator.DragBy(-120, 200);
        NativeMethods.GetWindowRect(window, out Rect moved);
        h.Expect(moved.Left == before.Left - 120 && moved.Top == before.Top + 200 && indicator.IsShowing, "the student's own drag moves it");
        indicator.DragBy(-100000, 100000);
        NativeMethods.GetWindowRect(window, out Rect pinned);
        h.Expect(pinned.Left >= area.Left && pinned.Bottom <= area.Bottom && pinned.Left <= area.Left + 2 && pinned.Bottom >= area.Bottom - 2 && indicator.IsShowing, "dragged off the screen, it stops at the edge, wholly inside the work area");
        indicator.PressSize();
        NativeMethods.GetWindowRect(window, out Rect stays);
        h.Expect(Math.Abs(stays.Left - pinned.Left) <= 2 && stays.Bottom <= area.Bottom, "made smaller where the student put it, it stays there");
        indicator.PressSize();

        NativeMethods.GetWindowRect(window, out Rect now);
        NativeMethods.SetWindowPos(window, IntPtr.Zero, area.Left + 300, area.Top + 300, 0, 0, 0x1 | 0x4 | 0x10);
        NativeMethods.GetWindowRect(window, out Rect refused);
        h.Expect(refused.Left == now.Left && refused.Top == now.Top, "another program's move is still refused: only the student's mouse moves it");
        (IntPtr control, _) = indicator.Parts();
        Guid iid = typeof(Accessibility.IAccessible).GUID;
        if (NativeMethods.AccessibleObjectFromWindow(control, 0xFFFFFFFC, ref iid, out object? found) == 0 && found is Accessibility.IAccessible button)
        {
            button.accDoDefaultAction(0);
        }

        h.Expect(Eventually.Reaches(() => indicator.CurrentSize == IndicatorSize.Compact ? 1 : 0, 1), "the control pressed through Windows' accessibility interface, as Narrator, Voice Access or a switch presses it, makes it smaller too");
        Thread.Sleep(350);
        indicator.PressSize();
        h.Expect(indicator.CurrentSize == IndicatorSize.Full, "and larger again");
        NativeMethods.SendMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
        NativeMethods.SendMessageW(window, 0x0112, new IntPtr(0xF060), IntPtr.Zero);
        h.Expect(indicator.IsShowing, "and nothing closes it while supervision continues");

        indicator.PressSize();
        indicator.Show(content with { Watchers = "Ms Dube and Mr Naidoo are watching" });
        h.Expect(indicator.CurrentSize == IndicatorSize.Full, "smaller, and then what it says changes: full again, so the student reads the whole of it");
        indicator.Show(content with { Watchers = "Ms Dube and Mr Naidoo are watching" });
        h.Expect(indicator.CurrentSize == IndicatorSize.Full, "and the same words again leave it as it is");

        indicator.DragBy(0, 300);
        NativeMethods.GetWindowRect(window, out Rect put);
        NativeMethods.ShowWindow(window, 6);
        h.Expect(Eventually.Reaches(() => indicator.IsShowing ? 1 : 0, 1), "minimised by another program, it is put back");
        NativeMethods.GetWindowRect(window, out Rect repaired);
        h.Expect(repaired.Left == put.Left && repaired.Top == put.Top, "where the student left it: only what keeps it from being seen there moves it to the top centre (W60-S5-AC2)");

        indicator.DragBy(0, 250);
        Thread.Sleep(350);
        indicator.PressSize();
        h.Expect(indicator.CurrentSize == IndicatorSize.Compact, "made smaller and moved before the release");
        indicator.Clear();
        h.Expect(!indicator.IsShowing && !NativeMethods.IsWindowVisible(window), "a release clears it (W35-S10-AC2)");
        indicator.Show(content with { RoomName = "Grade 10 Science" });
        NativeMethods.GetWindowRect(window, out Rect again);
        h.Expect(indicator.CurrentSize == IndicatorSize.Full && Math.Abs(((again.Left + again.Right) / 2) - ((area.Left + area.Right) / 2)) <= 2 && again.Top < area.Top + 40, "and the next admission starts it full at the top centre again");
        indicator.Clear();
        h.Expect(ui.Faults == 0, "and nothing on the interface thread failed throughout");
    }

    private static Rectangle Screen(IntPtr window)
    {
        var area = default(Rect);
        NativeMethods.SystemParametersInfoW(0x0030, 0, ref area, 0);
        return Rectangle.FromLTRB(area.Left, area.Top, area.Right, area.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);

        [DllImport("oleacc.dll")]
        public static extern int AccessibleObjectFromWindow(IntPtr window, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? found);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SystemParametersInfoW(uint action, uint param, ref Rect value, uint flags);
    }
}
