using System.Globalization;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The agent's link to the relay (W35-S4-AC3, ADR-0080 decision 5). It runs the connection again after every ending but a stop, first
/// waiting a delay drawn by full jitter, the attempt counting the runs since the last one on which the relay acknowledged a beat: a
/// greeting resets the count once the connection it greeted has done its one job, so a relay that greets and closes at once, again and
/// again, is tried again with the delay growing as for any failure. Every ending is retried, the credential's among them: the store is
/// read again on each run, so an enrolment completed or redone is noticed within a minute, and nothing is sent until the store gives a
/// credential for this configuration. A run that fails in a way nothing foresaw is an ending too, said by its kind, since a link that
/// stopped retrying would leave the student unsupervised with nobody told. Each retry is logged with its delay. A stop ends the link at
/// once: during a run it closes the connection, and during a wait it ends the wait. One link runs at a time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RelayLink
{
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
    /// Runs the connection until <paramref name="stop"/>, trying again after each ending. Never throws, whatever a run does; it throws
    /// only when called while this link is already running, since a link runs once at a time.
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
                bool answered = false;
                try
                {
                    RelayResult result = await Connection.RunAsync(stop).ConfigureAwait(false);
                    if (result.End == RelayEnd.Stopped || stop.IsCancellationRequested)
                    {
                        return;
                    }

                    answered = result.Answered;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (stop.IsCancellationRequested)
                    {
                        return;
                    }

                    Say($"a run of the connection to the relay failed ({error.GetType().Name})");
                }

                attempt = answered ? 0 : attempt;
                TimeSpan delay = _backoff.Delay(attempt);
                attempt = Math.Min(attempt + 1, Backoff.MaximumExponent);
                Say($"trying the relay again in {delay.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s");
                await Task.Delay(delay, _time, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped during a wait, or during a run that ended by throwing.
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    // The link's own lines: a log that fails takes nothing with it, least of all the retrying.
    private void Say(string line)
    {
        try
        {
            _log?.Invoke(line);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Nowhere left to say it.
        }
    }
}
