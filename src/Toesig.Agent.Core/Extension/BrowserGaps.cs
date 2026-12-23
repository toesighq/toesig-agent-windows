namespace Toesig.Agent.Core.Extension;

/// <summary>
/// The family's two lines about browsers (W50-S4-AC1, W50-S3-AC3, as the macOS agent's BrowserConnector gap watch after W48): which
/// supported browsers have been open a minute with no Toesig extension in them, and which have had Toesig a minute without it being allowed
/// in their private windows. Looked at every fifteen seconds, in a room and out of one (the owner's D190, on the computer only: nothing of
/// it is sent outside a room, and the log names browsers only in one). A browser is in one line at most; the private windows' minute counts
/// from when they were first uncovered, time with no extension at all included, so a browser that gains Toesig without private windows
/// moves from the first line to the second at once. Only a browser Toesig can be added to is named: never Tor Browser, never another
/// edition, never a browser Toesig does not know. A release is named as a family knows it ("Chrome"), Firefox Developer Edition and
/// Nightly by their own names. Once supervision has stopped (a consent withdrawal) both lines are empty at once and the look ends.
/// </summary>
public sealed class BrowserGaps(Func<IReadOnlyList<RunningBrowser>> running, Func<IReadOnlyList<Attachment>> attached, TimeProvider time, Action<string> log, Func<bool> inMembership)
{
    /// <summary>How often the browsers are looked at.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    /// <summary>How long a browser is open without Toesig, or its private windows uncovered, before the family is told.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _withoutSince = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _privateSince = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _missing = [];
    private IReadOnlyList<string> _privateWindowsOff = [];
    private string? _logged;
    private bool _stopped;

    /// <summary>The supported browsers open a minute with no Toesig extension in them, by the names a family knows.</summary>
    public IReadOnlyList<string> Missing
    {
        get
        {
            lock (_gate)
            {
                return _stopped ? [] : _missing;
            }
        }
    }

    /// <summary>The browsers with Toesig whose private windows it has not been allowed in for a minute, by the names a family knows.</summary>
    public IReadOnlyList<string> PrivateWindowsOff
    {
        get
        {
            lock (_gate)
            {
                return _stopped ? [] : _privateWindowsOff;
            }
        }
    }

    /// <summary>One look; false once supervision has stopped, which ends the look's timer.</summary>
    public bool Look()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return false;
            }
        }

        DateTimeOffset now = time.GetUtcNow();
        IReadOnlyList<Attachment> connections = attached();
        // In the table's order, then by name, never the order the windows are in, which changes as the student raises one: the lines
        // would reorder, the log say them again and the menu be drawn again for nothing (the senior review of W50, R3). The Mac's follow
        // the order its programs were started in, which is as steady.
        RunningBrowser[] open = [.. running().Where(browser => browser.CanBeCovered).DistinctBy(browser => browser.Identity, StringComparer.OrdinalIgnoreCase).OrderBy(BrowserCheck.Order).ThenBy(browser => browser.Name, StringComparer.Ordinal)];
        var missing = new List<string>();
        var privately = new List<string>();
        lock (_gate)
        {
            if (_stopped)
            {
                return false;
            }

            foreach (string gone in _withoutSince.Keys.Where(identity => !open.Any(browser => Same(browser.Identity, identity))).ToList())
            {
                _ = _withoutSince.Remove(gone);
            }

            foreach (string gone in _privateSince.Keys.Where(identity => !open.Any(browser => Same(browser.Identity, identity))).ToList())
            {
                _ = _privateSince.Remove(gone);
            }

            foreach (RunningBrowser browser in open)
            {
                Attachment[] own = [.. BrowserCheck.Connections(browser, connections)];
                bool covered = own.Length > 0;
                bool privateCovered = covered && own.All(attachment => attachment.PrivateWindows);
                string name = browser.Name == browser.Browser.Shown ? browser.Browser.FamilyName : browser.Name;
                if (covered)
                {
                    _ = _withoutSince.Remove(browser.Identity);
                }
                else if (!_withoutSince.ContainsKey(browser.Identity))
                {
                    _withoutSince[browser.Identity] = now;
                }

                if (privateCovered)
                {
                    _ = _privateSince.Remove(browser.Identity);
                }
                else if (!_privateSince.ContainsKey(browser.Identity))
                {
                    _privateSince[browser.Identity] = now;
                }

                if (!covered && now - _withoutSince[browser.Identity] >= Grace && !missing.Contains(name))
                {
                    missing.Add(name);
                }
                else if (covered && !privateCovered && now - _privateSince[browser.Identity] >= Grace && !privately.Contains(name) && !missing.Contains(name))
                {
                    privately.Add(name);
                }
            }

            _missing = missing;
            _privateWindowsOff = privately;
        }

        Said(missing, privately);
        return true;
    }

    /// <summary>Supervision has stopped (a consent withdrawal): both lines are empty at once, and the next look ends the timer.</summary>
    public void Stop()
    {
        bool said;
        lock (_gate)
        {
            said = !_stopped;
            _stopped = true;
            _withoutSince.Clear();
            _privateSince.Clear();
            _missing = [];
            _privateWindowsOff = [];
        }

        if (said)
        {
            log("browsers: the agent has stopped, so the browser check has stopped");
        }
    }

    // The log names browsers only in a room, and counts them outside one (D190), and says only a change.
    private void Said(List<string> missing, List<string> privately)
    {
        string line = inMembership()
            ? $"browsers open without the Toesig extension: {(missing.Count == 0 ? "none" : string.Join(", ", missing))}; with Toesig not allowed in their private windows: {(privately.Count == 0 ? "none" : string.Join(", ", privately))}"
            : $"browsers open without the Toesig extension: {missing.Count}; with Toesig not allowed in their private windows: {privately.Count} (named only in a room)";
        lock (_gate)
        {
            if (line == _logged)
            {
                return;
            }

            _logged = line;
        }

        log(line);
    }

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
