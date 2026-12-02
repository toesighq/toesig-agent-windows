using System.Reflection;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC7) The distribution tier the agent says it was installed under (ADR-0081 decision 5): a property of the build, written
/// as an assembly attribute by the installer's build and read at the start; absent or unrecognised it is DEVELOPER, so no local or test
/// build claims a family's tier. The hello that carries it is RelayConnectionTests'.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DistributionTierTests
{
    public static void Run(Harness h)
    {
        h.Section("the tier is the build's, DEVELOPER unless the build says otherwise (ADR-0081 decision 5)");

        h.Equal(DistributionTier.Parse("FAMILY"), "FAMILY", "a family build says FAMILY");
        h.Equal(DistributionTier.Parse("IN_PERSON"), "IN_PERSON", "an in-person build says IN_PERSON");
        h.Equal(DistributionTier.Parse(" FAMILY "), "FAMILY", "spaces around it are not part of it, as on macOS");
        h.Equal(DistributionTier.Parse(null), "DEVELOPER", "a build that says nothing is a developer's");
        h.Equal(DistributionTier.Parse("family"), "DEVELOPER", "and so is one that says something else, a tier in the wrong case among them");
        h.Equal(DistributionTier.Parse("ADMIN"), "DEVELOPER", "or a tier that does not exist");
        h.Equal(DistributionTier.Of(typeof(DistributionTierTests).Assembly), "DEVELOPER", "an assembly carrying no tier, as every local and test build does, is a developer's");
        h.Equal(DistributionTier.Of(null), "DEVELOPER", "and no assembly at all is one too");

        // An assembly as the installer's build writes it: the attribute names the tier.
        var family = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("toesig-tier-family"), System.Reflection.Emit.AssemblyBuilderAccess.Run);
        family.SetCustomAttribute(new System.Reflection.Emit.CustomAttributeBuilder(typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!, ["ToesigDistributionTier", "FAMILY"]));
        h.Equal(DistributionTier.Of(family), "FAMILY", "an assembly whose build named a tier says it");

        h.Section("every tier and every permission makes a hello the schema copy takes (ADR-0081)");

        bool all = true;
        foreach (string tier in (string[])["DEVELOPER", "IN_PERSON", "FAMILY"])
        {
            foreach (string permission in (string[])["unknown", "granted", "denied"])
            {
                all &= AgentHello.Problem(AgentHello.Build(Guid.NewGuid(), Guid.NewGuid(), "0.1.0", tier, permission)) is null;
            }
        }

        h.Expect(all, "each of the three tiers with each of the three permissions, so no value the agent can send keeps its hello unsent");

        LaunchConfiguration where = LaunchConfiguration.Create("https://api.example.invalid", "wss://api.example.invalid/ws", Guid.NewGuid().ToString("D"), [Convert.ToBase64String(new byte[32])], null).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(Path.GetTempPath(), "toesig-tier-" + Guid.NewGuid().ToString("N")));
        h.Expect(new RelayConnection(where, store, "0.1.0").Tier == "DEVELOPER" && new RelayConnection(where, store, "0.1.0") { Tier = "FAMILY" }.Tier == "FAMILY", "a connection names DEVELOPER unless given a tier, and the tier it is given");
        h.Expect(new RelayConnection(where, store, "0.1.0") { Tier = "Family" }.Tier == "DEVELOPER", "and a tier the protocol does not know is read as DEVELOPER, never sent to fail the schema");
    }
}
