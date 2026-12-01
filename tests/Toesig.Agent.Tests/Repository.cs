using System.Diagnostics;
using System.Text;

namespace Toesig.Agent.Tests;

/// <summary>The repository the tests run in: its root, and exactly the files Git tracks, which are the files CI builds.</summary>
internal static class Repository
{
    public static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Toesig.Agent.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("the repository root (Toesig.Agent.slnx) was not found above the tests");
    }

    /// <summary>The tracked files, relative to the root with forward slashes, or null where git cannot list them.</summary>
    public static List<string>? TrackedFiles(string root)
    {
        try
        {
            var start = new ProcessStartInfo("git", ["-C", root, "ls-files", "-z"])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using Process git = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
            string output = git.StandardOutput.ReadToEnd();
            git.WaitForExit();
            return git.ExitCode == 0 ? [.. output.Split('\0', StringSplitOptions.RemoveEmptyEntries)] : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
