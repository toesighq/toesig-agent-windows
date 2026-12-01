using System.Reflection;

namespace Toesig.Agent.Tests;

/// <summary>
/// Finds the suites among the classes given: each class named for tests must have <c>public static void Run(Harness)</c>. One so
/// named without it is reported as broken, not skipped, so a suite cannot drop out of the run through a mistyped signature.
/// </summary>
internal static class Suites
{
    public static (List<MethodInfo> Runnable, List<string> Broken) Find(IEnumerable<Type> types)
    {
        var runnable = new List<MethodInfo>();
        var broken = new List<string>();
        foreach (Type type in types.Where(t => t.IsClass && t.Name.EndsWith("Tests", StringComparison.Ordinal)).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            MethodInfo? run = type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, [typeof(Harness)]);
            if (run is null || run.ReturnType != typeof(void))
            {
                broken.Add(type.Name);
            }
            else
            {
                runnable.Add(run);
            }
        }

        return (runnable, broken);
    }
}
