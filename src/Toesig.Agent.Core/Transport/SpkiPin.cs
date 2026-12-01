using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Toesig.Agent.Core.Transport;

/// <summary>
/// SPKI pinning (NC-5): a pin is the base64 of SHA-256 over a certificate's SubjectPublicKeyInfo, so it survives a renewal that
/// keeps the key. An empty pin set matches no certificate, so it refuses rather than allows. The chain check is internal: on its
/// own it must never decide a connection, because it trusts whatever certificates it is handed; <see cref="PinnedCertificateValidator"/>
/// hands it only a chain the platform built and validated.
/// </summary>
public static class SpkiPin
{
    public static string Of(X509Certificate2 certificate) =>
        Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    internal static bool ChainMatches(IEnumerable<X509Certificate2> chain, IReadOnlyCollection<string> pins) =>
        chain.Any(certificate => pins.Contains(Of(certificate), StringComparer.Ordinal));
}
