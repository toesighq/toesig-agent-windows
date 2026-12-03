using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Findings;

/// <summary>
/// What Windows says about this computer for the scanner (W35-S13): the adapters by their drivers' descriptions, the running programs by
/// name, what the firmware calls the computer and whether the session is a remote one. Each read when a scan asks, as the student's own
/// Windows user may read it, with no administrator and nothing kept.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsEvasionEnvironment : IEvasionEnvironment
{
    public IReadOnlyList<AdapterInfo> Adapters()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces().Select(Adapter).OfType<AdapterInfo>()];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    public IReadOnlyList<string> ProcessNames()
    {
        Process[] processes = Process.GetProcesses();
        try
        {
            using Process self = Process.GetCurrentProcess();
            int session = self.SessionId;
            return [.. processes.Where(process => InSession(process, session)).Select(Name).OfType<string>()];
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    public (string? Manufacturer, string? Product, string? FirmwareVendor) Firmware()
    {
        try
        {
            using Microsoft.Win32.RegistryKey? bios = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return (bios?.GetValue("SystemManufacturer") as string, bios?.GetValue("SystemProductName") as string, bios?.GetValue("BIOSVendor") as string);
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return (null, null, null);
        }
    }

    public bool RemoteSession() => GetSystemMetrics(0x1000) != 0;

    /// <summary>The connections Windows' own VPN client holds, asked of Windows' remote access service; its broadband diallers are not counted.</summary>
    public unsafe int WindowsVpnConnections()
    {
        int size = sizeof(RasConnection);
        var connections = new RasConnection[16];
        connections[0].Size = size;
        int bytes = size * connections.Length;
        try
        {
            fixed (RasConnection* first = connections)
            {
                if (RasEnumConnectionsW(first, ref bytes, out int count) != 0)
                {
                    return 0;
                }

                int vpns = 0;
                for (int i = 0; i < Math.Min(count, connections.Length); i++)
                {
                    RasConnection* connection = first + i;
                    if (new string(connection->DeviceType).TrimEnd('\0').Equals("vpn", StringComparison.OrdinalIgnoreCase))
                    {
                        vpns++;
                    }
                }

                return vpns;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    /// <summary>
    /// What Windows' remote access service answers to the question the VPN count asks: 0 when it accepts the structure as this agent lays
    /// it out, for the test that proves the count is not silently refused on every computer.
    /// </summary>
    internal static unsafe int Probe()
    {
        var connections = new RasConnection[1];
        connections[0].Size = sizeof(RasConnection);
        int bytes = sizeof(RasConnection);
        fixed (RasConnection* first = connections)
        {
            return RasEnumConnectionsW(first, ref bytes, out _);
        }
    }

    // One adapter as the scan needs it, or none when Windows cannot say: one that will not answer never hides the others.
    private static AdapterInfo? Adapter(NetworkInterface adapter)
    {
        try
        {
            return new AdapterInfo(adapter.Description, adapter.OperationalStatus == OperationalStatus.Up, [.. adapter.GetIPProperties().UnicastAddresses.Select(a => a.Address.ToString())]);
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private static bool InSession(Process process, int session)
    {
        try
        {
            return process.SessionId == session;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // RASCONNW as Windows 7 and later lay it out, packed to four bytes as ras.h packs it: the size, the handle, the entry's name, the
    // device's type and name, and the rest.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private unsafe struct RasConnection
    {
        public int Size;
        public IntPtr Handle;
        public fixed char EntryName[257];
        public fixed char DeviceType[17];
        public fixed char DeviceName[129];
        public fixed char Phonebook[260];
        public int SubEntry;
        public Guid Entry;
        public int Flags;
        public long Luid;
        public Guid Correlation;
    }

    [LibraryImport("rasapi32.dll")]
    private static unsafe partial int RasEnumConnectionsW(RasConnection* connections, ref int bytes, out int count);

    private static string? Name(Process process)
    {
        try
        {
            return process.ProcessName;
        }
        catch (InvalidOperationException)
        {
            // It ended while the list was read.
            return null;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
