using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC2) SPKI pinning, the unit half (NC-5): the pin is SHA-256 over the certificate's SubjectPublicKeyInfo, checked
/// against every certificate in the chain so an intermediate can be pinned, and an empty pin set refuses rather than allows. The
/// expected pins are computed here by a different route from the code under test (the certificate's DER walked with an ASN.1
/// reader), because a test that asked the code for its own expected value would pass on an implementation returning anything.
/// The live half (a wrong pin establishing no session against the dev stack's real chain) waits for the stack.
/// </summary>
internal static class SpkiPinTests
{
    public static void Run(Harness h)
    {
        h.Section("the pin of a certificate, computed two independent ways");

        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest("CN=Throwaway Test Root", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using X509Certificate2 ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var leafRequest = new CertificateRequest("CN=api.example.invalid", leafKey, HashAlgorithmName.SHA256);
        using X509Certificate2 leaf = leafRequest.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(12), [1, 2, 3, 4]);

        using var otherKey = RSA.Create(2048);
        using X509Certificate2 other = new CertificateRequest("CN=Someone Else", otherKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));

        string leafPin = IndependentPin(leaf);
        string caPin = IndependentPin(ca);
        h.Equal(SpkiPin.Of(leaf), leafPin, "the leaf's pin matches the one read from its DER");
        h.Equal(SpkiPin.Of(ca), caPin, "the root's pin matches the one read from its DER");
        h.Equal(SpkiPin.Of(other), IndependentPin(other), "an RSA certificate's pin matches too");
        h.Expect(leafPin != caPin, "different keys give different pins");

        h.Section("a chain is accepted only when one of its certificates carries a pin");

        X509Certificate2[] chain = [leaf, ca];
        h.Expect(SpkiPin.ChainMatches(chain, [leafPin]), "pinning the leaf accepts the chain");
        h.Expect(SpkiPin.ChainMatches(chain, [caPin]), "pinning the root (or an intermediate) accepts the chain");
        h.Expect(!SpkiPin.ChainMatches(chain, [IndependentPin(other)]), "a pin for another key refuses the chain");
        h.Expect(!SpkiPin.ChainMatches(chain, []), "an empty pin set refuses rather than allows");
        h.Expect(!SpkiPin.ChainMatches([], [leafPin]), "an empty chain is refused");
        h.Expect(!SpkiPin.ChainMatches([other], [leafPin, caPin]), "a chain made of another key is refused whatever the pins");
    }

    // The certificate's SubjectPublicKeyInfo, found by walking its DER: Certificate ::= SEQUENCE { tbsCertificate SEQUENCE {
    // [0] version OPTIONAL, serialNumber, signature, issuer, validity, subject, subjectPublicKeyInfo, ... }, ... }.
    private static string IndependentPin(X509Certificate2 certificate)
    {
        var reader = new AsnReader(certificate.RawData, AsnEncodingRules.DER);
        AsnReader tbs = reader.ReadSequence().ReadSequence();
        if (tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            _ = tbs.ReadEncodedValue();
        }

        for (int field = 0; field < 5; field++)
        {
            _ = tbs.ReadEncodedValue(); // serialNumber, signature, issuer, validity, subject
        }

        ReadOnlyMemory<byte> subjectPublicKeyInfo = tbs.ReadEncodedValue();
        return Convert.ToBase64String(SHA256.HashData(subjectPublicKeyInfo.Span));
    }
}
