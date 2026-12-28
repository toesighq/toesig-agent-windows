using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Core.Capture.Windows;

/// <summary>What the source does with what Windows answered when asked for a frame (ADR-0082 decision 2).</summary>
internal enum FrameAction
{
    /// <summary>Windows says nothing changed and a picture at this width is kept: hand it back as unchanged.</summary>
    UseKept,

    /// <summary>Nothing changed, but no picture at this width is kept: read the copy on the card again at this width.</summary>
    RereadCopy,

    /// <summary>A new frame: copy it on the card and make the picture from it.</summary>
    CopyNew,

    /// <summary>Windows has given no frame of the screen yet (the first frame of a duplication reads blank until something is drawn).</summary>
    NoPictureYet,

    /// <summary>The desktop went where the agent cannot follow (the lock screen, the secure desktop, another user).</summary>
    Interrupted,

    /// <summary>The graphics card was removed or reset: everything opened on it is closed and opened again.</summary>
    ResetDevice,

    /// <summary>Anything else that failed.</summary>
    Failed,
}

/// <summary>
/// The capture source on Windows (ADR-0082): DXGI Desktop Duplication, one duplication per display on the adapter that drives it, asked
/// for a frame only when the loop asks. The frame is halved on the graphics card to the smallest halving still at least the send width,
/// only that copy is read back, and it is scaled here to the send width; nothing full-size is read, kept or sent. A picture is kept for
/// its display and width and handed back only while Windows reports no change. Any failure forgets every picture and copy kept for that
/// display, and a lost graphics card closes everything opened on it. A study room keeps only its study browsers' visible windows, the
/// rest black (StudyMask, W35-S5-AC6), and is a gap, never the desktop, when none is visible (ADR-0020). A rotated display is refused rather than sent on its side. Live video takes each display
/// from the same duplication (one process may hold only one of a display), at its own rate, as NV12 at a halving the card made (ADR-0089
/// decision 1); the stills and live video each keep their own account of the frame they last took, so neither takes a change the other saw
/// as no change. Every call holds one lock (DXGI's objects may be used from any thread, one at a time), and the stills' pictures are
/// encoded only on the capture thread, which keeps Windows Imaging Component's factory there.
/// </summary>
/// <remarks>
/// <see cref="Discard"/> lists the displays again and forgets every kept picture. It keeps a display's open duplication and the last
/// frame copied on its card when it is the same output as before (same name, adapter and position): that copy is still the screen as it
/// is, because Windows counts every change between asks and ends the duplication ("access lost") at every desktop switch and mode change,
/// which closes it here. Without that copy a screen on which nothing is drawn could give no picture at all, since the first frame of a new
/// duplication reads blank.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class DesktopDuplicationSource : ICaptureSource, ILiveVideoScreens, IRecordingScreen, IDisposable
{
    private const int NotCurrentlyAvailable = unchecked((int)0x887A0022);
    private const int DeviceRemoved = unchecked((int)0x887A0005);
    private const int DeviceReset = unchecked((int)0x887A0007);
    private const uint Bgra = 87;

    private static readonly Guid _factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid _output1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid _texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private readonly StudyBrowsers _study;
    private readonly Lock _lock = new();
    private List<Display> _displays = [];

    /// <param name="study">The study browsers a study room may capture (ADR-0084); Windows' own signature check unless a test gives another.</param>
    public DesktopDuplicationSource(StudyBrowsers? study = null) => _study = study ?? new StudyBrowsers();
    private bool _listed;

    // The Direct3D devices this program has made, counted.
    private static long _devicesMade;

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped
    {
        public byte* Data;
        public uint RowPitch, DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize, PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerShapeInfo
    {
        public uint Type, Width, Height, Pitch;
        public int HotX, HotY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    /// <summary>
    /// The smallest halving of a frame <paramref name="width"/> wide that is still at least <paramref name="target"/> wide: 0 for the
    /// frame itself.
    /// </summary>
    internal static int Level(int width, int target)
    {
        int level = 0;
        while (level < 14 && (width >> (level + 1)) >= Math.Max(1, target))
        {
            level++;
        }

        return level;
    }

    /// <summary>What to do with Windows' answer, given what is kept (ADR-0082 decision 2); every case is in the tests.</summary>
    internal static FrameAction Decide(int result, long lastPresentTime, bool copied, int? keptWidth, int width)
    {
        if (result == Com.WaitTimeout)
        {
            return keptWidth == width ? FrameAction.UseKept : copied ? FrameAction.RereadCopy : FrameAction.NoPictureYet;
        }

        if (result is Com.AccessLost or Com.AccessDenied)
        {
            return FrameAction.Interrupted;
        }

        if (result is DeviceRemoved or DeviceReset)
        {
            return FrameAction.ResetDevice;
        }

        if (result < 0)
        {
            return FrameAction.Failed;
        }

        if (lastPresentTime == 0)
        {
            // Only the pointer moved, or nothing has been drawn since the duplication began.
            return !copied ? FrameAction.NoPictureYet : keptWidth == width ? FrameAction.UseKept : FrameAction.RereadCopy;
        }

        return FrameAction.CopyNew;
    }

    /// <summary>
    /// What the hello reports for the screen permission (ADR-0082 decision 7): <c>granted</c> when Windows lists at least one display
    /// attached to the desktop, this is not a Remote Desktop session and it is the session at the console, asked without opening a
    /// duplication and touching no source's state; otherwise <c>denied</c>, with why in <paramref name="reason"/> for the agent's log.
    /// </summary>
    public static string Permission(out string? reason)
    {
        reason = null;
        if (NativeMethods.GetSystemMetrics(0x1000) != 0)
        {
            reason = "this is a Remote Desktop session, where the screen is not captured";
            return "denied";
        }

        if (NativeMethods.ProcessIdToSessionId((uint)Environment.ProcessId, out uint session) && session != NativeMethods.WTSGetActiveConsoleSessionId())
        {
            reason = "this session is not the one at the computer's screen (another user is signed in there)";
            return "denied";
        }

        List<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)> found;
        try
        {
            found = Enumerate();
        }
        catch (ComFailedException)
        {
            reason = "Windows did not list the displays";
            return "denied";
        }

        foreach (var (adapter, output, _) in found)
        {
            IntPtr a = adapter, o = output;
            Com.Release(ref a);
            Com.Release(ref o);
        }

        if (found.Count == 0)
        {
            reason = "Windows lists no display attached to this desktop";
            return "denied";
        }

        return "granted";
    }

    /// <summary>The screen permission without its reason.</summary>
    public static string Permission() => Permission(out _);

    /// <summary>The displays now, numbered as the agent numbers them: the primary 0, then the rest by position, at most four.</summary>
    public IReadOnlyList<DisplayInfo> Displays()
    {
        lock (_lock)
        {
            Relist();
            return [.. _displays.Select(d => d.Info)];
        }
    }

    public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth)
    {
        lock (_lock)
        {
            return CaptureHeld(displayIndex, scope, maximumWidth);
        }
    }

    /// <summary>How many displays there are now, listed again: see <see cref="ILiveVideoScreens.Count"/>.</summary>
    public int Count() => Displays().Count;

    /// <summary>One display as live video takes it (W60-S7): the one of that number at each call, or none.</summary>
    ILiveVideoScreen ILiveVideoScreens.Display(int index) => new OneDisplay(this, index);

    // A display by its number, whichever has that number now. When one of several is unplugged those after it are numbered again, so for up to a
    // second, until live video sees that the displays changed and begins them again, a number may give the picture of the display that took it:
    // the same student's, encoded again from a whole picture where its size is another. A number that no display has gives none.
    private sealed class OneDisplay(DesktopDuplicationSource source, int index) : ILiveVideoScreen
    {
        public (int Width, int Height)? SizeFor(int maximumWidth) => source.SizeFor(index, maximumWidth);

        public Nv12Frame? Take(int maximumWidth)
        {
            lock (source._lock)
            {
                return source.Numbered(index).Video(maximumWidth);
            }
        }

        public void Restart()
        {
            lock (source._lock)
            {
                source._displays.FirstOrDefault(d => d.Info.Index == index)?.ForgetVideo();
            }
        }
    }

    /// <summary>The size the main display is recorded at: the largest halving of it no wider than <paramref name="maximumWidth"/>, made even.</summary>
    public (int Width, int Height)? SizeFor(int maximumWidth) => SizeFor(0, maximumWidth);

    private (int Width, int Height)? SizeFor(int index, int maximumWidth)
    {
        lock (_lock)
        {
            if (!_listed)
            {
                Relist();
            }

            if (_displays.FirstOrDefault(d => d.Info.Index == index) is not { } display)
            {
                return null;
            }

            int level = Nv12.Halving(display.Info.WidthPx, maximumWidth);
            return Nv12.SizeFor(Math.Max(1, display.Info.WidthPx >> level), Math.Max(1, display.Info.HeightPx >> level));
        }
    }

    /// <summary>The recording's picture of the main display (W59, ADR-0120): see <see cref="IRecordingScreen.TakeRecording"/>.</summary>
    public IVideoFrame? TakeRecording(int maximumWidth, bool onCard)
    {
        lock (_lock)
        {
            IVideoFrame? taken = Main().Recording(maximumWidth, onCard);

            // A display that is another size than the list says: the next to ask for its size reads the list again.
            if (taken is not null && SizeFor(maximumWidth) is { } size && (taken.Width, taken.Height) != size)
            {
                _listed = false;
            }

            return taken;
        }
    }

    /// <summary>Forgets the recording's account of what it last took, and what was kept to take it with.</summary>
    public void RestartRecording()
    {
        lock (_lock)
        {
            foreach (Display display in _displays)
            {
                display.ForgetRecording();
            }
        }
    }

    /// <summary>Which device the main display is captured on, another number for each that was ever made; 0 while there is none.</summary>
    public long Card
    {
        get
        {
            lock (_lock)
            {
                return _displays.FirstOrDefault(d => d.Info.Index == 0)?.DeviceNumber ?? 0;
            }
        }
    }

    /// <summary>The main display's graphics card for an encoder, or null with why where its pictures cannot be made there.</summary>
    public CardDevice? OpenCard(out string? why)
    {
        lock (_lock)
        {
            try
            {
                why = null;
                return Main().OpenCard();
            }
            catch (Exception problem) when (problem is ComFailedException or CaptureInterruptedException or DllNotFoundException or EntryPointNotFoundException)
            {
                why = problem is ComFailedException ? problem.Message : "the main display's graphics card could not be asked";
                return null;
            }
        }
    }

    /// <summary>Which display is the main one and at what size, in words that change when either does; empty when none is attached or Windows does not say.</summary>
    public string MainDisplay()
    {
        try
        {
            List<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)> found = Enumerate();
            string main = "";
            foreach (var (adapter, output, desc) in found)
            {
                if (main.Length == 0 && desc.Left == 0 && desc.Top == 0)
                {
                    main = $"{desc.DeviceName} {desc.Right}x{desc.Bottom} {desc.Rotation}";
                }

                IntPtr a = adapter, o = output;
                Com.Release(ref a);
                Com.Release(ref o);
            }

            return main;
        }
        catch (ComFailedException)
        {
            return "";
        }
    }

    /// <summary>
    /// Which displays there are and in which order they are numbered, in words that change when either does and not with a display's size
    /// (<see cref="ILiveVideoScreens.Arrangement"/>); empty when none is attached or Windows does not say. Lists nothing again.
    /// </summary>
    public string Arrangement()
    {
        try
        {
            List<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)> found = Enumerate();
            string words = string.Join("|", Numbered(found).Take(FrameEnvelope.MaximumDisplays).Select(f => f.Desc.DeviceName));
            foreach (var (adapter, output, _) in found)
            {
                IntPtr a = adapter, o = output;
                Com.Release(ref a);
                Com.Release(ref o);
            }

            return words;
        }
        catch (ComFailedException)
        {
            return "";
        }
    }

    // The order the agent numbers displays in: the primary first, then by position.
    private static IOrderedEnumerable<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)> Numbered(List<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)> found) =>
        found.OrderBy(f => f.Desc.Left == 0 && f.Desc.Top == 0 ? 0 : 1).ThenBy(f => f.Desc.Left).ThenBy(f => f.Desc.Top);

    // Under the lock.
    private Display Main() => Numbered(0);

    private Display Numbered(int index)
    {
        if (!_listed)
        {
            Relist();
        }

        return _displays.FirstOrDefault(d => d.Info.Index == index) ?? throw new CaptureInterruptedException("no display is attached now");
    }

    private Surface CaptureHeld(int displayIndex, CaptureScope scope, int maximumWidth)
    {
        // A study room's windows are found before anything is captured, so with none there is no capture at all (ADR-0084).
        StudyView? view = null;
        if (scope == CaptureScope.StudyWindows)
        {
            view = _study.Now();
            if (view.Gap is { } gap)
            {
                throw new NoStudyWindowException(gap == "window_minimised");
            }
        }
        else if (scope != CaptureScope.FullDesktop)
        {
            throw new NoStudyWindowException();
        }

        if (!_listed)
        {
            Relist();
        }

        Display display = _displays.FirstOrDefault(d => d.Info.Index == displayIndex)
            ?? throw new CaptureInterruptedException("that display is not attached now");
        if (view is null)
        {
            return display.Capture(Math.Max(1, maximumWidth));
        }

        if (!view.Visible.Any(r => r.IntersectsWith(display.Bounds)))
        {
            throw new NoStudyWindowException();
        }

        // The windows are found again once the frame is taken, and only what was visible both times is kept: a window that moved while
        // the frame was taken never shows what it uncovered (the eighteenth milestone's security review).
        Surface surface = display.Capture(Math.Max(1, maximumWidth));
        StudyView after = _study.Now();

        // The frame may be a refresh older than the first look, so what the last tick saw is asked too.
        List<Rectangle> both = StudyMask.Both(view.Visible, after.Visible);
        if (display.LastView is { } earlier)
        {
            both = StudyMask.Both(both, earlier);
        }

        display.LastView = after.Visible;
        List<Rectangle> onThis = [.. both.Where(r => r.IntersectsWith(display.Bounds))];
        if (onThis.Count == 0)
        {
            throw after.Gap is { } moved ? new NoStudyWindowException(moved == "window_minimised") : new NoStudyWindowException();
        }

        return display.Masked(surface, onThis);
    }

    /// <summary>Lists the displays again and forgets every kept picture (see the remarks for the copy on the card).</summary>
    public void Discard()
    {
        lock (_lock)
        {
            Relist();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (Display display in _displays)
            {
                display.Dispose();
            }

            _displays = [];
            _listed = false;
        }
    }

    // Every attached output of every adapter, the primary first. A display that is the same output as before keeps what it had open;
    // the rest are closed.
    private void Relist()
    {
        List<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)> found = Enumerate();
        var next = new List<Display>();
        bool primaryNamed = false;
        int index = 0;
        foreach (var (adapter, output, desc) in Numbered(found))
        {
            IntPtr a = adapter, o = output;
            if (index >= FrameEnvelope.MaximumDisplays)
            {
                Com.Release(ref a);
                Com.Release(ref o);
                continue;
            }

            // Two outputs mirroring each other both sit at the origin; only the first is called primary.
            bool primary = desc.Left == 0 && desc.Top == 0 && !primaryNamed;
            primaryNamed |= primary;
            var info = new DisplayInfo(index++, desc.DeviceName ?? "", desc.Right - desc.Left, desc.Bottom - desc.Top, primary);
            var bounds = Rectangle.FromLTRB(desc.Left, desc.Top, desc.Right, desc.Bottom);
            string identity = $"{AdapterId(adapter)}|{desc.DeviceName}|{desc.Left},{desc.Top},{desc.Right},{desc.Bottom}|{desc.Rotation}";
            Display? same = _displays.FirstOrDefault(d => d.Identity == identity && !next.Contains(d));
            if (same is not null)
            {
                same.Renumber(info);
                same.Forget();
                next.Add(same);
                Com.Release(ref a);
                Com.Release(ref o);
            }
            else
            {
                next.Add(new Display(info, bounds, identity, desc.Rotation, adapter, output));
            }
        }

        foreach (Display gone in _displays.Except(next))
        {
            gone.Dispose();
        }

        _displays = next;
        _listed = true;
    }

    private static List<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)> Enumerate()
    {
        IntPtr factory = IntPtr.Zero;
        Guid iid = _factory1;
        Com.Check(NativeMethods.CreateDXGIFactory1(&iid, &factory), "CreateDXGIFactory1");
        var found = new List<(IntPtr Adapter, IntPtr Output, OutputDesc Desc)>();
        IntPtr adapter = IntPtr.Zero, output = IntPtr.Zero;
        try
        {
            for (uint a = 0; ; a++)
            {
                // IDXGIFactory1::EnumAdapters1 is slot 12.
                int result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Slot(factory, 12))(factory, a, &adapter);
                if (result == Com.NotFound)
                {
                    break;
                }

                Com.Check(result, "EnumAdapters1");
                for (uint o = 0; ; o++)
                {
                    // IDXGIAdapter::EnumOutputs is slot 7; IDXGIOutput::GetDesc is slot 7.
                    int listed = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Slot(adapter, 7))(adapter, o, &output);
                    if (listed == Com.NotFound)
                    {
                        break;
                    }

                    Com.Check(listed, "EnumOutputs");
                    OutputDesc desc = Describe(output);
                    if (desc.AttachedToDesktop != 0 && desc.Right > desc.Left && desc.Bottom > desc.Top)
                    {
                        Marshal.AddRef(adapter);
                        found.Add((adapter, output, desc));
                        output = IntPtr.Zero;
                    }
                    else
                    {
                        Com.Release(ref output);
                    }
                }

                Com.Release(ref adapter);
            }
        }
        catch
        {
            foreach (var (fa, fo, _) in found)
            {
                IntPtr x = fa, y = fo;
                Com.Release(ref x);
                Com.Release(ref y);
            }

            throw;
        }
        finally
        {
            Com.Release(ref output);
            Com.Release(ref adapter);
            Com.Release(ref factory);
        }

        return found;
    }

    // The adapter's own id, unique on this computer until it restarts, so a display on a graphics card that was swapped or reset is
    // never mistaken for the same output. IDXGIAdapter1::GetDesc1 is slot 10; DXGI_ADAPTER_DESC1 is 312 bytes, its LUID at offset 296.
    private static long AdapterId(IntPtr adapter)
    {
        byte* desc = stackalloc byte[312];
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Com.Slot(adapter, 10))(adapter, desc), "IDXGIAdapter1.GetDesc1");
        return *(long*)(desc + 296);
    }

    private static OutputDesc Describe(IntPtr output)
    {
        IntPtr raw = Marshal.AllocHGlobal(Marshal.SizeOf<OutputDesc>());
        try
        {
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Slot(output, 7))(output, raw), "IDXGIOutput.GetDesc");
            return Marshal.PtrToStructure<OutputDesc>(raw);
        }
        finally
        {
            Marshal.FreeHGlobal(raw);
        }
    }

    /// <summary>What live video or the recording last took of a display, and what it is read back with.</summary>
    private sealed class VideoTaker
    {
        public TakenAccount Took;
        public long Pointer = -1;
        public IntPtr Staging;
        public TextureDesc StagingDesc;
        public Nv12Frame? Frame;

        public void Forget()
        {
            Took.Forget();
            Pointer = -1;
        }

        public void Close()
        {
            Forget();
            Com.Release(ref Staging);
            StagingDesc = default;
            if (Frame is { } frame)
            {
                Array.Clear(frame.Bytes);
            }

            Frame = null;
        }
    }

    /// <summary>One display: its adapter's device, its duplication, the copy of its last frame on the card and the picture kept for it.</summary>
    private sealed class Display(DisplayInfo info, Rectangle bounds, string identity, int rotation, IntPtr adapter, IntPtr output) : IDisposable
    {
        private List<Rectangle>? _lastMask;

        private IntPtr _adapter = adapter;
        private IntPtr _output = output;
        private IntPtr _device;
        private IntPtr _context;
        private IntPtr _duplication;
        private IntPtr _mips;
        private IntPtr _view;
        private IntPtr _staging;
        private TextureDesc _mipsDesc;
        private TextureDesc _stagingDesc;
        private Picture? _kept;
        private bool _copied;

        // Frames copied to the card, counted, and the frame the stills' kept picture and live video's and the recording's last pictures were
        // each made from, so none takes a change another saw as no change (ADR-0089 decision 1).
        private long _frames;
        private TakenAccount _stillsTook;

        // The pointer, which Desktop Duplication leaves out of its frames: where it is and its shape, as Windows last told either of the two
        // (it tells each change once, to whichever asks first), counted so live video draws it again when it moves on a still screen, and
        // forgotten with the duplication that told it. The stills do not draw it (ADR-0082 decision 6); live video does, as the Mac's does
        // (ADR-0089 as amended).
        private readonly PointerTracker _pointer = new();
        private PointerTracker.ShapeReader? _readShape;
        private readonly VideoTaker _live = new(), _recording = new();
        private CardConverter? _card;
        private long _deviceNumber;

        /// <summary>This display's device, by a number no other ever had; 0 while it has none.</summary>
        public long DeviceNumber => _device == IntPtr.Zero ? 0 : _deviceNumber;

        public DisplayInfo Info { get; private set; } = info;

        public string Identity { get; } = identity;

        public void Renumber(DisplayInfo info) => Info = info;

        /// <summary>Where the display sits on the desktop, in the desktop's own coordinates.</summary>
        public Rectangle Bounds { get; } = bounds;

        /// <summary>What of the study windows was visible at this display's last capture, for the next to ask too.</summary>
        public IReadOnlyCollection<Rectangle>? LastView { get; set; }

        public void Forget()
        {
            _kept = null;
            _lastMask = null;
            LastView = null;
            _live.Forget();
            _recording.Forget();
        }

        public void ForgetVideo() => _live.Forget();

        public void ForgetRecording()
        {
            // Between two recordings nothing of the last one's pictures is left in memory, nor of what was under the pointer in them.
            _recording.Close();
            _card?.ForgetPatch();
        }

        /// <summary>The manager of the device this display is captured on, once its video processor has shown that it can make the pictures.</summary>
        public CardDevice OpenCard()
        {
            OpenDevice();
            _card ??= new CardConverter(_device, _context);
            return CardDevice.Of(_device);
        }

        /// <summary>
        /// Live video's picture at the halving given, when the display changed since live video last took it; null when it did not. The
        /// frame is this display's own, reused at the next call.
        /// </summary>
        public Nv12Frame? Video(int maximumWidth) => (Nv12Frame?)Take(_live, maximumWidth, onCard: false);

        /// <summary>The same for the recording, which has an account of its own and its picture on the card where it was asked for there.</summary>
        public IVideoFrame? Recording(int maximumWidth, bool onCard) => Take(_recording, maximumWidth, onCard);

        private IVideoFrame? Take(VideoTaker taker, int maximumWidth, bool onCard)
        {
            int level = Nv12.Halving(Info.WidthPx, maximumWidth);
            if (rotation is not (0 or 1))
            {
                throw new ComFailedException("a rotated display is not captured yet");
            }

            try
            {
                return AcquireVideo(taker, level, onCard);
            }
            catch (Exception problem) when (problem is CaptureInterruptedException or NoPictureYetException)
            {
                throw;
            }
            catch
            {
                Close();
                throw;
            }
        }

        /// <summary>
        /// A copy of <paramref name="surface"/>'s picture with everything outside <paramref name="visible"/> blackened (ADR-0084); unchanged
        /// only when the screen and the visible parts are both as they were. The picture kept is never the masked one.
        /// </summary>
        public Surface Masked(Surface surface, List<Rectangle> visible)
        {
            Picture picture = surface.Picture;
            List<Rectangle> parts = StudyMask.OntoPicture(visible, Bounds, picture.Width, picture.Height);
            byte[] pixels = (byte[])picture.Pixels.Clone();
            StudyMask.Blacken(pixels, picture.Width, picture.Height, parts);
            bool same = _lastMask is { } last && last.SequenceEqual(parts);
            _lastMask = parts;
            return new Surface(new Picture(pixels, picture.Width, picture.Height), surface.Unchanged && same);
        }

        public Surface Capture(int width)
        {
            // DXGI_MODE_ROTATION: 1 is identity (0 unspecified). A rotated display's frame is on its side, and is not sent so.
            if (rotation is not (0 or 1))
            {
                throw new ComFailedException("a rotated display is not captured yet");
            }

            try
            {
                return Acquire(width);
            }
            catch (Exception problem) when (problem is CaptureInterruptedException or NoPictureYetException)
            {
                // Kept open: the next frame drawn is the first picture, and an interruption has closed what it must already.
                throw;
            }
            catch
            {
                // Whatever failed, nothing kept from before it is handed back afterwards.
                Close();
                throw;
            }
        }

        public void Dispose()
        {
            Close();
            Com.Release(ref _context);
            Com.Release(ref _device);
            Com.Release(ref _output);
            Com.Release(ref _adapter);
        }

        private Surface Acquire(int width)
        {
            Open();
            FrameInfo frame = default;
            IntPtr resource = IntPtr.Zero;

            // IDXGIOutputDuplication: AcquireNextFrame slot 8, ReleaseFrame slot 14. Asked without waiting: Windows has kept count meanwhile.
            int result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, FrameInfo*, IntPtr*, int>)Com.Slot(_duplication, 8))(_duplication, 0, &frame, &resource);
            try
            {
                if (result >= 0)
                {
                    TakePointer(frame);
                }

                // A picture is never wider than the frame, so a kept one is compared with the width it could be made at.
                // A kept picture counts only while it is of the newest frame on the card: live video may have taken a newer one meanwhile.
                int possible = _copied ? Math.Min(width, (int)_mipsDesc.Width) : width;
                switch (Decide(result, frame.LastPresentTime, _copied, _kept is not null && _stillsTook.Current(_frames, _kept.Width) ? _kept.Width : null, possible))
                {
                    case FrameAction.UseKept:
                        return new Surface(_kept!, unchanged: true);
                    case FrameAction.RereadCopy:
                        _kept = ReadBack(width);
                        _stillsTook.Took(_frames, _kept.Width);
                        return new Surface(_kept, unchanged: false);
                    case FrameAction.NoPictureYet:
                        throw new NoPictureYetException();
                    case FrameAction.Interrupted:
                        Close();
                        throw new CaptureInterruptedException();
                    case FrameAction.ResetDevice:
                        Close();
                        Com.Release(ref _context);
                        Com.Release(ref _device);
                        throw new ComFailedException("AcquireNextFrame", result);
                    case FrameAction.Failed:
                        throw new ComFailedException("AcquireNextFrame", result);
                }

                _kept = null;
                _copied = false;
                IntPtr texture = Com.Query(resource, _texture2D);
                try
                {
                    Copy(texture);
                }
                finally
                {
                    Com.Release(ref texture);
                }

                _kept = ReadBack(width);
                _stillsTook.Took(_frames, _kept.Width);
                return new Surface(_kept, unchanged: false);
            }
            finally
            {
                if (result >= 0)
                {
                    Com.Release(ref resource);
                    _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_duplication, 14))(_duplication);
                }
            }
        }

        // Live video's turn at the duplication, or the recording's: the same frames as the stills', each with its own account of the one it last took.
        private IVideoFrame? AcquireVideo(VideoTaker taker, int level, bool onCard)
        {
            Open();
            FrameInfo frame = default;
            IntPtr resource = IntPtr.Zero;
            int result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, FrameInfo*, IntPtr*, int>)Com.Slot(_duplication, 8))(_duplication, 0, &frame, &resource);
            try
            {
                if (result >= 0)
                {
                    TakePointer(frame);
                }

                // Decide's "kept at this width" is live video's last picture being of the newest frame, at this halving, with the pointer
                // where it was drawn: a pointer that moved on a screen that did not is a new picture too.
                bool current = taker.Took.Current(_frames, level) && taker.Pointer == _pointer.Changes;
                switch (Decide(result, frame.LastPresentTime, _copied, current ? 1 : null, 1))
                {
                    case FrameAction.UseKept:
                        return null;
                    case FrameAction.RereadCopy:
                        return MakeVideo(taker, level, onCard);
                    case FrameAction.NoPictureYet:
                        throw new NoPictureYetException();
                    case FrameAction.Interrupted:
                        Close();
                        throw new CaptureInterruptedException();
                    case FrameAction.ResetDevice:
                        Close();
                        Com.Release(ref _context);
                        Com.Release(ref _device);
                        throw new ComFailedException("AcquireNextFrame", result);
                    case FrameAction.Failed:
                        throw new ComFailedException("AcquireNextFrame", result);
                }

                _copied = false;
                IntPtr texture = Com.Query(resource, _texture2D);
                try
                {
                    Copy(texture);
                }
                finally
                {
                    Com.Release(ref texture);
                }

                return MakeVideo(taker, level, onCard);
            }
            finally
            {
                if (result >= 0)
                {
                    Com.Release(ref resource);
                    _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_duplication, 14))(_duplication);
                }
            }
        }

        private IVideoFrame MakeVideo(VideoTaker taker, int level, bool onCard)
        {
            if (!onCard)
            {
                return ReadVideo(taker, level);
            }

            (int width, int height) = Nv12.SizeFor(Math.Max(1, (int)_mipsDesc.Width >> level), Math.Max(1, (int)_mipsDesc.Height >> level));
            CardFrame made;
            try
            {
                _card ??= new CardConverter(_device, _context);
                made = _card.Convert(_mips, level, width, height, _pointer.Position.Visible ? _pointer.Shape : null, _pointer.Position.X, _pointer.Position.Y);
            }
            catch (ComFailedException problem)
            {
                // The display was captured and the card's own part was not done, which taking the picture through memory gets round.
                throw new CardFailedException(problem.Message, problem);
            }

            taker.Took.Took(_frames, level);
            taker.Pointer = _pointer.Changes;
            return made;
        }

        // The halving read back into the taker's own staging texture and converted to NV12, pixel for pixel: nothing scaled here.
        private Nv12Frame ReadVideo(VideoTaker taker, int level)
        {
            int levels = 1;
            while ((Math.Max(_mipsDesc.Width, _mipsDesc.Height) >> levels) > 0)
            {
                levels++;
            }

            level = Math.Clamp(level, 0, levels - 1);
            uint w = Math.Max(1, _mipsDesc.Width >> level), h = Math.Max(1, _mipsDesc.Height >> level);
            if (w < 2 || h < 2)
            {
                throw new ComFailedException("the display is too small for live video");
            }

            if (taker.Staging == IntPtr.Zero || taker.StagingDesc.Width != w || taker.StagingDesc.Height != h)
            {
                Com.Release(ref taker.Staging);
                taker.StagingDesc = default;
                var desc = new TextureDesc { Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = Bgra, SampleCount = 1, Usage = 3, CpuAccessFlags = 0x20000 };
                IntPtr staging;
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, IntPtr, IntPtr*, int>)Com.Slot(_device, 5))(_device, &desc, IntPtr.Zero, &staging), "CreateTexture2D(live video)");
                taker.Staging = staging;
                taker.StagingDesc = desc;
            }

            // ID3D11DeviceContext: CopySubresourceRegion slot 46, Map slot 14, Unmap slot 15.
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, IntPtr, void>)Com.Slot(_context, 46))(_context, taker.Staging, 0, 0, 0, 0, _mips, (uint)level, IntPtr.Zero);
            Mapped mapped;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Com.Slot(_context, 14))(_context, taker.Staging, 0, 1, 0, &mapped), "Map(live video)");
            try
            {
                if (mapped.RowPitch < w * 4)
                {
                    throw new ComFailedException("the read-back rows are shorter than the picture");
                }

                (int width, int height) = Nv12.SizeFor((int)w, (int)h);
                if (taker.Frame is null || taker.Frame.Width != width || taker.Frame.Height != height)
                {
                    taker.Frame = new Nv12Frame(width, height);
                }

                var read = new ReadOnlySpan<byte>(mapped.Data, checked((int)((mapped.RowPitch * (h - 1)) + (w * 4))));
                Nv12.Convert(read, (int)w, (int)h, (int)mapped.RowPitch, taker.Frame);
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Slot(_context, 15))(_context, taker.Staging, 0);
            }

            if (_pointer.Position.Visible && _pointer.Shape is { } shape)
            {
                PointerDrawing.Draw(taker.Frame, shape, _pointer.Position.X, _pointer.Position.Y, level);
            }

            taker.Took.Took(_frames, level);
            taker.Pointer = _pointer.Changes;
            return taker.Frame;
        }

        // What a frame says of the pointer, taken by whichever of the two acquired it: where its shape's top-left corner is, and its shape
        // when it changed, asked of Windows before the frame is released, since it is told only once.
        private void TakePointer(in FrameInfo frame) =>
            _pointer.Take(frame.LastMouseUpdateTime, frame.PointerX, frame.PointerY, frame.PointerVisible != 0, frame.PointerShapeBufferSize, _readShape ??= ReadShape);

        // IDXGIOutputDuplication::GetFramePointerShape, slot 11, into a buffer the tracker owns; asked only for the frame just acquired.
        private bool ReadShape(byte[] buffer, out int type, out int width, out int height, out int pitch)
        {
            PointerShapeInfo info = default;
            uint needed;
            int got;
            fixed (byte* at = buffer)
            {
                got = ((delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, uint*, PointerShapeInfo*, int>)Com.Slot(_duplication, 11))(_duplication, (uint)buffer.Length, at, &needed, &info);
            }

            (type, width, height, pitch) = ((int)info.Type, (int)info.Width, (int)info.Height, (int)info.Pitch);
            return got >= 0;
        }

        private void OpenDevice()
        {
            if (_device == IntPtr.Zero)
            {
                IntPtr device, context;

                // On the adapter that drives this display (driver type unknown, as Windows requires with an adapter), able to read BGRA and, where
                // the driver has it, to make video's pictures (0x800, ADR-0120).
                int made = NativeMethods.D3D11CreateDevice(_adapter, 0, IntPtr.Zero, 0x820, IntPtr.Zero, 0, 7, &device, null, &context);
                if (made < 0)
                {
                    made = NativeMethods.D3D11CreateDevice(_adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, &device, null, &context);
                }

                Com.Check(made, "D3D11CreateDevice");
                _device = device;
                _context = context;
                _deviceNumber = Interlocked.Increment(ref _devicesMade);
            }
        }

        private void Open()
        {
            OpenDevice();

            if (_duplication == IntPtr.Zero)
            {
                IntPtr output1 = Com.Query(_output, _output1);
                try
                {
                    IntPtr duplication;

                    // IDXGIOutput1::DuplicateOutput is slot 22. A desktop the agent cannot reach is an interruption; a refusal that will
                    // not pass (too many duplications, a mode Windows cannot duplicate) is a failure, never mistaken for a locked screen.
                    int result = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Com.Slot(output1, 22))(output1, _device, &duplication);
                    if (result is Com.AccessDenied or Com.SessionDisconnected or Com.AccessLost)
                    {
                        throw new CaptureInterruptedException();
                    }

                    if (result is DeviceRemoved or DeviceReset)
                    {
                        _card?.Dispose();
                        _card = null;
                        Com.Release(ref _context);
                        Com.Release(ref _device);
                    }

                    Com.Check(result, result is Com.Unsupported or NotCurrentlyAvailable ? "DuplicateOutput (refused)" : "DuplicateOutput");
                    _duplication = duplication;

                    // A display rotated since it was listed is refused too: IDXGIOutputDuplication::GetDesc is slot 7, and
                    // DXGI_OUTDUPL_DESC holds the rotation at offset 28 (1 is none, 0 unspecified).
                    byte* described = stackalloc byte[36];
                    ((delegate* unmanaged[Stdcall]<IntPtr, byte*, void>)Com.Slot(_duplication, 7))(_duplication, described);
                    if (*(int*)(described + 28) is not (0 or 1))
                    {
                        Close();
                        throw new ComFailedException("a rotated display is not captured yet");
                    }
                }
                finally
                {
                    Com.Release(ref output1);
                }
            }
        }

        private void Close()
        {
            _kept = null;
            _copied = false;

            // A new duplication tells the pointer again with its first frame, as Microsoft's own sample relies on: until it does, none is drawn,
            // never the last one at its old place (the reviews of the pointer).
            _pointer.Clear();
            _live.Close();
            _recording.Close();
            _card?.Dispose();
            _card = null;
            Com.Release(ref _duplication);
            Com.Release(ref _staging);
            Com.Release(ref _view);
            Com.Release(ref _mips);
            _mipsDesc = default;
            _stagingDesc = default;
        }

        // The frame copied into a texture on the card with its full chain of halvings, kept there until the next frame or a closing.
        private void Copy(IntPtr texture)
        {
            TextureDesc source;

            // ID3D11Texture2D::GetDesc is slot 10.
            ((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, void>)Com.Slot(texture, 10))(texture, &source);
            if (source.Format != Bgra)
            {
                throw new ComFailedException("the frame is not in the BGRA format Desktop Duplication gives");
            }

            if (_mips == IntPtr.Zero || _mipsDesc.Width != source.Width || _mipsDesc.Height != source.Height)
            {
                Com.Release(ref _view);
                Com.Release(ref _mips);
                Com.Release(ref _staging);
                _mipsDesc = default;
                _stagingDesc = default;
                var desc = new TextureDesc
                {
                    Width = source.Width,
                    Height = source.Height,
                    MipLevels = 0,
                    ArraySize = 1,
                    Format = Bgra,
                    SampleCount = 1,
                    BindFlags = 0x8 | 0x20,
                    MiscFlags = 0x1,
                };
                IntPtr mips = IntPtr.Zero, view = IntPtr.Zero;
                try
                {
                    // ID3D11Device: CreateTexture2D slot 5, CreateShaderResourceView slot 7. Kept only once both exist.
                    Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, IntPtr, IntPtr*, int>)Com.Slot(_device, 5))(_device, &desc, IntPtr.Zero, &mips), "CreateTexture2D");
                    Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Com.Slot(_device, 7))(_device, mips, IntPtr.Zero, &view), "CreateShaderResourceView");
                }
                catch
                {
                    Com.Release(ref view);
                    Com.Release(ref mips);
                    throw;
                }

                _mips = mips;
                _view = view;
                _mipsDesc = desc;
            }

            // ID3D11DeviceContext: CopySubresourceRegion slot 46, GenerateMips slot 54.
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, IntPtr, void>)Com.Slot(_context, 46))(_context, _mips, 0, 0, 0, 0, texture, 0, IntPtr.Zero);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Slot(_context, 54))(_context, _view);
            _copied = true;
            _frames++;
        }

        // The smallest halving still at least the width, read back, then scaled here to the width (ADR-0082 decision 3).
        private Picture ReadBack(int width)
        {
            int target = Math.Min(width, (int)_mipsDesc.Width);
            int level = Level((int)_mipsDesc.Width, target);
            uint w = Math.Max(1, _mipsDesc.Width >> level), h = Math.Max(1, _mipsDesc.Height >> level);
            if (_staging == IntPtr.Zero || _stagingDesc.Width != w || _stagingDesc.Height != h)
            {
                Com.Release(ref _staging);
                _stagingDesc = default;
                var desc = new TextureDesc { Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = Bgra, SampleCount = 1, Usage = 3, CpuAccessFlags = 0x20000 };
                IntPtr staging;
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, IntPtr, IntPtr*, int>)Com.Slot(_device, 5))(_device, &desc, IntPtr.Zero, &staging), "CreateTexture2D(staging)");
                _staging = staging;
                _stagingDesc = desc;
            }

            // ID3D11DeviceContext: CopySubresourceRegion slot 46, Map slot 14, Unmap slot 15.
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, IntPtr, void>)Com.Slot(_context, 46))(_context, _staging, 0, 0, 0, 0, _mips, (uint)level, IntPtr.Zero);
            Mapped mapped;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Com.Slot(_context, 14))(_context, _staging, 0, 1, 0, &mapped), "Map");
            try
            {
                if (mapped.RowPitch < w * 4)
                {
                    throw new ComFailedException("the read-back rows are shorter than the picture");
                }

                var read = new ReadOnlySpan<byte>(mapped.Data, checked((int)((mapped.RowPitch * (h - 1)) + (w * 4))));
                return Picture.Scaled(read, (int)w, (int)h, (int)mapped.RowPitch, target);
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Slot(_context, 15))(_context, _staging, 0);
            }
        }
    }

    internal sealed class Surface(Picture picture, bool unchanged) : ICaptureSurface
    {
        public bool Unchanged { get; } = unchanged;

        public Picture Picture { get; } = picture;

        public byte[] Greyscale(int width, int height) => Picture.Greyscale(width, height);

        public byte[] Jpeg(int maximumWidth, int quality)
        {
            Picture sized = maximumWidth < Picture.Width ? Picture.Narrowed(maximumWidth) : Picture;
            return JpegEncoder.Encode(sized.Pixels, sized.Width, sized.Height, sized.Width * 4, quality);
        }

        public void Dispose()
        {
        }
    }

    private static class NativeMethods
    {
        [DllImport("dxgi.dll")]
        public static extern int CreateDXGIFactory1(Guid* iid, IntPtr* factory);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ProcessIdToSessionId(uint process, out uint session);

        [DllImport("kernel32.dll")]
        public static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("d3d11.dll")]
        public static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, IntPtr* device, int* level, IntPtr* context);
    }
}

/// <summary>A picture in memory, BGRA rows with no padding, made no wider than it will be sent.</summary>
internal sealed class Picture(byte[] pixels, int width, int height)
{
    public byte[] Pixels { get; } = pixels;

    public int Width { get; } = width;

    public int Height { get; } = height;

    /// <summary>A picture <paramref name="width"/> wide, its height in proportion, each pixel the average of the source pixels it covers.</summary>
    public static Picture Scaled(ReadOnlySpan<byte> bgra, int sourceWidth, int sourceHeight, int stride, int width)
    {
        width = Math.Clamp(width, 1, sourceWidth);
        int height = Math.Max(1, (int)Math.Round((double)sourceHeight * width / sourceWidth));
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            int y0 = y * sourceHeight / height, y1 = Math.Max(y0 + 1, (y + 1) * sourceHeight / height);
            for (int x = 0; x < width; x++)
            {
                int x0 = x * sourceWidth / width, x1 = Math.Max(x0 + 1, (x + 1) * sourceWidth / width);
                int b = 0, g = 0, r = 0, n = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    ReadOnlySpan<byte> row = bgra.Slice(sy * stride);
                    for (int sx = x0; sx < x1; sx++)
                    {
                        b += row[sx * 4];
                        g += row[(sx * 4) + 1];
                        r += row[(sx * 4) + 2];
                        n++;
                    }
                }

                int at = ((y * width) + x) * 4;
                pixels[at] = (byte)(b / n);
                pixels[at + 1] = (byte)(g / n);
                pixels[at + 2] = (byte)(r / n);
                pixels[at + 3] = 255;
            }
        }

        return new Picture(pixels, width, height);
    }

    public Picture Narrowed(int width) => Scaled(Pixels, Width, Height, Width * 4, width);

    /// <summary>The picture as a greyscale plane of the given size, each cell the average brightness of what it covers.</summary>
    public byte[] Greyscale(int width, int height)
    {
        byte[] plane = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            int y0 = y * Height / height, y1 = Math.Max(y0 + 1, (y + 1) * Height / height);
            for (int x = 0; x < width; x++)
            {
                int x0 = x * Width / width, x1 = Math.Max(x0 + 1, (x + 1) * Width / width);
                long sum = 0;
                int n = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int at = ((sy * Width) + sx) * 4;
                        sum += ((Pixels[at] * 29) + (Pixels[at + 1] * 150) + (Pixels[at + 2] * 77)) >> 8;
                        n++;
                    }
                }

                plane[(y * width) + x] = (byte)(sum / n);
            }
        }

        return plane;
    }
}

/// <summary>
/// Windows has given no frame of the screen yet: the first frame of a duplication reads blank until something is drawn. The duplication
/// stays open so the next frame drawn is the first picture; the loop reports it by its kind and asks again at its next tick.
/// </summary>
public sealed class NoPictureYetException : Exception
{
    public NoPictureYetException()
        : base("Windows has given no picture of this display yet")
    {
    }

    public NoPictureYetException(string message)
        : base(message)
    {
    }

    public NoPictureYetException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// What one of the two that take from a display, the stills or live video, last took (ADR-0089 decision 1): the frame on the card it was
/// made from and its width, or halving. A picture it keeps counts as current only while it is of the newest frame on the card at the same
/// width; once the other takes a newer frame it is not, and is made again, so neither takes a change the other saw as no change.
/// </summary>
internal struct TakenAccount
{
    private long _frame;
    private int _width;
    private bool _took;

    /// <summary>Whether what was last taken is of frame <paramref name="frames"/>, the newest on the card, at <paramref name="width"/>.</summary>
    public readonly bool Current(long frames, int width) => _took && _frame == frames && _width == width;

    public void Took(long frames, int width) => (_frame, _width, _took) = (frames, width, true);

    public void Forget() => _took = false;
}
