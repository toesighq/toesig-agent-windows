using System.Net;
using System.Net.Http;
using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Core.Transport;

/// <summary>
/// The one handler every connection to the school's server and relay goes through (ADR-0079 decision 1): .NET's own, with the TLS
/// policy of <see cref="ConnectionSecurity"/>, no redirect followed, no cookie kept and the system's proxy used. A test may give it its
/// own way of opening the socket, to reach a server inside the test under the reserved name; nothing else changes.
/// </summary>
public static class AgentConnections
{
    /// <summary>How long opening a connection may take before it fails.</summary>
    public static readonly TimeSpan ConnectWait = TimeSpan.FromSeconds(15);

    public static SocketsHttpHandler Handler(
        LaunchConfiguration where,
        Action<string>? log = null,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = ConnectWait,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new ConnectionSecurity(where, log).ClientOptions(),
        };

        if (connect is not null)
        {
            handler.ConnectCallback = connect;
        }

        return handler;
    }
}
