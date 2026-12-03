using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace Toesig.Agent.Core.Capture.Windows;

/// <summary>What of the study browsers' windows the student can see on the desktop now, or why there is nothing (ADR-0084).</summary>
public sealed record StudyView(IReadOnlyList<Rectangle> Visible, string? Gap);

/// <summary>
/// The study browsers on Windows (ADR-0084, as amended after the eighteenth milestone's reviews): a process whose image is named
/// <c>chrome.exe</c>, <c>msedge.exe</c> or <c>firefox.exe</c>, whose signed version information declares that same original file name, and
/// whose signature Windows confirms is that browser's publisher's, all read through one handle that keeps the file from being changed,
/// renamed or deleted while it is checked; never a window's title. A browser window's visible parts are the window less every visible
/// window above it, whatever its styles, and less any window of another program placed inside it. Each process's answer is kept for that
/// process (its id and the moment it started), so a file swapped in later is never taken for one already checked. A refusal is said once.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class StudyBrowsers
{
    private const int KeptAnswers = 256;

    private static readonly Dictionary<string, string> _publishers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome.exe"] = "Google LLC",
        ["msedge.exe"] = "Microsoft Corporation",
        ["firefox.exe"] = "Mozilla Corporation",
    };

    private readonly Dictionary<(uint Process, long Started), bool> _known = [];
    private readonly HashSet<string> _refusalsSaid = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, bool> _isBrowser;
    private readonly Action<string>? _log;
    private readonly Lock _lock = new();

    /// <param name="isBrowser">Whether a program at a path is a study browser; Windows' own checks unless a test gives another.</param>
    /// <param name="log">The agent's log, told once of each program refused that is named as a browser.</param>
    public StudyBrowsers(Func<string, bool>? isBrowser = null, Action<string>? log = null)
    {
        _log = log;
        _isBrowser = isBrowser ?? (path => IsStudyBrowser(path, out _));
    }

    /// <summary>For the tests, whose windows all share one program: a browser window named by its handle, in place of its program.</summary>
    internal Func<IntPtr, bool>? IsBrowserWindow { get; init; }

    /// <summary>
    /// Whether the program at <paramref name="path"/> is a study browser: its file name one of the three, its signed version information
    /// declaring that original file name, and its image signed, as Windows checks it with no network fetch, by that browser's publisher.
    /// <paramref name="why"/> says why not, naming the publisher found, when it is not.
    /// </summary>
    public static bool IsStudyBrowser(string path, out string? why)
    {
        ArgumentNullException.ThrowIfNull(path);
        string name = Path.GetFileName(path);
        if (!_publishers.TryGetValue(name, out string? publisher))
        {
            why = "not named as a study browser";
            return false;
        }

        // A path through a junction or link could be pointed elsewhere between the reads, so the file and every folder above it must be
        // what they say (the eighteenth milestone's second look).
        if (ThroughALink(path))
        {
            why = "its path passes through a link, which could point the checks at different files";
            return false;
        }

        try
        {
            // Read and verified through one handle that lets nobody write, rename or delete the file meanwhile.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string? original = FileVersionInfo.GetVersionInfo(path).OriginalFilename;
            if (!string.Equals(original, name, StringComparison.OrdinalIgnoreCase))
            {
                why = $"its version information names it {original ?? "nothing"}, not {name}";
                return false;
            }

            string? signer = Verified(path, file.SafeFileHandle.DangerousGetHandle()).Publisher;
            if (signer != publisher)
            {
                why = signer is null ? "it carries no signature Windows accepts" : $"it is signed by {signer}, not {publisher}";
                return false;
            }

            why = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            why = $"it could not be read ({error.GetType().Name})";
            return false;
        }
    }

    /// <summary>The publisher whose signature Windows accepts on the file, read from the certificate Windows itself verified; null when none.</summary>
    public static string? SignedBy(string path) => Verify(path).Publisher;

    /// <summary>
    /// Windows' verdict on the file's signature (0 when it holds, or the error Windows gives), and the publisher it names when the verdict
    /// holds and the root is one the machine itself trusts; for the agent's check of its own file (W35-S13-AC3).
    /// </summary>
    public static (int Verdict, string? Publisher) Verify(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Verified(path, file.SafeFileHandle.DangerousGetHandle());
    }

    /// <summary>The visible parts of every study browser window now, in desktop coordinates, or the gap that says why there are none.</summary>
    public StudyView Now()
    {
        var above = new List<Rectangle>();
        var visible = new List<Rectangle>();
        bool minimised = false;
        foreach ((IntPtr window, Rectangle bounds, bool iconic) in Windows())
        {
            bool browser = Browser(window);
            if (iconic)
            {
                minimised |= browser;
                continue;
            }

            if (browser)
            {
                visible.AddRange(StudyMask.Subtract(bounds, [.. above, .. Intruders(window)]));
            }

            above.Add(bounds);
        }

        return visible.Count > 0 ? new StudyView(visible, null) : new StudyView([], minimised ? "window_minimised" : "no_study_window");
    }

    // The signing certificate's name from the very check Windows ran on this handle, which is then closed.
    private static unsafe (int Verdict, string? Publisher) Verified(string path, IntPtr handle)
    {
        fixed (char* file = path)
        {
            var info = new NativeMethods.FileInfo { Size = (uint)sizeof(NativeMethods.FileInfo), Path = (IntPtr)file, Handle = handle };
            var data = new NativeMethods.TrustData
            {
                Size = (uint)sizeof(NativeMethods.TrustData),
                UiChoice = 2,
                RevocationChecks = 0,
                UnionChoice = 1,
                File = (IntPtr)(&info),
                StateAction = 1,
                ProviderFlags = 0x10 | 0x1000,
            };
            Guid action = NativeMethods.GenericVerifyV2;
            int verdict = NativeMethods.WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            try
            {
                if (verdict != 0)
                {
                    return (verdict, null);
                }

                // CRYPT_PROVIDER_SGNR: its chain of CRYPT_PROVIDER_CERT at offset 16; each certificate context at offset 8.
                IntPtr provider = NativeMethods.WTHelperProvDataFromStateData(data.StateData);
                IntPtr signer = provider == IntPtr.Zero ? IntPtr.Zero : NativeMethods.WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                if (signer == IntPtr.Zero)
                {
                    return (verdict, null);
                }

                // The chain Windows built: its count at offset 12, the certificates at 16, each element as long as its own first field says.
                int count = Marshal.ReadInt32(signer, 12);
                IntPtr chain = Marshal.ReadIntPtr(signer, 16);
                IntPtr certificate = chain == IntPtr.Zero || count < 1 ? IntPtr.Zero : Marshal.ReadIntPtr(chain, IntPtr.Size);
                if (certificate == IntPtr.Zero)
                {
                    return (verdict, null);
                }

                // Only a root the machine itself trusts counts: one a user added to their own store, which needs no administrator, does not.
                int stride = Marshal.ReadInt32(chain);
                IntPtr root = Marshal.ReadIntPtr(chain + ((count - 1) * stride), IntPtr.Size);
                if (root == IntPtr.Zero || !MachineTrusts(root))
                {
                    return (verdict, null);
                }

                char[] name = new char[256];
                int length = NativeMethods.CertGetNameStringW(certificate, 4, 0, IntPtr.Zero, name, name.Length);
                return (verdict, length > 1 ? new string(name, 0, length - 1) : null);
            }
            finally
            {
                data.StateAction = 2;
                _ = NativeMethods.WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
        }
    }

    // Whether the root certificate is in one of the machine's own root stores, which only an administrator can change.
    private static bool MachineTrusts(IntPtr root)
    {
#pragma warning disable SYSLIB0057 // A certificate context Windows' own verification handed back, not one loaded from bytes or a file.
        using var certificate = new X509Certificate2(root);
#pragma warning restore SYSLIB0057
        foreach (StoreName name in (StoreName[])[StoreName.Root, StoreName.AuthRoot])
        {
            using var store = new X509Store(name, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            if (store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, validOnly: false).Count > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ThroughALink(string path)
    {
        for (string? at = path; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
        {
            try
            {
                if (Path.GetPathRoot(at) == at)
                {
                    return false;
                }

                if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }

    // Every visible top-level window from the top of the order down, with its bounds and whether it is minimised. Cloaked ones (on
    // another virtual desktop, or hidden by Windows) are passed over, being nothing the student sees; every other one counts, a
    // click-through overlay included, since it is drawn on the screen.
    private static List<(IntPtr Window, Rectangle Bounds, bool Iconic)> Windows()
    {
        var found = new List<(IntPtr, Rectangle, bool)>();
        NativeMethods.EnumWindows(
            (window, _) =>
            {
                if (!NativeMethods.IsWindowVisible(window))
                {
                    return true;
                }

                if (NativeMethods.DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                {
                    return true;
                }

                bool iconic = NativeMethods.IsIconic(window);
                if (Bounds(window) is { } bounds && (iconic || (bounds.Width > 0 && bounds.Height > 0)))
                {
                    found.Add((window, bounds, iconic));
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    private static Rectangle? Bounds(IntPtr window)
    {
        if (NativeMethods.DwmGetWindowAttribute(window, 9, out NativeMethods.Rect frame, Marshal.SizeOf<NativeMethods.Rect>()) != 0
            && !NativeMethods.GetWindowRect(window, out frame))
        {
            return null;
        }

        return Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
    }

    // Windows of another program placed inside a browser window: their pixels are not the browser's, so they are taken out of it. A
    // browser's own helper processes (its GPU process's compositing window) are study browsers themselves, and stay.
    private List<Rectangle> Intruders(IntPtr browser)
    {
        var found = new List<Rectangle>();
        if (NativeMethods.GetWindowThreadProcessId(browser, out uint owner) == 0)
        {
            return found;
        }

        NativeMethods.EnumChildWindows(
            browser,
            (child, _) =>
            {
                if (NativeMethods.IsWindowVisible(child) && NativeMethods.GetWindowThreadProcessId(child, out uint process) != 0 && process != owner
                    && !Browser(child) && Bounds(child) is { Width: > 0, Height: > 0 } bounds)
                {
                    found.Add(bounds);
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    private bool Browser(IntPtr window)
    {
        if (IsBrowserWindow is { } named)
        {
            return named(window);
        }

        if (NativeMethods.GetWindowThreadProcessId(window, out uint process) == 0 || process == 0)
        {
            return false;
        }

        IntPtr handle = NativeMethods.OpenProcess(0x1000, false, process);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!NativeMethods.GetProcessTimes(handle, out long started, out _, out _, out _))
            {
                return false;
            }

            lock (_lock)
            {
                if (_known.TryGetValue((process, started), out bool kept))
                {
                    return kept;
                }
            }

            char[] buffer = new char[1024];
            uint length = (uint)buffer.Length;
            if (!NativeMethods.QueryFullProcessImageNameW(handle, 0, buffer, ref length))
            {
                return false;
            }

            string path = new(buffer, 0, (int)length);
            bool browser = _isBrowser(path);
            lock (_lock)
            {
                if (_known.Count >= KeptAnswers)
                {
                    _known.Clear();
                }

                _known[(process, started)] = browser;
            }

            bool say;
            lock (_lock)
            {
                if (_refusalsSaid.Count >= KeptAnswers)
                {
                    _refusalsSaid.Clear();
                }

                say = !browser && _publishers.ContainsKey(Path.GetFileName(path)) && _refusalsSaid.Add(path);
            }

            if (say && _log is { } log)
            {
                _ = IsStudyBrowser(path, out string? why);
                log($"a program named {Path.GetFileName(path)} is not taken for a study browser: {why}");
            }

            return browser;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private static class NativeMethods
    {
        public static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        public delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FileInfo
        {
            public uint Size;
            public IntPtr Path;
            public IntPtr Handle;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TrustData
        {
            public uint Size;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr File;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProviderFlags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll")]
        public static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

        [DllImport("wintrust.dll")]
        public static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

        [DllImport("wintrust.dll")]
        public static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint signer, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode)]
        public static extern int CertGetNameStringW(IntPtr certificate, uint type, uint flags, IntPtr typeParameter, [Out] char[] name, int length);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);

        [DllImport("kernel32.dll")]
        public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] name, ref uint size);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);
    }
}
