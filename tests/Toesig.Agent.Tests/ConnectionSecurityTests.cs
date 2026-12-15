using System.Net.Http;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC6) What a connection trusts (ADR-0079 decisions 2 and 3). The handshake fetches nothing a certificate names: a chain
/// built by the handshake's own policy stops short of an issuer that only an address names and never fetches it, while the same chain
/// allowed to download does, and a real connection through the agent's own handler is shown handing over a chain built by that
/// policy. Revocation is not checked when a pin matches the server's own key, since rotating that pin is the revocation; when only an
/// authority's key matched, the server's certificate and every authority below the root are checked after the pin, and the connection
/// is refused unless each is shown not revoked. Revocation lists are published on the loopback, built from the loopback's own address.
/// Not shown: the check against the system's own roots, which a test cannot use without installing a root.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ConnectionSecurityTests
{
    private const string Revoked = "an authority revoked the server's certificate or one above it";
    private const string Unchecked = "could not be checked for revocation";
    private static readonly string _tenant = Guid.NewGuid().ToString("D");

    public static void Run(Harness h)
    {
        string folder = Path.Combine(Path.GetTempPath(), "toesig-connection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            NothingFetched(h, folder);
            Handshake(h, folder);
            PlainInvokers(h);
#if TOESIG_DEVELOPMENT
            Revocation(h, folder);
            Authorities(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // @ac(W44-S2-AC8) The independent review before the first release to a family (W35-S18-AC6, R1-1): setup handed its pinned handler to HttpClient, whose
    // SendAsync reads a whole answer into memory before it returns, so every size limit the clients apply as they read (the notice, the
    // logo, the redeemed credential) came after the whole body was already held. The running agent's clients were plain invokers already.
    private static void PlainInvokers(Harness h)
    {
        h.Section("every client over the pinned connection is a plain invoker, never HttpClient, which reads a whole answer before a limit could apply (W35-S18-AC6's review, R1-1)");

        string source = Path.Combine(Repository.Root(), "src");
        string[] files = [.. Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories).Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        string[] making = [.. files.Where(file => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), @"new\s+(System\.Net\.Http\.)?HttpClient\s*\(")).Select(file => Path.GetRelativePath(source, file))];
        h.Expect(files.Length > 50, $"the agent's source is read ({files.Length} files)");
        h.Expect(making.Length == 0, making.Length == 0 ? "no production code makes an HttpClient" : "an HttpClient is made in: " + string.Join(", ", making));
        h.Expect(System.Text.RegularExpressions.Regex.IsMatch("using var http = new HttpClient(handler);", @"new\s+(System\.Net\.Http\.)?HttpClient\s*\("), "and the check finds one written as setup wrote it (its positive control)");
    }

    private static void NothingFetched(Harness h, string folder)
    {
        h.Section("the handshake fetches nothing a certificate names (W35-S2-AC6)");

        using var files = new TestFileServer { ContentType = "application/pkix-cert" };
        using var authority = new TestAuthority(intermediateAt: files.Address);
        files.Content = authority.Intermediate!.RawData;
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], BuildKind.IsDevelopment ? authority.WriteRoot(folder) : null);
        var security = new ConnectionSecurity(where);

        // The chain as the handshake builds it, with the handshake's own policy. A server inside the test cannot show this end to end:
        // Windows' own TLS server fetches what its certificate names and presents it, as a probe on this computer showed.
        using var chain = new X509Chain { ChainPolicy = security.ClientOptions().CertificateChainPolicy! };
        bool built = chain.Build(authority.Server);
        bool stopped = !built && chain.ChainElements.Count == 1 && files.Asked == 0;
        h.Expect(stopped, $"the handshake's chain for a certificate whose issuer is only at an address it names stops short, and that address is never fetched{(stopped ? "" : $" (built {built}, {chain.ChainElements.Count} certificates, fetched {files.Asked} times: {string.Join(", ", chain.ChainStatus.Select(status => status.Status))})")}");
        h.Expect(!security.Accepts(authority.Server, chain, SslPolicyErrors.RemoteCertificateChainErrors) && files.Asked == 0, "the certificate is then refused, and judging it fetches nothing either");

        // The control: the same certificate, allowed to download, is completed from that address, so only the policy kept it unfetched.
        using var control = new X509Chain();
        control.ChainPolicy.DisableCertificateDownloads = false;
        control.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        control.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        control.ChainPolicy.CustomTrustStore.Add(authority.Root);
        h.Expect(control.Build(authority.Server) && files.Asked >= 1, "while a chain allowed to download fetches the issuer from that address and is completed by it");
    }

    private static void Handshake(Harness h, string folder)
    {
        h.Section("the agent's own handler applies that policy on a real connection");

        using var authority = new TestAuthority();
        using var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}"));
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], BuildKind.IsDevelopment ? authority.WriteRoot(folder) : null);
        h.Expect(new ConnectionSecurity(where).ClientOptions().EnabledSslProtocols == (SslProtocols.Tls12 | SslProtocols.Tls13), "only TLS 1.2 and 1.3 are offered");

        // The handler as the agent makes it, its certificate callback wrapped to note the chain it is handed before the agent judges it.
        SocketsHttpHandler handler = AgentConnections.Handler(where, null, server.Connect);
        RemoteCertificateValidationCallback judge = handler.SslOptions.RemoteCertificateValidationCallback!;
        bool called = false, downloadsOff = false, revocationOff = false;
        handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
        {
            called = true;
            downloadsOff = chain?.ChainPolicy.DisableCertificateDownloads == true;
            revocationOff = chain?.ChainPolicy.RevocationMode == X509RevocationMode.NoCheck;
            return judge(sender, certificate, chain, errors);
        };

        using (var http = new HttpClient(handler))
        {
            try
            {
                using HttpResponseMessage answered = http.GetAsync(new Uri(where.Server, "check")).GetAwaiter().GetResult();
            }
            catch (HttpRequestException)
            {
                // A release build refuses the test's root; the chain it was handed is what this checks.
            }
        }

        h.Expect(called && downloadsOff && revocationOff, "the chain a real handshake hands over was built with downloads and revocation off");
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
            h.Expect(said.Any(line => line.Contains(Revoked, StringComparison.Ordinal)) && !said.Any(line => line.Contains(Unchecked, StringComparison.Ordinal)), "saying it was revoked");
        }

        using (var authority = new TestAuthority(revocationList: TestFileServer.Nowhere()))
        using (var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}")))
        {
            LaunchConfiguration authorityKey = Configure([TestAuthority.PinOf(authority.Root)], authority.WriteRoot(folder));
            h.Expect(!Reaches(authorityKey, server, out List<string> said) && server.Requests.Count == 0, "and when the authority's revocation service cannot be reached, the connection is refused too: unknown is not good enough");
            h.Expect(said.Any(line => line.Contains(Unchecked, StringComparison.Ordinal)) && !said.Any(line => line.Contains(Revoked, StringComparison.Ordinal)), "saying why");
        }

        using (var authority = new TestAuthority())
        using (var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}")))
        {
            LaunchConfiguration authorityKey = Configure([TestAuthority.PinOf(authority.Root)], authority.WriteRoot(folder));
            h.Expect(!Reaches(authorityKey, server, out List<string> said) && server.Requests.Count == 0 && said.Any(line => line.Contains(Unchecked, StringComparison.Ordinal)), "a certificate that names no revocation service cannot be shown not revoked, so a pin on an authority's key refuses it");
        }

        using (var files = new TestFileServer())
        using (var authority = new TestAuthority(revocationList: files.Address))
        using (var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}")))
        {
            files.Content = authority.RevocationList(serverRevoked: false, expired: true);
            LaunchConfiguration authorityKey = Configure([TestAuthority.PinOf(authority.Root)], authority.WriteRoot(folder));
            h.Expect(!Reaches(authorityKey, server, out _) && server.Requests.Count == 0, "and a revocation list past its next update is no answer either");
        }
    }

    private static void Authorities(Harness h, string folder)
    {
        h.Section("every authority below a pinned root is checked too (W35-S2-AC6, development build)");

        using var leaves = new TestFileServer();
        using var middles = new TestFileServer();
        using var authority = new TestAuthority(revocationList: leaves.Address, presentedIntermediate: middles.Address);
        using var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}"), authority.Presented);
        leaves.Content = authority.RevocationList(serverRevoked: false);
        LaunchConfiguration rootKey = Configure([TestAuthority.PinOf(authority.Root)], authority.WriteRoot(folder));

        middles.Content = authority.RootRevocationList(intermediateRevoked: false);
        h.Expect(Reaches(rootKey, server, out _) && leaves.Asked >= 1 && middles.Asked >= 1, "pinned on the root, the server's certificate and the intermediate above it are each shown not revoked, by their own authority's list");

        using var revokedLeaves = new TestFileServer();
        using var revokedMiddles = new TestFileServer();
        using var revokedAuthority = new TestAuthority(revocationList: revokedLeaves.Address, presentedIntermediate: revokedMiddles.Address);
        using var revokedServer = new TestHttpsServer(revokedAuthority.Server, _ => new ServedAnswer(200, "{}"), revokedAuthority.Presented);
        revokedLeaves.Content = revokedAuthority.RevocationList(serverRevoked: false);
        revokedMiddles.Content = revokedAuthority.RootRevocationList(intermediateRevoked: true);
        LaunchConfiguration revokedRoot = Configure([TestAuthority.PinOf(revokedAuthority.Root)], revokedAuthority.WriteRoot(folder));
        h.Expect(!Reaches(revokedRoot, revokedServer, out List<string> said) && revokedServer.Requests.Count == 0 && said.Any(line => line.Contains(Revoked, StringComparison.Ordinal)), "an intermediate its root revoked cannot vouch for a server, though the server's own certificate is on no list");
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
