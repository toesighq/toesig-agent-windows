using System.Reflection;
using Toesig.Agent.Core.Connection;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC7) The distribution tier the agent says it was installed under (ADR-0081 decision 5): a property of the build, written
/// as an assembly attribute by the installer's build and read at the start; absent or unrecognised it is DEVELOPER, so no local or test
/// build claims a family's tier. The hello that carries it is RelayConnectionTests'.
/// </summary>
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
    }
}
