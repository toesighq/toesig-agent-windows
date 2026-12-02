using System.Net.Http;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The agent's connection to the relay as its program runs it (ADR-0072 item 4, as amended before the eleventh milestone's code): the
/// launch configuration is read once at the start, and with none usable the agent says why and is not started, so its program can exit
/// with the code the supervisor retries once a minute. With one, the link runs (ADR-0080 decision 5), reading the credential from the
/// store on each run, so a computer not yet enrolled keeps running and sends nothing. Stopping it sends the relay its close and waits at
/// most a second, so the end of a session is never held back waiting on the network.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AgentRelay : IDisposable
{
    /// <summary>The longest the end of the session waits for the link to end once it is stopped.</summary>
    public static readonly TimeSpan StopWait = TimeSpan.FromSeconds(1);

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _running;

    private AgentRelay(RelayLink link)
    {
        Link = link;
        _running = link.RunAsync(_stop.Token);
    }

    /// <summary>The link the agent runs, whose connection's handlers are the agent's.</summary>
    public RelayLink Link { get; }

    /// <summary>
    /// Reads the configuration at <paramref name="configurationPath"/> and, when it is usable, starts the link with the credential store
    /// at <paramref name="credentialPath"/>; null, with the reason said, when it is not.
    /// </summary>
    public static AgentRelay? Start(string configurationPath, string credentialPath, string agentVersion, Action<string> log) =>
        Start(configurationPath, credentialPath, agentVersion, log, connect: null, time: null);

    internal static AgentRelay? Start(
        string configurationPath,
        string credentialPath,
        string agentVersion,
        Action<string> log,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect,
        TimeProvider? time)
    {
        LaunchConfigurationResult read = LaunchConfigurationFile.Read(configurationPath);
        if (read.Configuration is not { } where)
        {
            // The problems are worded without the configuration's values, so the log names none of them.
            log($"no usable launch configuration ({string.Join("; ", read.Problems)}), so the agent stops for the supervisor to try again in a minute");
            return null;
        }

        var connection = new RelayConnection(where, new CredentialStore(credentialPath), agentVersion, log, connect, time);
        return new AgentRelay(new RelayLink(connection, log, time: time));
    }

    /// <summary>
    /// Stops the link: the connection, if it is open, sends the relay its close. Waits at most <see cref="StopWait"/>; true when the link
    /// ended within it.
    /// </summary>
    public bool Stop()
    {
        _stop.Cancel();
        try
        {
            return _running.Wait(StopWait);
        }
        catch (AggregateException)
        {
            // The link never throws for what a run does; whatever ended it, it has ended.
            return true;
        }
    }

    public void Dispose()
    {
        if (_running.IsCompleted)
        {
            _stop.Dispose();
        }
    }
}
