using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Extension;

/// <summary>
/// Which browser started a client of the extension's channel, as Windows says, never as the extension says (the extension's hello names
/// every Chromium browser "chrome", Brave's and Opera's included). A browser starts its native-messaging host through the command
/// interpreter, so the bridge's parent is cmd.exe and the browser is the one above it: the first ancestor that is not cmd.exe, at
/// most four steps up, each parent required to have started before its child so that a process id Windows has given to
/// another process since is never taken for the browser. Null when Windows will not say, or when no browser started it.
/// </summary>
public static partial class BrowserLauncher
{
    /// <summary>The browsers the extension's channel can meet, by their program's file name, and the name each is shown by.</summary>
    public static readonly IReadOnlyList<(string Program, string Shown)> Known =
    [
        ("chrome.exe", "Google Chrome"), ("msedge.exe", "Microsoft Edge"), ("brave.exe", "Brave"),
        ("opera.exe", "Opera"), ("vivaldi.exe", "Vivaldi"), ("firefox.exe", "Firefox"),
    ];

    private static readonly string[] _between = ["cmd.exe"];

    /// <summary>The program file name (lower case) of the browser that started process <paramref name="pid"/>, or null.</summary>
    [SupportedOSPlatform("windows")]
    public static string? Of(int pid) => Of(pid, [.. Known.Select(browser => browser.Program)]);

    /// <summary>As <see cref="Of(int)"/>, with the programs counted as browsers given: for the tests, which start no browser.</summary>
    [SupportedOSPlatform("windows")]
    internal static string? Of(int pid, IReadOnlyCollection<string> browsers)
    {
        if (Program(pid) is not (_, long childStarted))
        {
            return null;
        }

        int child = pid;
        for (int step = 0; step < 4; step++)
        {
            if (Parent(child) is not { } parent || Program(parent) is not ({ } program, long started) || started > childStarted)
            {
                return null;
            }

            if (!_between.Contains(program))
            {
                return browsers.Contains(program) ? program : null;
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

    /// <summary>The name a browser's program is shown by, or the program's own name when it is not one the agent knows.</summary>
    public static string ShownFor(string program) => Known.FirstOrDefault(browser => browser.Program == program).Shown ?? program;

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

    [SupportedOSPlatform("windows")]
    private static (string Program, long Started)? Program(int pid)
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
                ? (Path.GetFileName(new string(path, 0, (int)size)).ToLowerInvariant(), started)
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
