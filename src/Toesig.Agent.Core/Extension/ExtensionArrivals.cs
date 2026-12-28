namespace Toesig.Agent.Core.Extension;

/// <summary>
/// The log's line for a browser's extension that connected (W60-S5-AC4, O37): which browser, in a room alone, since outside one the log
/// never names which browsers a family runs (D190), and never a page. A browser is said at most once in ten minutes, however often it lets go of its
/// connection and takes another, so none can push the rest of the log out. <paramref name="inRoom"/> is whether a membership is held now.
/// </summary>
public sealed class ExtensionArrivals(TimeProvider time, Func<bool> inRoom, Action<string> log)
{
    /// <summary>How long a browser said is not said again.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _said = new(StringComparer.Ordinal);

    /// <summary>An extension said its first hello on a connection that <paramref name="browser"/> started.</summary>
    public void Connected(string? browser)
    {
        string line = inRoom() && browser is not null ? $"Toesig's extension connected from {browser}" : "Toesig's extension connected from a browser (which one is named only in a room)";
        lock (_gate)
        {
            if (_said.TryGetValue(line, out long at) && time.GetElapsedTime(at) < Quiet)
            {
                return;
            }

            _said[line] = time.GetTimestamp();
        }

        log(line);
    }
}
