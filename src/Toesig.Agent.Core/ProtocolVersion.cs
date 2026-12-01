namespace Toesig.Agent.Core;

/// <summary>The version of the wire protocol this agent speaks, as it appears on the wire.</summary>
public static class ProtocolVersion
{
    /// <summary>"MAJOR.MINOR". It must equal <c>protocol/VERSION</c>, the version the schema copy was taken at.</summary>
    public const string Current = "1.16";
}
