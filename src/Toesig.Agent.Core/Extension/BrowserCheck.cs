using Toesig.Agent.Core.Findings;

namespace Toesig.Agent.Core.Extension;

/// <summary>
/// The browser check's answer to a scan (W50-S2, W50-S3, as the macOS agent's EvasionScanner after the W48 reviews): each browser running
/// on the computer and whether Toesig's extension covers it, and a finding for each that it does not, in the Mac's words. A running browser
/// is covered only where a connection that counts was started by that very program (its full path), never by another of the same name:
/// Chrome's extension does not cover a copy of Chrome elsewhere, and another edition or Tor Browser is never covered. Where several programs
/// share a name, the row says covered only when every one of them is, so a proctor is never shown a browser restricted while a copy of it
/// is not. A covered browser whose extension may not run in its private windows keeps its row and gains another, "&lt;browser&gt; private
/// windows", not covered, with its own finding (W50-S3-AC2). At most thirty rows, the server's limit for a report.
/// </summary>
public static class BrowserCheck
{
    /// <summary>The most rows a report carries: the server refuses a whole report past thirty.</summary>
    public const int MaximumRows = 30;

    /// <summary>The rows and findings for the browsers running now, against the connections that count now.</summary>
    public static (IReadOnlyList<EvasionFinding> Findings, IReadOnlyList<(string Name, bool Covered)> Rows) Report(IEnumerable<RunningBrowser> running, IReadOnlyList<Attachment> attached)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(attached);
        var findings = new List<EvasionFinding>();
        var rows = new List<(string Name, bool Covered)>();
        RunningBrowser[] browsers = [.. running.DistinctBy(browser => browser.Identity, StringComparer.OrdinalIgnoreCase).OrderBy(Order).ThenBy(browser => browser.Name, StringComparer.Ordinal)];
        foreach (IGrouping<string, RunningBrowser> named in browsers.GroupBy(browser => browser.Name, StringComparer.Ordinal))
        {
            RunningBrowser? uncovered = named.FirstOrDefault(browser => !IsCovered(browser, attached));
            rows.Add((named.Key, uncovered is null));
            if (uncovered is not null)
            {
                findings.Add(new EvasionFinding(3, "UNMONITORED_BROWSER", NotCovered(uncovered)));
            }
        }

        // Private windows, per browser: a covered program any of whose connections says they are not allowed (the Mac's
        // browsersWithoutPrivateWindows). Named by the browser, so a Nightly's are Firefox's, as on a Mac.
        foreach (KnownBrowser browser in browsers.Where(running => IsCovered(running, attached) && Connections(running, attached).Any(attachment => !attachment.PrivateWindows)).Select(running => running.Browser).Distinct())
        {
            rows.Add(($"{browser.Shown} private windows", false));
            findings.Add(new EvasionFinding(3, "UNMONITORED_BROWSER", $"Toesig is not allowed in {browser.Shown}'s private windows, so sites are not restricted in a private window and its tabs are not visible."));
        }

        return (findings, [.. rows.Take(MaximumRows)]);
    }

    /// <summary>Whether a running browser is covered: it can be, and a connection that counts was started by that very program.</summary>
    public static bool IsCovered(RunningBrowser browser, IReadOnlyList<Attachment> attached)
    {
        ArgumentNullException.ThrowIfNull(browser);
        return browser.CanBeCovered && Connections(browser, attached).Any();
    }

    /// <summary>The words a proctor reads for a running browser that is not covered, the Mac's own (EvasionScanner).</summary>
    public static string NotCovered(RunningBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        if (browser.Browser.NotCoveredReason is { } reason)
        {
            return $"{browser.Name} is running. {reason}, so its tabs are not visible and sites are not restricted in it.";
        }

        return browser.IsOtherEdition
            ? $"{browser.Name} is running. Toesig does not work in this edition of {browser.Browser.Shown}, so its tabs are not visible and sites are not restricted in it."
            : $"{browser.Name} is running without the Toesig extension, so its tabs are not visible and sites are not restricted in it.";
    }

    /// <summary>The connections that count from this very program.</summary>
    public static IEnumerable<Attachment> Connections(RunningBrowser browser, IReadOnlyList<Attachment> attached)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(attached);
        return attached.Where(attachment => attachment.Origin.Token == browser.Browser.Token && string.Equals(attachment.Origin.Identity, browser.Identity, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Where a browser stands in the table, so rows and the family's lines are in one order whatever order its windows are in.</summary>
    internal static int Order(RunningBrowser browser)
    {
        int at = BrowserIdentity.Table.ToList().IndexOf(browser.Browser);
        return at < 0 ? int.MaxValue : at;
    }
}
