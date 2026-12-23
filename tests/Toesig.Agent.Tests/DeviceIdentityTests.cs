using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S3-AC3) What the agent reports at enrolment (ADR-0078 decision 6): Windows' MachineGuid, read from the 64-bit registry view
/// as Windows' own registry tool reads it and refused unless it is a GUID; as the serial, a pseudonym of it for the school, computed
/// here independently, the same on every read and different for every school, with the MachineGuid itself in none of it; and the
/// computer's name as its hostname. Both are assertions the server treats as such.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DeviceIdentityTests
{
    public static void Run(Harness h)
    {
        h.Section("Windows' machine identifier, read as Windows reads it");

        string? machine = DeviceIdentity.MachineGuid();
        h.Expect(machine is not null && Guid.TryParseExact(machine, "D", out _) && !machine.Any(char.IsAsciiLetterUpper), $"the MachineGuid is a GUID, written in lowercase{(machine is null ? " (there is none)" : "")}");
        string? fromWindows = ReadWithRegTool();
        if (fromWindows is null)
        {
            h.Skip("Windows' registry tool could not be run here, so the MachineGuid was not compared with it");
        }
        else
        {
            h.Expect(string.Equals(machine, fromWindows, StringComparison.OrdinalIgnoreCase), "and the same value Windows' own registry tool reads, from the 64-bit view");
        }

        h.Section("a value that is not a GUID is none");

        Guid sample = Guid.NewGuid();
        h.Expect(DeviceIdentity.AsMachineGuid("To be filled by O.E.M.") is null && DeviceIdentity.AsMachineGuid("") is null && DeviceIdentity.AsMachineGuid(null) is null, "a placeholder, an empty value and no value are none");
        h.Expect(DeviceIdentity.AsMachineGuid(42) is null && DeviceIdentity.AsMachineGuid(sample.ToByteArray()) is null && DeviceIdentity.AsMachineGuid(sample.ToString("B")) is null, "and so are a number, bytes and a GUID in braces");
        h.Equal(DeviceIdentity.AsMachineGuid(sample.ToString("D").ToUpperInvariant()), sample.ToString("D"), "a GUID in capitals is given back in lowercase, so one computer never has two spellings");

        h.Section("the serial: a pseudonym of the MachineGuid for its school (W35-S3-AC3)");

        Guid school = Guid.NewGuid();
        string? serial = DeviceIdentity.Serial(school);
        h.Expect(serial is { Length: 64 } && serial.All(char.IsAsciiHexDigitLower), $"64 lowercase hex characters, within the server's 128{(serial is null ? " (there is none)" : "")}");
        h.Equal(serial, machine is null ? "no MachineGuid" : Pseudonym(school, fromWindows?.ToLowerInvariant() ?? machine), "the SHA-256 of the prefix, the tenant and the MachineGuid, each on a line of its own, as computed here");
        h.Equal(DeviceIdentity.Serial(school), serial, "the same on every read, as across reboots and reinstalls of the agent");
        h.Expect(serial is not null && DeviceIdentity.Serial(Guid.NewGuid()) is { } elsewhere && elsewhere != serial, "another school gets an unrelated serial for the same computer");
        h.Expect(serial is not null && machine is not null && !serial.Contains(machine.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase), "and the MachineGuid itself is in none of it");

        // @ac(W50-S8-AC1) Setup given no school (D149): the school is known only from the server's answer to the code, after the serial is
        // sent, so the serial is a pseudonym for the school's server instead, the same at every enrolment of this computer with that server.
        // With a school given, it is the school's, as before. The builder's decision, for the owner to confirm.
        h.Section("the serial when setup names no school: a pseudonym of the MachineGuid for the school's server (W50-S8-AC1)");

        string origin = "https" + "://" + "api.example.invalid:8443";
        string? forServer = DeviceIdentity.SerialForServer(new Uri(origin + "/"));
        h.Expect(forServer is { Length: 64 } && forServer.All(char.IsAsciiHexDigitLower), $"64 lowercase hex characters{(forServer is null ? " (there is none)" : "")}");
        h.Equal(forServer, machine is null ? "no MachineGuid" : ServerPseudonym(origin, fromWindows?.ToLowerInvariant() ?? machine), "the SHA-256 of its own prefix, the server's origin and the MachineGuid, each on a line of its own, as computed here");
        h.Equal(DeviceIdentity.SerialForServer(new Uri("HTTPS" + "://" + "API.EXAMPLE.INVALID:8443")), forServer, "the same server however its address is spelt, so the same on every enrolment");
        h.Expect(forServer is not null && DeviceIdentity.SerialForServer(new Uri("https" + "://" + "api.example.invalid:9443")) != forServer && forServer != serial, "another server's, and a school's, are unrelated");
        h.Expect(forServer is not null && machine is not null && !forServer.Contains(machine.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase), "and the MachineGuid itself is in none of it");
        LaunchConfiguration? given = LaunchConfiguration.Create(origin, "wss" + "://" + "api.example.invalid:8443/ws", school.ToString("D"), [Convert.ToBase64String(new byte[32])], null).Configuration;
        LaunchConfiguration? none = LaunchConfiguration.CreateForSetup(origin, "wss" + "://" + "api.example.invalid:8443/ws", null, [Convert.ToBase64String(new byte[32])], null).Configuration;
        h.Expect(given is not null && none is not null && DeviceIdentity.Serial(given) == serial && DeviceIdentity.Serial(none) == forServer, "setup sends the school's serial when it was given the school, as before, and the server's when it was given none");

        h.Equal(DeviceIdentity.Hostname, Environment.MachineName, "the hostname is the computer's name");
    }

    private static string Pseudonym(Guid tenant, string machine) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("toesig-windows-serial-v1" + "\n" + tenant.ToString("D") + "\n" + machine)));

    private static string ServerPseudonym(string origin, string machine) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("toesig-windows-serial-server-v1" + "\n" + origin + "\n" + machine)));

    // reg.exe, Windows' own tool, asked for the same value in the 64-bit view: an independent reading, given ten seconds.
    private static string? ReadWithRegTool()
    {
        string reg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "reg.exe");
        if (!File.Exists(reg))
        {
            return null;
        }

        var start = new ProcessStartInfo(reg, @"query HKLM\SOFTWARE\Microsoft\Cryptography /v MachineGuid /reg:64")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        using Process? process = Process.Start(start);
        if (process is null)
        {
            return null;
        }

        Task<string> reading = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(10_000) || !reading.Wait(10_000))
        {
            try
            {
                process.Kill();
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It ended on its own after all.
            }

            return null;
        }

        string? line = reading.Result.Split('\n').FirstOrDefault(l => l.Contains("MachineGuid", StringComparison.Ordinal));
        return line?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
    }
}
