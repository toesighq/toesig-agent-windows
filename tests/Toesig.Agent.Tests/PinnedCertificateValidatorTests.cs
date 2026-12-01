using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC2) The TLS decision, the unit half (NC-5): a pin counts only against a chain the platform built from the server's
/// own certificate, after the platform's validation passed, so an attacker who appends the real, public intermediate to their own
/// chain is refused; a release build never takes a trust anchor; a development build checks its anchor alone and still demands the
/// right name. The certificates are generated here; the live half (a wrong pin establishing no session against the dev stack's real
/// chain) waits for the stack.
/// </summary>
internal static class PinnedCertificateValidatorTests
{
    public static void Run(Harness h)
    {
        using var realRootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 realRoot = Authority("CN=Throwaway Real Root", realRootKey);
        using var realIntermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 realIntermediate = Issued("CN=Throwaway Real Intermediate", realIntermediateKey, realRoot, authority: true);
        using var realLeafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 realLeaf = Issued("CN=api.example.invalid", realLeafKey, realIntermediate, authority: false);

        using var attackerRootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 attackerRoot = Authority("CN=Attacker Root", attackerRootKey);
        using var attackerLeafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 attackerLeaf = Issued("CN=api.example.invalid", attackerLeafKey, attackerRoot, authority: false);

        // An attacker's intermediate that copies the real one's name, so only its key tells them apart.
        using var lookalikeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 lookalike = Issued("CN=Throwaway Real Intermediate", lookalikeKey, attackerRoot, authority: true);
        using var lookalikeLeafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 lookalikeLeaf = Issued("CN=api.example.invalid", lookalikeLeafKey, lookalike, authority: false);

        string intermediatePin = SpkiPin.Of(realIntermediate);
        string leafPin = SpkiPin.Of(realLeaf);

        h.Section("a release connection: the platform's validation, then a pin on the chain it built");

        using X509Chain realChain = Validated(realLeaf, realRoot, realIntermediate);
        h.Expect(PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.None, [intermediatePin], null), "a validated chain carrying the pinned intermediate is accepted");
        h.Expect(PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.None, [leafPin], null), "and one carrying the pinned leaf");
        h.Expect(!PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.RemoteCertificateChainErrors, [intermediatePin], null), "a chain the platform did not validate is refused whatever the pins");
        h.Expect(!PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.RemoteCertificateNameMismatch, [leafPin], null), "a certificate for another name is refused whatever the pins");
        h.Expect(!PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.None, [SpkiPin.Of(attackerRoot)], null), "a validated chain without a pinned key is refused");
        h.Expect(!PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.None, [], null), "an empty pin set refuses");
        h.Expect(!PinnedCertificateValidator.Validate(null, realChain, SslPolicyErrors.None, [leafPin], null), "no certificate at all is refused");
        h.Expect(!PinnedCertificateValidator.Validate(realLeaf, null, SslPolicyErrors.None, [leafPin], null), "no chain at all is refused");

        // The attack: the attacker's leaf, under a root the attacker has installed on this computer (so Windows calls it valid),
        // presented together with the real intermediate, which is public. The chain the platform builds from the attacker's leaf
        // runs to the attacker's root; the real intermediate never signed anything in it, so it is not in that chain.
        using X509Chain appended = Validated(attackerLeaf, attackerRoot, realIntermediate);
        h.Expect(!Holds(appended, realIntermediate), "the chain built from the attacker's leaf does not contain the appended intermediate");
        h.Expect(!PinnedCertificateValidator.Validate(attackerLeaf, appended, SslPolicyErrors.None, [intermediatePin], null), "so an attacker's chain with the real intermediate appended is refused, though Windows trusts the attacker's root");

        using X509Chain lookalikeChain = Validated(lookalikeLeaf, attackerRoot, lookalike, realIntermediate);
        h.Expect(Holds(lookalikeChain, lookalike) && !Holds(lookalikeChain, realIntermediate), "an intermediate copying the real one's name is told apart by its key");
        h.Expect(!PinnedCertificateValidator.Validate(lookalikeLeaf, lookalikeChain, SslPolicyErrors.None, [intermediatePin], null), "so a lookalike intermediate with the real one appended is refused too");
        h.Expect(!PinnedCertificateValidator.Validate(attackerLeaf, realChain, SslPolicyErrors.None, [intermediatePin], null), "and a validated chain whose first element is not the certificate being judged is refused");

        h.Section("a trust anchor: never in a release build; alone, and with the right name, in a development one");

        // What the platform hands the callback when it could not validate: its own attempt over what the server presented.
        using X509Chain presented = Presented(realLeaf, realIntermediate);
        using X509Chain attackerPresented = Presented(attackerLeaf, realIntermediate);

        // The same attempt with the platform's extra store emptied afterwards, so the intermediate is only in the chain it built.
        using X509Chain builtOnly = Presented(realLeaf, realIntermediate);
        builtOnly.ChainPolicy.ExtraStore.Clear();

        var anchor = new X509Certificate2Collection { realRoot };
        const SslPolicyErrors ChainErrors = SslPolicyErrors.RemoteCertificateChainErrors;
        bool anchored = PinnedCertificateValidator.Validate(realLeaf, presented, ChainErrors, [intermediatePin], anchor);
        bool anchoredFromBuilt = PinnedCertificateValidator.Validate(realLeaf, builtOnly, ChainErrors, [intermediatePin], anchor);
        bool anchoredValid = PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.None, [intermediatePin], anchor);
        bool wrongName = PinnedCertificateValidator.Validate(realLeaf, presented, ChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, [intermediatePin], anchor);
        bool otherAnchor = PinnedCertificateValidator.Validate(realLeaf, presented, ChainErrors, [intermediatePin], [attackerRoot]);
        bool attackerAnchored = PinnedCertificateValidator.Validate(attackerLeaf, attackerPresented, ChainErrors, [intermediatePin], [attackerRoot]);

        // The attacker's leaf judged with the real chain beside it: a pin found in that chain must not count for the anchored path,
        // which pins only the chain it built to its anchor.
        bool attackerBesideReal = PinnedCertificateValidator.Validate(attackerLeaf, realChain, ChainErrors, [intermediatePin], [attackerRoot]);
        h.Expect(!PinnedCertificateValidator.Validate(realLeaf, realChain, SslPolicyErrors.None, [intermediatePin], []), "an anchor configured but yielding no certificate refuses, never falling back to the system's roots");
#if TOESIG_DEVELOPMENT
        h.Expect(anchored, "a development build accepts the dev stack's chain against its anchor, the presented intermediate used");
        h.Expect(anchoredFromBuilt, "and finds the intermediate in the chain the platform built when its extra store does not hold it");
        h.Expect(anchoredValid, "and a chain the platform validated, checked again against the anchor alone");
        h.Expect(!wrongName, "but never excuses a wrong name");
        h.Expect(!otherAnchor, "and refuses a chain that does not run to its anchor");
        h.Expect(!attackerAnchored, "and still demands a pin on the anchored chain, the appended intermediate not counting");
        h.Expect(!attackerBesideReal, "and a pin in the chain passed beside the certificate does not count, only one in the chain built to the anchor");
#else
        h.Expect(!anchored && !anchoredFromBuilt && !wrongName && !otherAnchor && !attackerAnchored && !attackerBesideReal, "a release build refuses any trust anchor, whatever else is true");
        h.Expect(!anchoredValid, "even beside a chain Windows validated with a pinned certificate: the anchor refuses, it is not ignored");
#endif
    }

    private static X509Certificate2 Authority(string subject, ECDsa key)
    {
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(1));
    }

    // Each certificate's window sits a minute inside its issuer's, so the dates nest however long the generation takes.
    private static X509Certificate2 Issued(string subject, ECDsa key, X509Certificate2 issuer, bool authority)
    {
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
        if (authority)
        {
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        }

        X509SubjectKeyIdentifierExtension issuerKeyId = issuer.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Single();
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(issuerKeyId));

        var notBefore = new DateTimeOffset(issuer.NotBefore).AddMinutes(1);
        var notAfter = new DateTimeOffset(issuer.NotAfter).AddMinutes(-1);
        using X509Certificate2 issued = request.Create(issuer, notBefore, notAfter, RandomNumberGenerator.GetBytes(8));
        return issued.CopyWithPrivateKey(key);
    }

    // The chain the platform builds once the server presented `extra` beside its certificate, with `root` trusted, so the test
    // needs no root installed on this computer. Nothing is downloaded, so a runner with a network behaves as one without.
    private static X509Chain Validated(X509Certificate2 leaf, X509Certificate2 root, params X509Certificate2[] extra)
    {
        var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.ExtraStore.AddRange(extra);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        _ = chain.Build(leaf);
        return chain;
    }

    private static X509Chain Presented(X509Certificate2 leaf, params X509Certificate2[] extra)
    {
        var chain = new X509Chain();
        chain.ChainPolicy.ExtraStore.AddRange(extra);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        _ = chain.Build(leaf);
        return chain;
    }

    private static bool Holds(X509Chain chain, X509Certificate2 certificate) =>
        chain.ChainElements.Any(element => element.Certificate.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span));
}
