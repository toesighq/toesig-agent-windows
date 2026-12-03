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
    private readonly Action<string> _log;
    private int _disposed;

    private AgentRelay(RelayLink link, Action<string> log)
    {
        Link = link;
        _log = log;
        // Off the program's own thread, so the first read of the credential store never holds the start up.
        _running = Task.Run(() => link.RunAsync(_stop.Token));
    }

    /// <summary>
    /// Ends only once the link has ended: after a stop, or, which nothing should ever cause, on its own, which the program answers by
    /// ending for the supervisor to start it again rather than waiting on with no connection (the eleventh milestone's security review).
    /// </summary>
    public Task Running => _running;

    /// <summary>The link the agent runs, whose connection's handlers are the agent's.</summary>
    public RelayLink Link { get; }

    /// <summary>
    /// Reads the configuration at <paramref name="configurationPath"/> and, when it is usable, starts the link with the credential store
    /// at <paramref name="credentialPath"/>, after <paramref name="prepare"/> has attached what answers the relay; null, with the reason
    /// said, when it is not.
    /// </summary>
    public static AgentRelay? Start(string configurationPath, string credentialPath, string agentVersion, Action<string> log, Action<RelayConnection>? prepare = null) =>
        Start(configurationPath, credentialPath, agentVersion, log, connect: null, time: null, DistributionTier.Of(System.Reflection.Assembly.GetEntryAssembly()), prepare);

    internal static AgentRelay? Start(
        string configurationPath,
        string credentialPath,
        string agentVersion,
        Action<string> log,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect,
        TimeProvider? time,
        string tier = "DEVELOPER",
        Action<RelayConnection>? prepare = null)
    {
        LaunchConfigurationResult read = LaunchConfigurationFile.Read(configurationPath);
        if (read.Configuration is not { } where)
        {
            // The problems are worded without the configuration's values, so the log names none of them.
            log($"no usable launch configuration ({string.Join("; ", read.Problems)}), so the agent stops for the supervisor to try again in a minute");
            return null;
        }

        var connection = new RelayConnection(where, new CredentialStore(credentialPath), agentVersion, log, connect, time)
        {
            Tier = tier,
        };
        // What answers the relay is attached before the link starts, so no directive arrives before there is something to hear it.
        prepare?.Invoke(connection);
        return new AgentRelay(new RelayLink(connection, log, time: time), log);
    }

    /// <summary>
    /// Stops the link: the connection, if it is open, sends the relay its close. Waits at most <see cref="StopWait"/>; true when the link
    /// ended within it.
    /// </summary>
    public bool Stop()
    {
        bool ended;
        try
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _stop.Cancel();
            }

            ended = _running.Wait(StopWait);
        }
        catch (Exception error) when (error is AggregateException or ObjectDisposedException)
        {
            // The link never throws for what a run does; whatever ended it, it has ended.
            ended = true;
        }

        if (!ended)
        {
            _log("the link to the relay had not ended a second after it was stopped, so the agent goes on without the relay's answer to its close");
        }

        return ended;
    }

    /// <summary>Stops the link if it was not stopped, and lets its token go once the link has ended.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _stop.Cancel();
        _running.ContinueWith(_ => _stop.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
