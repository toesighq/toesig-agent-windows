using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Inventory;

namespace Toesig.Agent.Core.Policy;

/// <summary>
/// Closes the applications a room blocks, on Windows (W35-S14-AC1, ADR-0069): only an application with a window the taskbar shows, in the
/// student's own session, whose name holds a blocked entry (as the Mac matches, ignoring case) or whose program is named by one exactly;
/// each asked to close as its own close button would (WM_CLOSE to each of its windows, a Store app's frame included), so it may save or
/// ask, and never forced. Before it is asked, the process is checked to be the one matched (its start time), and the policy asked once more.
/// It has ended when its process ends within three seconds; when its windows leave the screen while it runs on (as one that sits in the
/// notification area does, or a Store app Windows suspends) it has hidden, which the policy counts as still open, not closed (W50-S6, the
/// builder's, for the owner to confirm). Never touched: the agent's own programs (by the folder it runs from, so a program renamed to look
/// like one is not spared) and Windows' shell. An application running with administrator rights cannot be asked by a program without them
/// (Windows drops the message), so it stays and is said.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsAppCloser : IAppCloser
{
    /// <summary>How long a closed application has to end or leave the screen.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    // Windows' shell and its own processes: closing any of them would take the student's desktop, never an application they chose.
    private static readonly HashSet<string> _never = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "dwm.exe", "csrss.exe", "winlogon.exe", "logonui.exe", "lockapp.exe", "sihost.exe", "ctfmon.exe",
        "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchui.exe", "searchapp.exe", "searchhost.exe",
        "textinputhost.exe", "applicationframehost.exe", "systemsettingsbroker.exe", "consent.exe", "fontdrvhost.exe",
    };

    private static readonly string _windowsFolder = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) + Path.DirectorySeparatorChar;

    private readonly WindowsAppInventory _inventory;
    private readonly string _agentFolder;

    public WindowsAppCloser()
        : this(null, AppContext.BaseDirectory)
    {
    }

    /// <summary>A closer that sees only the processes <paramref name="include"/> names: for the tests, which close only what they started.</summary>
    internal WindowsAppCloser(Func<int, bool>? include, string agentFolder)
    {
        _inventory = new WindowsAppInventory(include, includeSelf: false);
        _agentFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(agentFolder)) + Path.DirectorySeparatorChar;
    }

    public IReadOnlyList<ClosableApp> Matching(IReadOnlyList<string> blocked)
    {
        ArgumentNullException.ThrowIfNull(blocked);
        var matched = new List<ClosableApp>();
        foreach ((int pid, string name, string program, _) in _inventory.ShownApps())
        {
            bool named = blocked.Any(entry => name.Contains(entry, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(program), entry, StringComparison.OrdinalIgnoreCase));
            if (named && !Spared(BrowserLauncher.ImageOf(pid), program, _agentFolder, _windowsFolder) && StartedOf(pid) is { } started)
            {
                matched.Add(new ClosableApp(pid, started, name));
            }
        }

        return matched;
    }

    public CloseOutcome Close(ClosableApp app, Func<bool> stillWanted)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(stillWanted);
        IntPtr process = OpenProcess(Synchronize | QueryLimited, false, (uint)app.Pid);
        if (process == IntPtr.Zero)
        {
            return CloseOutcome.NotAsked;
        }

        try
        {
            // The process matched, not another Windows has since given its number to; and its windows found again now.
            if (!GetProcessTimes(process, out long started, out _, out _, out _) || started != app.Started)
            {
                return CloseOutcome.NotAsked;
            }

            List<IntPtr> windows = Windows(app.Pid);
            if (windows.Count == 0 || !stillWanted())
            {
                return CloseOutcome.NotAsked;
            }

            bool asked = false;
            foreach (IntPtr window in windows)
            {
                asked |= PostMessageW(window, WmClose, IntPtr.Zero, IntPtr.Zero);
            }

            if (!asked)
            {
                return CloseOutcome.Stayed;
            }

            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (waiting.Elapsed < Patience)
            {
                uint waited = WaitForSingleObject(process, 100);
                if (waited == 0)
                {
                    return CloseOutcome.Ended;
                }

                // A wait Windows says failed is not waited out: the application is taken as having stayed.
                if (waited == uint.MaxValue)
                {
                    return CloseOutcome.Stayed;
                }
            }

            // Hidden only when the program has no visible window left at all: one merely minimised, a Store app's included, has stayed.
            return WaitForSingleObject(process, 0) == 0 ? CloseOutcome.Ended
                : Windows(app.Pid).Count == 0 && !WindowsAppInventory.HasVisibleWindow(app.Pid) ? CloseOutcome.Hidden
                : CloseOutcome.Stayed;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    public bool IsRunning(ClosableApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        IntPtr process = OpenProcess(Synchronize | QueryLimited, false, (uint)app.Pid);
        if (process == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return GetProcessTimes(process, out long started, out _, out _, out _) && started == app.Started && WaitForSingleObject(process, 0) == StillGoing;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    /// <summary>
    /// Whether a program is never closed, whatever a list says: one of the agent's own (by its folder), or Windows' shell run from Windows'
    /// own folder (so a game renamed to a shell program's name is not spared), or one whose path Windows will not say.
    /// </summary>
    internal static bool Spared(string? path, string program, string agentFolder, string windowsFolder) =>
        path is null || path.StartsWith(agentFolder, StringComparison.OrdinalIgnoreCase)
        || (_never.Contains(program) && path.StartsWith(windowsFolder, StringComparison.OrdinalIgnoreCase));

    private List<IntPtr> Windows(int pid) => [.. _inventory.ShownApps().Where(shown => shown.Pid == pid).SelectMany(shown => shown.Windows)];

    private static long? StartedOf(int pid)
    {
        IntPtr process = OpenProcess(QueryLimited, false, (uint)pid);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return GetProcessTimes(process, out long started, out _, out _, out _) ? started : null;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    private const uint WmClose = 0x0010;

    // What a wait of no time says of a process that has not ended (WAIT_TIMEOUT).
    private const uint StillGoing = 0x102;
    private const uint Synchronize = 0x00100000;
    private const uint QueryLimited = 0x1000;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
