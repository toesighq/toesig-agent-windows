using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W52-S15-AC2) What the block list did, told to the student in a notice of Toesig's own, as the Mac's StudentNotice (F27, ADR-0018):
/// until W52-S15 it was a Windows notification balloon, which Windows holds back in front of a full-screen program and does not show at all
/// where its notifications are switched off, while the agent counted it as shown. The
/// Mac's card and its measures, never taking the keyboard or the mouse, told to Narrator, at the top centre clear of the banner and of the
/// notices still up and beneath the banner in Windows' order, above a full-screen window, gone after its words' time, and refused while the
/// student's own desktop does not take the input. On real windows on this computer's screen, in a work area of the test's own.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StudentNoticeTests
{
    private const string Title = "Notepad was closed";
    private const string Detail = "Your school does not allow Notepad during Grade 9 Mathematics.";
    private static readonly IndicatorSettings _plain = new(() => false, () => 100);

    public static void Run(Harness h)
    {
        Timing(h);
        Card(h);
        Placement(h);
        Going(h);
        Refused(h);
        Bounded(h);
        Late(h);
        Wiring(h);
    }

    private static void Timing(Harness h)
    {
        h.Section("how long a notice stays: the Mac's NoticeTiming, by its words at two and a half a second, between twelve seconds and two minutes (W52-S15-AC2, @ac(W60-S5-AC6))");

        h.Expect(NoticeTiming.Shortest == TimeSpan.FromSeconds(12) && NoticeTiming.Longest == TimeSpan.FromSeconds(120) && NoticeTiming.WordsPerSecond == 2.5, "twelve seconds, the Mac's two minutes and two and a half words a second");
        h.Equal(NoticeTiming.OnScreen(Title, Detail), TimeSpan.FromSeconds(12), "a \"was closed\" line, sixteen words, stays the twelve seconds every notice is given at least");
        string fifty = string.Join(' ', Enumerable.Repeat("word", 48));
        h.Equal(NoticeTiming.OnScreen("Two words", fifty), TimeSpan.FromSeconds(20), "fifty words stay twenty seconds");
        h.Equal(NoticeTiming.OnScreen(Title, string.Join(' ', Enumerable.Repeat("word", 600))), TimeSpan.FromSeconds(120), "and nothing stays more than two minutes, since it cannot be closed");
        h.Equal(NoticeTiming.OnScreen("  Spaced   out  ", "\tby\nany   space "), TimeSpan.FromSeconds(12), "words counted across any space, as the Mac counts them");
    }

    private static void Card(Harness h)
    {
        h.Section("the notice drawn as the Mac's card: the headline bold in ink, the sentence muted, 420 wide at 18, 16, 6 and 14; never taking the keyboard or the mouse, above other windows and told to Narrator (W52-S15-AC2)");

        Rectangle area = Area();
        using var ui = new InterfaceThread();
        using var alerts = new AccessibilityTests.AlertListener();
        using var notice = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        IntPtr before = GetForegroundWindow();
        h.Expect(notice.Show(Title, Detail), "shown, and said to be on the screen");
        StudentNoticeDrawing? drawn = notice.Drawings().SingleOrDefault();
        h.Expect(drawn is { Title: Title, Detail: Detail }, "one notice, with the block list's words");
        if (drawn is null)
        {
            return;
        }

        int scale = drawn.Dpi;
        int Px(int logical) => (int)Math.Round(logical * scale / 96.0, MidpointRounding.AwayFromZero);
        h.Expect(drawn.Bounds.Width == Px(420), $"420 of the Mac's points wide at the window's scale ({drawn.Bounds.Width} at {scale} dpi)");
        h.Expect(drawn.Headline.Left == Px(18) && drawn.Headline.Top == Px(16) && drawn.Sentence.Top == drawn.Headline.Bottom + Px(6) && drawn.Bounds.Height == drawn.Sentence.Bottom + Px(14), "18 at each side, 16 above the headline, 6 between it and the sentence and 14 below, as tall as its words");
        h.Expect(Math.Abs(drawn.HeadlinePoints - (15f * 0.75f * scale / 96f)) < 0.2f && drawn.HeadlineBold && Math.Abs(drawn.SentencePoints - (13f * 0.75f * scale / 96f)) < 0.2f, $"the headline 15 of the Mac's points, bold, and the sentence 13 ({drawn.HeadlinePoints} and {drawn.SentencePoints} points)");
        h.Expect(drawn.Back == ToesigPalette.Surface && drawn.HeadlineColour == ToesigPalette.Ink && drawn.SentenceColour == ToesigPalette.Muted, "on the bone surface, the headline in ink and the sentence muted, as the Mac's");

        // @ac(W60-S5-AC6) The frame that has it noticed over a white window filling the screen (O34): its pixels, not its settings, since a
        // hairline was what went unnoticed. Whether it is noticed is a person's to judge on a real screen.
        using Bitmap picture = ui.Run(() =>
        {
            Control card = Control.FromHandle(notice.Handles()[0])!;
            var bitmap = new Bitmap(card.Width, card.Height);
            card.DrawToBitmap(bitmap, new Rectangle(Point.Empty, card.Size));
            return bitmap;
        });
        int width = Px(4), middle = picture.Height / 2;
        bool Framed(Func<int, Color> at, int length) => Enumerable.Range(0, width).All(i => Near(at(i), ToesigPalette.Ink) && Near(at(length - 1 - i), ToesigPalette.Ink)) && Near(at(width + 1), ToesigPalette.Surface) && Near(at(length - 2 - width), ToesigPalette.Surface);
        h.Expect(drawn.Frame == ToesigPalette.Ink && drawn.FrameWidth == width && Framed(x => picture.GetPixel(x, middle), picture.Width) && Framed(y => picture.GetPixel(picture.Width / 2, y), picture.Height), $"framed in ink {width} pixels wide on all four sides, as drawn, with the surface inside it");
        h.Expect(ToesigPalette.Contrast(ToesigPalette.Ink, Color.White) > 7, "which stands out against a white window more than seven to one");
        h.Expect(drawn.TopMost && drawn.ToolWindow, "above other windows, a tool window out of the taskbar and Alt+Tab");
        h.Expect(drawn.NoActivate && GetForegroundWindow() == before, "never taking the keyboard from whatever the student is typing in");
        h.Expect(drawn.ClickThrough, "and letting the mouse through to the student's work beneath, as the Mac's ignores it");
        h.Expect(drawn.Role == AccessibleRole.Alert && drawn.Name == $"{Title}. {Detail}" && alerts.WaitFor(notice.Handles()[0], 1), "Narrator told it is there, the headline and the sentence read as one");
        h.Expect(drawn.Bounds.Top == area.Top + Px(80) && Math.Abs(drawn.Bounds.Left + (drawn.Bounds.Width / 2) - (area.Left + (area.Width / 2))) <= 1, "at the top centre of the work area, 80 down, with no banner to keep clear of");

        // A long sentence on a short screen is tried wider before it is cut, as the Mac's is; the text size the student chose is followed.
        // At twice the text size, since what is drawn is held to 255 characters (the security review of W53, finding 2): at the default size no
        // notice is now tall enough to need widening on a screen of this height, so twice the size is the way to it.
        Rectangle shortArea = new(area.Left, area.Top, area.Width, 360);
        using var wide = new WindowsStudentNotice(ui, null, new IndicatorSettings(() => false, () => 200), () => shortArea, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        h.Expect(wide.Show(Title, string.Join(' ', Enumerable.Repeat("Your school does not allow this program during the room.", 20))), "a long notice shown");
        StudentNoticeDrawing? widened = wide.Drawings().SingleOrDefault();
        h.Expect(widened is not null && widened.Bounds.Width > Px(420) && widened.Bounds.Height <= Math.Max(Px(160), shortArea.Height - Px(120)), $"a notice too tall for the screen at 420 is drawn wider, and never taller than the screen allows ({widened?.Bounds.Size})");
        using var larger = new WindowsStudentNotice(ui, null, new IndicatorSettings(() => false, () => 200), () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        h.Expect(larger.Show(Title, Detail) && larger.Drawings().SingleOrDefault() is { } big && Math.Abs(big.HeadlinePoints - (2 * 15f * 0.75f * scale / 96f)) < 0.3f && big.Bounds.Height > drawn.Bounds.Height, "at twice the text size its words are twice as large, and the card grows to hold them");
        using var contrast = new WindowsStudentNotice(ui, null, new IndicatorSettings(() => true, () => 100), () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        h.Expect(contrast.Show(Title, Detail) && contrast.Drawings().SingleOrDefault() is { } high && high.Back == SystemColors.Window && high.HeadlineColour == SystemColors.WindowText, "with a high-contrast theme on, in Windows' own colours");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed");
    }

    private static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) <= 2 && Math.Abs(a.G - b.G) <= 2 && Math.Abs(a.B - b.B) <= 2;

    private static void Placement(Harness h)
    {
        h.Section("clear of the banner and of the notices still up, and beneath the banner in Windows' order where it cannot be clear (W52-S15-AC2, the Mac's D229)");

        Rectangle area = Area();
        using var ui = new InterfaceThread();
        using var indicator = new WindowsIndicator(ui, _plain, () => area);
        indicator.Show(new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9 Mathematics", "Ms Dube is watching"));
        IntPtr bannerWindow = indicator.Handle;
        h.Expect(indicator.Placement() is { } up && up.Window == bannerWindow && area.Contains(up.Bounds), "the real banner up, at the top centre of the work area");
        Rectangle bannerAt = indicator.Placement()?.Bounds ?? Rectangle.Empty;
        using var notice = new WindowsStudentNotice(ui, indicator.Placement, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        h.Expect(notice.Show(Title, Detail) && notice.Show("Paint was closed", "Your school does not allow Paint during Grade 9 Mathematics."), "two notices shown with the banner up");
        IReadOnlyList<StudentNoticeDrawing> drawn = notice.Drawings();
        h.Expect(drawn.Count == 2 && !drawn[0].Bounds.IntersectsWith(bannerAt) && drawn[0].Bounds.Top >= bannerAt.Bottom, $"the first stands below the banner, clear of it ({(drawn.Count > 0 ? drawn[0].Bounds : Rectangle.Empty)} under {bannerAt})");
        h.Expect(drawn.Count == 2 && !drawn[1].Bounds.IntersectsWith(drawn[0].Bounds) && !drawn[1].Bounds.IntersectsWith(bannerAt) && drawn[1].Bounds.Top >= drawn[0].Bounds.Bottom, "and the second below the first, covering neither");
        IReadOnlyList<IntPtr> cards = notice.Handles();
        h.Expect(cards.Count == 2 && cards.All(card => Below(card, bannerWindow)), "each beneath the banner in Windows' order, so a banner dragged onto one is still seen whole");

        // The banner moved to the bottom by the student: the notice goes back to the top, clear of it.
        indicator.DragBy(0, area.Height);
        Rectangle moved = indicator.Placement()?.Bounds ?? Rectangle.Empty;
        using var again = new WindowsStudentNotice(ui, indicator.Placement, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        h.Expect(moved.Bottom > area.Top + (area.Height / 2) && again.Show(Title, Detail) && again.Drawings().SingleOrDefault() is { } top && top.Bounds.Top < moved.Top && !top.Bounds.IntersectsWith(moved), $"with the banner dragged to the bottom ({moved}), the notice at the top, clear of it");

        // A banner that has for the moment lost its place above other windows (another program took its style; its watchdog puts it back
        // within a second): a notice put after it would lose its own place too, so it goes to the top of the windows kept above others.
        using Form unkept = ui.Run(() =>
        {
            var form = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(area.Left, area.Top, 300, 100), BackColor = Color.SteelBlue };
            form.Show();
            return form;
        });
        IntPtr ordinary = ui.Run(() => unkept.Handle);
        Rectangle ordinaryAt = ui.Run(() => unkept.Bounds);
        using var kept = new WindowsStudentNotice(ui, () => (ordinaryAt, ordinary), _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        h.Expect(kept.Show(Title, Detail) && kept.Drawings().SingleOrDefault() is { TopMost: true }, "beside a banner not kept above others, the notice is shown and keeps its own place above other windows");
        ui.Run(unkept.Hide);
        indicator.Clear();

        // A full-screen window of the student's, borderless and the size of the work area, in front: the notice is above it, as the banner is.
        using Form fullScreen = ui.Run(() =>
        {
            var form = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = area, BackColor = Color.DarkOliveGreen };
            form.Show();
            form.Activate();
            return form;
        });
        IntPtr program = ui.Run(() => fullScreen.Handle);
        using var over = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        h.Expect(over.Show(Title, Detail) && over.Handles().SingleOrDefault() is var shown && shown != IntPtr.Zero && Below(program, shown), "in front of a borderless window the size of the screen, the notice is above it in Windows' order");
        ui.Run(fullScreen.Hide);
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed");
    }

    private static void Going(Harness h)
    {
        h.Section("gone after its time, and every notice gone when the agent stops (W52-S15-AC2)");

        Rectangle area = Area();
        using var ui = new InterfaceThread();
        using var brief = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMilliseconds(400), () => null, null);
        h.Expect(brief.Show(Title, Detail) && brief.Drawings().Count == 1, "shown");
        IntPtr briefWindow = brief.Handles().SingleOrDefault();
        // Reaches waits for a count to rise to what is wanted, so the going is counted as one (a check of zero would pass at once).
        h.Expect(Eventually.Reaches(() => brief.Drawings().Count == 0 ? 1 : 0, 1, TimeSpan.FromSeconds(5)) && briefWindow != IntPtr.Zero && !IsWindow(briefWindow), "and gone once its time is up, its window with it, nothing left on the screen");
        var lasting = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMinutes(5), () => null, null);
        h.Expect(lasting.Show(Title, Detail), "a notice given five minutes");
        IntPtr window = lasting.Handles().SingleOrDefault();
        lasting.Dispose();
        h.Expect(window != IntPtr.Zero && !IsWindow(window), "is taken away at once when the agent stops");
        h.Expect(!lasting.Show(Title, Detail), "and nothing is shown after it has stopped");
    }

    private static void Refused(Harness h)
    {
        h.Section("refused while nothing of Toesig's can be seen (the screen locked, a full-screen game in front), so it is tried again rather than drawn unseen (W52-S15-AC2)");

        Rectangle area = Area();
        using var ui = new InterfaceThread();
        var said = new List<string>();
        string? why = "their own desktop does not take the input (the screen may be locked)";
        using var notice = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => why, said.Add);
        h.Expect(!notice.Show(Title, Detail) && notice.Drawings().Count == 0 && said.Exists(line => line.Contains("does not take the input", StringComparison.Ordinal)), "the screen locked: nothing drawn, said not shown, and the log says why");
        h.Expect(!notice.Show(Title, Detail) && said.Count == 1, "and tried again while it stays locked: still not drawn, and the log not told again in the same stretch");
        why = "Windows says a full-screen Direct3D program is in front, over which nothing of Toesig's can be seen";
        h.Expect(!notice.Show(Title, Detail) && notice.Drawings().Count == 0 && said.Count == 2 && said[1].Contains("full-screen Direct3D", StringComparison.Ordinal), "a full-screen game in front, which the measurement saw cover everything of Toesig's: not drawn, and said");
        why = null;
        h.Expect(notice.Show(Title, Detail) && notice.Drawings().Count == 1, "once the student can see the screen again, the same notice is shown when it is tried again");
    }

    // @ac(W52-S15-AC2) The words carry an application's own name, which any program the student runs chooses: what is drawn is cleaned of
    // control and direction characters and held to the 63 and 255 characters the notification it replaced held (the security review of
    // W53, finding 2); and a notice that is not on the screen once drawn is taken down at once, so the next pass's try never stacks a
    // second (finding 3).
    private static void Bounded(Harness h)
    {
        h.Section("what is drawn is one plain line each, held to the notification's own limits, and a notice off the screen leaves nothing behind (W52-S15-AC2, the security review of W53)");

        Rectangle area = Area();
        using var ui = new InterfaceThread();
        using var notice = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, null);
        string reversed = new string((char)0x202E, 1);
        string ellipsis = new string((char)0x2026, 1);
        string name = "notepad " + new string('R', 300);
        string sentence = "Your school does not allow " + name + Environment.NewLine + "a second line" + reversed + " during Grade 9 Mathematics.";
        h.Expect(notice.Show(name + " was closed", sentence) && notice.Drawings().SingleOrDefault() is { } drawn
            && drawn.Title.Length == WindowsStatusIcon.MostInTitle && drawn.Title.EndsWith(ellipsis, StringComparison.Ordinal)
            && drawn.Detail.Length == WindowsStatusIcon.MostInText && drawn.Detail.EndsWith(ellipsis, StringComparison.Ordinal), "a name of the program's own choosing, three hundred characters long, is cut to the notification's 63 and 255, ending in an ellipsis");
        h.Expect(notice.Drawings().SingleOrDefault() is { } plain && !plain.Detail.Contains('\n', StringComparison.Ordinal) && !plain.Detail.Contains(reversed, StringComparison.Ordinal) && !plain.Title.Contains(reversed, StringComparison.Ordinal), "and drawn as plain lines: no line break or direction mark of the program's reaches the card");

        // The block list's own words for a program that names itself so: what was done stays in them, the name cut to forty characters before
        // the words are made, and a line break in a name read as a space (the reviews of W53, second round).
        (string closedTitle, string closedText) = Toesig.Agent.Core.Policy.PolicyCopy.Closed(name, "Grade 9 Mathematics");
        h.Expect(closedTitle.EndsWith(" was closed", StringComparison.Ordinal) && closedTitle.Length <= Toesig.Agent.Core.Policy.PolicyCopy.MostOfAName + " was closed".Length && closedText.EndsWith(" during Grade 9 Mathematics.", StringComparison.Ordinal), "a name three hundred characters long is cut before the words are made, so the title still says it was closed and the text names the room");
        h.Expect(notice.Show(closedTitle, closedText) && notice.Drawings()[^1] is { } kept && kept.Title.EndsWith(" was closed", StringComparison.Ordinal) && kept.Detail.EndsWith(" during Grade 9 Mathematics.", StringComparison.Ordinal), "and the notice draws them whole");
        h.Expect(Toesig.Agent.Core.Policy.PolicyCopy.Closed("Calculator" + Environment.NewLine + "Open", "Grade 9").Title == "Calculator Open was closed", "a line break in a name is read as a space, never run into the next word");

        // The cut's edges (the senior review of W53's third round): forty characters are kept whole, forty-one cut to thirty-nine and an
        // ellipsis, a character of two halves across the cut left out whole, and no space left before the ellipsis.
        static string Named(string app) => Toesig.Agent.Core.Policy.PolicyCopy.Closed(app, "Grade 9").Title[..^" was closed".Length];
        string forty = new('a', 40);
        h.Expect(Named(forty) == forty, "a name of exactly forty characters is kept whole");
        h.Expect(Named(forty + "b") == new string('a', 39) + ellipsis, "one of forty-one is cut to thirty-nine and an ellipsis");
        h.Expect(Named(new string('a', 38) + char.ConvertFromUtf32(0x1F600) + "bb") == new string('a', 38) + ellipsis, "a character of two halves across the cut is left out whole, never split");
        h.Expect(Named(new string('a', 38) + " bbbbb") == new string('a', 38) + ellipsis, "and no space is left before the ellipsis");

        // A room's name as long as the protocol allows: the instruction after it is still whole once the notice holds the text to 255.
        string tooLong = Toesig.Agent.Core.Policy.PolicyCopy.NotAllowed(name, new string('G', 200)).Text;
        h.Expect(notice.Show("Notepad is not allowed", tooLong) && notice.Drawings()[^1].Detail.EndsWith(". Save your work, then close it.", StringComparison.Ordinal), "a room's name two hundred characters long is cut too, so the notice still says to save the work and close it");

        // The notice cleans what it is given as the words do: a line break is a space and a private-use character is dropped.
        string privateUse = new((char)0xE000, 1);
        h.Expect(notice.Show("Calc" + privateUse + "\n" + "Open was closed", "Your school" + privateUse + "\n" + "does not allow it.") && notice.Drawings()[^1] is { } cleaned
            && cleaned.Title == "Calc Open was closed" && cleaned.Detail == "Your school does not allow it.", "the notice reads a line break as a space and drops a private-use character, in its title and its text");

        var notShown = new List<string>();
        using var gone = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, notShown.Add) { OnScreenCheck = _ => false };
        h.Expect(!gone.Show(Title, Detail) && gone.Drawings().Count == 0, "a notice not on the screen once drawn is said not shown and taken down, so nothing is left behind it");
        h.Expect(!gone.Show(Title, Detail) && gone.Drawings().Count == 0 && notShown.Count == 1, "and the next pass's try stacks nothing beneath it, the log told once for the stretch");
        gone.OnScreenCheck = null;
        h.Expect(gone.Show(Title, Detail) && gone.Drawings().Count == 1, "once Windows has it on the screen, one notice, shown");
    }

    // @ac(W52-S15-AC2) A notice the interface comes to only after its asker's five seconds is never drawn late, as the Mac's is given up on
    // after its five (W52-S9-AC2): the block list tries it again at its next pass, which would otherwise draw a second beside it (the senior
    // review of W53, finding 2).
    private static void Late(Harness h)
    {
        h.Section("a notice the interface does not draw within five seconds is given up on, said not shown, and never appears later (W52-S15-AC2, as the Mac's W52-S9-AC2)");

        Rectangle area = Area();
        using var ui = new InterfaceThread();
        var said = new List<string>();
        using var notice = new WindowsStudentNotice(ui, null, _plain, () => area, (_, _) => TimeSpan.FromMinutes(1), () => null, line =>
        {
            lock (said)
            {
                said.Add(line);
            }
        });
        using var held = new ManualResetEventSlim();
        Task holding = Task.Run(() =>
        {
            try
            {
                ui.Run(() =>
                {
                    held.Set();
                    Thread.Sleep(TimeSpan.FromSeconds(7));
                });
            }
            catch (TimeoutException)
            {
                // This holder's own five seconds pass first; the interface goes on holding for the seven.
            }
        });
        bool busy = held.Wait(TimeSpan.FromSeconds(5));
        bool shown = notice.Show(Title, Detail);
        // The interface is free again two seconds after the asker gave up, and comes to the draw then: a negative, so a fixed wait.
        Thread.Sleep(TimeSpan.FromSeconds(4));
        string[] lines;
        lock (said)
        {
            lines = [.. said];
        }

        h.Expect(busy && !shown && notice.Drawings().Count == 0 && lines.Any(line => line.Contains("never will", StringComparison.Ordinal)), "the interface held past five seconds: said not shown, and the draw it came to later drew nothing");
        h.Expect(notice.Show(Title, Detail) && notice.Drawings().Count == 1, "and once it is free, the next try draws the one notice");
        holding.Wait(TimeSpan.FromSeconds(10));
    }

    // @ac(W52-S15-AC2) The agent's wiring: the block list's two notices go to the notice, and no longer to a Windows notification from the icon.
    private static void Wiring(Harness h)
    {
        h.Section("the agent tells the student what the block list did with the notice, never a Windows notification (its wiring, checked as text)");

        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(program.Contains("_notices = new WindowsStudentNotice(_ui, _indicator, log);", StringComparison.Ordinal), "the notice is given the agent's own banner to keep clear of and beneath (the policy's half is PolicyTests' wiring check)");
        h.Expect(!program.Contains("_status?.Announce(title, text)", StringComparison.Ordinal), "and the icon's Windows notification is no longer how the block list tells the student");
    }

    // A work area of the test's own: the main display's, so the windows are really drawn, left as it is.
    private static Rectangle Area() => Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);

    // Whether <lower> comes after <upper> in Windows' order of the windows on the screen, top first.
    private static bool Below(IntPtr lower, IntPtr upper)
    {
        for (IntPtr next = GetWindow(upper, 2); next != IntPtr.Zero; next = GetWindow(next, 2))
        {
            if (next == lower)
            {
                return true;
            }
        }

        return false;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();


    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint relation);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);
}
