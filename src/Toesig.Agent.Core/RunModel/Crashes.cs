using System.Runtime.InteropServices;
using Toesig.Agent.Core.Diagnostics;

namespace Toesig.Agent.Core.RunModel;

/// <summary>
/// What a crash does (ADR-0072 item 3, added after the fifth milestone's senior review, M1). It is logged, by the error's kind and the
/// method that threw it, never its message, so a crash is more than a number in the supervisor's log; and it ends the process at once,
/// with no Windows Error Reporting dialog on the student's screen to hold it open and keep the supervisor from restarting it. Nor does
/// Windows write a report of it: the agent may hold the last minutes of a child's screen in its memory, which is never written to a disk
/// (W59-S2-AC1, ADR-0120), so what a crash leaves is the supervisor's line with its code.
/// </summary>
public static class Crashes
{
    // SEM_FAILCRITICALERRORS and SEM_NOOPENFILEERRORBOX: Windows shows no box for a critical error or a file it cannot find, and
    // fails the call instead. SEM_NOGPFAULTERRORBOX: Windows Error Reporting is not begun for a crash, so it writes neither a report nor a
    // dump of this process. A child process inherits all three.
    internal const uint QuietErrorMode = 0x0001 | 0x0002 | 0x8000;

    // WER_FAULT_REPORTING_NO_UI and WER_FAULT_REPORTING_FLAG_NOHEAP: should a report be made all the same, it shows nothing and holds no
    // heap of this process.
    private const uint NoReportingUi = 0x0020;
    private const uint NoHeap = 0x0001;

    /// <summary>Sets both, and logs any crash that follows. True when Windows took the reporting setting.</summary>
    public static bool Quietly(AgentLog log, string program)
    {
        ArgumentNullException.ThrowIfNull(log);
        _ = SetErrorMode(QuietErrorMode);
        bool reporting = WerSetFlags(NoReportingUi | NoHeap) == 0;
        AppDomain.CurrentDomain.UnhandledException += (_, crash) => log.Write($"{program} stopped on an unexpected error: {Describe(crash.ExceptionObject)}");
        return reporting;
    }

    /// <summary>The error's kind and the method that threw it, never its message, which may hold a path or a value.</summary>
    public static string Describe(object error) => error is Exception exception
        ? $"{exception.GetType().Name} in {exception.TargetSite?.DeclaringType?.Name ?? "an unknown type"}.{exception.TargetSite?.Name ?? "an unknown method"}"
        : "something thrown that is not an exception";

    /// <summary>This process's error mode, for the tests.</summary>
    internal static uint ErrorMode() => GetErrorMode();

    /// <summary>Whether Windows Error Reporting has this process down for no dialog and no heap, for the tests.</summary>
    internal static bool ReportingShowsNothing() => WerGetFlags(-1, out uint flags) == 0 && (flags & NoReportingUi) != 0 && (flags & NoHeap) != 0;

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetErrorMode(uint mode);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetErrorMode();

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WerSetFlags(uint flags);

    // -1 is the current process's own handle.
    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WerGetFlags(nint process, out uint flags);
}
