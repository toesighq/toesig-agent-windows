using Microsoft.Win32;

namespace Toesig.Agent.Core.Enrolment;

/// <summary>
/// What the agent reports about the computer at enrolment (ADR-0078): Windows' MachineGuid as its serial, unique per Windows
/// installation, the same across reboots and reinstalls of the agent, and readable without administrator; and the computer's name
/// as its hostname. Both are assertions the server treats as such (ADR-0032, ADR-0019 rule 1).
/// </summary>
public static class DeviceIdentity
{
    /// <summary>The computer's name.</summary>
    public static string Hostname => Environment.MachineName;

    /// <summary>
    /// Windows' MachineGuid, read from the 64-bit registry view (a 32-bit view has none); null when it cannot be read or is not a
    /// GUID.
    /// </summary>
    public static string? Serial()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? cryptography = machine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            return cryptography?.GetValue("MachineGuid") is string value && Guid.TryParseExact(value, "D", out _) ? value : null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
