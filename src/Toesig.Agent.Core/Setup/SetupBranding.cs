using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Core.Setup;

/// <summary>
/// The school's branding as setup has it (ADR-0086 decision 6, W50-S8): the cache kept for the school this computer is set up for, which
/// setup knows only once the enrolment code has decided it (D149), or from what was kept when it is reopened. Until then there is none,
/// so the window and the indicator's preview show Toesig's own colours and never another school's. Read on the window's thread and set
/// from setup's steps, so the cache is swapped whole.
/// </summary>
public sealed class SetupBranding(string folder)
{
    private ThemeCache? _cache;

    /// <summary>The cache for the school this computer is set up for, or null while setup knows none.</summary>
    public ThemeCache? Cache => Volatile.Read(ref _cache);

    /// <summary>From now on, the branding kept for <paramref name="school"/>.</summary>
    public void For(Guid school)
    {
        if (Cache?.Tenant != school)
        {
            Volatile.Write(ref _cache, new ThemeCache(folder, school));
        }
    }

    /// <summary>The branding kept for the school setup knows, or null with none known or none kept.</summary>
    public ThemeTokens? Read() => Cache?.Read();
}
