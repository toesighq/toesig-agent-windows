using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W42-S2-AC4) A consent withdrawal's steps on this computer (ADR-0022, W35-S22-AC1), held to what the independent review before the first release to a
/// family found (W35-S18-AC6, R2-3): a throw in removing the startup entry or in showing the household's notice left the agent connected,
/// heartbeating and answering nothing, since the program waits for the withdrawal's steps to say it may stop.
/// </summary>
internal static class WithdrawalStepsTests
{
    public static void Run(Harness h)
    {
        h.Section("a withdrawal's steps always let the agent stop, the household's notice handed over first, whatever removing the startup entry or showing the notice throws (W35-S18-AC6's review, R2-3)");

        var order = new List<string>();
        SelfDisable? toldWith = null;
        var notice = new TaskCompletionSource();
        Attempt(() => WithdrawalSteps.Run(
            () =>
            {
                order.Add("disable");
                return SelfDisable.Removed;
            },
            disabled =>
            {
                order.Add("tell");
                toldWith = disabled;
                return notice.Task;
            },
            shown => order.Add(ReferenceEquals(shown, notice.Task) ? "told the notice" : "told something else"),
            () => order.Add("stopped"),
            _ => { }));
        h.Expect(order.SequenceEqual(["disable", "tell", "told the notice", "stopped"]) && toldWith == SelfDisable.Removed, "in order: the entry removed, the household told what came of it, the notice handed over, and only then the agent let stop");

        var thrown = new List<string>();
        var lines = new List<string>();
        SelfDisable? afterThrow = null;
        Exception? escaped = Attempt(() => WithdrawalSteps.Run(
            () => throw new ArgumentException("the entry named a path Windows would not read"),
            disabled =>
            {
                afterThrow = disabled;
                thrown.Add("tell");
                return Task.CompletedTask;
            },
            _ => thrown.Add("told"),
            () => thrown.Add("stopped"),
            lines.Add));
        h.Expect(escaped is null && thrown.SequenceEqual(["tell", "told", "stopped"]), "an entry whose removal throws: the household is still told and the agent still stops, nothing thrown");
        h.Expect(afterThrow == SelfDisable.NotRemoved && lines.Any(l => l.Contains("could not be removed", StringComparison.Ordinal)), "and the household is told Toesig may start again, since nothing shows it will not; said in the log");

        var unshown = new List<string>();
        Task? handed = null;
        escaped = Attempt(() => WithdrawalSteps.Run(
            () => SelfDisable.Removed,
            _ => throw new InvalidOperationException("the interface thread has gone"),
            shown => handed = shown,
            () => unshown.Add("stopped"),
            lines.Add));
        h.Expect(escaped is null && unshown.SequenceEqual(["stopped"]) && handed is { IsCompleted: true }, "a notice that throws as it is shown: the agent still stops, with nothing left for it to wait on");
        h.Expect(lines.Any(l => l.Contains("could not be told", StringComparison.Ordinal)), "and that the household could not be told is said in the log");
    }

    private static Exception? Attempt(Action run)
    {
        try
        {
            run();
            return null;
        }
#pragma warning disable CA1031 // What the steps let escape is what is checked.
        catch (Exception error)
#pragma warning restore CA1031
        {
            return error;
        }
    }
}
