using System.Net.Http;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC6) What a connection trusts (ADR-0079 decisions 2 and 3), over real connections to a server inside the test: the
/// handshake fetches nothing a certificate names, so a server whose issuer is only at an address in its certificate is refused and
/// that address is never reached; and revocation is not checked when a pin matches the server's own key, since rotating that pin is
/// the revocation, but is checked when only an authority's key matched, after the pin, refusing unless the server's certificate is
/// shown not revoked. A revocation list is published on the loopback, built from the loopback's own address.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ConnectionSecurityTests
{
    private static readonly string _tenant = Guid.NewGuid().ToString("D");

    public static void Run(Harness h)
    {
        string folder = Path.Combine(Path.GetTempPath(), "toesig-connection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            NothingFetched(h, folder);
#if TOESIG_DEVELOPMENT
            Revocation(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void NothingFetched(Harness h, string folder)
    {
        h.Section("the handshake fetches nothing a certificate names (W35-S2-AC6)");

        using var files = new TestFileServer();
        using var authority = new TestAuthority(intermediateAt: files.Address);
        files.Content = authority.Intermediate!.RawData;
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], BuildKind.IsDevelopment ? authority.WriteRoot(folder) : null);
        var security = new ConnectionSecurity(where);

        // The chain as the handshake builds it, with the handshake's own policy. A server inside the test cannot show this end to end:
        // Windows' own TLS server fetches what its certificate names and presents it, as a probe on this computer showed, so the
        // client would never need to fetch it. The policy is what the handshake applies.
        using var chain = new X509Chain { ChainPolicy = security.ClientOptions().CertificateChainPolicy! };
        bool built = chain.Build(authority.Server);
        h.Expect(!built && chain.ChainElements.Count == 1 && files.Asked == 0, "the handshake's chain for a certificate whose issuer is only at an address it names stops short, and that address is never fetched");
        h.Expect(!security.Accepts(authority.Server, chain, SslPolicyErrors.RemoteCertificateChainErrors) && files.Asked == 0, "the certificate is then refused, and judging it fetches nothing either");
    }

#if TOESIG_DEVELOPMENT
    private static void Revocation(Harness h, string folder)
    {
        h.Section("revocation: checked only when an authority's key matched, and refusing unless shown not revoked (W35-S2-AC6, development build)");

        using (var authority = new TestAuthority(revocationList: TestFileServer.Nowhere()))
        using (var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}")))
        {
            LaunchConfiguration ownKey = Configure([TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder));
            h.Expect(Reaches(ownKey, server, out _) && server.Requests.Count == 1, "pinned on the server's own key, the connection is made though its revocation service cannot be reached: rotating that pin is the revocation");
        }

        using (var files = new TestFileServer())
        using (var authority = new TestAuthority(revocationList: files.Address))
        using (var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}")))
        {
            files.Content = authority.RevocationList(serverRevoked: false);
            LaunchConfiguration ownKey = Configure([TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder));
            h.Expect(Reaches(ownKey, server, out _) && files.Asked == 0, "and the revocation list is not even asked for");

            LaunchConfiguration authorityKey = Configure([TestAuthority.PinOf(authority.Root)], authority.WriteRoot(folder));
            h.Expect(Reaches(authorityKey, server, out _) && files.Asked >= 1, "pinned on the authority's key, the list is asked for after the pin, and a certificate not on it is let through");
        }

        using (var files = new TestFileServer())
        using (var authority = new TestAuthority(revocationList: files.Address))
        using (var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}")))
        {
            files.Content = authority.RevocationList(serverRevoked: true);
            LaunchConfiguration authorityKey = Configure([TestAuthority.PinOf(authority.Root)], authority.WriteRoot(folder));
            h.Expect(!Reaches(authorityKey, server, out List<string> said) && server.Requests.Count == 0, "a certificate the authority has revoked is refused, and the server is sent nothing");
            h.Expect(said.Any(line => line.Contains("has been revoked", StringComparison.Ordinal)), "saying it was revoked");
        }

        using (var authority = new TestAuthority(revocationList: TestFileServer.Nowhere()))
        using (var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}")))
        {
            LaunchConfiguration authorityKey = Configure([TestAuthority.PinOf(authority.Root)], authority.WriteRoot(folder));
            h.Expect(!Reaches(authorityKey, server, out List<string> said) && server.Requests.Count == 0, "and when the authority's revocation service cannot be reached, the connection is refused too: unknown is not good enough");
            h.Expect(said.Any(line => line.Contains("could not be learnt", StringComparison.Ordinal)), "saying why");
        }
    }
#endif

    private static LaunchConfiguration Configure(IReadOnlyList<string> pins, string? anchor) =>
        LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant, [.. pins], anchor).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");

    // Whether a request through the agent's own handler reached the server and was answered.
    private static bool Reaches(LaunchConfiguration where, TestHttpsServer server, out List<string> said)
    {
        said = [];
        using var http = new HttpClient(AgentConnections.Handler(where, said.Add, server.Connect));
        try
        {
            using HttpResponseMessage answered = http.GetAsync(new Uri(where.Server, "check")).GetAwaiter().GetResult();
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }
}
