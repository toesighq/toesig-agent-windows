using System.Globalization;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Core.Video;

/// <summary>
/// A driver that crashes the agent while it records does not do it twice (W59-S2-AC6, ADR-0120). The recording's encoder runs for a whole
/// exam and the server asks for it again at every connection, so a crash would repeat for ever and leave the computer unsupervised. A small
/// file says that the recording runs, naming this version, and goes when it ends; one that is found at the agent's start was left by an
/// agent that never ended it. How that agent ended is what its supervisor says: a crash of the program or of a driver in it, and this
/// version records no more on this computer; anything else (a power cut, the program ended in Task Manager, an error of the agent's own), and
/// it takes three in a row, because load-shedding is not a fault of a driver's. The file holds a version and a number, and nothing seen.
/// </summary>
public sealed class RecordingGuard
{
    /// <summary>What a teacher is told once this version records no more.</summary>
    public const string NotAgain = "recording the screen stopped Toesig on this computer before, so this version does not try it again";

    /// <summary>How many ends in a row that nobody can explain are taken for crashes.</summary>
    public const int MostUnexplained = 3;

    // The runtime's code for an exception of our own that nothing caught, which is no driver's.
    private const int ManagedException = unchecked((int)0xE0434352);

    private readonly string _path;
    private readonly string _version;
    private readonly Lock _gate = new();
    private int _unexplained;

    /// <param name="path">The file.</param>
    /// <param name="version">This agent's version: another version's file says nothing about this one.</param>
    /// <param name="lastExit">The code the agent before this one ended with, as the supervisor says it; null when it does not.</param>
    public RecordingGuard(string path, string version, int? lastExit)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(version);
        (_path, _version) = (path, version);
        if (Read() is not { } found)
        {
            return;
        }

        _unexplained = found.Unexplained;
        if (found.Running)
        {
            _unexplained = IsCrash(lastExit) ? MostUnexplained : IsPlanned(lastExit) ? _unexplained : _unexplained + 1;
        }

        if (_unexplained >= MostUnexplained)
        {
            Never = NotAgain;
        }

        Write(running: false);
    }

    /// <summary>Why this version records no more on this computer, or null while it may.</summary>
    public string? Never { get; }

    /// <summary>Whether <paramref name="exit"/> is a crash of the program or of a driver in it: one of Windows' own error codes, and not an exception of the agent's own.</summary>
    public static bool IsCrash(int? exit) => exit is < 0 and not ManagedException;

    // The agent's own ways of ending (ExitCodes), which end the recording first: one whose driver would not let go of it in time leaves the
    // file as it was, and is no crash.
    private static bool IsPlanned(int? exit) => exit is ExitCodes.Clean or ExitCodes.LockHeld or ExitCodes.SessionEnded or ExitCodes.NotConfigured or ExitCodes.Updated;

    /// <summary>The recording is about to run: said in the file before a driver is asked for anything.</summary>
    public void Began()
    {
        lock (_gate)
        {
            Write(running: true);
        }
    }

    /// <summary>It has ended, with the driver's own work done: nothing before this counts any more.</summary>
    public void Ended()
    {
        lock (_gate)
        {
            _unexplained = 0;
            Write(running: false);
        }
    }

    // A file that cannot be read or written costs only the guard.
    private (bool Running, int Unexplained)? Read()
    {
        try
        {
            string[] lines = File.Exists(_path) ? File.ReadAllLines(_path) : [];
            return lines.Length >= 3 && lines[0] == _version && int.TryParse(lines[2], NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                ? (lines[1] == "running", count)
                : null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Write(bool running)
    {
        try
        {
            if (!running && _unexplained == 0)
            {
                File.Delete(_path);
                return;
            }

            _ = Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            // To the disk itself and not only to Windows: a driver can take the whole computer down with it.
            using var file = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read);
            file.Write(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', _version, running ? "running" : "ended", _unexplained.ToString(CultureInfo.InvariantCulture)) + "\n"));
            file.Flush(flushToDisk: true);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
        }
    }
}
