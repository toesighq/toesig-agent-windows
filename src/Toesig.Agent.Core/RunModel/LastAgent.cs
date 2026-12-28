using System.Globalization;

namespace Toesig.Agent.Core.RunModel;

/// <summary>
/// How the agent before this one ended, as the supervisor that waited for it says to the next one it starts (W59-S2-AC6, ADR-0120): two
/// arguments, a word and Windows' exit code. The agent takes it for one thing, whether recording the screen crashed it
/// (<see cref="Video.RecordingGuard"/>). An agent started by anything else is told nothing, and nothing else reads it.
/// </summary>
public static class LastAgent
{
    private const string Word = "after";

    /// <summary>What to start the next agent with: nothing where this supervisor has not seen one end.</summary>
    public static IReadOnlyList<string> Arguments(int? exitCode) =>
        exitCode is { } code ? [Word, code.ToString(CultureInfo.InvariantCulture)] : [];

    /// <summary>
    /// What the agent is started with so that .NET itself writes no copy of its memory when it crashes, whatever this user's environment asks
    /// for: that is .NET's own tool and not Windows', so what <see cref="Crashes"/> tells Windows does not reach it (ADR-0120).
    /// </summary>
    public static void NoDump(IDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        environment["DOTNET_DbgEnableMiniDump"] = "0";
        environment["COMPlus_DbgEnableMiniDump"] = "0";
    }

    /// <summary>The exit code the arguments name, or null when they name none.</summary>
    public static int? ExitCode(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments is [Word, var code] && int.TryParse(code, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int exit) ? exit : null;
    }
}
