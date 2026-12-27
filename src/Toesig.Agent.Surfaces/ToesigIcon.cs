using System.Drawing;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// Toesig's picture for a window with a place in the taskbar (W55-S3-AC1): Windows Forms gives every window a picture of its own, never the
/// program's, so each window that shows there takes this one. The same file the programs carry.
/// </summary>
internal static class ToesigIcon
{
    private static readonly Lazy<Icon> _icon = new(() =>
    {
        using Stream file = typeof(ToesigIcon).Assembly.GetManifestResourceStream("Toesig.Agent.Surfaces.Toesig.ico") ?? throw new InvalidOperationException("this library was built without its icon");
        return new Icon(file);
    });

    /// <summary>The one picture, kept for as long as the program runs: a window never lets its picture go, and none may be let go under it.</summary>
    public static Icon Shared => _icon.Value;
}
