using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Toesig.Agent.Core.Transport;

/// <summary>
/// The one decision the TLS callback makes (NC-5, ADR-0076). The pins are checked only against a chain the platform built and
/// validated from the server's own certificate, never against the certificates the server presented: an attacker can append the
/// real, public intermediate to a chain whose leaf they control, and a check over the presented set would accept it.
/// <list type="bullet">
/// <item>Release: Windows' own validation must have passed (name, dates, signatures, a trusted root), and then a pin must match a
/// certificate of the chain it built. A locally installed root can make the first true; it cannot make the second.</item>
/// <item>Development, with the dev stack's trust anchor: the chain is built again against that anchor alone, the system store
/// ignored (a store the student administers is exactly what cannot be trusted), the name must still match, and a pin must match a
/// certificate of that chain. A release build never takes this path: it refuses any anchor.</item>
/// </list>
/// </summary>
public static class PinnedCertificateValidator
{
    public static bool Validate(
        X509Certificate2? certificate,
        X509Chain? chain,
        SslPolicyErrors errors,
        IReadOnlyCollection<string> pins,
        X509Certificate2Collection? trustAnchors)
    {
        if (certificate is null || pins.Count == 0)
        {
            return false;
        }

        if (trustAnchors is null || trustAnchors.Count == 0)
        {
            return errors == SslPolicyErrors.None && chain is not null && SpkiPin.ChainMatches(Certificates(chain), pins);
        }

        if (!BuildKind.IsDevelopment)
        {
            return false;
        }

        // Only the chain error is the anchor's to settle; a wrong name or no certificate at all is never excused.
        if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
        {
            return false;
        }

        using var anchored = new X509Chain();
        anchored.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        anchored.ChainPolicy.CustomTrustStore.AddRange(trustAnchors);
        anchored.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            // What the server presented, as candidate intermediates only: trust still has to end at the anchor, and the pins are
            // checked on the path built to it, so a certificate appended to the presented set and not on that path never counts.
            anchored.ChainPolicy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore);
            anchored.ChainPolicy.ExtraStore.AddRange(Certificates(chain).ToArray());
        }

        return anchored.Build(certificate) && SpkiPin.ChainMatches(Certificates(anchored), pins);
    }

    private static IEnumerable<X509Certificate2> Certificates(X509Chain chain) =>
        chain.ChainElements.Select(element => element.Certificate);
}
