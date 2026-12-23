using System.Reflection;
using Toesig.Agent.Tests;

var h = new Harness("toesig agent for windows");

// The positive control first: nothing the harness reports is trusted until it has shown it notices a failure and a skip.
HarnessSelfTests.Run(h);

// Then every other suite in this assembly, found rather than listed, so a suite cannot be dropped from the run by forgetting a
// line here: every top-level class whose name ends in "Tests" is run, in name order, and one the run cannot call (no
// `public static void Run(Harness)`) is a failure rather than a silent omission.
(List<MethodInfo> suites, List<string> broken) = Suites.Find(
    typeof(Harness).Assembly.GetTypes().Where(t => !t.IsNested && t != typeof(HarnessSelfTests)));

h.Section("suites found");
h.Expect(suites.Count > 0, $"at least one suite besides the positive control ({suites.Count} found)");
h.Expect(broken.Count == 0, broken.Count == 0
    ? "every class named for tests can be run"
    : "named for tests but with no public static void Run(Harness): " + string.Join(", ", broken));

// A builder's own iterations may name the suites to run in TOESIG_TEST_ONLY (class names, separated by commas). Every other suite is
// then recorded as a skip, never left out quietly, and a skip fails the run wherever CI is set, so a filtered run cannot pass as CI's.
string? only = Environment.GetEnvironmentVariable("TOESIG_TEST_ONLY");
HashSet<string>? chosen = string.IsNullOrWhiteSpace(only) ? null : [.. only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
if (chosen is not null)
{
    h.Section("suites named in TOESIG_TEST_ONLY");
    string[] unknown = [.. chosen.Where(name => !suites.Any(run => run.DeclaringType!.Name == name))];
    h.Expect(unknown.Length == 0, unknown.Length == 0 ? "every suite it names exists" : "it names suites that do not exist: " + string.Join(", ", unknown));
}

foreach (MethodInfo run in suites)
{
    string name = run.DeclaringType!.Name;
    if (chosen is not null && !chosen.Contains(name))
    {
        h.Section(name);
        h.Skip($"{name} was not run: TOESIG_TEST_ONLY names other suites");
        continue;
    }

    h.RunSuite(name, harness => run.Invoke(null, [harness]));
}

int code = h.Finish();

// A filtered run is never the whole program: one that otherwise passed says so and ends with a code of its own, 3, so a filter left set in
// a shell cannot pass as the whole run where CI is not set either (the security review of W50, S8).
if (chosen is not null && code == 0 && h.FailureCount == 0)
{
    Console.WriteLine($"TOESIG_TEST_ONLY named {chosen.Count} suite(s): this was not the whole program, so it ends with code 3");
    return 3;
}

// A recorded failure fails the run even if the harness's own verdict were broken, which the positive control can report but
// not enforce.
return h.FailureCount > 0 ? 1 : code;
