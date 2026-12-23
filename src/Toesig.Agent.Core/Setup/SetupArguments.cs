using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// Setup's command line (ADR-0076 items 2 and 5): <c>setup --server ... --relay ... [--tenant ...] --pin ...</c> from the installer, never
/// the enrolment code, which the parent types in the window. The school is optional, as on the Mac's setup command (W50-S8, D149): the
/// enrolment code decides it, and the server names it when the code is redeemed; one given is held to the rules it always was, and the
/// server, the relay and the pins are still required. An argument setup does not know is refused by its position, never repeated, so a
/// code given by mistake is never written to the log.
/// </summary>
public static class SetupArguments
{
    /// <summary>Whether the command line asks for setup.</summary>
    public static bool Asked(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Count > 0 && string.Equals(args[0], "setup", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The configuration the command line gives, or its problems; null when it gives none (setup opened again by the parent).</summary>
    public static LaunchConfigurationResult? Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? server = null, relay = null, tenant = null, anchor = null;
        var pins = new List<string?>();
        for (int i = 1; i < args.Count; i++)
        {
            string? value = i + 1 < args.Count ? args[i + 1] : null;
            bool known = true;
            switch (args[i])
            {
                case "--server":
                    server = value;
                    break;
                case "--relay":
                    relay = value;
                    break;
                case "--tenant":
                    tenant = value;
                    break;
                case "--pin":
                    pins.Add(value);
                    break;
                case "--trust-anchor" when BuildKind.IsDevelopment:
                    anchor = value;
                    break;
                default:
                    known = false;
                    break;
            }

            if (!known)
            {
                return new LaunchConfigurationResult(null, [$"setup does not know its argument number {i}"]);
            }

            if (value is null || value.StartsWith("--", StringComparison.Ordinal))
            {
                return new LaunchConfigurationResult(null, [$"setup's argument number {i} has no value"]);
            }

            i++;
        }

        return server is null && relay is null && tenant is null && pins.Count == 0 ? null : LaunchConfiguration.CreateForSetup(server, relay, tenant, pins, anchor);
    }
}
