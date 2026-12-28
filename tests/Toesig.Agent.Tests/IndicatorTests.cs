using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S6-AC2) The indicator (CLAUDE.md section 8): what it says, as the macOS agent's says it, and a real window on this computer's
/// screen, asked of Windows directly: above other windows, never taking the keyboard, never in the taskbar, refusing every way another
/// program has of closing, hiding, moving, lowering or fading it, put back when minimised, and reporting itself not showing whenever the
/// student could not see it. It captures nothing.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class IndicatorTests
{
    private const uint Close = 0x0010;
    private const uint SystemCommand = 0x0112;
    private const uint DisplayChange = 0x007E;

    public static void Run(Harness h)
    {
        h.Section("the indicator says what the macOS agent's says, inventing nothing (W35-S6-AC2)");

        IndicatorContent bare = IndicatorContent.Unbranded();
        h.Expect(bare.Lines.SequenceEqual(["Toesig is supervising this computer", "School branding unavailable"]), "without the school's theme: Toesig, and that the branding is unavailable");
        var full = new IndicatorContent("Ridge High", "#123456", "#ffffff", true, null, "Grade 9 Mathematics", "Ms Dube is watching", LiveVideo: true);
        h.Expect(full.Lines.SequenceEqual(["Grade 9 Mathematics", "Ridge High is supervising this computer", "Enhanced screen view is on", "Ms Dube is watching"]), "with it: the room, the school, enhanced view when on, and the watcher the server named, in that order");
        h.Expect(new IndicatorContent("Ridge High", "#123456", "#ffffff", true, null, " ", "").Lines.Count == 1, "a room or watcher that is only blank is left out, never shown as an empty line");
        h.Expect(new IndicatorContent(" ", "#123456", "#ffffff", true, null).Lines[0] == "Toesig is supervising this computer", "a school whose name is blank is called Toesig, never left as a gap");
        h.Expect(IndicatorContent.Clean("Grade 9\nMaths" + (char)0x200B + (char)0x202E) == "Grade 9Maths" && IndicatorContent.Clean(((char)0x200B).ToString()) is null, "line breaks and invisible or reversing characters from the server are removed, and a name of only those is no name");
        h.Expect(IndicatorContent.Colour("#ef8667") == (0xEF, 0x86, 0x67) && IndicatorContent.Colour("ef8667") is null && IndicatorContent.Colour("#ef866") is null && IndicatorContent.Colour("#gggggg") is null && IndicatorContent.Colour("xef8667") is null, "a colour is read only as #rrggbb; anything else falls back to Toesig's own");

        Kept(h, full);
        h.Section("the indicator is a real window above the others, never taking the keyboard, and taken away only by the agent (W35-S6-AC2)");

        using var ui = new InterfaceThread();
        using var indicator = new WindowsIndicator(ui);
        h.Expect(!indicator.IsShowing && !indicator.ShowsNow, "nothing is on the screen before it is shown");
        indicator.Show(full);
        IntPtr window = indicator.Handle;
        h.Expect(indicator.IsShowing && indicator.ShowsNow && NativeMethods.IsWindowVisible(window), "shown, Windows says it is on the screen and it is the window at its own centre and corners");
        long extended = NativeMethods.GetWindowLongPtrW(window, -20).ToInt64();
        h.Expect((extended & 0x8) != 0, "above other windows");
        h.Expect((extended & 0x80) != 0 && (extended & 0x08000000) != 0, "a tool window that never takes activation, so not in the taskbar or Alt+Tab, and never the keyboard's");
        NativeMethods.GetWindowRect(window, out Rect placed);
        Rect area = WorkArea();
        h.Expect(placed.Top >= area.Top && placed.Bottom <= area.Bottom && placed.Left >= area.Left && placed.Right <= area.Right && Math.Abs((placed.Left + placed.Right) / 2 - (area.Left + area.Right) / 2) <= 2, "at the top centre of the primary display's work area, wholly inside it");

        NativeMethods.SendMessageW(window, Close, IntPtr.Zero, IntPtr.Zero);
        h.Expect(indicator.IsShowing, "a close sent by another program is refused");
        IntPtr asked = NativeMethods.SendMessageW(window, 0x0011, IntPtr.Zero, IntPtr.Zero);
        NativeMethods.SendMessageW(window, Close, IntPtr.Zero, IntPtr.Zero);
        NativeMethods.SendMessageW(window, 0x0016, new IntPtr(1), IntPtr.Zero);
        NativeMethods.SendMessageW(window, Close, IntPtr.Zero, IntPtr.Zero);
        h.Expect(asked == 1 && indicator.IsShowing && indicator.Handle == window, "a session's end claimed by another program, Windows' question and its notice each followed by a close, is answered yes and closes nothing: the session is never held back, and only the agent's own end-of-session window ends the agent (the security review of W35-S11)");
        using (var replaced = new WindowsIndicator(ui))
        {
            replaced.Show(full);
            IntPtr first = replaced.Handle;
            replaced.Clear();
            NativeMethods.SendMessageW(first, Close, IntPtr.Zero, IntPtr.Zero);
            bool shownAgain = Tried(() => replaced.Show(full));
            h.Expect(shownAgain && replaced.IsShowing && replaced.Handle == first, "a close sent while it is cleared closes nothing either: shown again, it is the same window");
            IntPtr current = replaced.Handle;
            ui.Run(() => System.Windows.Forms.Control.FromHandle(current)?.Dispose());
            bool cleared = Tried(replaced.Clear), shown = Tried(() => replaced.Show(full));
            h.Expect(cleared && shown && replaced.IsShowing && replaced.Handle != current, "a window something destroyed is cleared without complaint and replaced at the next show, never kept");
        }
        foreach (int command in (int[])[0xF060, 0xF020, 0xF030, 0xF010])
        {
            NativeMethods.SendMessageW(window, SystemCommand, command, IntPtr.Zero);
        }

        h.Expect(indicator.IsShowing && !NativeMethods.IsIconic(window), "and so are the system menu's close (Alt+F4's), minimise, maximise and move");
        NativeMethods.ShowWindow(window, 0);
        h.Expect(indicator.IsShowing && NativeMethods.IsWindowVisible(window), "another program hiding it is refused");
        NativeMethods.SetWindowPos(window, IntPtr.Zero, -5000, -5000, 0, 0, 0x1 | 0x4 | 0x10);
        NativeMethods.GetWindowRect(window, out Rect after);
        h.Expect(after.Left == placed.Left && after.Top == placed.Top && indicator.IsShowing, "moving it off the screen is refused");
        NativeMethods.SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
        h.Expect((NativeMethods.GetWindowLongPtrW(window, -20).ToInt64() & 0x8) != 0 && indicator.IsShowing, "dropping it below other windows is refused");
        NativeMethods.SetWindowLongPtrW(window, -20, new IntPtr(NativeMethods.GetWindowLongPtrW(window, -20).ToInt64() | 0x80000 | 0x20));
        long faded = NativeMethods.GetWindowLongPtrW(window, -20).ToInt64();
        h.Expect((faded & (0x80000 | 0x20)) == 0 && indicator.IsShowing, "making it layered or click-through, the way to fade it out, is refused");

        int restored = indicator.Restorations;
        NativeMethods.ShowWindow(window, 6);
        bool reported = !indicator.IsShowing || indicator.Restorations > restored;
        h.Expect(reported, "minimised by another program, it does not claim to be showing while it is not");
        h.Expect(Eventually.Reaches(() => indicator.IsShowing ? 1 : 0, 1) && indicator.Restorations > restored, "and the watchdog puts it back within moments, counting it");
        bool promptly = true;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            NativeMethods.ShowWindow(window, 6);
            var since = System.Diagnostics.Stopwatch.StartNew();
            while (NativeMethods.IsIconic(window) && since.ElapsedMilliseconds < 300)
            {
                Thread.Sleep(10);
            }

            promptly &= !NativeMethods.IsIconic(window);
            Thread.Sleep(50);
        }

        h.Expect(promptly, "and each time at once, well inside the watchdog's second: three minimises in a row, each undone within 300 ms");

        indicator.Show(IndicatorContent.Unbranded(new string('A', 600)));
        NativeMethods.GetWindowRect(window, out Rect wide);
        h.Expect(indicator.IsShowing && wide.Right - wide.Left <= area.Right - area.Left && wide.Left >= area.Left, "a room's name too long for one line wraps, and the bar stays on the screen");
        h.Expect(indicator.Handle == window, "showing it again changes what it says, in the same window");

        // @ac(W35-S23-AC5) (W28-S2-AC4, W29-S4-AC2): Windows' own display-change message, sent to this window as Windows sends it to every
        // top-level window, is heard while the banner is on the screen, so capture can follow the displays (the session test shows it does).
        int heard = 0;
        indicator.DisplaysChanged += () => Interlocked.Increment(ref heard);
        NativeMethods.SendMessageW(window, DisplayChange, new IntPtr(32), new IntPtr((1080 << 16) | 1920));
        h.Expect(Eventually.Reaches(() => Volatile.Read(ref heard), 1, TimeSpan.FromSeconds(5)) && indicator.IsShowing, "a change of displays, as Windows says it to the window on the screen, is heard once, and the banner stays");
        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(Regex.IsMatch(program, @"_indicator = new WindowsIndicator\(_ui\);") && Regex.IsMatch(program, @"new AgentSession\(\s*connection,\s*connection\.Tenant,\s*_indicator,"), "and the agent hands the session this very indicator, unwrapped, so the session that follows a change of displays hears this window");

        indicator.Clear();
        h.Expect(!indicator.IsShowing && !indicator.ShowsNow && !NativeMethods.IsWindowVisible(window), "cleared, Windows says it is gone");
        NativeMethods.SendMessageW(window, DisplayChange, new IntPtr(32), new IntPtr((1080 << 16) | 1920));
        Thread.Sleep(300);
        h.Expect(Volatile.Read(ref heard) == 1, "and with no banner on the screen, so nothing captured, a change of displays is not passed on");
        Thread.Sleep(1500);
        h.Expect(!NativeMethods.IsWindowVisible(window) && !indicator.IsShowing, "and the watchdog, whose tick is a second, does not bring it back once cleared");
        indicator.Clear();
        h.Expect(!indicator.IsShowing, "clearing again is harmless");
        indicator.Show(bare);
        h.Expect(indicator.IsShowing, "and it can be shown again afterwards");
        indicator.Clear();
        h.Expect(ui.Faults == 0, "and nothing on the interface thread failed throughout");
    }

    // @ac(W60-S5-AC2) and @ac(W59-S2-AC2): what lies over the banner, and what the recording asks of it meanwhile.
    private static void Kept(Harness h, IndicatorContent content)
    {
        h.Section("the banner stays where the student left it when a lock screen has been over it (W60-S5-AC2, F44)");
        using var ui = new InterfaceThread();
        using var others = new InterfaceThread();
        bool locked = false;
        int wide = 1000;
        using var indicator = new WindowsIndicator(ui, IndicatorSettings.Windows, () => Volatile.Read(ref wide) == 1000 ? new Rectangle(0, 0, 1000, 700) : new Rectangle(0, 0, 640, 360)) { Locked = () => Volatile.Read(ref locked) };
        indicator.Show(content);
        NativeMethods.GetWindowRect(indicator.Handle, out Rect centre);
        indicator.DragBy(90, 300);
        NativeMethods.GetWindowRect(indicator.Handle, out Rect left);
        bool There(Rect where)
        {
            NativeMethods.GetWindowRect(indicator.Handle, out Rect now);
            return (now.Left, now.Top) == (where.Left, where.Top);
        }

        // Something that keeps itself above everything where the banner is, as the lock screen does.
        System.Windows.Forms.Form Cover() => others.Run(() =>
        {
            var cover = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, ShowInTaskbar = false, TopMost = true, BackColor = Color.SlateGray, Text = "Toesig test" };
            cover.Bounds = Rectangle.FromLTRB(left.Left - 4, left.Top - 4, left.Right + 4, left.Bottom + 4);
            var raise = new System.Windows.Forms.Timer { Interval = 40 };
            raise.Tick += (_, _) => NativeMethods.SetWindowPos(cover.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
            cover.Disposed += (_, _) => raise.Dispose();
            NativeMethods.ShowWindow(cover.Handle, 4);
            raise.Start();
            return cover;
        });

        Volatile.Write(ref locked, true);
        System.Windows.Forms.Form over = Cover();
        bool hidden = Eventually.Reaches(() => indicator.IsShowing ? 0 : 1, 1);
        Thread.Sleep(3_300);
        h.Expect(hidden && !indicator.IsShowing && indicator.ShowsNow && There(left), "under a lock screen for three seconds it is put back where it was each time, and nowhere else, while its window is still said to be there");
        others.Run(over.Dispose);
        Volatile.Write(ref locked, false);
        h.Expect(Eventually.Reaches(() => indicator.IsShowing && There(left) ? 1 : 0, 1), "and once that has gone it is seen where the student left it");
        Thread.Sleep(1_200);
        h.Expect(There(left), "and stays there");

        over = Cover();
        h.Expect(Eventually.Reaches(() => There(centre) && indicator.IsShowing ? 1 : 0, 1), "what keeps itself over it with no lock is not outwaited there: it goes to the top centre, where it is seen");
        others.Run(over.Dispose);

        indicator.DragBy(90, 300);
        Volatile.Write(ref wide, 640);
        NativeMethods.SendMessageW(indicator.Handle, DisplayChange, new IntPtr(32), new IntPtr((360 << 16) | 640));
        h.Expect(Eventually.Reaches(() => { NativeMethods.GetWindowRect(indicator.Handle, out Rect now); return now.Bottom <= 360 && now.Right <= 640 && now.Top >= 0 && now.Left >= 0 ? 1 : 0; }, 1), "on a smaller display it is wholly on it");
        Volatile.Write(ref wide, 1000);
        NativeMethods.SendMessageW(indicator.Handle, DisplayChange, new IntPtr(32), new IntPtr((700 << 16) | 1000));
        h.Expect(Eventually.Reaches(() => There(left) ? 1 : 0, 1), "and where the student left it again once the display is as it was");
        // What the recording asks (W59-S2-AC5), looked at while the interface thread is held, so the watchdog has not yet put it back.
        IntPtr bar = indicator.Handle;
        (bool Shown, bool Minimised, bool Cloaked) saw = ui.Run(() =>
        {
            bool shown = indicator.ShowsNow;
            NativeMethods.ShowWindow(bar, 6);
            bool minimised = indicator.ShowsNow;
            NativeMethods.ShowWindow(bar, 4);
            int on = 1, off = 0;
            _ = DwmSetWindowAttribute(bar, 13, ref on, sizeof(int));
            bool cloaked = indicator.ShowsNow;
            _ = DwmSetWindowAttribute(bar, 13, ref off, sizeof(int));
            return (shown, minimised, cloaked);
        });
        h.Expect(saw.Shown && !saw.Minimised, "while it is minimised the recording is told that it is not there");
        h.Expect(!saw.Cloaked, "and while Windows hides it by cloaking, though it calls the window visible");
        NativeMethods.ShowWindow(bar, 6);
        h.Expect(Eventually.Reaches(() => indicator.ShowsNow && indicator.IsShowing ? 1 : 0, 1) && There(left), "minimised by another program, it is put back there too");
        indicator.Clear();
        NativeMethods.ShowWindow(bar, 4);
        h.Expect(NativeMethods.IsWindowVisible(bar) && !indicator.ShowsNow, "once cleared, its window shown by something else is not the banner");
        NativeMethods.ShowWindow(bar, 0);
        indicator.Show(content);
        h.Expect(There(centre), "the next admission begins at the top centre");
    }

    private static Rect WorkArea()
    {
        var area = default(Rect);
        NativeMethods.SystemParametersInfoW(0x0030, 0, ref area, 0);
        return area;
    }

    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    // Whether the banner did what it was asked, its refusal being an answer the test reads rather than one that ends the suite.
    private static bool Tried(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (IndicatorException)
        {
            return false;
        }
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SystemParametersInfoW(uint action, uint param, ref Rect value, uint flags);
    }
}
