using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// Whether this program runs with an administrator's rights that its user does not sign in with (ADR-0072): opened with "Run as
/// administrator", or from a window that was. Whatever it starts would have them too, so setup starts nothing then (W61-S12).
/// </summary>
[SupportedOSPlatform("windows")]
public static class Elevation
{
    private const uint Query = 0x0008;
    private const int ElevationType = 18;
    private const int Full = 2;

    /// <summary>Whether this process runs so. A token that cannot be read is taken for one that does, so nothing is started on a guess.</summary>
    public static bool Now()
    {
        if (!OpenProcessToken(GetCurrentProcess(), Query, out nint token))
        {
            return true;
        }

        try
        {
            return !GetTokenInformation(token, ElevationType, out int type, sizeof(int), out _) || IsFull(type);
        }
        finally
        {
            _ = CloseHandle(token);
        }
    }

    /// <summary>
    /// Whether a TOKEN_ELEVATION_TYPE is the full half of an administrator's two tokens. The limited half (3) is what they sign in with, and
    /// a token with no other half (1) is an ordinary account's, or that of a computer on which every program has what its user has.
    /// </summary>
    internal static bool IsFull(int type) => type == Full;

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int kind, out int value, int size, out int needed);
}
