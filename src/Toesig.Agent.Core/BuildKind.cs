namespace Toesig.Agent.Core;

/// <summary>Whether this is a development build, which may use the dev stack's plain addresses and trust anchor, or a release.</summary>
public static class BuildKind
{
#if TOESIG_DEVELOPMENT
    public const bool IsDevelopment = true;
#else
    public const bool IsDevelopment = false;
#endif
}
