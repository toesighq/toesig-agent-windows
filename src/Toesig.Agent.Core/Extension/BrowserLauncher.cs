using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Extension;

/// <summary>
/// Which browser started a client of the extension's channel, as Windows says, never as the extension says (W50-S2-AC1; the extension's
/// hello names every Chromium browser "chrome", Brave's and Opera's included). Chromium's browsers start a native-messaging host through
/// the command interpreter by default (Chromium's launch_context_win.cc: cmd.exe /d /s /c), Edge and Chrome directly where a policy or a
/// rollout says so, and Firefox directly (its subprocess module's CreateProcessW): so the bridge's parent is cmd.exe or the browser, and the
/// browser is the first ancestor that is not cmd.exe, at most four steps up, each parent required to have started before its child so that
/// a process id Windows has given to another process since is never taken for the browser. That program is named by its full path
/// (<see cref="BrowserIdentity"/>): three outcomes, as on a Mac. A browser Toesig can cover: that browser, by its program. Anything else
/// still running, another edition of a browser, Tor Browser, a console or a script included: nobody's. And where no parent is left, also
/// nobody's: no browser on Windows starts the bridge so that it has none, and the Windows bridge sends no first frame, so where the Mac falls
/// back to the frames and the extension's word for Safari's handler (which launchd starts), the Windows agent has nothing to fall back to
/// and believes neither. What it does not stop, and accepts in writing (the security review of W50, S1): Windows lets a program choose the
/// parent its child is shown with (PROC_THREAD_ATTRIBUTE_PARENT_PROCESS), so a program of the student's own can start the bridge as a
/// running browser's child, and that browser reads as covered while the program speaks for it; nothing the bridge is given tells the two
/// apart (a service worker's --parent-window is 0). Corroborating evidence, as everything an agent reports is.
/// </summary>
public static partial class BrowserLauncher
{
    private static readonly string[] _between = ["cmd.exe"];

    /// <summary>The browser that started process <paramref name="pid"/>, a browser Toesig can cover, or null for anything else.</summary>
    [SupportedOSPlatform("windows")]
    public static BrowserOrigin? Of(int pid) => OriginOf(StarterOf(pid));

    /// <summary>
    /// The connection's origin, from the full path of the program that started its bridge: a browser Toesig can cover, or null for anything
    /// else (another edition, Tor Browser, a program that is not a browser, or none at all).
    /// </summary>
    public static BrowserOrigin? OriginOf(string? starter, Func<string, string?>? productName = null) =>
        starter is not null && BrowserIdentity.Of(starter, productName) is { CanBeCovered: true } browser ? new BrowserOrigin(browser.Browser.Token, browser.Identity, browser.Name) : null;

    /// <summary>
    /// The full path of the program that started process <paramref name="pid"/>, looking past the command interpreter, or null when Windows
    /// will not say or its starter has gone.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string? StarterOf(int pid)
    {
        if (Program(pid) is not (_, long childStarted))
        {
            return null;
        }

        int child = pid;
        for (int step = 0; step < 4; step++)
        {
            if (Parent(child) is not { } parent || Program(parent) is not ({ } path, long started) || started > childStarted)
            {
                return null;
            }

            if (!_between.Contains(Path.GetFileName(path).ToLowerInvariant()))
            {
                return path;
            }

            (child, childStarted) = (parent, started);
        }

        return null;
    }

    /// <summary>The full path of process <paramref name="pid"/>'s program, or null when Windows will not say.</summary>
    [SupportedOSPlatform("windows")]
    public static string? ImageOf(int pid)
    {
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

    [SupportedOSPlatform("windows")]
    internal static int? Parent(int pid)
    {
        IntPtr handle = OpenProcess(0x1000, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return NtQueryInformationProcess(handle, 0, out BasicInformation information, Marshal.SizeOf<BasicInformation>(), out _) == 0
                ? (int)information.InheritedFromUniqueProcessId.ToInt64()
                : null;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    // A process's program, by its full path, and when it started; null when it has gone or Windows will not say.
    [SupportedOSPlatform("windows")]
    private static (string Path, long Started)? Program(int pid)
    {
        IntPtr handle = OpenProcess(0x1000, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            char[] path = new char[1024];
            uint size = (uint)path.Length;
            return GetProcessTimes(handle, out long started, out _, out _, out _) && QueryFullProcessImageNameW(handle, 0, path, ref size)
                ? (new string(path, 0, (int)size), started)
                : null;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(IntPtr process, int informationClass, out BasicInformation information, int length, out int returned);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] path, ref uint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
