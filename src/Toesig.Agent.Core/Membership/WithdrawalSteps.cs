using Toesig.Agent.Core.Setup;

namespace Toesig.Agent.Core.Membership;

/// <summary>
/// A consent withdrawal's steps on this computer, once the session has let go of any membership (ADR-0022, W35-S22-AC1): this copy's startup
/// entry removed first, so it does not start again at the next sign-in; then the household told, in a notice that says so when the entry could
/// not be removed; then the agent let stop. Whatever removing the entry or showing the notice throws, the agent still stops: until 2026-12-15 a
/// throw in either left it connected and heartbeating, answering nothing, since the program waits for these steps before it ends (the
/// independent review before the first release to a family, W35-S18-AC6, R2-3).
/// </summary>
public static class WithdrawalSteps
{
    /// <summary>
    /// Runs the steps: <paramref name="disable"/>, then <paramref name="tell"/> with what it came to, its notice handed to
    /// <paramref name="told"/>, and then <paramref name="stopped"/>, which always runs. A removal that threw is told as one that did not
    /// happen, since nothing shows it did; a notice that threw is handed over as finished, so nothing waits on it.
    /// </summary>
    public static void Run(Func<SelfDisable> disable, Func<SelfDisable, Task> tell, Action<Task> told, Action stopped, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(disable);
        ArgumentNullException.ThrowIfNull(tell);
        ArgumentNullException.ThrowIfNull(told);
        ArgumentNullException.ThrowIfNull(stopped);
        ArgumentNullException.ThrowIfNull(log);
        try
        {
            SelfDisable disabled;
            try
            {
                disabled = disable();
            }
#pragma warning disable CA1031 // Whatever removing the entry threw, the household is still told and the agent still stops.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log($"the startup entry could not be removed for the withdrawal ({error.GetType().Name}), so the household is told Toesig may start again");
                disabled = SelfDisable.NotRemoved;
            }

            Task shown;
            try
            {
                shown = tell(disabled);
            }
#pragma warning disable CA1031 // A notice that could not be shown is said, and the agent still stops.
            catch (Exception error)
#pragma warning restore CA1031
            {
                log($"the household could not be told of the withdrawal ({error.GetType().Name})");
                shown = Task.CompletedTask;
            }

            told(shown);
        }
        finally
        {
            stopped();
        }
    }
}
