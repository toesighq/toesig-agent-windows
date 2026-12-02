using System.Reflection;

namespace Toesig.Agent.Core.Connection;

/// <summary>
/// The distribution tier the agent says it was installed under (W35-S4-AC7, ADR-0081 decision 5): a property of the build, which the
/// installer's build writes as the agent's assembly attribute <c>ToesigDistributionTier</c>. Absent or unrecognised it is DEVELOPER, as
/// on macOS, so no local or test build claims what families are given. The server records it and acts on nothing it says.
/// </summary>
public static class DistributionTier
{
    /// <summary>The name of the assembly attribute that carries the tier.</summary>
    public const string MetadataKey = "ToesigDistributionTier";

    private const string Developer = "DEVELOPER";

    private static readonly string[] _tiers = [Developer, "IN_PERSON", "FAMILY"];

    /// <summary>The tier a build named, or DEVELOPER when it named none the protocol knows.</summary>
    public static string Parse(string? named) =>
        named?.Trim() is { } tier && Array.IndexOf(_tiers, tier) >= 0 ? tier : Developer;

    /// <summary>The tier an assembly's build named in its attribute, or DEVELOPER.</summary>
    public static string Of(Assembly? assembly) =>
        Parse(assembly?.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(attribute => attribute.Key == MetadataKey)?.Value);
}
