using System.Globalization;
using System.Text;

namespace Toesig.Agent.Core.Findings;

/// <summary>
/// Layer 3's VPN extensions as ONE finding naming each (W50-S5-AC1), as the macOS agent sends them since the senior review of W48 (F6) and
/// ADR-0017's amendment of 2026-12-23: the server keeps one open finding per layer and kind for a kind a teacher's allow hangs on, so two
/// findings of that kind in one report made one row and one match's words were lost. Each match is "&lt;name&gt; is installed and enabled in
/// &lt;browser&gt;", sorted by browser and then name so the words stay the same while the matches do, joined with "; " and ended with a full
/// stop, as layers 1 and 2 name everything they matched in one sentence. Inside the server's 500 characters: each name is cut to 100, and
/// where the matches do not all fit, as many as fit are named and the rest counted. The browser is named as this agent names it to the
/// proctor ("Google Chrome"), where the Mac gives its token ("chrome"): both read as a name on the card.
/// </summary>
public static class LayerThree
{
    /// <summary>The longest detail a finding may carry: the server refuses a whole report for one past it, counting as JavaScript does (UTF-16).</summary>
    public const int DetailLimit = 500;

    /// <summary>The longest a match's name may run inside the finding, so one long name cannot crowd out the rest.</summary>
    public const int NameLimit = 100;

    /// <summary>The finding's words for the matches, or null where nothing matched.</summary>
    public static string? Detail(IEnumerable<(string Browser, string Name)> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);
        string[] sentences =
        [
            .. matches
                .Select(match => (match.Browser, Name: Fitted(match.Name, NameLimit)))
                .OrderBy(match => match.Browser, StringComparer.Ordinal)
                .ThenBy(match => match.Name, StringComparer.Ordinal)
                .Select(match => $"{match.Name} is installed and enabled in {match.Browser}"),
        ];
        if (sentences.Length == 0)
        {
            return null;
        }

        string whole = string.Join("; ", sentences) + ".";
        if (whole.Length <= DetailLimit)
        {
            return whole;
        }

        var named = new List<string>();
        foreach (string sentence in sentences)
        {
            string candidate = string.Join("; ", named.Append(sentence)) + MoreFound(sentences.Length - named.Count - 1);
            if (candidate.Length > DetailLimit)
            {
                break;
            }

            named.Add(sentence);
        }

        int more = sentences.Length - named.Count;
        return named.Count == 0 ? $"{more} matching extensions are installed and enabled." : string.Join("; ", named) + MoreFound(more);
    }

    /// <summary>
    /// <paramref name="text"/> cut to at most <paramref name="limit"/> UTF-16 units, between characters as a reader sees them (text
    /// elements), never inside one: the Mac's BrowserIdentity.fitted.
    /// </summary>
    public static string Fitted(string text, int limit)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= limit)
        {
            return text;
        }

        var kept = new StringBuilder();
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (kept.Length + element.Length > limit)
            {
                break;
            }

            _ = kept.Append(element);
        }

        return kept.ToString();
    }

    private static string MoreFound(int count) => count == 1 ? "; and 1 more was found." : $"; and {count} more were found.";
}
