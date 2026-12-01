namespace Toesig.Agent.Core.Configuration;

/// <summary>
/// What the agent connects to, given to setup and kept per user (ADR-0076): the server's HTTPS origin, the relay's WSS URL, the
/// tenant and the SPKI pins, and in a development build only the absolute path of a trust anchor for the dev stack's throwaway CA.
/// No default exists anywhere in this source: a school's real values never belong in a public repository.
/// </summary>
public sealed record LaunchConfiguration
{
    private LaunchConfiguration(Uri server, Uri relay, Guid tenant, IReadOnlyList<string> pins, string? trustAnchor)
    {
        Server = server;
        Relay = relay;
        Tenant = tenant;
        Pins = pins;
        TrustAnchor = trustAnchor;
    }

    /// <summary>The server's origin, normalised: scheme, host and port, with no path.</summary>
    public Uri Server { get; }

    /// <summary>The relay's WebSocket URL, normalised.</summary>
    public Uri Relay { get; }

    public Guid Tenant { get; }

    /// <summary>The pins, each in canonical base64, without duplicates. Empty only for a development build's plain addresses.</summary>
    public IReadOnlyList<string> Pins { get; }

    public string? TrustAnchor { get; }

    /// <summary>Whether the connection is encrypted, and so pinned: always, in a release build.</summary>
    public bool UsesTls => Server.Scheme == "https" && Relay.Scheme == "wss";

    /// <summary>Validates the values and builds a configuration, or says every reason it cannot. Never throws on bad input.</summary>
    public static LaunchConfigurationResult Create(string? server, string? relay, string? tenant, IReadOnlyList<string?>? pins, string? trustAnchor)
    {
        var problems = new List<string>();
        Uri? serverUri = Address(server, "server", BuildKind.IsDevelopment ? ["https", "http"] : ["https"], problems);
        Uri? relayUri = Address(relay, "relay", BuildKind.IsDevelopment ? ["wss", "ws"] : ["wss"], problems);

        if (serverUri is not null && serverUri.AbsolutePath != "/")
        {
            problems.Add("the server must be an origin (scheme, host and port), with no path");
        }

        if (!Guid.TryParseExact(tenant, "D", out Guid tenantId) || tenantId == Guid.Empty)
        {
            problems.Add("the tenant is not a UUID, written with hyphens and not all zeros");
        }

        var cleanPins = new List<string>();
        foreach (string? pin in pins ?? [])
        {
            string? canonical = CanonicalPin(pin);
            if (canonical is null)
            {
                problems.Add("a pin is not the canonical base64 of a SHA-256");
            }
            else if (!cleanPins.Contains(canonical, StringComparer.Ordinal))
            {
                cleanPins.Add(canonical);
            }
        }

        bool encrypted = serverUri?.Scheme == "https" || relayUri?.Scheme == "wss";
        if (encrypted && cleanPins.Count == 0)
        {
            problems.Add("there is no pin, and an unpinned encrypted connection is refused rather than allowed (NC-5)");
        }

        if (trustAnchor is not null)
        {
            if (!BuildKind.IsDevelopment)
            {
                problems.Add("a release build accepts no trust anchor: only a development build may trust the dev stack's own CA");
            }
            else if (!IsDrivePath(trustAnchor))
            {
                problems.Add("the trust anchor must be the absolute path of a certificate file on a drive of this computer");
            }
        }

        return problems.Count == 0
            ? new LaunchConfigurationResult(new LaunchConfiguration(serverUri!, relayUri!, tenantId, cleanPins.AsReadOnly(), trustAnchor), [])
            : new LaunchConfigurationResult(null, problems);
    }

    public bool Equals(LaunchConfiguration? other) =>
        other is not null
        && Server == other.Server
        && Relay == other.Relay
        && Tenant == other.Tenant
        && Pins.SequenceEqual(other.Pins)
        && TrustAnchor == other.TrustAnchor;

    public override int GetHashCode() => HashCode.Combine(Server, Relay, Tenant, Pins.Count, TrustAnchor);

    private static Uri? Address(string? value, string name, string[] schemes, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim() != value || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            problems.Add($"the {name} is not an absolute URL");
            return null;
        }

        if (!schemes.Contains(uri.Scheme, StringComparer.Ordinal))
        {
            problems.Add($"the {name} must use {string.Join(" or ", schemes.Select(s => s + "://"))}");
        }

        // An "@" anywhere, even with nothing before it, is a user part; Uri reports an empty one as none at all.
        if (value.Contains('@', StringComparison.Ordinal) || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            problems.Add($"the {name} may not carry a user name, password, query or fragment");
        }

        // A domain name in ASCII and nothing else: no IP address (Uri turns "1234" and "0x7f.1" into one), no trailing dot, no
        // character from another script that Windows' name lookup and the certificate check could read differently.
        if (uri.HostNameType != UriHostNameType.Dns || !string.Equals(uri.Host, uri.IdnHost, StringComparison.Ordinal) || uri.Host.EndsWith('.'))
        {
            problems.Add($"the {name} must name its host as a domain name in ASCII, with no trailing dot and no IP address");
        }

        if (uri.Port == 0)
        {
            problems.Add($"the {name} may not use port 0");
        }

        return new Uri(uri.AbsoluteUri);
    }

    // A full path on a drive of this computer (C:\ and the like); a network path is not one.
    private static bool IsDrivePath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':'
        && (path[2] == Path.DirectorySeparatorChar || path[2] == Path.AltDirectorySeparatorChar)
        && Path.IsPathFullyQualified(path);

    // The pin as base64 of exactly 32 bytes, in the one canonical spelling; anything else (whitespace, missing padding, URL-safe
    // characters, a different length) is refused rather than stored in a form that could never match.
    private static string? CanonicalPin(string? pin)
    {
        if (string.IsNullOrEmpty(pin))
        {
            return null;
        }

        Span<byte> buffer = stackalloc byte[48];
        if (!Convert.TryFromBase64String(pin, buffer, out int written) || written != 32)
        {
            return null;
        }

        string canonical = Convert.ToBase64String(buffer[..32]);
        return canonical == pin ? canonical : null;
    }
}

/// <summary>A configuration, or every reason there is none.</summary>
public sealed record LaunchConfigurationResult(LaunchConfiguration? Configuration, IReadOnlyList<string> Problems);
