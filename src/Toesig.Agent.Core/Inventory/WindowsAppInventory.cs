using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Inventory;

/// <summary>
/// The applications on the student's screen as Windows shows them in the taskbar (W35-S13-AC4): every process owning a top-level window
/// that is visible, owned by no other window, not a tool window, not cloaked on another desktop and not the desktop itself (Program
/// Manager, WorkerW), in the student's own session, the agent's own windows left out. A Store app's frame belongs to one host process
/// for all of them, so each is told by the process behind its frame. Each named by its file's description where it has one (as the Mac
/// names an application), its file's name otherwise, read through the access Windows gives any user and kept per process; the
/// foreground one marked; its first such window's title read. The list is read afresh each time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsAppInventory : IAppInventory
{
    private readonly Func<int, bool> _include;
    private readonly bool _includeSelf;
    private readonly Dictionary<int, (long Started, string Name)> _names = [];

    public WindowsAppInventory()
        : this(null, includeSelf: false)
    {
    }

    /// <summary>An inventory of only the processes <paramref name="include"/> names, and the agent's own when asked: for the tests, which look at their own windows and never another program's.</summary>
    internal WindowsAppInventory(Func<int, bool>? include, bool includeSelf)
    {
        _include = include ?? (_ => true);
        _includeSelf = includeSelf;
    }

    public IReadOnlyList<RunningApp> Running()
    {
        int self = Environment.ProcessId;
        using Process current = Process.GetCurrentProcess();
        int session = current.SessionId;
        var titles = new Dictionary<int, string>();
        var order = new List<int>();
        var hostless = new List<(int Pid, string Title)>();
        _ = EnumWindows(
            (window, state) =>
            {
                if (!Shown(window))
                {
                    return true;
                }

                (int pid, bool frameOnly) = Owner(window);
                if ((pid == self && !_includeSelf) || pid == 0 || !_include(pid))
                {
                    return true;
                }

                char[] text = new char[512];
                int length = GetWindowTextW(window, text, text.Length);
                string title = length > 0 ? new string(text, 0, length) : "";

                // A Store app suspended or minimised has left its frame: the frame is all there is, one host process for every such app,
                // so each is listed on its own, named by its frame's title, never merged with another.
                if (frameOnly)
                {
                    hostless.Add((pid, title));
                    return true;
                }

                if (titles.TryAdd(pid, title))
                {
                    order.Add(pid);
                }

                return true;
            },
            IntPtr.Zero);

        // The foreground window's application, told the same way, so a Store app in front is marked as itself, not as its host.
        IntPtr front = GetForegroundWindow();
        int foreground = front == IntPtr.Zero ? 0 : Owner(front).Pid;
        var apps = new List<RunningApp>();
        lock (_names)
        {
            foreach (int pid in order)
            {
                if (Named(pid, session) is { } name)
                {
                    apps.Add(new RunningApp(name, pid, pid == foreground, titles[pid].Length > 0 ? titles[pid] : null));
                }
            }

            foreach ((int pid, string title) in hostless.Where(frame => frame.Title.Length > 0))
            {
                apps.Add(LeftFrame(pid, title));
            }

            // Names kept only for processes still listed: a pid Windows gives again is never named for the process before it.
            foreach (int gone in _names.Keys.Except(order).ToArray())
            {
                _names.Remove(gone);
            }
        }

        return apps;
    }

    /// <summary>
    /// A Store app that has left its frame, as the list holds it: named by the frame's title, since no program is there to name it by, and
    /// marked as such, so the name goes only where titles are collected (AppSampler.Reduce).
    /// </summary>
    internal static RunningApp LeftFrame(int pid, string title) => new(title, pid, false, title) { NamedByTitle = true };

    /// <summary>
    /// Each application with a window the taskbar shows, in the student's session: its process, its name as the list gives it, its program's
    /// file name and its shown windows, for the room's block list (W35-S14-AC1). No title is read. A Store app's frame it has left is not
    /// included: it belongs to the host every Store app shares.
    /// </summary>
    internal IReadOnlyList<(int Pid, string Name, string Program, IReadOnlyList<IntPtr> Windows)> ShownApps()
    {
        int self = Environment.ProcessId;
        using Process current = Process.GetCurrentProcess();
        int session = current.SessionId;
        var windows = new Dictionary<int, List<IntPtr>>();
        _ = EnumWindows(
            (window, state) =>
            {
                if (Shown(window) && Owner(window) is (int pid, false) && pid != 0 && (pid != self || _includeSelf) && _include(pid))
                {
                    if (!windows.TryGetValue(pid, out List<IntPtr>? list))
                    {
                        windows[pid] = list = [];
                    }

                    list.Add(window);
                }

                return true;
            },
            IntPtr.Zero);
        var apps = new List<(int, string, string, IReadOnlyList<IntPtr>)>();
        lock (_names)
        {
            foreach ((int pid, List<IntPtr> list) in windows)
            {
                if (Named(pid, session) is { } name && ProgramOf(pid, session) is { } program)
                {
                    apps.Add((pid, name, program, list));
                }
            }
        }

        return apps;
    }

    /// <summary>Whether process <paramref name="pid"/> has any visible top-level window, on the taskbar or not, minimised or not.</summary>
    internal static bool HasVisibleWindow(int pid)
    {
        bool found = false;
        _ = EnumWindows(
            (window, state) =>
            {
                _ = GetWindowThreadProcessId(window, out uint owner);
                if ((int)owner == pid && IsWindowVisible(window))
                {
                    found = true;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    public IReadOnlyList<string> Programs() => [.. ProgramPaths().Select(path => Path.GetFileName(path).ToLowerInvariant()).Distinct(StringComparer.Ordinal)];

    public IReadOnlyList<string> ProgramPaths()
    {
        int self = Environment.ProcessId;
        using Process current = Process.GetCurrentProcess();
        int session = current.SessionId;
        var owners = new HashSet<int>();
        _ = EnumWindows(
            (window, state) =>
            {
                // No title is read: only which process owns a window the taskbar shows. A Store app's frame it has left is not a browser.
                if (Shown(window) && Owner(window) is (int pid, false) && pid != 0 && (pid != self || _includeSelf) && _include(pid))
                {
                    _ = owners.Add(pid);
                }

                return true;
            },
            IntPtr.Zero);
        return [.. owners.Select(pid => ProgramOf(pid, session)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    // A process's program, by its full path, in the student's session only; null when it has gone or is another session's.
    private static string? ProgramOf(int pid, int session)
    {
        if (!ProcessIdToSessionId((uint)pid, out uint processSession) || processSession != (uint)session)
        {
            return null;
        }

        IntPtr handle = OpenProcess(0x1000, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            char[] path = new char[1024];
            uint size = (uint)path.Length;
            return QueryFullProcessImageNameW(handle, 0, path, ref size) ? new string(path, 0, (int)size) : null;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    // A window the taskbar shows: visible, owned by no other window, not a tool window, not cloaked, not the desktop, not empty.
    private static bool Shown(IntPtr window)
    {
        if (!IsWindowVisible(window))
        {
            return false;
        }

        // As the taskbar decides: a window that asks for a button has one, owned or not; an owned or tool window that does not, has none.
        long extended = GetWindowLongPtrW(window, -20).ToInt64();
        bool asks = (extended & 0x40000) != 0;
        if (!asks && (GetWindow(window, 4) != IntPtr.Zero || (extended & 0x80) != 0))
        {
            return false;
        }

        if (ClassOf(window) is "Progman" or "WorkerW" or "Shell_TrayWnd")
        {
            return false;
        }

        if (GetWindowRect(window, out Rect bounds) && (bounds.Right - bounds.Left <= 0 || bounds.Bottom - bounds.Top <= 0))
        {
            return false;
        }

        return !(DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0);
    }

    // The process a window belongs to, or, for a Store app's frame, the process behind it (its core window's); and whether it is a frame
    // its app has left, which belongs only to the host every Store app shares.
    private static (int Pid, bool FrameOnly) Owner(IntPtr window)
    {
        bool frame = ClassOf(window) == "ApplicationFrameWindow";
        if (frame)
        {
            IntPtr core = FindWindowExW(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core != IntPtr.Zero)
            {
                _ = GetWindowThreadProcessId(core, out uint app);
                return ((int)app, false);
            }
        }

        _ = GetWindowThreadProcessId(window, out uint owner);
        return ((int)owner, frame);
    }

    private static string ClassOf(IntPtr window)
    {
        char[] name = new char[256];
        int length = GetClassNameW(window, name, name.Length);
        return length > 0 ? new string(name, 0, length) : "";
    }

    // The application's name, in the student's session only: its file's description, or its file's name; null when it has gone. Read
    // with the access Windows gives any user for any process (elevated ones included), and kept while the same process lives.
    private string? Named(int pid, int session)
    {
        if (!ProcessIdToSessionId((uint)pid, out uint processSession) || processSession != (uint)session)
        {
            return null;
        }

        IntPtr handle = OpenProcess(0x1000, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (!GetProcessTimes(handle, out long started, out _, out _, out _))
            {
                return null;
            }

            if (_names.TryGetValue(pid, out (long Started, string Name) kept) && kept.Started == started)
            {
                return kept.Name;
            }

            char[] path = new char[1024];
            uint size = (uint)path.Length;
            if (!QueryFullProcessImageNameW(handle, 0, path, ref size))
            {
                return null;
            }

            string file = new(path, 0, (int)size);
            string name;
            try
            {
                name = NameOf(FileVersionInfo.GetVersionInfo(file).FileDescription, file);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A file whose description cannot be read is named by its file: one such program never empties the list.
                name = Path.GetFileNameWithoutExtension(file);
            }

            _names[pid] = (started, name);
            return name;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    /// <summary>
    /// An application's name: its file's description with the spaces around it taken off, or its program's name where the description is
    /// missing or holds nothing visible (spaces, or only invisible characters, which read as a blank just the same). A program built with no
    /// description carries one space as its description (the C# compiler's default version resource), and was named as a blank in the
    /// proctor's timeline and list until the live suite's block list showed it.
    /// </summary>
    internal static string NameOf(string? description, string file) =>
        description is null || !description.Any(Visible) ? Path.GetFileNameWithoutExtension(file) : description.Trim();

    private static bool Visible(char c) =>
        !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control);

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindow(IntPtr window, uint command);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindowLongPtrW(IntPtr window, int index);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetWindowTextW(IntPtr window, [Out] char[] text, int length);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassNameW(IntPtr window, [Out] char[] name, int length);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowExW(IntPtr parent, IntPtr after, string type, string? title);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr window, out Rect rect);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ProcessIdToSessionId(uint process, out uint session);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] name, ref uint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
