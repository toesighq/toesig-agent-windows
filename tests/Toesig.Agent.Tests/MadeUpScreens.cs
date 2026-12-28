using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// This computer's displays, for a test to plug in and out. As Windows does, it names them in their order, gives nothing of one that is not
/// there, and can fail to say.
/// </summary>
internal sealed class MadeUpScreens(params ILiveVideoScreen[] attached) : ILiveVideoScreens
{
    private readonly Lock _gate = new();
    private (string Name, ILiveVideoScreen Screen)[] _attached = [.. attached.Select((screen, at) => ($"display {(char)('A' + at)}", screen))];

    /// <summary>Whether Windows does not say which displays there are.</summary>
    public volatile bool Silent;

    /// <summary>Whether Windows names no display for a moment, though it lists them.</summary>
    public volatile bool Unnamed;

    /// <summary>The displays now, by name and in their order.</summary>
    public void Attach(params (string Name, ILiveVideoScreen Screen)[] now)
    {
        lock (_gate)
        {
            _attached = now;
        }
    }

    public string Arrangement()
    {
        lock (_gate)
        {
            return Silent || Unnamed ? "" : string.Join("|", _attached.Select(display => display.Name));
        }
    }

    public int Count()
    {
        lock (_gate)
        {
            return Silent ? throw new ComFailedException("CreateDXGIFactory1 failed with 0x887A0022") : _attached.Length;
        }
    }

    public ILiveVideoScreen Display(int index) => new Numbered(this, index);

    private ILiveVideoScreen? At(int index)
    {
        lock (_gate)
        {
            return index < _attached.Length ? _attached[index].Screen : null;
        }
    }

    // Whichever display has the number at each call, as Desktop Duplication's.
    private sealed class Numbered(MadeUpScreens screens, int index) : ILiveVideoScreen
    {
        public (int Width, int Height)? SizeFor(int maximumWidth) => screens.At(index)?.SizeFor(maximumWidth);

        public Nv12Frame? Take(int maximumWidth) => (screens.At(index) ?? throw new CaptureInterruptedException("no display is attached now")).Take(maximumWidth);

        public void Restart() => screens.At(index)?.Restart();
    }
}
