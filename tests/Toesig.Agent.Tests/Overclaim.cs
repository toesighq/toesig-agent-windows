using System.Text.RegularExpressions;

namespace Toesig.Agent.Tests;

/// <summary>
/// The honesty rule the tests hold student-facing words to: the monorepo's OVERCLAIM (packages/protocol/src/honesty.ts), word for word, in
/// one place here. That repository compares this copy with its own whenever it records this repository's evidence, so the two cannot
/// drift apart unseen, as a second copy here once did.
/// </summary>
internal static class Overclaim
{
    public static readonly Regex Rule = new(
        @"\b(protected|secure|secured|tamper[- ]?proof|tamperproof|cannot be bypassed|can['\u2019]t be bypassed|unbypassable|fully monitored|complete coverage|all clear|safe)\b|100\s*%|\bcan(?:not|['\u2019]t) be (?:moved|switched off|turned off|disabled|removed|closed|stopped|dismissed|hidden|avoided)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
