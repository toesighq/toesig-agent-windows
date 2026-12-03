namespace Toesig.Agent.Core.Findings;

/// <summary>One thing the agent found that may mean supervision is being worked around (ADR-0017), worded as what it is.</summary>
/// <param name="Layer">ADR-0017's layer: 1 the network, 2 what is running, 3 the browser.</param>
/// <param name="Kind">The protocol's kind: VPN_DETECTED, VIRTUAL_MACHINE, SCREEN_SHARE_ACTIVE and the rest.</param>
public sealed record EvasionFinding(int Layer, string Kind, string? Detail);

/// <summary>A name the scanner looks for, and how a finding says it.</summary>
/// <param name="Match">What a driver's description contains, or a program's name begins with, without regard to case.</param>
/// <param name="Shown">How the finding names it.</param>
public sealed record KnownName(string Match, string Shown);

/// <summary>
/// What the scanner looks for on Windows: the agent's own list, never the server's. The server's signature update names a Mac's
/// interfaces (utun, tun, tap) and a Mac's programs, which on Windows would match Windows' own idle tunnels; and a list the server could
/// fill would let it ask whether any program it named were running, of a family's computer, at any hour. So the agent looks only for the
/// VPNs it knows, and says each by its own spelling, never the server's or the computer's.
/// </summary>
public static class EvasionSignatures
{
    /// <summary>The drivers Windows' VPNs install. Windows' own VPN client is found by its connections instead (see the environment).</summary>
    public static readonly IReadOnlyList<KnownName> Adapters =
    [
        new("WireGuard", "WireGuard"), new("TAP-Windows", "OpenVPN TAP"), new("TAP-Win32", "OpenVPN TAP"), new("Wintun", "Wintun"),
        new("OpenVPN", "OpenVPN"), new("NordLynx", "NordVPN"), new("AnyConnect", "Cisco AnyConnect"), new("Fortinet", "FortiClient"),
        new("PANGP", "GlobalProtect"), new("Juniper", "Juniper"), new("Pulse Secure", "Pulse Secure"), new("ProtonVPN", "Proton VPN"),
        new("Windscribe", "Windscribe"), new("Surfshark", "Surfshark"), new("ExpressVPN", "ExpressVPN"), new("Mullvad", "Mullvad VPN"),
        new("Hotspot Shield", "Hotspot Shield"), new("TunnelBear", "TunnelBear"),
    ];

    /// <summary>The VPN programs, by the start of their process names.</summary>
    public static readonly IReadOnlyList<KnownName> Programs =
    [
        new("openvpn", "OpenVPN"), new("wireguard", "WireGuard"), new("nordvpn", "NordVPN"), new("expressvpn", "ExpressVPN"),
        new("protonvpn", "Proton VPN"), new("windscribe", "Windscribe"), new("surfshark", "Surfshark"), new("mullvad", "Mullvad VPN"),
        new("tunnelbear", "TunnelBear"), new("hotspotshield", "Hotspot Shield"), new("psiphon", "Psiphon"), new("ultrasurf", "UltraSurf"),
        new("cyberghost", "CyberGhost"), new("pia-client", "Private Internet Access"),
    ];
}

/// <summary>A network adapter as Windows describes it: its driver's description, never the name the family gave it.</summary>
/// <param name="Description">The adapter's driver, as Windows reports it ("WireGuard Tunnel", "TAP-Windows Adapter V9").</param>
/// <param name="Up">The adapter is connected.</param>
/// <param name="Addresses">Its unicast addresses, as text.</param>
public sealed record AdapterInfo(string Description, bool Up, IReadOnlyList<string> Addresses)
{
    /// <summary>Whether it holds an address that carries traffic: not a link-local, automatic or loopback one.</summary>
    public bool CarriesTraffic => Up && Addresses.Any(address =>
    {
        string lower = address.ToLowerInvariant();
        return !(lower.StartsWith("fe80:", StringComparison.Ordinal) || lower.StartsWith("169.254.", StringComparison.Ordinal)
                 || lower.StartsWith("127.", StringComparison.Ordinal) || lower == "::1");
    });
}

/// <summary>What the computer says about itself, read when a scan asks: never kept, never sent except as a finding's own words.</summary>
public interface IEvasionEnvironment
{
    /// <summary>The network adapters.</summary>
    IReadOnlyList<AdapterInfo> Adapters();

    /// <summary>
    /// The names of the programs running in the student's own Windows session, without their paths or arguments: never services, which
    /// run whenever a VPN is installed, nor another user's programs.
    /// </summary>
    IReadOnlyList<string> ProcessNames();

    /// <summary>How many connections Windows' own VPN client holds now (as Windows says of each: a VPN, not a broadband dialler).</summary>
    int WindowsVpnConnections();

    /// <summary>What the firmware says the computer is: its maker, its model and its firmware's maker.</summary>
    (string? Manufacturer, string? Product, string? FirmwareVendor) Firmware();

    /// <summary>Whether this Windows session is a remote desktop session, its screen sent to another computer.</summary>
    bool RemoteSession();
}

/// <summary>
/// The findings of ADR-0017's first two layers on Windows (W35-S13-AC1 and AC2, as the macOS agent's EvasionScanner, W5): a VPN's adapter
/// or program, a virtual machine and a remote desktop session. Each is reported, worded as what it is and never acted on: nothing here
/// closes, blocks or changes anything on the computer, and nothing claims the agent cannot be worked around. An adapter counts only when
/// its driver is a known VPN's and it carries traffic, as the Mac's does, so Windows' own idle tunnels never fire. Every name a finding
/// carries is the agent's own spelling of something on its own list. A virtual machine is told from the firmware's own words, so a
/// computer running Windows' virtualisation-based security, whose processor reports a hypervisor on bare metal, is not called one; a
/// guest is. Remote access software is not reported: installed, it runs all the time, and the only kind the protocol has for it would
/// block every admission as screen sharing when nothing is being shared.
/// </summary>
public sealed class EvasionScanner(IEvasionEnvironment environment)
{
    // The words a virtual machine's firmware uses for itself; a Hyper-V guest is told by its maker and model together.
    private static readonly string[] _guestFirmware = ["VMware", "VirtualBox", "innotek", "QEMU", "Xen ", "Parallels", "Bochs", "KVM "];

    public IReadOnlyList<EvasionFinding> Scan()
    {
        var findings = new List<EvasionFinding>();

        // Layer 1: an adapter whose driver is a known VPN's and which carries traffic, said by the agent's own name for it.
        string[] tunnels =
        [
            .. environment.Adapters()
                .Where(adapter => adapter.CarriesTraffic)
                .Select(adapter => EvasionSignatures.Adapters.FirstOrDefault(known => adapter.Description.Contains(known.Match, StringComparison.OrdinalIgnoreCase)))
                .OfType<KnownName>()
                .Select(known => known.Shown)
                .Concat(environment.WindowsVpnConnections() > 0 ? ["Windows VPN"] : [])
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
        if (tunnels.Length > 0)
        {
            findings.Add(new EvasionFinding(1, "VPN_DETECTED", tunnels.Length == 1
                ? $"A VPN's network adapter is carrying traffic ({tunnels[0]})."
                : $"{tunnels.Length} VPNs' network adapters are carrying traffic ({string.Join(", ", tunnels)})."));
        }

        // Layer 2: a known VPN's program running, by the start of its name.
        IReadOnlyList<string> running = environment.ProcessNames();
        string[] programs =
        [
            .. EvasionSignatures.Programs
                .Where(known => running.Any(name => name.StartsWith(known.Match, StringComparison.OrdinalIgnoreCase)))
                .Select(known => known.Shown)
                .Distinct(StringComparer.Ordinal),
        ];
        if (programs.Length > 0)
        {
            findings.Add(new EvasionFinding(2, "VPN_DETECTED", $"{string.Join(", ", programs)} {(programs.Length == 1 ? "is" : "are")} running."));
        }

        // A virtual machine, from the firmware's own words: a hypervisor bit alone is set on bare metal under virtualisation-based security.
        (string? manufacturer, string? product, string? vendor) = environment.Firmware();
        string firmware = $" {manufacturer} {product} {vendor} ";
        bool hyperVGuest = (manufacturer ?? "").Contains("Microsoft", StringComparison.OrdinalIgnoreCase) && (product ?? "").Contains("Virtual Machine", StringComparison.OrdinalIgnoreCase);
        if (hyperVGuest || _guestFirmware.Any(word => firmware.Contains(word, StringComparison.OrdinalIgnoreCase)))
        {
            findings.Add(new EvasionFinding(2, "VIRTUAL_MACHINE", "This agent is running inside a virtual machine."));
        }

        // Screen sharing: a remote desktop session sends this screen to another computer.
        if (environment.RemoteSession())
        {
            findings.Add(new EvasionFinding(2, "SCREEN_SHARE_ACTIVE", "This Windows session is a remote desktop session: its screen is being sent to another computer."));
        }

        return findings;
    }
}
