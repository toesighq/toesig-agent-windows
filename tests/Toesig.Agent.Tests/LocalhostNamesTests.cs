using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC5) How a development build reaches the dev stack, which runs in Ubuntu under WSL and is published on Windows' own
/// loopback by WSL's forwarding (ADR-0079 as amended on 2026-12-07). Windows resolves no name under localhost, though RFC 6761 says
/// every such name is the loopback, so a development build connects those names to this computer's IPv4 loopback itself, past any
/// system proxy, and connects every other name as .NET does. A release build does neither: its handler has no way of its own to
/// open a socket and uses the system's proxy as it is. The dev stack's own CA is trusted through the development build's trust
/// anchor (ADR-0076), as the test's root is here.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class LocalhostNamesTests
{
    private const string Name = "check.toesig.localhost";
    private static readonly string _tenant = Guid.NewGuid().ToString("D");

    public static void Run(Harness h)
    {
        h.Section("names under localhost (W35-S2-AC5)");
        h.Expect(
            AgentConnections.IsLocalhostName("localhost") && AgentConnections.IsLocalhostName(Name) && AgentConnections.IsLocalhostName("API.TOESIG.LOCALHOST"),
            "localhost and every name under it are names under localhost, in any case");
        h.Expect(
            !AgentConnections.IsLocalhostName("localhost.example.invalid") && !AgentConnections.IsLocalhostName("evil-localhost")
            && !AgentConnections.IsLocalhostName("notlocalhost") && !AgentConnections.IsLocalhostName("") && !AgentConnections.IsLocalhostName(".localhost"),
            "a name that only contains localhost, ends in it with no dot before it, or has nothing before the dot is not");

        // The bypass on its own, over a proxy the test names, so it is seen deciding on a computer whose own settings name no proxy and
        // would call every address bypassed anyway.
        var system = new WebProxy(new Uri("http" + "://" + "proxy.example.invalid:3128"), BypassOnLocal: false);
        var bypass = new AgentConnections.LocalhostBypass(system);
        var local = new Uri("https" + "://" + Name + ":8443/check");
        var other = new Uri("https" + "://" + TestAuthority.Host + "/check");
        h.Expect(bypass.IsBypassed(local) && bypass.GetProxy(local) is null, "a name under localhost is never given to the proxy");
        h.Expect(!bypass.IsBypassed(other) && Equals(bypass.GetProxy(other), system.GetProxy(other)), "while every other name is, as the proxy itself would decide");

#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-localhost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Development(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#else
        Release(h);
#endif
    }

#if TOESIG_DEVELOPMENT
    private static void Development(Harness h, string folder)
    {
        h.Section("a development build reaches a name under localhost on this computer's loopback (W35-S2-AC5)");

        using var authority = new TestAuthority(serverName: Name);
        using var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(200, "{}"));
        LaunchConfiguration where = Configure(Name, server.Port, TestAuthority.PinOf(authority.Server), authority.WriteRoot(folder));

        // The handler as the agent makes it, with no socket of the test's: the request names the dev stack's kind of name and the port
        // the server inside the test listens on, on the loopback.
        SocketsHttpHandler handler = AgentConnections.Handler(where);
        h.Expect(handler.ConnectCallback is not null, "a development build's handler opens its own sockets");
        bool answered = Get(handler, new Uri(where.Server, "check"));
        IReadOnlyList<ServedRequest> served = server.Requests;
        h.Expect(
            answered && served.Count == 1 && served[0].Headers.TryGetValue("Host", out string? host) && host == $"{Name}:{server.Port}",
            "the request reaches the server on the loopback, with the name kept for its TLS and its Host header");

        // A name that is not under localhost is connected as .NET connects it: .invalid resolves nowhere, so nothing is reached, and the
        // server on the loopback, at the same port, sees no connection.
        int before = server.Connections;
        LaunchConfiguration elsewhere = Configure("localhost.example.invalid", server.Port, TestAuthority.PinOf(authority.Server), authority.WriteRoot(folder));
        bool reached = Get(AgentConnections.Handler(elsewhere), new Uri(elsewhere.Server, "check"));
        h.Expect(!reached && server.Connections == before, "a name that only contains localhost is not taken to the loopback");

        // The system's proxy is never asked to carry a name under localhost, which a proxy would resolve on its own side.
        IWebProxy? proxy = handler.Proxy;
        h.Expect(proxy is not null && handler.UseProxy && proxy.IsBypassed(new Uri(where.Server, "check")), "and no name under localhost goes to the system's proxy");
        var other = new Uri("https://" + TestAuthority.Host + "/check");
        IWebProxy system = HttpClient.DefaultProxy;
        h.Expect(
            proxy is not null && proxy.IsBypassed(other) == system.IsBypassed(other) && Equals(proxy.GetProxy(other), system.GetProxy(other)),
            "while every other name goes to the system's proxy as it would without the development build");
    }

    private static bool Get(SocketsHttpHandler handler, Uri address)
    {
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            using HttpResponseMessage answer = http.GetAsync(address).GetAwaiter().GetResult();
            return answer.StatusCode == HttpStatusCode.OK;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }
#else
    private static void Release(Harness h)
    {
        h.Section("a release build takes no name to the loopback (W35-S2-AC5)");
        LaunchConfiguration where = Configure(Name, 8443, Convert.ToBase64String(new byte[32]), anchor: null);
        SocketsHttpHandler handler = AgentConnections.Handler(where);
        h.Expect(
            handler.ConnectCallback is null && handler.Proxy is null && handler.UseProxy,
            "a release build opens every socket as .NET does and uses the system's proxy as it is");
    }
#endif

    private static LaunchConfiguration Configure(string name, int port, string pin, string? anchor) =>
        LaunchConfiguration.Create("https://" + name + ":" + port, "wss://" + name + ":" + port + "/ws", _tenant, [pin], anchor).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");
}
