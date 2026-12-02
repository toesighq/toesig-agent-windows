using System.Diagnostics;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S3-AC3) The serial the agent reports at enrolment (ADR-0078): Windows' MachineGuid, read from the 64-bit registry view,
/// the same on every read and the same as Windows' own registry tool reads it; and the computer's name as its hostname. Both are
/// assertions the server treats as such.
/// </summary>
internal static class DeviceIdentityTests
{
    public static void Run(Harness h)
    {
        h.Section("Windows' machine identifier as the serial, and the computer's name");

        string? serial = DeviceIdentity.Serial();
        h.Expect(serial is not null && Guid.TryParseExact(serial, "D", out _), $"the serial is Windows' MachineGuid, a GUID ({serial ?? "none"})");
        h.Equal(DeviceIdentity.Serial(), serial, "and the same on every read, as across reboots and reinstalls of the agent");

        string? fromWindows = ReadWithRegTool();
        if (fromWindows is null)
        {
            h.Skip("Windows' registry tool could not be run here, so the serial was not compared with it");
        }
        else
        {
            h.Expect(string.Equals(serial, fromWindows, StringComparison.OrdinalIgnoreCase), "and the same value Windows' own registry tool reads, from the 64-bit view");
        }

        h.Equal(DeviceIdentity.Hostname, Environment.MachineName, "the hostname is the computer's name");
    }

    // reg.exe, Windows' own tool, asked for the same value in the 64-bit view: an independent reading.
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

        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(10_000);
        string? line = output.Split('\n').FirstOrDefault(l => l.Contains("MachineGuid", StringComparison.Ordinal));
        return line?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
    }
}
