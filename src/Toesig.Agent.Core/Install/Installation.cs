using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Core.Install;

/// <summary>Where Toesig lives for one Windows user: its program folder, its data folder and its keys, all in that user's own profile.</summary>
/// <param name="Programs">The program folder, <c>%LOCALAPPDATA%\Programs\Toesig</c> (ADR-0072).</param>
/// <param name="Data">The agent's data: its log, launch configuration, credential, theme and the bridge's manifest.</param>
/// <param name="User">The user's own registry hive (a test's own key in the tests).</param>
[SupportedOSPlatform("windows")]
public sealed record InstallPlaces(string Programs, string Data, RegistryKey User)
{
    /// <summary>This Windows user's places.</summary>
    public static InstallPlaces ForUser()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!StartupEntry.Local(local))
        {
            throw new InvalidOperationException("this user's local application data folder is not a full path on this computer");
        }

        return new InstallPlaces(Path.Combine(local, "Programs", "Toesig"), Path.Combine(local, "Toesig"), Registry.CurrentUser);
    }

    /// <summary>Whether both folders are full paths on this computer, each named Toesig: anything else is never written to or removed.</summary>
    public bool Sound() =>
        StartupEntry.Local(Programs) && StartupEntry.Local(Data)
        && string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(Programs)), "Toesig", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(Data)), "Toesig", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Toesig's per-user installation (W35-S16-AC1, AC2, ADR-0072): installed into the user's own program folder with no administrator prompt,
/// with a per-user uninstall entry Windows' Settings lists, and never a startup entry (setup writes that, last); removed with nothing left:
/// the startup entry, the bridge's registration, the uninstall entry, the agent's data (the credential with it) and, once the uninstaller has
/// exited, the program folder. Nothing system-wide is ever written, and nothing outside Toesig's own folders and keys is ever removed: a
/// folder is removed only if it is the one named and holds the agent's program.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Installation
{
    /// <summary>The per-user uninstall entry's key.</summary>
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Toesig";

    /// <summary>The agent's program, whose presence marks a folder as Toesig's own.</summary>
    public const string AgentProgram = "Toesig.Agent.exe";

    // What a package holds: programs, libraries, their settings and the licences they come under. A folder holding anything else (a
    // Downloads folder the package was unpacked into, say) is not taken for the package.
    private static readonly HashSet<string> _packaged = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".json", ".pdb", ".ico", ".config", ".xml", ".txt" };

    private static readonly EnumerationOptions _noJunctions = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = false };

    /// <summary>
    /// Copies the package in <paramref name="package"/> into the program folder and writes the uninstall entry; never a startup entry. The
    /// package must hold the agent's program. Returns the installed agent's path.
    /// </summary>
    public static string Install(string package, InstallPlaces places, string version)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(places);
        string from = Path.GetFullPath(package);
        string to = Path.GetFullPath(places.Programs);
        if (!places.Sound())
        {
            throw new ArgumentException("the places to install to are not full paths on this computer named Toesig", nameof(places));
        }

        if (!File.Exists(Path.Combine(from, AgentProgram)))
        {
            throw new ArgumentException("the package does not hold the agent's program", nameof(package));
        }

        string fromRoot = Path.TrimEndingDirectorySeparator(from) + Path.DirectorySeparatorChar, toRoot = Path.TrimEndingDirectorySeparator(to) + Path.DirectorySeparatorChar;
        bool same = string.Equals(fromRoot, toRoot, StringComparison.OrdinalIgnoreCase);
        if (!same && (fromRoot.StartsWith(toRoot, StringComparison.OrdinalIgnoreCase) || toRoot.StartsWith(fromRoot, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("the package and the program folder cannot be inside one another", nameof(package));
        }

        string[] files = [.. Directory.EnumerateFiles(from, "*", _noJunctions)];
        if (files.Any(file => !_packaged.Contains(Path.GetExtension(file))))
        {
            throw new ArgumentException("the folder holds more than Toesig's package, so nothing was copied: run the installer from the folder it came in", nameof(package));
        }

        if (!same)
        {
            foreach (string file in files)
            {
                string target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }

        string agent = Path.Combine(to, AgentProgram);

        // Installed again, the package at the root is what starts: an update's pointer left from before would keep an older version running.
        foreach (string pointer in new[] { "current", "previous" })
        {
            File.Delete(Path.Combine(to, pointer));
        }

        using RegistryKey entry = places.User.CreateSubKey(UninstallKey, writable: true);
        entry.SetValue("DisplayName", "Toesig", RegistryValueKind.String);
        entry.SetValue("Publisher", "Toesig", RegistryValueKind.String);
        entry.SetValue("DisplayVersion", version, RegistryValueKind.String);
        entry.SetValue("InstallLocation", to, RegistryValueKind.String);
        entry.SetValue("DisplayIcon", agent, RegistryValueKind.String);
        entry.SetValue("UninstallString", $"\"{agent}\" uninstall", RegistryValueKind.String);
        entry.SetValue("NoModify", 1, RegistryValueKind.DWord);
        entry.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        entry.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, Directory.EnumerateFiles(to, "*", _noJunctions).Sum(file => new FileInfo(file).Length) / 1024), RegistryValueKind.DWord);
        return agent;
    }

    /// <summary>
    /// Removes everything but the program folder, which the running uninstaller is part of: the startup entry, the bridge's registration, the
    /// agent's data and, last, the uninstall entry, whatever else could not be removed: the program folder goes once the uninstaller has
    /// exited whatever is left (RemoveProgramsAfterExit), so an entry kept would leave Settings listing a Toesig whose Uninstall had nothing
    /// left to run (W52-S12-AC1; until then it was kept when anything was left, "so a parent told something is left can still remove Toesig
    /// again from Settings", which the folder's removal made untrue). <paramref name="stopToesig"/> first ends this user's running Toesig
    /// programs, so nothing is held open or written again. Returns what could not be removed, for the uninstaller to say.
    /// </summary>
    public static IReadOnlyList<string> RemoveAllButPrograms(InstallPlaces places, Action stopToesig)
    {
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(stopToesig);
        if (!places.Sound())
        {
            throw new ArgumentException("the places to remove are not full paths on this computer named Toesig", nameof(places));
        }

        var left = new List<string>();
        stopToesig();
        Try(left, "the startup entry", () => StartupEntry.Remove(places.User));
        Try(left, "the browsers' registration", () => NativeMessagingRegistration.Unregister(places.User, Path.Combine(places.Data, "native-messaging")));

        // Stopped again now no browser can start the bridge, so one restarted in between holds nothing open.
        stopToesig();
        Try(left, "the agent's data", () =>
        {
            if (Directory.Exists(places.Data) && !new DirectoryInfo(places.Data).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(places.Data, recursive: true);
            }
        });
        Try(left, "the uninstall entry", () => places.User.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false));
        return left;
    }

    /// <summary>
    /// Whether <paramref name="folder"/> may be removed as Toesig's program folder: it is the one named in <paramref name="places"/>, and it
    /// holds the agent's program. Anything else is never removed.
    /// </summary>
    public static bool IsProgramFolder(string folder, InstallPlaces places)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(places);
        string named = Path.GetFullPath(places.Programs).TrimEnd(Path.DirectorySeparatorChar);
        string given = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        return places.Sound() && string.Equals(named, given, StringComparison.OrdinalIgnoreCase) && Directory.Exists(given)
            && !new DirectoryInfo(given).Attributes.HasFlag(FileAttributes.ReparsePoint) && File.Exists(Path.Combine(given, AgentProgram));
    }

    /// <summary>
    /// Starts the removal of the program folder once the uninstaller has exited, by Windows' own command interpreter, tried again every
    /// second or so (a running program cannot remove its own folder, and the uninstaller may still be closing) until it is gone, for about a
    /// minute at most. Refused for any folder that is not Toesig's program folder, or whose path the interpreter would read as more than a
    /// path.
    /// </summary>
    public static void RemoveProgramsAfterExit(InstallPlaces places, TimeSpan pause)
    {
        ArgumentNullException.ThrowIfNull(places);
        string folder = Path.GetFullPath(places.Programs).TrimEnd(Path.DirectorySeparatorChar);
        if (!IsProgramFolder(folder, places) || folder.IndexOfAny(['"', '%', '!']) >= 0)
        {
            throw new InvalidOperationException("only Toesig's own program folder is ever removed");
        }

        int seconds = (int)Math.Clamp(pause.TotalSeconds, 1, 30);
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        // The command interpreter's own quoting, written out: it strips the outer pair after /c and runs the rest, with no variable expanded
        // (/v:off, and no % or ! in the path). The pause is a ping of localhost, which needs no console, as timeout does.
        var removal = new ProcessStartInfo(Path.Combine(system, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
            Arguments = $"/d /v:off /c \"\"{Path.Combine(system, "PING.EXE")}\" -n {seconds + 1} localhost >nul & for /l %i in (1,1,60) do @(if exist \"{folder}\" (rmdir /s /q \"{folder}\" 2>nul & if exist \"{folder}\" \"{Path.Combine(system, "PING.EXE")}\" -n 2 localhost >nul))\"",
        };
        using Process? started = Process.Start(removal);
    }

    /// <summary>
    /// Whether <paramref name="folder"/> is the program folder <paramref name="programs"/> or a folder beneath it, as a version folder an
    /// update made is: the test by which an agent knows it is the installed one, which the updater asks before it runs and the browsers'
    /// registration before it writes anything (W50-S1-AC4). Both are made full paths and compared without regard to case, as Windows
    /// compares them, each ending in a separator, so a folder beside the program folder whose name begins with the same letters is not it.
    /// </summary>
    public static bool IsWithin(string folder, string programs)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(programs);
        string here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        string installed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programs)) + Path.DirectorySeparatorChar;
        return here.StartsWith(installed, StringComparison.OrdinalIgnoreCase);
    }

    private static void Try(List<string> left, string what, Action remove)
    {
        try
        {
            remove();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            left.Add(what);
        }
    }
}
