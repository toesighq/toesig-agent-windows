namespace Toesig.Agent.Core;

/// <summary>
/// Whether this is a development build, which may use the dev stack's plain addresses and trust anchor, or a release. A property,
/// not a constant: a constant is copied into every assembly that uses it, so code compiled against a development build of this
/// library would go on believing it was one whatever library it ran with.
/// </summary>
public static class BuildKind
{
#if TOESIG_DEVELOPMENT
    public static bool IsDevelopment => true;
#else
    public static bool IsDevelopment => false;
#endif
}
