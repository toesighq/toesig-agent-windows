using System.Text.Json;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The timings the relay names in its greeting, held within the bounds of ADR-0080 decision 2: the beat from 5 to 60 seconds, and the
/// silence limit from twice the beat to 300, each otherwise the nearer bound. The relay's numbers are honoured whenever they are sane,
/// and a misconfigured or hostile one can neither drain a family's data nor overflow a timer, nor leave the computer unsupervised
/// because the agent refused it. What the relay asked for is kept, so an adjustment can be said with both numbers.
/// </summary>
internal sealed record RelayTimings(TimeSpan Beat, TimeSpan Silence, double AskedBeat, double AskedGrace)
{
    /// <summary>How long a relay has to answer the upgrade, from the start of the connection (ADR-0080 decision 3).</summary>
    public static readonly TimeSpan UpgradeDeadline = TimeSpan.FromSeconds(30);

    /// <summary>How long a relay has to greet a connection after the upgrade (ADR-0080 decision 3).</summary>
    public static readonly TimeSpan GreetingDeadline = TimeSpan.FromSeconds(30);

    private const double BeatFloor = 5;
    private const double BeatCeiling = 60;
    private const double SilenceCeiling = 300;

    // ADR-0003's, for a greeting without them, which the schema refuses before this is ever asked.
    private const double UsualBeat = 10;
    private const double UsualGrace = 45;

    /// <summary>Whether the beat the agent uses is not the one the relay asked for.</summary>
    public bool BeatAdjusted => Beat.TotalSeconds != AskedBeat;

    /// <summary>Whether the silence limit the agent uses is not the grace the relay named.</summary>
    public bool SilenceAdjusted => Silence.TotalSeconds != AskedGrace;

    public static RelayTimings From(JsonElement greeting)
    {
        double beat = Seconds(greeting, "heartbeatSeconds", UsualBeat);
        double grace = Seconds(greeting, "graceSeconds", UsualGrace);
        double used = Math.Clamp(beat, BeatFloor, BeatCeiling);
        return new RelayTimings(TimeSpan.FromSeconds(used), TimeSpan.FromSeconds(Math.Clamp(grace, 2 * used, SilenceCeiling)), beat, grace);
    }

    // A number past what a double holds counts as the largest there is.
    private static double Seconds(JsonElement greeting, string name, double usual)
    {
        if (greeting.ValueKind != JsonValueKind.Object || !greeting.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
        {
            return usual;
        }

        return value.TryGetDouble(out double seconds) && double.IsFinite(seconds) ? seconds : double.MaxValue;
    }
}
