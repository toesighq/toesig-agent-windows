using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Forms;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S5-AC6) A study room (ADR-0084): only the visible parts of the study browsers' windows, worked out as each window less every
/// window above it and scaled onto the picture, everything else black; a browser known by its file name and its publisher's signature as
/// Windows checks it, never by a title, so a renamed program is refused; and no visible study window a gap with its reason. Real windows
/// of the test's own are used for what is visible; nothing is captured.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StudyRoomTests
{
    public static void Run(Harness h)
    {
        Arithmetic(h);
        Identity(h);
        Windows(h);
    }

    private static void Arithmetic(Harness h)
    {
        h.Section("what is visible of a window is the window less each window above it, and only that is kept (ADR-0084)");

        var window = new Rectangle(0, 0, 100, 100);
        h.Expect(StudyMask.Subtract(window, []).SequenceEqual([window]), "a window with nothing above it is all visible");
        h.Expect(StudyMask.Subtract(window, [new Rectangle(-10, -10, 200, 200)]).Count == 0, "a window wholly covered is not visible at all");
        List<Rectangle> holed = StudyMask.Subtract(window, [new Rectangle(25, 25, 50, 50)]);
        h.Expect(holed.Sum(r => r.Width * r.Height) == (100 * 100) - (50 * 50) && holed.All(r => !r.IntersectsWith(new Rectangle(25, 25, 50, 50))), "a window with another over its middle keeps everything round it, and nothing of the middle");
        h.Expect(holed.SelectMany((a, i) => holed.Skip(i + 1), (a, b) => a.IntersectsWith(b)).All(x => !x), "and the pieces kept never overlap, so no pixel is counted twice");
        h.Expect(StudyMask.Subtract(window, [new Rectangle(200, 200, 10, 10)]).SequenceEqual([window]), "a window elsewhere covers nothing");

        List<Rectangle> scaled = StudyMask.OntoPicture([new Rectangle(960, 0, 960, 1080)], new Rectangle(0, 0, 1920, 1080), 800, 450);
        h.Expect(scaled.SequenceEqual([new Rectangle(400, 0, 400, 450)]), "the right half of a 1920 by 1080 display is the right half of its 800 by 450 picture");
        List<Rectangle> second = StudyMask.OntoPicture([new Rectangle(1920, 0, 640, 1024)], new Rectangle(1920, 0, 1280, 1024), 640, 512);
        h.Expect(second.SequenceEqual([new Rectangle(0, 0, 320, 512)]), "and on a second display it is measured from that display's own corner");
        h.Expect(StudyMask.OntoPicture([new Rectangle(0, 0, 100, 100)], new Rectangle(1920, 0, 1280, 1024), 640, 512).Count == 0, "a window on another display keeps nothing of this one");

        byte[] picture = Enumerable.Repeat((byte)200, 10 * 10 * 4).ToArray();
        StudyMask.Blacken(picture, 10, 10, [new Rectangle(2, 2, 3, 3)]);
        bool inside = picture[((3 * 10) + 3) * 4] == 200, corner = picture[0] == 0 && picture[3] == 255, outside = picture[((9 * 10) + 9) * 4] == 0;
        h.Expect(inside && corner && outside, "inside what is kept the picture is as captured; everywhere else it is black and opaque");
        List<Rectangle> both = StudyMask.Both([new Rectangle(0, 0, 100, 100)], [new Rectangle(50, 0, 100, 100)]);
        h.Expect(both.SequenceEqual([new Rectangle(50, 0, 50, 100)]), "a window that moved while the frame was taken keeps only what it covered both before and after");
        List<Rectangle> inward = StudyMask.OntoPicture([new Rectangle(1, 1, 1918, 1078)], new Rectangle(0, 0, 1920, 1080), 800, 450);
        h.Expect(inward.SequenceEqual([new Rectangle(1, 1, 798, 448)]), "an edge that falls inside a picture pixel is rounded inward, so no sliver of what lies beyond it shows");
    }

    private static void Identity(Harness h)
    {
        h.Section("a study browser is known by its file name and its publisher's signature, never by a title (ADR-0084)");

        string edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        string folder = Path.Combine(Path.GetTempPath(), "toesig-study-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            if (File.Exists(edge))
            {
                h.Expect(StudyBrowsers.IsStudyBrowser(edge, out _) && StudyBrowsers.SignedBy(edge) == "Microsoft Corporation", "Edge, signed by Microsoft Corporation as Windows checks it, is a study browser");
                string renamed = Path.Combine(folder, "chrome.exe");
                File.Copy(edge, renamed);
                h.Expect(!StudyBrowsers.IsStudyBrowser(renamed, out string? why) && why is not null, "Edge copied and renamed chrome.exe is refused: its signed version information and its publisher both say otherwise");
                string copy = Path.Combine(folder, "msedge.exe");
                File.Copy(edge, copy);
                h.Expect(StudyBrowsers.IsStudyBrowser(copy, out _), "a genuine Edge copied elsewhere under its own name is still Edge, as a portable build is (ADR-0084 decision 4)");
                string junction = Path.Combine(folder, "linked");
                using (var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{Path.GetDirectoryName(edge)}\"") { CreateNoWindow = true, UseShellExecute = false }))
                {
                    made?.WaitForExit(10_000);
                }

                h.Expect(Directory.Exists(junction) && !StudyBrowsers.IsStudyBrowser(Path.Combine(junction, "msedge.exe"), out string? linked) && linked!.Contains("link", StringComparison.Ordinal), "the real Edge reached through a junction is refused: a link could point the checks at different files");
                string helper = Path.Combine(Path.GetDirectoryName(edge)!, "msedge_proxy.exe");
                if (File.Exists(helper))
                {
                    string disguised = Path.Combine(folder, "sub", "msedge.exe");
                    Directory.CreateDirectory(Path.GetDirectoryName(disguised)!);
                    File.Copy(helper, disguised);
                    h.Expect(!StudyBrowsers.IsStudyBrowser(disguised, out string? reason) && reason!.Contains("version information", StringComparison.Ordinal), "another program by the same publisher renamed msedge.exe is refused: its signed version information names it otherwise, which a rename cannot change");
                }
                else
                {
                    h.Expect(true, "Edge's own helper is not installed beside it here, so a same-publisher rename is shown where it is");
                }
            }
            else
            {
                h.Expect(true, "Edge is not installed on this computer, so its signature is shown on one where it is");
            }

            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            h.Expect(!StudyBrowsers.IsStudyBrowser(explorer, out _), "a program not named as a browser is not one, whoever signed it");
            string unsigned = Path.Combine(folder, "firefox.exe");
            File.WriteAllBytes(unsigned, [0x4D, 0x5A, 0, 0, 1, 2, 3, 4]);
            h.Expect(!StudyBrowsers.IsStudyBrowser(unsigned, out _) && StudyBrowsers.SignedBy(unsigned) is null, "a file named firefox.exe with no signature is refused");
        }
        finally
        {
            // The junction is removed as a link first, so the folder's removal never reaches through it into the browser's own folder.
            string junction = Path.Combine(folder, "linked");
            if (Directory.Exists(junction) && (File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(junction);
            }

            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Windows(Harness h)
    {
        h.Section("what the student can see of a study window is worked out from the windows on the screen (W35-S5-AC6)");

        using var ui = new InterfaceThread();
        (IntPtr browser, IntPtr cover) = ui.Run(() =>
        {
            Form study = Window(new Rectangle(100, 100, 400, 300), topMost: true);
            Form over = Window(new Rectangle(300, 100, 400, 300), topMost: true);
            Form through = Window(new Rectangle(100, 330, 100, 60), topMost: true, clickThrough: true);
            _clickThrough = through.Handle;
            return (study.Handle, over.Handle);
        });
        try
        {
            var finder = new StudyBrowsers { IsBrowserWindow = window => window == browser };
            StudyView view = finder.Now();
            h.Expect(view.Gap is null && view.Visible.Count > 0, "a study window on the screen is found by what it is, not by its title");
            Rectangle covered = Rectangle.Intersect(Bounds(browser), Bounds(cover));
            h.Expect(view.Visible.All(r => !r.IntersectsWith(covered)) && view.Visible.Any(r => r.Contains(new Point(150, 150))), "the part another window covers is not kept, the uncovered part is");
            Rectangle overlay = Rectangle.Intersect(Bounds(browser), Bounds(_clickThrough));
            h.Expect(!overlay.IsEmpty && view.Visible.All(r => !r.IntersectsWith(overlay)), "and a click-through window over it is taken out too: it draws on the screen though clicks pass through it");

            ui.Run(() => ((Form)Control.FromHandle(browser)!).WindowState = FormWindowState.Minimized);
            h.Expect(finder.Now().Gap == "window_minimised", "every study window minimised: the gap says so");
            ui.Run(() => Control.FromHandle(browser)!.Hide());
            h.Expect(finder.Now() is { Gap: "no_study_window", Visible.Count: 0 }, "no study window at all: the gap is no study window, and nothing is visible to capture");
            h.Expect(new StudyBrowsers(_ => false).Now().Gap == "no_study_window", "and with no program known as a browser, there is never one");
        }
        finally
        {
            ui.Run(() =>
            {
                Control.FromHandle(browser)?.Dispose();
                Control.FromHandle(cover)?.Dispose();
                Control.FromHandle(_clickThrough)?.Dispose();
            });
        }
    }

    private static IntPtr _clickThrough;

    private static Form Window(Rectangle bounds, bool topMost, bool clickThrough = false)
    {
        Form form = clickThrough ? new ClickThroughForm() : new Form();
        form.StartPosition = FormStartPosition.Manual;
        form.Bounds = bounds;
        form.ShowInTaskbar = false;
        form.FormBorderStyle = FormBorderStyle.None;
        form.Show();

        // Set once shown, where Windows takes it: above the student's own windows, so what covers it is only the test's cover.
        form.TopMost = topMost;
        return form;
    }

    private sealed class ClickThroughForm : Form
    {
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= 0x20;
                return parameters;
            }
        }
    }

    private static Rectangle Bounds(IntPtr window)
    {
        NativeMethods.GetWindowRect(window, out NativeMethods.Rect r);
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    }
}
