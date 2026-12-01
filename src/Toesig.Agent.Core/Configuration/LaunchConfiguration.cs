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

        if (!Guid.TryParseExact(tenant, "D", out Guid tenantId))
        {
            problems.Add("the tenant is not a UUID");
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
            else if (!Path.IsPathFullyQualified(trustAnchor))
            {
                problems.Add("the trust anchor must be the absolute path of a certificate file");
            }
        }

        return problems.Count == 0
            ? new LaunchConfigurationResult(new LaunchConfiguration(serverUri!, relayUri!, tenantId, cleanPins, trustAnchor), [])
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

        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            problems.Add($"the {name} may not carry a user name, password, query or fragment");
        }

        return new Uri(uri.AbsoluteUri);
    }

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
