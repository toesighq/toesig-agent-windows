using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Toesig.Agent.Core.Transport;

/// <summary>
/// The one decision the TLS callback makes (NC-5, ADR-0076). The pins are checked only against a chain the platform built and
/// validated from the server's own certificate, never against the certificates the server presented: an attacker can append the
/// real, public intermediate to a chain whose leaf they control, and a check over the presented set would accept it.
/// <list type="bullet">
/// <item>Release: Windows' own validation must have passed (name, dates, signatures, a trusted root), the chain's first element must be the
/// certificate being judged, and then a pin must match a certificate of that chain. A locally installed root can make the first
/// true; it cannot make the last, unless whoever installed it also wrote the pin.</item>
/// <item>Development, with the dev stack's trust anchor: the chain is built again against that anchor alone, the system store
/// ignored (a store the student administers is exactly what cannot be trusted) and nothing downloaded, the name must still match,
/// and a pin must match a certificate of that chain. A release build never takes this path: it refuses any anchor.</item>
/// </list>
/// <paramref name="trustAnchors"/> is null when no anchor is configured. An empty set means one was configured and yielded no
/// certificate, and refuses: it is never read as "no anchor", which would fall back to the system's roots.
/// </summary>
public static class PinnedCertificateValidator
{
    public static bool Validate(
        X509Certificate2? certificate,
        X509Chain? chain,
        SslPolicyErrors errors,
        IReadOnlyCollection<string> pins,
        X509Certificate2Collection? trustAnchors) => Judge(certificate, chain, errors, pins, trustAnchors) == CertificateRefusal.None;

    /// <summary>
    /// The same decision, saying why a certificate is refused: a chain that did not validate, or one that did with no pinned key on it
    /// (W35-S22-AC11). Nothing is accepted here that <see cref="Validate"/> refuses, or refused that it accepts: the reason only chooses
    /// which sentence a parent reads.
    /// </summary>
    public static CertificateRefusal Judge(
        X509Certificate2? certificate,
        X509Chain? chain,
        SslPolicyErrors errors,
        IReadOnlyCollection<string> pins,
        X509Certificate2Collection? trustAnchors)
    {
        ArgumentNullException.ThrowIfNull(pins);
        if (certificate is null)
        {
            return CertificateRefusal.NotTrusted;
        }

        if (trustAnchors is null)
        {
            bool validated = errors == SslPolicyErrors.None
                && chain is not null
                && chain.ChainElements.Count > 0
                && SameCertificate(chain.ChainElements[0].Certificate, certificate);
            if (!validated)
            {
                return CertificateRefusal.NotTrusted;
            }

            return pins.Count > 0 && SpkiPin.ChainMatches(Certificates(chain!), pins) ? CertificateRefusal.None : CertificateRefusal.NotPinned;
        }

        if (!BuildKind.IsDevelopment || trustAnchors.Count == 0)
        {
            return CertificateRefusal.NotTrusted;
        }

        // Only the chain error is the anchor's to settle; a wrong name or no certificate at all is never excused.
        if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
        {
            return CertificateRefusal.NotTrusted;
        }

        using var anchored = new X509Chain();
        anchored.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        anchored.ChainPolicy.CustomTrustStore.AddRange(trustAnchors);
        anchored.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        anchored.ChainPolicy.DisableCertificateDownloads = true;
        if (chain is not null)
        {
            // What the server presented, as candidate intermediates only: trust still has to end at the anchor, and the pins are
            // checked on the path built to it, so a certificate appended to the presented set and not on that path never counts.
            // Both the platform's extra store and the chain it built, since either may be where an intermediate ended up.
            anchored.ChainPolicy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore);
            anchored.ChainPolicy.ExtraStore.AddRange(Certificates(chain).ToArray());
        }

        if (!anchored.Build(certificate))
        {
            return CertificateRefusal.NotTrusted;
        }

        return pins.Count > 0 && SpkiPin.ChainMatches(Certificates(anchored), pins) ? CertificateRefusal.None : CertificateRefusal.NotPinned;
    }

    private static bool SameCertificate(X509Certificate2 left, X509Certificate2 right) =>
        left.RawDataMemory.Span.SequenceEqual(right.RawDataMemory.Span);

    private static IEnumerable<X509Certificate2> Certificates(X509Chain chain) =>
        chain.ChainElements.Select(element => element.Certificate);
}
