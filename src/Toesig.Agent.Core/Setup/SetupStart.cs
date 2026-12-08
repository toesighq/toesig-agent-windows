using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// Whether setup can start, decided before its window opens (W22-S5-AC3, W24-S7-AC4, W35-S22-AC6): a launch that cannot go on is said to the
/// parent in a window (ILaunchNotice) and in the log together, never in the log alone. Here rather than in setup's own program, so the tests
/// reach it; the program calls nothing else to refuse a launch, which a check over its source holds.
/// </summary>
public static class SetupStart
{
    /// <summary>
    /// The configuration setup runs with: the installer's, written to <paramref name="path"/> first, or the one already written; null when
    /// neither can be used, which has been said.
    /// </summary>
    public static LaunchConfiguration? Configuration(string[] args, string path, ILaunchNotice notice, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(log);
        if (SetupArguments.Parse(args) is { } given)
        {
            if (given.Configuration is not { } written)
            {
                notice.Say(SetupLaunchCopy.CannotStartTitle, SetupLaunchCopy.CannotStart, $"setup was given a configuration it cannot use: {string.Join("; ", given.Problems)}", log);
                return null;
            }

            LaunchConfigurationFile.Write(path, written);
        }

        if (LaunchConfigurationFile.Read(path).Configuration is not { } where)
        {
            notice.Say(SetupLaunchCopy.CannotStartTitle, SetupLaunchCopy.CannotStart, "setup has no usable configuration: the installer gives it, so setup is opened again from the installer", log);
            return null;
        }

        return where;
    }

    /// <summary>Setup already open in this session: said, and this one stops.</summary>
    public static void AlreadyOpen(ILaunchNotice notice, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(notice);
        notice.Say(SetupLaunchCopy.AlreadyOpenTitle, SetupLaunchCopy.AlreadyOpen, "setup is already open in this session, so this one stops", log);
    }
}
