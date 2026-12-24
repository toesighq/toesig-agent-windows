using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S22-AC10) Every surface the student sees is drawn on the one interface thread the agent makes (W26-S2-AC1, the Mac's "from one
/// place"): no surface can be made without being handed that thread, none makes one of its own, and the agent's program makes exactly one
/// and hands it to each surface it makes. Setup is its own program, with a thread of its own, and is not one of these.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class OneThreadTests
{
    private static readonly string[] _surfaces = ["WindowsChatPanel", "WindowsExamNotice", "WindowsExamQuestion", "WindowsIndicator", "WindowsStatusIcon", "WindowsStudentNotice", "WindowsWithdrawalNotice"];

    public static void Run(Harness h)
    {
        h.Section("every surface the agent shows is drawn on its one interface thread, handed to each, never made by any (W35-S22-AC10, as W26-S2-AC1)");

        Assembly assembly = typeof(InterfaceThread).Assembly;
        Type[] found = [.. assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false, IsNested: false } && type.Name.StartsWith("Windows", StringComparison.Ordinal) && typeof(IDisposable).IsAssignableFrom(type))];
        h.Expect(found.Select(type => type.Name).Order(StringComparer.Ordinal).SequenceEqual(_surfaces), $"the surfaces are the seven this test names (the notice of what the block list did since W52-S15), so one added is seen here ({string.Join(", ", found.Select(type => type.Name).Order(StringComparer.Ordinal))})");
        string[] unhanded = [.. found.Where(type => type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Any(made => made.GetParameters() is not [{ ParameterType: var first }, ..] || first != typeof(InterfaceThread))).Select(type => type.Name)];
        h.Expect(unhanded.Length == 0, unhanded.Length == 0 ? "each can be made only by handing it the interface thread: it is every constructor's first parameter" : "made without being handed the interface thread: " + string.Join(", ", unhanded));

        string root = Repository.Root();
        string[] making = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Toesig.Agent.Surfaces"), "*.cs")
            .Where(file => !file.EndsWith("InterfaceThread.cs", StringComparison.Ordinal) && File.ReadAllText(file).Contains("new InterfaceThread(", StringComparison.Ordinal))
            .Select(Path.GetFileName)!];
        h.Expect(making.Length == 0, making.Length == 0 ? "and none makes an interface thread of its own" : "a surface that makes its own interface thread: " + string.Join(", ", making));

        string program = File.ReadAllText(Path.Combine(root, "src", "Toesig.Agent", "Program.cs"));
        int threads = Regex.Count(program, @"new InterfaceThread\(");
        h.Expect(threads == 1, $"the agent's program makes exactly one interface thread ({threads})");
        string[] given = [.. _surfaces.Where(name => name != "WindowsExamNotice").Where(name => !Regex.IsMatch(program, @"new " + name + @"\(\s*_ui!?\s*[,)]"))];
        bool examGiven = Regex.IsMatch(program, @"WindowsExamMode\.Make\(\s*_ui!?\s*,") && Regex.IsMatch(File.ReadAllText(Path.Combine(root, "src", "Toesig.Agent.Surfaces", "WindowsExamMode.cs")), @"new WindowsExamNotice\(ui,");
        h.Expect(given.Length == 0 && examGiven, given.Length == 0 && examGiven ? "and hands that thread to every surface it makes, the exam's notice through the exam's own maker" : "a surface the program makes without its one thread: " + string.Join(", ", given) + (examGiven ? "" : " (the exam's notice)"));
    }
}
