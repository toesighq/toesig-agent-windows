using System.Globalization;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The agent's link to the relay (W35-S4-AC3, ADR-0080 decision 5). It runs the connection again after every ending but a stop,
/// first waiting a delay drawn by full jitter, the attempt counting the runs since the last one the relay greeted, so a greeting
/// resets it, as the macOS agent's does. Every ending is retried, the credential's among them: the store is read again on each run,
/// so an enrolment completed or redone is noticed within a minute, and nothing is sent until the store gives a credential for this
/// configuration. Each retry is logged with its delay. A stop ends the link at once: during a run it closes the connection, and
/// during a wait it ends the wait. One link runs at a time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RelayLink
{
    // Past this the delay is at its cap whatever the count, so the count stops growing rather than ever overflow.
    private const int MaximumAttempt = 32;

    private readonly Action<string>? _log;
    private readonly Backoff _backoff;
    private readonly TimeProvider _time;
    private int _running;

    public RelayLink(RelayConnection connection, Action<string>? log = null, Backoff? backoff = null, TimeProvider? time = null)
    {
        Connection = connection;
        _log = log;
        _backoff = backoff ?? new Backoff();
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The connection the link runs, whose handlers are the agent's.</summary>
    public RelayConnection Connection { get; }

    /// <summary>
    /// Runs the connection until <paramref name="stop"/>, trying again after each ending. Never throws for what the relay or the network
    /// does; it throws only when called while this link is already running, since a link runs once at a time.
    /// </summary>
    public async Task RunAsync(CancellationToken stop)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            throw new InvalidOperationException("this link is already running, and it runs once at a time");
        }

        try
        {
            int attempt = 0;
            while (!stop.IsCancellationRequested)
            {
                RelayResult result = await Connection.RunAsync(stop).ConfigureAwait(false);
                if (result.End == RelayEnd.Stopped || stop.IsCancellationRequested)
                {
                    return;
                }

                attempt = result.Greeted ? 0 : attempt;
                TimeSpan delay = _backoff.Delay(attempt);
                attempt = Math.Min(attempt + 1, MaximumAttempt);
                _log?.Invoke($"trying the relay again in {delay.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s");
                await Task.Delay(delay, _time, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped during a wait.
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }
}
