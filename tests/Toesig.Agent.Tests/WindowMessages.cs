using System.Runtime.InteropServices;

namespace Toesig.Agent.Tests;

/// <summary>What the tests need to find a program's hidden window and send it Windows' end-of-session messages, as Windows does.</summary>
internal static class WindowMessages
{
    /// <summary>WM_CLOSE, WM_DESTROY and WM_QUIT: what another program could send to take a window away.</summary>
    public const uint Close = 0x0010;

    public const uint Destroy = 0x0002;

    public const uint Quit = 0x0012;

    // SMTO_ABORTIFHUNG: give up at once on a window whose thread has stopped answering.
    private const uint AbortIfHung = 0x0002;

    // GA_PARENT: a window's parent, which for a top-level window is the desktop.
    private const uint Parent = 1;

    /// <summary>The top-level window of this class, or zero.</summary>
    public static nint Find(string className) => FindWindowW(className, null);

    /// <summary>Sends and waits for the answer, at most the time given; null when there was none in time.</summary>
    public static nint? Send(nint window, uint message, nint wParam, nint lParam, uint milliseconds) =>
        SendMessageTimeoutW(window, message, wParam, lParam, AbortIfHung, milliseconds, out nint result) != 0 ? result : null;

    public static bool Post(nint window, uint message, nint wParam, nint lParam) => PostMessageW(window, message, wParam, lParam);

    /// <summary>A top-level window (its parent is the desktop, so not a message-only one) that has never been shown.</summary>
    public static bool TopLevelAndHidden(nint window) => window != 0 && GetAncestor(window, Parent) == GetDesktopWindow() && !IsWindowVisible(window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint FindWindowW(string className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetDesktopWindow();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
}
