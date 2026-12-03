using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Findings;

/// <summary>
/// The agent's check of its own signature at start (W35-S13-AC3, NC-6, as W2-S1-AC8 on macOS), said in every hello as the protocol's
/// signature status: <c>valid</c> only when Windows' own verification holds, the root is one the machine itself trusts and the publisher
/// is the one the agent's releases are signed by (SignPath Foundation, W24-S18); <c>unsigned</c> when the file carries no signature, as a
/// development build does; <c>mismatch</c> for any other signature, a tampered file or another publisher; <c>unknown</c> when the check
/// could not be made. A mismatch is said in the hello and the agent keeps running: nothing on the computer is decided by it. It says
/// what the files are, not that the agent cannot be replaced.
/// </summary>
public static class SelfSignature
{
    /// <summary>The publisher Windows names on the agent's releases (W24-S18 section 1).</summary>
    public const string Publisher = "SignPath Foundation";

    // Windows' verdicts for a file that carries no signature at all, and for one it could not read.
    private const int NoSignature = unchecked((int)0x800B0100);
    private const int SubjectFormUnknown = unchecked((int)0x800B0003);
    private const int FileError = unchecked((int)0x80092003);

    /// <summary>The status for a verdict and the publisher it named.</summary>
    public static string Classify(int verdict, string? publisher) => verdict switch
    {
        0 when string.Equals(publisher, Publisher, StringComparison.Ordinal) => "valid",
        NoSignature or SubjectFormUnknown => "unsigned",
        FileError => "unknown",
        _ => "mismatch",
    };

    /// <summary>
    /// The status of the agent as a whole, its launcher and every one of its own libraries (the agent is not one file): a mismatch in any
    /// is a mismatch, all valid is valid, any unsigned with none mismatched is unsigned, and otherwise unknown. A status the agent says of
    /// itself is a report, never proof: a changed agent could say anything, and the school reads it that way.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string Check(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string[] each = [.. paths.Select(Check)];
        return each.Length == 0 ? "unknown"
            : each.Contains("mismatch") ? "mismatch"
            : each.All(status => status == "valid") ? "valid"
            : each.Contains("unsigned") && !each.Contains("unknown") ? "unsigned"
            : "unknown";
    }

    /// <summary>The status of the file at <paramref name="path"/>, asked of Windows now.</summary>
    [SupportedOSPlatform("windows")]
    public static string Check(string path)
    {
        try
        {
            (int verdict, string? publisher) = Capture.Windows.StudyBrowsers.Verify(path);
            return Classify(verdict, publisher);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Whatever the check met, the agent starts: the status it could not learn is unknown, never valid.
            return "unknown";
        }
    }
}
