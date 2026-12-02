using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Toesig.Agent.Core.Enrolment;

/// <summary>
/// What the agent reports about the computer at enrolment (ADR-0078 decision 6): as its serial, a pseudonym of Windows' MachineGuid for
/// the school, so the school's server never sees the MachineGuid itself and two schools see two unrelated serials; and the computer's
/// name as its hostname. Both are the same across reboots and reinstalls of the agent, readable without administrator and assertions
/// the server treats as such (ADR-0032, ADR-0019 rule 1).
/// </summary>
[SupportedOSPlatform("windows")]
public static class DeviceIdentity
{
    /// <summary>The computer's name.</summary>
    public static string Hostname => Environment.MachineName;

    /// <summary>
    /// The serial for this school: the lowercase hex SHA-256 of the prefix, the tenant's id and the MachineGuid, each on a line of its
    /// own; null when the MachineGuid cannot be read.
    /// </summary>
    public static string? Serial(Guid tenant) =>
        MachineGuid() is { } machine ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"toesig-windows-serial-v1\n{tenant:D}\n{machine}"))) : null;

    /// <summary>Windows' MachineGuid in lowercase, read from the 64-bit registry view (a 32-bit view has none); null when it cannot be read.</summary>
    public static string? MachineGuid()
    {
        try
        {
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? cryptography = machine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            return AsMachineGuid(cryptography?.GetValue("MachineGuid"));
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>A registry value as a MachineGuid: a GUID written with hyphens, given back in lowercase so one computer never has two spellings; anything else is none.</summary>
    public static string? AsMachineGuid(object? value) => value is string text && Guid.TryParseExact(text, "D", out Guid id) ? id.ToString("D") : null;
}
