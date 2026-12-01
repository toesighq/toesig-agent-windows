namespace Toesig.Agent.Core.Configuration;

/// <summary>
/// What the agent connects to, given to setup and kept per user: the server's HTTPS origin, the relay's WSS URL, the tenant and the
/// SPKI pins, and in a development build only a trust anchor for the dev stack's throwaway CA. No default exists anywhere in this
/// source: a school's real values never belong in a public repository.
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

    public Uri Server { get; }

    public Uri Relay { get; }

    public Guid Tenant { get; }

    public IReadOnlyList<string> Pins { get; }

    public string? TrustAnchor { get; }

    /// <summary>Validates the values and builds a configuration, or says every reason it cannot.</summary>
    public static LaunchConfigurationResult Create(string? server, string? relay, string? tenant, IReadOnlyList<string>? pins, string? trustAnchor)
    {
        var problems = new List<string>();
        Uri? serverUri = Address(server, "server", BuildKind.IsDevelopment ? ["https", "http"] : ["https"], problems);
        Uri? relayUri = Address(relay, "relay", BuildKind.IsDevelopment ? ["wss", "ws"] : ["wss"], problems);

        if (!Guid.TryParseExact(tenant, "D", out Guid tenantId))
        {
            problems.Add("the tenant is not a UUID");
        }

        var cleanPins = new List<string>();
        if (pins is null || pins.Count == 0)
        {
            problems.Add("there is no pin, and an unpinned connection is refused rather than allowed (NC-5)");
        }
        else
        {
            foreach (string pin in pins)
            {
                if (IsSha256Base64(pin))
                {
                    cleanPins.Add(pin);
                }
                else
                {
                    problems.Add("a pin is not the base64 of a SHA-256");
                }
            }
        }

        if (trustAnchor is not null && !BuildKind.IsDevelopment)
        {
            problems.Add("a release build accepts no trust anchor: only a development build may trust the dev stack's own CA");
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
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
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

        return uri;
    }

    private static bool IsSha256Base64(string pin)
    {
        Span<byte> buffer = stackalloc byte[48];
        return Convert.TryFromBase64String(pin, buffer, out int written) && written == 32;
    }
}

/// <summary>A configuration, or every reason there is none.</summary>
public sealed record LaunchConfigurationResult(LaunchConfiguration? Configuration, IReadOnlyList<string> Problems);
