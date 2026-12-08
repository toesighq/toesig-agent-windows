using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Core.Transport;

/// <summary>
/// What every connection the agent makes trusts (ADR-0079 decisions 2 and 3). The handshake's chain is built with nothing downloaded
/// and no revocation checked, so a certificate the server presents can make the agent fetch nothing, and the certificate is judged by
/// <see cref="PinnedCertificateValidator"/> alone (ADR-0076 decision 4). When a pin matches the server's own certificate, that is the
/// whole decision: the school controls that key, and rotating the pin is the revocation. When only an authority's key matched, the
/// server's certificate and every authority below the root are then checked for revocation, online, on a chain that must still hold
/// a pinned key, and refused unless each is shown not revoked: revoked and unknown both refuse, and a certificate that names no
/// revocation service is unknown. TLS 1.2 and 1.3 only.
/// </summary>
public sealed class ConnectionSecurity
{
    // How long a revocation check may wait on the authority's service before its answer counts as unknown, and so refuses.
    private static readonly TimeSpan _revocationWait = TimeSpan.FromSeconds(15);

    private readonly IReadOnlyCollection<string> _pins;
    private readonly X509Certificate2Collection? _anchors;
    private readonly Action<string>? _log;
    private readonly HandshakeVerdicts? _verdicts;

    /// <summary>The policy for <paramref name="where"/>; each verdict written to <paramref name="verdicts"/>, when given, so a refusal can be told apart.</summary>
    public ConnectionSecurity(LaunchConfiguration where, Action<string>? log = null, HandshakeVerdicts? verdicts = null)
    {
        ArgumentNullException.ThrowIfNull(where);
        _pins = where.Pins;
        _anchors = where.TrustAnchor is { } path ? Anchors(path, log) : null;
        _log = log;
        _verdicts = verdicts;
    }

    /// <summary>The handshake's options: nothing downloaded, no revocation, and the certificate judged here. The host is the caller's.</summary>
    public SslClientAuthenticationOptions ClientOptions() => new()
    {
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        CertificateChainPolicy = new X509ChainPolicy
        {
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck,
        },
        RemoteCertificateValidationCallback = (_, certificate, chain, errors) => Accepts(certificate as X509Certificate2, chain, errors),
    };

    /// <summary>Whether the server's certificate is the pinned server's, shown not revoked where an authority's key is what matched.</summary>
    public bool Accepts(X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        CertificateRefusal refusal = PinnedCertificateValidator.Judge(certificate, chain, errors, _pins, _anchors);
        if (refusal != CertificateRefusal.None)
        {
            _verdicts?.Record(refusal);
            _log?.Invoke(refusal == CertificateRefusal.NotPinned
                ? "the server's certificate is valid and not the pinned one, so the connection was refused"
                : "the server's certificate did not validate, so the connection was refused");
            return false;
        }

        // The server's own key: the school controls it, and rotating its pin is the revocation.
        if (_pins.Contains(SpkiPin.Of(certificate!), StringComparer.Ordinal))
        {
            _verdicts?.Record(CertificateRefusal.None);
            return true;
        }

        bool shown = NotRevoked(certificate!, chain);
        _verdicts?.Record(shown ? CertificateRefusal.None : CertificateRefusal.NotShownUnrevoked);
        return shown;
    }

    // Only now, with the pin matched, is anything fetched: the revocation list or answer at the address the pinned authority wrote
    // into the server's certificate.
    private bool NotRevoked(X509Certificate2 server, X509Chain? presented)
    {
        using var check = new X509Chain();
        check.ChainPolicy.RevocationMode = X509RevocationMode.Online;
        // Every certificate but the root: an authority below a pinned root that was itself revoked cannot vouch for the server.
        check.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        check.ChainPolicy.UrlRetrievalTimeout = _revocationWait;
        if (_anchors is not null)
        {
            check.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            check.ChainPolicy.CustomTrustStore.AddRange(_anchors);
        }

        if (presented is not null)
        {
            check.ChainPolicy.ExtraStore.AddRange(presented.ChainPolicy.ExtraStore);
            check.ChainPolicy.ExtraStore.AddRange(presented.ChainElements.Select(element => element.Certificate).ToArray());
        }

        bool built = check.Build(server);
        if (check.ChainElements.Count == 0)
        {
            _log?.Invoke("the server's certificate could not be checked for revocation, and a pin on an authority's key needs it, so the connection was refused");
            return false;
        }

        X509ChainStatusFlags found = check.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, status) => all | status.Status);
        if ((found & X509ChainStatusFlags.Revoked) != 0)
        {
            _log?.Invoke("an authority revoked the server's certificate or one above it, so the connection was refused");
            return false;
        }

        if ((found & (X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)) != 0 || !built)
        {
            _log?.Invoke("the server's certificate could not be checked for revocation, and a pin on an authority's key needs it, so the connection was refused");
            return false;
        }

        // The chain the answer came on must still hold a pinned key, so it is the pinned authority's answer and not another issuer's.
        if (!SpkiPin.ChainMatches(check.ChainElements.Select(element => element.Certificate), _pins))
        {
            _log?.Invoke("the server's certificate was checked for revocation on a chain without the pinned key, so the connection was refused");
            return false;
        }

        return true;
    }

    // The development build's trust anchor (ADR-0076): certificates from the file, PEM or DER. One that yields none gives an empty
    // set, which refuses every connection rather than falling back to the system's roots.
    private static X509Certificate2Collection Anchors(string path, Action<string>? log)
    {
        var anchors = new X509Certificate2Collection();
        try
        {
            anchors.ImportFromPemFile(path);
            if (anchors.Count == 0)
            {
                anchors.Add(X509CertificateLoader.LoadCertificateFromFile(path));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            log?.Invoke($"the trust anchor could not be read ({error.GetType().Name}), so no connection is trusted");
            anchors.Clear();
        }

        return anchors;
    }
}
