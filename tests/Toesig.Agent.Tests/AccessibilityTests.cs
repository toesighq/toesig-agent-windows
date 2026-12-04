using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Accessibility;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S6-AC5) The student-facing surfaces asserted for accessibility, as W13-S5-AC5 asserts the macOS agent's: on the real indicator
/// window, read through Windows' own accessibility interface as Narrator reads it, never from a model of what it ought to expose. Its
/// name is exactly the lines it draws, whole (a line too long for the bar wraps), and every line is reachable as text; the logo is named for the school;
/// Narrator is told, as one alert heard through Windows' own event hook, when the bar appears and when what it says changes, and not
/// again for the same words; every line's text is given colours at least 4.5 to 1 apart, whatever colours the school sends; a
/// high-contrast theme's highlight colours are used while one is on and a larger text size draws larger text, both asked of Windows
/// each time. The bar has nothing to press, so it has no target to size and nothing takes the keyboard; the notification-area icon
/// (S6-AC4) will be held to the same audit. What is measured is the colours the window's controls are given, not pixels.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class AccessibilityTests
{
    private const int RoleAlert = 8;
    private const int RoleStaticText = 41;
    private const int RoleGraphic = 40;
    private const int StateInvisible = 0x8000;

    // The kinds of thing a student could press, type in or choose from: menu items, links, fields, buttons, boxes, lists and sliders.
    private static readonly HashSet<int> _interactive = [12, 30, 33, 34, 42, 43, 44, 45, 46, 51, 52, 56, 57, 62];

    public static void Run(Harness h)
    {
        Palette(h);
        Window(h);
    }

    private static void Palette(Harness h)
    {
        h.Section("the bar's text can be read on its colours, whatever the school sends (W35-S6-AC5)");

        h.Expect(ThemeBranding.Contrast(IndicatorContent.DefaultAccent, IndicatorContent.DefaultForeground) is >= ThemeBranding.MinimumContrast, "Toesig's own colours are at least 4.5 to 1");
        var readable = new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null);
        h.Expect(WindowsIndicator.IndicatorFormPalette(readable, false) == (Color.FromArgb(0x1a, 0x4d, 0x8f), Color.FromArgb(0xff, 0xff, 0xff)), "a school's readable pair is drawn as it is");
        var unreadable = new IndicatorContent("Ridge High", "#ffff00", "#ffffff", false, null);
        (Color back, Color fore) = WindowsIndicator.IndicatorFormPalette(unreadable, false);
        h.Expect(ThemeBranding.Contrast(Hex(back), Hex(fore)) is >= ThemeBranding.MinimumContrast && Hex(back) == IndicatorContent.DefaultAccent, "a pair the text cannot be read on is drawn in Toesig's own colours instead, wherever it came from");
        h.Expect(WindowsIndicator.IndicatorFormPalette(readable, true) == (SystemColors.Highlight, SystemColors.HighlightText), "with a high-contrast theme on, the theme's highlight colours, which it makes readable and sets apart from windows, never the school's");
    }

    private static void Window(Harness h)
    {
        h.Section("the real indicator, as Narrator reads it through Windows' accessibility interface (W35-S6-AC5)");

        using var alerts = new AlertListener();
        using var ui = new InterfaceThread();
        using var indicator = new WindowsIndicator(ui);
        var content = new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", true, null, "Grade 9 Mathematics", "Ms Dube is watching", Logo: Png(64, 32));
        indicator.Show(content);

        IntPtr window = indicator.Handle;

        IAccessible bar = Client(window);
        h.Expect((int)bar.get_accRole(0) == RoleAlert, "the bar is an alert");
        h.Equal(bar.get_accName(0), "Grade 9 Mathematics. Ridge High is supervising this computer. Ms Dube is watching.", "its name is what it says, every line in order, each a sentence");
        h.Expect(bar.get_accDescription(0) is string description && description.Contains("supervised", StringComparison.Ordinal), "and its description says what it is");

        List<(int Role, string? Name, int State)> found = [];
        Walk(bar, found, 0);
        List<(int Role, string? Name, int State)> reachable = [.. found.Where(f => (f.State & StateInvisible) == 0)];
        h.Expect(content.Lines.All(line => reachable.Exists(f => f.Role == RoleStaticText && f.Name == line)), "every line is reachable as text, with its words as its name");
        h.Expect(reachable.Exists(f => f.Role == RoleGraphic && f.Name == "Ridge High logo"), "the logo is a picture named for the school");
        // Windows says "focusable" of every enabled window's own object, so that flag says nothing; what a student could press or tab to
        // is a control of an interactive kind, or a window that is a tab stop, and the bar has neither.
        List<(int Role, string? Name, int State)> pressable = [.. reachable.Where(f => _interactive.Contains(f.Role))];
        h.Expect(pressable.Count > 0 && pressable.All(f => f.Role == 43 && f.Name == IndicatorLayout.ControlLabel(IndicatorSize.Full)), "the one thing in it that can be pressed is its size control, named for which way it goes (W35-S10-AC1); nothing can be typed in");
        (string controlName, Size controlSize, bool controlTabStop) = indicator.SizeControl();
        h.Expect(controlSize.Height * 96 / Math.Max(96, NativeMethods.GetDpiForWindow(window)) >= 24 && controlSize.Width * 96 / Math.Max(96, NativeMethods.GetDpiForWindow(window)) >= 24 && controlName.Length > 0 && !controlTabStop, "and it is at least 24 logical pixels each way (WCAG 2.2's smallest target), and not a tab stop, so the bar still never takes the keyboard");
        h.Expect(!ChildWindows(window).Exists(child => (NativeMethods.GetWindowLongPtrW(child, -16).ToInt64() & 0x10000) != 0), "and no part of it is a tab stop, so nothing takes the keyboard");

        h.Expect(indicator.DrawnColours.Length > content.Lines.Count && indicator.DrawnColours.All(c => ThemeBranding.Contrast(Hex(c.Back), Hex(c.Fore)) is >= ThemeBranding.MinimumContrast), "every line's text, and the bar's own, is at least 4.5 to 1 on what it is drawn on");
        indicator.Show(new IndicatorContent("Ridge High", "#ffff00", "#ffffff", false, null, "Grade 9 Mathematics"));
        h.Expect(indicator.DrawnColours.All(c => ThemeBranding.Contrast(Hex(c.Back), Hex(c.Fore)) is >= ThemeBranding.MinimumContrast), "and so with colours it cannot be read on, which are never drawn");

        string longRoom = new string('a', 119) + "b and then words everyone sees";
        indicator.Show(IndicatorContent.Unbranded(longRoom));
        h.Expect(Client(window).get_accName(0) is string spoken && spoken.Contains(longRoom, StringComparison.Ordinal), "a line too long for the bar's width wraps rather than being cut, and Narrator reads it whole (W30-S8-AC1)");
        string vast = new string('a', 299) + "b and then words no one sees";
        indicator.Show(IndicatorContent.Unbranded(vast));
        h.Expect(Client(window).get_accName(0) is string cut && cut.Contains(new string('a', 299), StringComparison.Ordinal) && !cut.Contains("no one sees", StringComparison.Ordinal), "only a line longer than any the protocol lets the banner say (300 characters) is cut, and Narrator says nothing the bar does not show");

        h.Section("Narrator is told when the bar appears and when what it says changes, once each time (W35-S6-AC5)");
        indicator.Clear();
        alerts.Clear();
        indicator.Show(content);
        h.Expect(alerts.WaitFor(window, 1), "shown: Windows is told of an alert from the bar, which Narrator reads by the bar's name");
        indicator.Show(content);
        h.Expect(!alerts.WaitFor(window, 2, TimeSpan.FromMilliseconds(500)), "shown again saying the same, it is not announced again");
        indicator.Show(content with { RoomName = "Grade 10 Science" });
        h.Expect(alerts.WaitFor(window, 2) && !alerts.WaitFor(window, 3, TimeSpan.FromMilliseconds(500)), "what it says changed, it is announced again, once");
        indicator.Clear();
        indicator.Show(content with { RoomName = "Grade 10 Science" });
        h.Expect(alerts.WaitFor(window, 3), "cleared and shown again, it is announced again, though the words are the same");
        indicator.Clear();

        h.Section("the student's own settings: a high-contrast theme and a larger text size (W35-S6-AC5)");
        bool contrast = true;
        int scale = 150;
        using var settled = new WindowsIndicator(ui, new IndicatorSettings(() => contrast, () => scale));
        settled.Show(content);
        h.Expect(settled.DrawnColours.All(c => c == (SystemColors.Highlight, SystemColors.HighlightText)), "with a high-contrast theme on, every line and the bar are drawn in its highlight colours, whatever the school sends");
        float[] large = settled.DrawnFontSizes;
        contrast = false;
        scale = 100;
        settled.Show(content with { RoomName = "Grade 10 Science" });
        float[] normal = settled.DrawnFontSizes;
        h.Expect(large.Length == normal.Length && large.Length > 0 && large.Zip(normal).All(pair => Math.Abs(pair.First - (pair.Second * 1.5f)) < 0.2f), "text made larger in Windows' settings, by half again, is drawn larger by half again");
        h.Expect(settled.DrawnColours.All(c => c.Back == Color.FromArgb(0x1a, 0x4d, 0x8f)), "and the theme turned off, the school's colours come back, asked of the settings each time the bar is drawn");
        settled.Clear();
        h.Expect(ui.Faults == 0, "and nothing on the interface thread failed throughout");
    }

    private static IAccessible Client(IntPtr window)
    {
        Guid iid = typeof(IAccessible).GUID;
        int result = NativeMethods.AccessibleObjectFromWindow(window, 0xFFFFFFFC, ref iid, out object? found);
        return result == 0 && found is IAccessible accessible ? accessible : throw new InvalidOperationException($"no accessible object for the bar ({result})");
    }

    // Everything under the bar, as Windows serves it to a screen reader: each object's role, name and state, its own and its children's.
    private static void Walk(IAccessible container, List<(int Role, string? Name, int State)> found, int depth)
    {
        int count = container.accChildCount;
        if (depth > 8 || count == 0 || found.Count > 500)
        {
            return;
        }

        object[] children = new object[count];
        if (NativeMethods.AccessibleChildren(container, 0, count, children, out int obtained) != 0)
        {
            return;
        }

        foreach (object child in children.Take(obtained))
        {
            if (child is IAccessible element)
            {
                found.Add((Number(element.get_accRole(0)), element.get_accName(0), Number(element.get_accState(0))));
                Walk(element, found, depth + 1);
            }
            else if (child is int id)
            {
                found.Add((Number(container.get_accRole(id)), container.get_accName(id), Number(container.get_accState(id))));
            }
        }
    }

    private static int Number(object? value) => value is int n ? n : 0;

    private static List<IntPtr> ChildWindows(IntPtr window)
    {
        var children = new List<IntPtr>();
        NativeMethods.EnumChildWindows(window, (child, _) =>
        {
            children.Add(child);
            return true;
        }, IntPtr.Zero);
        return children;
    }

    private static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    // The alerts Windows tells screen readers of, heard as Narrator hears them: an out-of-context hook on a thread of its own.
    internal sealed class AlertListener : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly List<IntPtr> _from = [];
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new();
        private NativeMethods.WinEventProc? _callback;
        private uint _threadId;
        private volatile bool _hooked;

        public AlertListener()
        {
            _thread = new Thread(Listen) { IsBackground = true, Name = "alert listener" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            if (!_ready.Wait(TimeSpan.FromSeconds(5)) || !_hooked)
            {
                throw new InvalidOperationException("the alert listener could not hook Windows' accessibility events");
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _from.Clear();
            }
        }

        /// <summary>Whether <paramref name="count"/> alerts from <paramref name="window"/> have been heard, waiting at most <paramref name="limit"/>.</summary>
        public bool WaitFor(IntPtr window, int count, TimeSpan? limit = null)
        {
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (Heard(window) < count)
            {
                if (waiting.Elapsed > (limit ?? TimeSpan.FromSeconds(5)))
                {
                    return false;
                }

                Thread.Sleep(20);
            }

            return true;
        }

        private int Heard(IntPtr window)
        {
            lock (_gate)
            {
                return _from.Count(from => from == window);
            }
        }

        public void Dispose()
        {
            NativeMethods.PostThreadMessageW(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(TimeSpan.FromSeconds(5));
            _ready.Dispose();
        }

        private void Listen()
        {
            _threadId = NativeMethods.GetCurrentThreadId();
            _callback = (_, _, window, _, _, _, _) =>
            {
                lock (_gate)
                {
                    _from.Add(window);
                }
            };
            IntPtr hook = NativeMethods.SetWinEventHook(0x0002, 0x0002, IntPtr.Zero, _callback, 0, 0, 0);
            _hooked = hook != IntPtr.Zero;
            _ready.Set();
            while (NativeMethods.GetMessageW(out NativeMethods.Message message, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.DispatchMessageW(ref message);
            }

            NativeMethods.UnhookWinEvent(hook);
            GC.KeepAlive(_callback);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    private static class NativeMethods
    {
        public delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time);

        [StructLayout(LayoutKind.Sequential)]
        public struct Message
        {
            public IntPtr Window;
            public uint Kind;
            public IntPtr W, L;
            public uint Time;
            public int X, Y;
        }

        [DllImport("oleacc.dll")]
        public static extern int AccessibleObjectFromWindow(IntPtr window, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? found);

        [DllImport("oleacc.dll")]
        public static extern int AccessibleChildren(IAccessible container, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Struct)] object[] children, out int obtained);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        public static extern int GetMessageW(out Message message, IntPtr window, uint min, uint max);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessageW(ref Message message);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostThreadMessageW(uint thread, uint message, IntPtr w, IntPtr l);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        public delegate bool EnumProc(IntPtr window, IntPtr state);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr state);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

        [DllImport("user32.dll")]
        public static extern int GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    }
}
