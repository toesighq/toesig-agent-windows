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

foreach (MethodInfo run in suites)
{
    h.RunSuite(run.DeclaringType!.Name, harness => run.Invoke(null, [harness]));
}

int code = h.Finish();

// A recorded failure fails the run even if the harness's own verdict were broken, which the positive control can report but
// not enforce.
return h.FailureCount > 0 ? 1 : code;
