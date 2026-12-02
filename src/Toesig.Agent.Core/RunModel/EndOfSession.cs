using System.Runtime.InteropServices;

namespace Toesig.Agent.Core.RunModel;

/// <summary>
/// Hears Windows' end-of-session notice for the agent (ADR-0072 item 6). Windows sends it only to top-level windows, so this keeps a
/// hidden one on a thread of its own; a message-only window would hear nothing. Windows' question whether the session may end is
/// answered at once and never refused. A notice is believed only while Windows itself says the session is ending: any program
/// running as the student can send the same message, so one Windows does not confirm is logged and ignored. A believed notice is
/// logged and cancels <see cref="Ending"/>, and the window holds Windows back, a few seconds at most, until the program has ended
/// or disposed of this, since Windows may end a program as soon as it has answered. Only <see cref="Dispose"/> closes the window: a
/// close, destroy or quit message from outside is ignored.
/// </summary>
public sealed class EndOfSession : IDisposable
{
    /// <summary>WM_QUERYENDSESSION: Windows asks whether the session may end.</summary>
    public const uint QueryEndSession = 0x0011;

    /// <summary>WM_ENDSESSION: Windows says whether the session is ending.</summary>
    public const uint EndSession = 0x0016;

    /// <summary>ENDSESSION_LOGOFF, in the notice's lParam: the user is signing out.</summary>
    public static readonly nint LogOff = unchecked((nint)0x80000000L);

    private const uint Close = 0x0010;
    private const uint Destroy = 0x0002;
    private const int ShuttingDown = 0x2000;

    private readonly TimeSpan _longestHold;
    private readonly CancellationTokenSource _ending = new();
    private readonly ManualResetEventSlim _finished = new();
    private readonly Action<string> _log;
    private readonly Func<bool> _sessionEnding;

    // Held for as long as this lives, so the procedure Windows calls is never collected while the window exists.
    private readonly WindowProcedure _procedure;
    private readonly Thread _thread;
    private nint _window;
    private volatile bool _closing;
    private long _lastIgnored = long.MinValue / 2;
    private int _ignoredSince;

    /// <param name="longestHold">How long a believed notice may hold Windows back: four seconds unless a test says otherwise.</param>
    public EndOfSession(string program, Action<string> log, Func<bool>? sessionEnding = null, TimeSpan? longestHold = null)
    {
        ClassName = "Toesig.EndOfSession." + program + DevelopmentHooks.LockSuffix;
        _log = log;
        _sessionEnding = sessionEnding ?? SessionIsEnding;
        _longestHold = longestHold ?? TimeSpan.FromSeconds(4);
        _procedure = Procedure;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Listen(ready)) { IsBackground = true, Name = "end of session" };
        _thread.Start();
        ready.Wait();
    }

    /// <summary>The window's class, by which the tests find it; in a development build it carries the run's lock suffix.</summary>
    public string ClassName { get; }

    /// <summary>Whether the window was made, so the notice can be heard.</summary>
    public bool Listening => _window != 0;

    /// <summary>Cancelled when a notice Windows confirms arrives.</summary>
    public CancellationToken Ending => _ending.Token;

    internal nint Window => _window;

    /// <summary>
    /// Whether Windows says this session is ending (signing out or shutting down), as it documents GetSystemMetrics with
    /// SM_SHUTTINGDOWN for; in a development build, also when the test says so.
    /// </summary>
    public static bool SessionIsEnding() => DevelopmentHooks.SessionEnding || GetSystemMetrics(ShuttingDown) != 0;

    public void Dispose()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        _finished.Set();
        bool ended = true;
        if (_window != 0)
        {
            // This close, and only this one, is let through to Windows' own handling, which destroys the window; the loop ends.
            _ = PostMessageW(_window, Close, 0, 0);
            ended = _thread.Join(TimeSpan.FromSeconds(5));
        }

        if (ended)
        {
            // What the once-a-minute line had not yet said is said now, so a flood that ends is still counted in the log.
            if (_ignoredSince > 0)
            {
                _log($"{_ignoredSince} more notices that the session is ending, which Windows did not confirm, were ignored");
            }

            _ending.Dispose();
            _finished.Dispose();
        }
    }

    private void Listen(ManualResetEventSlim ready)
    {
        nint instance = GetModuleHandleW(null);
        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(),
            Procedure = _procedure,
            Instance = instance,
            ClassName = ClassName,
        };
        // A window that cannot be made is logged before the constructor is let go, so the log says so by the time anyone looks.
        if (RegisterClassExW(ref windowClass) == 0)
        {
            _log($"the end-of-session notice cannot be heard here (Windows error {Marshal.GetLastPInvokeError()})");
            ready.Set();
            return;
        }

        // A top-level window: no parent, so not a message-only one; never shown.
        _window = CreateWindowExW(0, ClassName, "Toesig", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        if (_window == 0)
        {
            _log($"the end-of-session notice cannot be heard here (Windows error {Marshal.GetLastPInvokeError()})");
            _ = UnregisterClassW(ClassName, instance);
            ready.Set();
            return;
        }

        ready.Set();

        // GetMessage answers 0 for a quit message: the loop ends on one only when this program is closing the window, never on one
        // posted from outside.
        int got;
        while ((got = GetMessageW(out Message message, 0, 0, 0)) != -1 && (got != 0 || !_closing))
        {
            if (got != 0)
            {
                _ = TranslateMessage(ref message);
                _ = DispatchMessageW(ref message);
            }
        }

        if (!_closing)
        {
            _log($"the end-of-session window stopped hearing (Windows error {Marshal.GetLastPInvokeError()})");
        }

        _ = UnregisterClassW(ClassName, instance);
    }

    private nint Procedure(nint window, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case QueryEndSession:
                // Never refused: a program with no visible window that refuses or takes long is ended anyway.
                return 1;
            case EndSession:
                if (wParam != 0)
                {
                    Heard();
                }

                return 0;
            case Close when !_closing:
                // A close from outside: ignored, so no other program can take the window away.
                return 0;
            case Destroy:
                // Only the window's own destruction, which Dispose starts, ends the loop; a destroy message sent from outside is not one.
                if (_closing)
                {
                    PostQuitMessage(0);
                }

                return 0;
            default:
                return DefWindowProcW(window, message, wParam, lParam);
        }
    }

    private void Heard()
    {
        // Nothing thrown here may cross back into Windows, which would end the program in the middle of answering it.
        try
        {
            if (!_sessionEnding())
            {
                // The first notice Windows does not confirm is logged, then at most one line a minute saying how many more came, so a
                // flood of forged ones cannot push the log's history out.
                long now = Environment.TickCount64;
                if (now - _lastIgnored >= 60_000)
                {
                    _log(_ignoredSince == 0
                        ? "a notice that the session is ending arrived while Windows says it is not, so it is ignored"
                        : $"a notice that the session is ending arrived while Windows says it is not, so it is ignored ({_ignoredSince} more since the last such line)");
                    _lastIgnored = now;
                    _ignoredSince = 0;
                }
                else
                {
                    _ignoredSince++;
                }

                return;
            }

            _log("the session is ending (Windows' notice, confirmed), so this program stops");
            _ending.Cancel();
            _ = _finished.Wait(_longestHold);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _log($"hearing the end-of-session notice failed: {Crashes.Describe(error)}");
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    // WNDCLASSEXW.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public WindowProcedure Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    // MSG.
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Code;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ushort RegisterClassExW(ref WindowClass windowClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string className, nint instance);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateWindowExW(uint extendedStyle, string className, string windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetMessageW(out Message message, nint window, uint first, uint last);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint DispatchMessageW(ref Message message);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetModuleHandleW(string? moduleName);
}
