using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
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
        NativeMethods.ShowWindow(window, 6);
        h.Expect(Eventually.Reaches(() => indicator.IsShowing ? 1 : 0, 1), "minimised by another program, it is put back");
        NativeMethods.GetWindowRect(window, out Rect repaired);
        h.Expect(Math.Abs(((repaired.Left + repaired.Right) / 2) - ((area.Left + area.Right) / 2)) <= 2 && repaired.Top < area.Top + 40, "and a repair puts it back at the top centre, not where it stopped being seen");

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
