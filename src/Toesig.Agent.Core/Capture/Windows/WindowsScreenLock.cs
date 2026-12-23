using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Capture.Windows;

/// <summary>What Windows says of this session's lock, in its own description of the session.</summary>
public enum SessionLockState
{
    /// <summary>Windows says the session is unlocked (WTS_SESSIONSTATE_UNLOCK).</summary>
    Unlocked,

    /// <summary>Windows says the session is locked (WTS_SESSIONSTATE_LOCK).</summary>
    Locked,

    /// <summary>Windows could not be asked, did not know or described the session in a form the agent does not read.</summary>
    Unknown,
}

/// <summary>Which desktop takes the keyboard and the mouse now.</summary>
public enum InputDesktop
{
    /// <summary>The student's own, which Windows names Default.</summary>
    Own,

    /// <summary>Another: the lock screen, a secure desktop such as an administrator's prompt, another program's desktop or one this user may not open.</summary>
    Other,

    /// <summary>One that was opened but whose name could not be read.</summary>
    Unnamed,
}

/// <summary>
/// The screen's lock on Windows, read from Windows itself at every ask (W50-S7-AC1, the owner's D156 and D168; ADR-0095 as amended): the
/// session's own state as Windows describes it (WTSQuerySessionInformation's level-1 session information, its SessionFlags) and which
/// desktop takes the input, as the exam notice reads it. Neither can be set by another program of the student's, as a lock or unlock
/// message posted to the agent's window could be: the Mac's reader reads its login session for the same reason (the security review of
/// W42, L1). The screen counts as unlocked only when Windows says the session is unlocked and the student's own desktop takes the input;
/// anything else is locked: the lock screen, a secure desktop and an answer that cannot be read alike, so nothing is sent while the agent
/// cannot tell (the builder's decision, for the owner to confirm; the Mac's reader takes a session it cannot read as unlocked). The agent's
/// log is told once when the state cannot be read, and once when it can be again. Safe from any thread: it keeps nothing but whether it
/// last said it could not read the state.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsScreenLock : IScreenLock
{
    // WTS_CURRENT_SESSION, WTSSessionInfoEx and where a level-1 WTSINFOEXW holds the session's id and its flags: Level is a DWORD, then the
    // level-1 data starts at the 8-byte boundary (it holds LARGE_INTEGERs), with SessionId, SessionState and SessionFlags its first three.
    private const int CurrentSession = -1;
    private const int SessionInfoEx = 25;
    private const int SessionIdOffset = 8;
    private const int FlagsOffset = 16;
    private const int LockFlag = 0;
    private const int UnlockFlag = 1;

    // The access a desktop is opened with (DESKTOP_READOBJECTS); what is asked of it (UOI_NAME, its name).
    private const uint ReadObjects = 0x0001;
    private const int ObjectName = 2;

    private const string Unreadable = "Windows described the session in a form the agent does not read";

    private readonly Func<(SessionLockState State, string? Why)> _session;
    private readonly Func<InputDesktop> _desktop;
    private readonly Action<string>? _log;
    private int _unreadable;

    /// <summary>The reader of this session on this computer, telling <paramref name="log"/> when it cannot read the state.</summary>
    public WindowsScreenLock(Action<string>? log = null)
        : this(ReadSession, ReadDesktop, log)
    {
    }

    /// <summary>A reader given Windows' two answers, for the tests.</summary>
    internal WindowsScreenLock(Func<(SessionLockState State, string? Why)> session, Func<InputDesktop> desktop, Action<string>? log)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(desktop);
        (_session, _desktop, _log) = (session, desktop, log);
    }

    public bool IsLocked
    {
        get
        {
            // The desktop first, which costs microseconds. Another desktop taking the input is locked, whatever the session says, so the
            // session is asked only otherwise: that costs a call to Windows' session manager, about half a millisecond as measured on a
            // development computer, of which some 66 microseconds were the agent's own processor time.
            InputDesktop desktop = _desktop();
            if (desktop == InputDesktop.Other)
            {
                return true;
            }

            (SessionLockState session, string? why) = _session();
            Said(session == SessionLockState.Unknown ? why ?? Unreadable : desktop == InputDesktop.Unnamed ? "the desktop that takes the input could not be named" : null);
            return Decide(session, desktop);
        }
    }

    /// <summary>
    /// The rule (W50-S7-AC1): unlocked only when Windows says the session is unlocked and the student's own desktop takes the input;
    /// locked otherwise, an answer that cannot be read included, so nothing is sent while the agent cannot tell.
    /// </summary>
    public static bool Decide(SessionLockState session, InputDesktop desktop) => session != SessionLockState.Unlocked || desktop != InputDesktop.Own;

    /// <summary>Windows' description of this process's session, asked now: locked or unlocked as its flags say, or unknown with why.</summary>
    internal static (SessionLockState State, string? Why) ReadSession()
    {
        if (!NativeMethods.ProcessIdToSessionId((uint)Environment.ProcessId, out uint own))
        {
            return (SessionLockState.Unknown, $"Windows did not say which session the agent runs in (error {Marshal.GetLastPInvokeError()})");
        }

        if (!NativeMethods.WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, SessionInfoEx, out IntPtr buffer, out int bytes))
        {
            return (SessionLockState.Unknown, $"Windows did not describe the session (error {Marshal.GetLastPInvokeError()})");
        }

        try
        {
            return buffer == IntPtr.Zero || bytes < FlagsOffset + sizeof(int)
                ? (SessionLockState.Unknown, Unreadable)
                : Parse(Marshal.ReadInt32(buffer), Marshal.ReadInt32(buffer, SessionIdOffset), own, Marshal.ReadInt32(buffer, FlagsOffset));
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                NativeMethods.WTSFreeMemory(buffer);
            }
        }
    }

    /// <summary>
    /// A description read: trusted only at level 1 and naming <paramref name="own"/>, this process's session, so one read at the wrong
    /// place is never taken for an answer; then its flags as Windows names them, anything else unknown.
    /// </summary>
    internal static (SessionLockState State, string? Why) Parse(int level, int sessionId, uint own, int flags) =>
        level != 1 || unchecked((uint)sessionId) != own
            ? (SessionLockState.Unknown, Unreadable)
            : flags switch
            {
                LockFlag => (SessionLockState.Locked, null),
                UnlockFlag => (SessionLockState.Unlocked, null),
                _ => (SessionLockState.Unknown, "Windows does not know whether the session is locked"),
            };

    /// <summary>Which desktop takes the input now, as the exam notice reads it: one this user cannot open is another's.</summary>
    internal static InputDesktop ReadDesktop()
    {
        IntPtr desktop = NativeMethods.OpenInputDesktop(0, false, ReadObjects);
        if (desktop == IntPtr.Zero)
        {
            return Classify(opened: false, null, tooLong: false);
        }

        try
        {
            char[] name = new char[64];
            bool named = NativeMethods.GetUserObjectInformationW(desktop, ObjectName, name, name.Length * sizeof(char), out int needed);
            return Classify(opened: true, named ? new string(name).TrimEnd('\0') : null, tooLong: !named && needed > name.Length * sizeof(char));
        }
        finally
        {
            _ = NativeMethods.CloseDesktop(desktop);
        }
    }

    /// <summary>
    /// What a desktop read comes to: one this user could not open is another's, as the lock screen's and an administrator's prompt's are
    /// to the agent; one named Default is the student's own; one whose name was too long for the space given is not Default's, so another's;
    /// one whose name could not be read for any other reason, unnamed.
    /// </summary>
    internal static InputDesktop Classify(bool opened, string? name, bool tooLong) =>
        !opened ? InputDesktop.Other
        : name is null ? (tooLong ? InputDesktop.Other : InputDesktop.Unnamed)
        : name.Equals("Default", StringComparison.OrdinalIgnoreCase) ? InputDesktop.Own : InputDesktop.Other;

    // Once when the state cannot be read, and once when it can be again; never at every ask.
    private void Said(string? unreadable)
    {
        if (_log is null)
        {
            return;
        }

        if (unreadable is not null)
        {
            if (Interlocked.Exchange(ref _unreadable, 1) == 0)
            {
                _log($"whether the screen is locked could not be read ({unreadable}), so it is taken as locked and nothing of the screen or the camera is sent until it can be");
            }
        }
        else if (Interlocked.Exchange(ref _unreadable, 0) == 1)
        {
            _log("whether the screen is locked can be read again");
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ProcessIdToSessionId(uint process, out uint session);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll")]
        public static extern void WTSFreeMemory(IntPtr memory);

        [DllImport("user32.dll")]
        public static extern IntPtr OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserObjectInformationW(IntPtr handle, int index, [Out] char[] info, int length, out int needed);
    }
}
