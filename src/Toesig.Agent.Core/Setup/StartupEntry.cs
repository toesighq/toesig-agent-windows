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
}
