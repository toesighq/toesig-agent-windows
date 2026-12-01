namespace Toesig.Agent.Tests;

/// <summary>
/// The test harness: no framework and no package. Every assertion must be able to fail, and the run proves it first:
/// <see cref="HarnessSelfTests"/> fails on purpose inside a nested harness and checks that the harness noticed. A green run
/// that cannot go red proves nothing.
/// </summary>
internal sealed class Harness
{
    private readonly List<string> _failures = [];
    private readonly List<string> _skips = [];
    private readonly string _label;
    private readonly bool _quiet;

    // Whether a skip fails the run. On wherever CI is set: a run that skipped its window tests has proved nothing about
    // windows, and "all passed" would say otherwise.
    private readonly bool _failOnSkip;

    public Harness(string label, bool quiet = false, bool? failOnSkip = null)
    {
        _label = label;
        _quiet = quiet;
        _failOnSkip = failOnSkip ?? Environment.GetEnvironmentVariable("CI") is not null;
    }

    public int PassCount { get; private set; }

    public int FailureCount => _failures.Count;

    public int SkipCount => _skips.Count;

    public void Section(string name)
    {
        if (!_quiet)
        {
            Console.WriteLine();
            Console.WriteLine($"== {name}");
        }
    }

    /// <summary>A check that could not run here. Not a pass: it is counted on its own, and fails the run where skips are not allowed.</summary>
    public void Skip(string why)
    {
        _skips.Add(why);
        if (!_quiet)
        {
            Console.WriteLine($"  SKIP  {why}");
        }
    }

    public void Expect(bool condition, string what)
    {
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
            _failures.Add(what);
            if (!_quiet)
            {
                Console.Error.WriteLine($"  FAIL  {what}");
            }
        }
    }

    public void Equal<T>(T actual, T expected, string what)
    {
        bool same = EqualityComparer<T>.Default.Equals(actual, expected);
        Expect(same, same ? what : $"{what} (expected {expected}, got {actual})");
    }

    /// <summary>Prints the result and returns the process exit code: non-zero when anything failed, so CI and a shell both see it.</summary>
    public int Finish()
    {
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
    public int FinishQuietly() => Verdict();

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
