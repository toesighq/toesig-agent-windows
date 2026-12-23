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
    /// The configuration setup runs with: the installer's, kept first in setup's own record beside the agent's configuration at
    /// <paramref name="path"/>, or the one already kept; null when neither can be used, which has been said. It names the school the
    /// installer named, or none (W50-S8, D149). A computer set up before setup kept a record of its own is reopened from the agent's
    /// configuration, its only record then.
    /// </summary>
    public static LaunchConfiguration? Configuration(string[] args, string path, ILaunchNotice notice, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(log);
        string record = LaunchConfigurationFile.SetupPathBeside(path);
        if (SetupArguments.Parse(args) is { } given)
        {
            if (given.Configuration is not { } written)
            {
                notice.Say(SetupLaunchCopy.CannotStartTitle, SetupLaunchCopy.CannotStart, $"setup was given a configuration it cannot use: {string.Join("; ", given.Problems)}", log);
                return null;
            }

            LaunchConfigurationFile.WriteForSetup(record, written);
            FollowInstaller(path, written, log);
        }

        if ((LaunchConfigurationFile.ReadForSetup(record).Configuration ?? LaunchConfigurationFile.Read(path).Configuration) is not { } where)
        {
            notice.Say(SetupLaunchCopy.CannotStartTitle, SetupLaunchCopy.CannotStart, "setup has no usable configuration: the installer gives it, so setup is opened again from the installer", log);
            return null;
        }

        return where;
    }

    /// <summary>
    /// The agent's configuration at setup's start, from the installer's (W50-S8, D149). One already kept names the school its enrolment code
    /// decided: it takes the installer's server, relay and pins at once, as an update by hand needs, and keeps its school, whatever school the
    /// installer named. With none kept, a school the installer named is written, as before, for the code to replace once it is redeemed.
    /// With neither, nothing is written: the agent reads this file at its start, and it always names a school.
    /// </summary>
    public static void FollowInstaller(string launchPath, LaunchConfiguration given, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(given);
        ArgumentNullException.ThrowIfNull(log);
        if (LaunchConfigurationFile.Read(launchPath).Configuration is { } kept)
        {
            if (given.NamedTenant is { } named && named != kept.Tenant)
            {
                log($"setup was given school {named:D}, and this computer is set up for school {kept.Tenant:D}, which its enrolment code decided: it stays with that school");
            }

            LaunchConfigurationFile.Write(launchPath, given.WithTenant(kept.Tenant));
        }
        else if (given.NamedTenant is not null)
        {
            LaunchConfigurationFile.Write(launchPath, given);
        }
    }

    /// <summary>Setup already open in this session: said, and this one stops.</summary>
    public static void AlreadyOpen(ILaunchNotice notice, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(notice);
        notice.Say(SetupLaunchCopy.AlreadyOpenTitle, SetupLaunchCopy.AlreadyOpen, "setup is already open in this session, so this one stops", log);
    }
}
