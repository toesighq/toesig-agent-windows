using System.Reflection;

namespace Toesig.Agent.Tests;

/// <summary>
/// The test harness: no framework and no package. Every assertion must be able to fail, and the run proves it first:
/// <see cref="HarnessSelfTests"/> fails on purpose inside a nested harness and checks that the harness noticed. A green run
/// that cannot go red proves nothing, and neither does a section that checked nothing.
/// </summary>
internal sealed class Harness
{
    private readonly List<string> _failures = [];
    private readonly List<string> _skips = [];
    private readonly string _label;
    private readonly bool _quiet;

    // Whether a skip fails the run. On wherever CI is set to anything but "false" or "0": a run that skipped its window tests has
    // proved nothing about windows, and "all passed" would say otherwise.
    private readonly bool _failOnSkip;

    private string? _section;
    private int _sectionChecks;

    public Harness(string label, bool quiet = false, bool? failOnSkip = null)
    {
        _label = label;
        _quiet = quiet;
        _failOnSkip = failOnSkip ?? IsCi();
    }

    public int PassCount { get; private set; }

    public int FailureCount => _failures.Count;

    public int SkipCount => _skips.Count;

    /// <summary>Starts a section. A section that records no check before the next one, or before the end, is a failure.</summary>
    public void Section(string name)
    {
        CloseSection();
        _section = name;
        _sectionChecks = 0;
        if (!_quiet)
        {
            Console.WriteLine();
            Console.WriteLine($"== {name}");
        }
    }

    /// <summary>A check that could not run here. Not a pass: it is counted on its own, and fails the run where skips are not allowed.</summary>
    public void Skip(string why)
    {
        _sectionChecks++;
        _skips.Add(why);
        if (!_quiet)
        {
            Console.WriteLine($"  SKIP  {why}");
        }
    }

    public void Expect(bool condition, string what)
    {
        _sectionChecks++;
        if (condition)
        {
            PassCount++;
            if (!_quiet)
            {
                Console.WriteLine($"  ok    {what}");
            }
        }
        else
        {
            Fail(what);
        }
    }

    public void Equal<T>(T actual, T expected, string what)
    {
        bool same = EqualityComparer<T>.Default.Equals(actual, expected);
        Expect(same, same ? what : $"{what} (expected {expected}, got {actual})");
    }

    /// <summary>
    /// Runs one suite. A suite that throws is a failure, named with what it threw, and the run goes on: one crash must not hide
    /// what the suites after it would have found. A suite that records no check at all is a failure too: it returned early, or its
    /// checks were deleted, and either way it proved nothing.
    /// </summary>
    public void RunSuite(string name, Action<Harness> suite)
    {
        int before = PassCount + _failures.Count + _skips.Count;
        try
        {
            suite(this);
        }
        catch (Exception thrown)
        {
            Exception cause = thrown is TargetInvocationException { InnerException: { } inner } ? inner : thrown;
            Fail($"{name} threw {cause.GetType().Name}: {cause.Message}");

            // The throw is the failure; the section it interrupted is not reported a second time as one that ran no checks.
            _section = null;
            return;
        }

        if (PassCount + _failures.Count + _skips.Count == before)
        {
            Fail($"{name} ran no checks");
        }
    }

    /// <summary>Prints the result and returns the process exit code: non-zero when anything failed, so CI and a shell both see it.</summary>
    public int Finish()
    {
        CloseSection();
        int code = Verdict();
        if (_failures.Count > 0)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine($"{_label}: {_failures.Count} failed");
        }
        else if (code != 0)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine($"{_label}: {_skips.Count} check group(s) were skipped, and this run does not allow skips.");
        }
        else
        {
            string skipped = _skips.Count == 0 ? "" : $", {_skips.Count} skipped";
            Console.WriteLine();
            Console.WriteLine($"{_label}: {PassCount} checks passed{skipped}");
        }

        return code;
    }

    /// <summary><see cref="Finish"/> without printing, so the harness can be asked what it would have decided.</summary>
    public int FinishQuietly()
    {
        CloseSection();
        return Verdict();
    }

    private static bool IsCi()
    {
        string? ci = Environment.GetEnvironmentVariable("CI");
        return !string.IsNullOrEmpty(ci) && ci != "0" && !string.Equals(ci, "false", StringComparison.OrdinalIgnoreCase);
    }

    private void CloseSection()
    {
        if (_section is not null && _sectionChecks == 0)
        {
            Fail($"section \"{_section}\" ran no checks");
        }

        _section = null;
    }

    private void Fail(string what)
    {
        _failures.Add(what);
        if (!_quiet)
        {
            Console.Error.WriteLine($"  FAIL  {what}");
        }
    }

    // The one place that decides whether a run passed; Finish and FinishQuietly both ask it, so a test of one tests the other.
    private int Verdict()
    {
        if (_failures.Count > 0)
        {
            return 1;
        }

        return _skips.Count == 0 || !_failOnSkip ? 0 : 1;
    }
}
