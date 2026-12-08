using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Core.Transport;

/// <summary>
/// The one handler every connection to the school's server and relay goes through (ADR-0079 decision 1): .NET's own, with the TLS
/// policy of <see cref="ConnectionSecurity"/>, no redirect followed, no cookie kept and the system's proxy used. The tests, and only
/// they, may give it their own way of opening the socket, to reach a server inside the test under the reserved name; nothing else
/// changes. A development build alone connects names under localhost to this computer's loopback, as RFC 6761 says they resolve and
/// Windows does not, so that it can reach the dev stack (ADR-0079 as amended on 2026-12-07); a release build never does.
/// </summary>
public static class AgentConnections
{
    /// <summary>How long opening a connection may take before it fails.</summary>
    public static readonly TimeSpan ConnectWait = TimeSpan.FromSeconds(15);

    public static SocketsHttpHandler Handler(LaunchConfiguration where, Action<string>? log = null) => Handler(where, log, connect: null);

    /// <summary>As <see cref="Handler(LaunchConfiguration, Action{string}?)"/>, the check's verdicts written to <paramref name="verdicts"/> (W35-S22-AC11).</summary>
    public static SocketsHttpHandler Handler(LaunchConfiguration where, Action<string>? log, HandshakeVerdicts verdicts) => Handler(where, log, connect: null, verdicts);

    internal static SocketsHttpHandler Handler(
        LaunchConfiguration where,
        Action<string>? log,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect,
        HandshakeVerdicts? verdicts = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = ConnectWait,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new ConnectionSecurity(where, log, verdicts).ClientOptions(),
        };

        // A test's own socket goes straight to the server inside the test: a proxy on the computer running the tests is not its way.
        if (connect is not null)
        {
            handler.ConnectCallback = connect;
            handler.UseProxy = false;
        }
        else if (BuildKind.IsDevelopment)
        {
            // The dev stack runs in Ubuntu under WSL and is published on Windows' own loopback, under names in localhost that Windows
            // does not resolve (W35-S2-AC5). Every other name is connected as .NET connects it, and goes to the system's proxy as before.
            handler.ConnectCallback = DevelopmentConnect;
            handler.Proxy = new LocalhostBypass(HttpClient.DefaultProxy);
        }

        return handler;
    }

    /// <summary>
    /// Whether a host is localhost or a name under it (RFC 6761 section 6.3), in any case: a name that only contains localhost, or
    /// ends in it with no dot before it, is not.
    /// </summary>
    internal static bool IsLocalhostName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (host.Length > ".localhost".Length && host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase));

    // A development build's way of opening a socket: a name under localhost goes to the IPv4 loopback, where the dev stack's edge is
    // published; every other name is resolved and connected as .NET's own connect does. The request keeps its name for TLS and the
    // Host header either way, so the pin, the trust anchor and the name check apply unchanged.
    private static async ValueTask<Stream> DevelopmentConnect(SocketsHttpConnectionContext context, CancellationToken cancel)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            DnsEndPoint target = context.DnsEndPoint;
            if (IsLocalhostName(target.Host))
            {
                await socket.ConnectAsync(IPAddress.Loopback, target.Port, cancel).ConfigureAwait(false);
            }
            else
            {
                await socket.ConnectAsync(target, cancel).ConfigureAwait(false);
            }

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>The system's proxy, asked about every name but those under localhost, which a proxy would resolve on its own side.</summary>
    internal sealed class LocalhostBypass(IWebProxy system) : IWebProxy
    {
        public ICredentials? Credentials
        {
            get => system.Credentials;
            set => system.Credentials = value;
        }

        public Uri? GetProxy(Uri destination) => IsBypassed(destination) ? null : system.GetProxy(destination);

        public bool IsBypassed(Uri host) => IsLocalhostName(host.Host) || system.IsBypassed(host);
    }
}
