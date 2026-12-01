namespace Toesig.Agent.Tests;

/// <summary>
/// The positive control, run before anything else: a harness that cannot fail proves nothing, so prove it notices a failure
/// and a skip before trusting any "ok" it prints.
/// </summary>
internal static class HarnessSelfTests
{
    public static void Run(Harness h)
    {
        h.Section("positive control (a harness that cannot fail proves nothing)");

        var nested = new Harness("self-test", quiet: true);
        nested.Expect(false, "a deliberately false assertion");
        h.Equal(nested.FailureCount, 1, "the harness records a failed assertion");
        h.Equal(nested.FinishQuietly(), 1, "and a run with a failure exits non-zero");

        nested.Expect(true, "a true assertion");
        h.Equal(nested.PassCount, 1, "the harness records a passing assertion");

        // A skipped check is not a passed one.
        var skipper = new Harness("self-test skip", quiet: true, failOnSkip: false);
        skipper.Skip("no desktop session");
        h.Equal(skipper.SkipCount, 1, "the harness records a skip");
        h.Equal(skipper.PassCount, 0, "and a skip is not counted as a pass");
        h.Equal(skipper.FinishQuietly(), 0, "a skip is allowed where a desktop may be missing (a terminal with no session)");

        var strict = new Harness("self-test strict", quiet: true, failOnSkip: true);
        strict.Expect(true, "a true assertion");
        strict.Skip("no desktop session");
        h.Equal(strict.FinishQuietly(), 1, "and it fails a run that does not allow skips, as CI does not");

        // A section that checked nothing proved nothing: a suite whose checks were all deleted, or that returned early.
        var empty = new Harness("self-test empty section", quiet: true, failOnSkip: false);
        empty.Section("a section with no checks");
        empty.Section("a section with one");
        empty.Expect(true, "a true assertion");
        h.Equal(empty.FinishQuietly(), 1, "a section that ran no checks fails the run");
        h.Equal(empty.FailureCount, 1, "and only that section is counted against it");

        // A suite that throws is a failure, and the suites after it still run: a crash must not hide what they would find.
        var crashing = new Harness("self-test crash", quiet: true, failOnSkip: false);
        bool laterRan = false;
        crashing.RunSuite("a suite that throws", _ => throw new InvalidOperationException("planted"));
        crashing.RunSuite("a later suite", inner =>
        {
            laterRan = true;
            inner.Section("after the crash");
            inner.Expect(true, "a true assertion");
        });
        h.Equal(crashing.FailureCount, 1, "a suite that throws is recorded as a failure");
        h.Expect(laterRan, "and the suites after it still run");
        h.Equal(crashing.FinishQuietly(), 1, "and the run fails");
    }
}
