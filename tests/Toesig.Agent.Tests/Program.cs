using System.Reflection;
using Toesig.Agent.Tests;

var h = new Harness("toesig agent for windows");

// The positive control first: nothing the harness reports is trusted until it has shown it notices a failure and a skip.
HarnessSelfTests.Run(h);

// Then every other suite in this assembly, found rather than listed, so a suite cannot be dropped from the run by forgetting a
// line here: any static class whose name ends in "Tests" and has `static void Run(Harness)` is run, in name order.
var suites = typeof(Harness).Assembly.GetTypes()
    .Where(t => t is { IsClass: true, IsAbstract: true, IsSealed: true } && t.Name.EndsWith("Tests", StringComparison.Ordinal))
    .Where(t => t != typeof(HarnessSelfTests))
    .OrderBy(t => t.Name, StringComparer.Ordinal)
    .Select(t => t.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, [typeof(Harness)]))
    .OfType<MethodInfo>()
    .ToList();

h.Section("suites found");
h.Expect(suites.Count > 0, $"at least one suite besides the positive control ({suites.Count} found)");

foreach (MethodInfo run in suites)
{
    h.RunSuite(run.DeclaringType!.Name, harness => run.Invoke(null, [harness]));
}

int code = h.Finish();

// A recorded failure fails the run even if the harness's own verdict were broken, which the positive control can report but
// not enforce.
return h.FailureCount > 0 ? 1 : code;
