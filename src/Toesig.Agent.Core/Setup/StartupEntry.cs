using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// The agent's startup entry (ADR-0072 item 2): this Windows user's Run value, named Toesig, holding the quoted path of the installed
/// supervisor. Written by setup alone and last, never by the installer; removed by the uninstaller. Nothing system-wide: no HKLM, no
/// service, no scheduled task. The key is given, so the tests write to a key of their own and never the user's real one.
/// </summary>
[SupportedOSPlatform("windows")]
public static class StartupEntry
{
    /// <summary>The Run key, under the user's own hive.</summary>
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The value's name.</summary>
    public const string ValueName = "Toesig";

    /// <summary>Writes this Windows user's entry, in their own hive and nowhere else: the only one the agent writes.</summary>
    public static void WriteForUser(string supervisor) => Write(Registry.CurrentUser, supervisor);

    /// <summary>Removes this Windows user's entry, if there is one.</summary>
    public static void RemoveForUser() => Remove(Registry.CurrentUser);

    /// <summary>The supervisor's program name, as setup writes it into the entry.</summary>
    public const string SupervisorName = "Toesig.Supervisor.exe";

    /// <summary>
    /// The supervisor whose startup entry is this copy's (W35-S22-AC1): the installed program folder's, the one setup names, when this copy
    /// runs from that folder or from a version folder beneath it, as it does after any update (ADR-0085); otherwise the one beside it. A
    /// folder whose name only begins with the program folder's is not beneath it.
    /// </summary>
    public static string SupervisorOf(string baseDirectory, string? programs)
    {
        ArgumentNullException.ThrowIfNull(baseDirectory);
        string here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)) + Path.DirectorySeparatorChar;
        if (programs is { Length: > 0 } && Local(programs))
        {
            string installed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programs)) + Path.DirectorySeparatorChar;
            if (here.StartsWith(installed, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(installed, SupervisorName);
            }
        }

        return Path.Combine(here, SupervisorName);
    }

    /// <summary>Whether <paramref name="supervisor"/> may be written: a full local path (never a network one) to a file that exists, with no quote.</summary>
    public static bool Writable(string? supervisor) =>
        supervisor is { Length: > 0 } && Local(supervisor) && !supervisor.Contains('"', StringComparison.Ordinal) && File.Exists(supervisor);

    /// <summary>Whether <paramref name="path"/> is a full path on this computer: never a network one, by either slash.</summary>
    internal static bool Local(string path) =>
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal);

    /// <summary>Writes the entry under <paramref name="root"/> to start <paramref name="supervisor"/> (the tests give a key of their own).</summary>
    internal static void Write(RegistryKey root, string supervisor)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(supervisor);
        if (!Writable(supervisor))
        {
            throw new ArgumentException("the supervisor must be a full path to a file that exists", nameof(supervisor));
        }

        using RegistryKey run = root.CreateSubKey(RunKey, writable: true);
        run.SetValue(ValueName, $"\"{supervisor}\"", RegistryValueKind.String);
    }

    /// <summary>The entry's command, or null when there is none.</summary>
    internal static string? Read(RegistryKey root)
    {
        ArgumentNullException.ThrowIfNull(root);
        using RegistryKey? run = root.OpenSubKey(RunKey);
        return run?.GetValue(ValueName) as string;
    }

    /// <summary>Removes the entry, if there is one.</summary>
    internal static void Remove(RegistryKey root)
    {
        ArgumentNullException.ThrowIfNull(root);
        using RegistryKey? run = root.OpenSubKey(RunKey, writable: true);
        run?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>
    /// ADR-0022's self-disable on a consent withdrawal (W35-S22-AC1): this Windows user's entry removed only when it starts
    /// <paramref name="supervisor"/>, this copy's own, so the agent does not start again at the next sign-in, and a copy run from anywhere
    /// else never switches off another. The program stays for the household to remove; setup writes the entry again only once a new code is
    /// redeemed. Never throws: what Windows refused is the outcome.
    /// </summary>
    public static SelfDisable DisableForUser(string supervisor) => Disable(Registry.CurrentUser, supervisor);

    /// <summary>As <see cref="DisableForUser"/>, under <paramref name="root"/> (the tests give a key of their own).</summary>
    internal static SelfDisable Disable(RegistryKey root, string supervisor)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(supervisor);
        try
        {
            // Read first, and the key opened for writing only when there is an entry of this copy's to remove.
            if (!Starts(Read(root), supervisor))
            {
                return SelfDisable.NoneOfThisCopys;
            }

            using RegistryKey? run = root.OpenSubKey(RunKey, writable: true);
            run?.DeleteValue(ValueName, throwOnMissingValue: false);
            return Read(root) is null ? SelfDisable.Removed : SelfDisable.NotRemoved;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return SelfDisable.NotRemoved;
        }
    }

    /// <summary>
    /// The program this user's entry starts, exactly as the entry names it, when that is <paramref name="supervisor"/> with nothing after it;
    /// null for no entry, one that starts something else and one Windows will not let be read (W61-S12).
    /// </summary>
    internal static string? ProgramStarted(RegistryKey root, string supervisor)
    {
        try
        {
            return Read(root) is { } command && Starts(command, supervisor) && Writable(command[1..^1]) ? command[1..^1] : null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    // Whether an entry's command is the quoted path of this supervisor, the form Write gives it, the two paths compared in full and in any case.
    private static bool Starts(string? command, string supervisor)
    {
        if (command is not { Length: > 2 } || command[0] != '"' || command[^1] != '"' || !Local(supervisor))
        {
            return false;
        }

        string named = command[1..^1];
        return Local(named) && string.Equals(Path.GetFullPath(named), Path.GetFullPath(supervisor), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>What became of the self-disable on a consent withdrawal.</summary>
public enum SelfDisable
{
    /// <summary>This copy's startup entry was removed: it does not start again at sign-in.</summary>
    Removed,

    /// <summary>There was no startup entry, or it starts another copy, which is left alone.</summary>
    NoneOfThisCopys,

    /// <summary>This copy's entry is there and Windows did not let it be removed.</summary>
    NotRemoved,
}
