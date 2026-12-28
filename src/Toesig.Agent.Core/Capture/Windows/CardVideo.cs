using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Core.Capture.Windows;

/// <summary>
/// A picture that stays on the graphics card, as NV12 (ADR-0120): the texture an encoder on the same card takes with nothing read back. It
/// holds one reference to the texture, let go of when it is disposed; whoever keeps it longer than the call it was given to shares it.
/// </summary>
internal sealed class CardFrame(IntPtr texture, int width, int height) : IVideoFrame, IDisposable
{
    private IntPtr _texture = texture;

    public int Width { get; } = width;

    public int Height { get; } = height;

    /// <summary>The texture, or zero once this was disposed.</summary>
    public IntPtr Texture => _texture;

    /// <summary>Another holder of the same picture, disposed on its own.</summary>
    public CardFrame Share()
    {
        ObjectDisposedException.ThrowIf(_texture == IntPtr.Zero, this);
        Marshal.AddRef(_texture);
        return new CardFrame(_texture, Width, Height);
    }

    public void Dispose() => Com.Release(ref _texture);
}

/// <summary>
/// The graphics card of the main display as an encoder is given it (ADR-0120): Media Foundation's manager of the device that the display is
/// captured on, so that the pictures it makes are the encoder's to read where they are.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class CardDevice : IDisposable
{
    private static readonly Guid _multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");

    private IntPtr _manager;

    private CardDevice(IntPtr manager) => _manager = manager;

    internal IntPtr Manager => _manager;

    /// <summary>The manager of <paramref name="device"/>, which is made safe to use from the encoder's threads as well as the agent's.</summary>
    internal static CardDevice Of(IntPtr device)
    {
        IntPtr threads = Com.Query(device, _multithread);

        // ID3D10Multithread::SetMultithreadProtected is slot 5.
        _ = ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Com.Slot(threads, 5))(threads, 1);
        Com.Release(ref threads);
        IntPtr manager;
        uint token;
        Com.Check(NativeMethods.MFCreateDXGIDeviceManager(&token, &manager), "MFCreateDXGIDeviceManager");
        try
        {
            // IMFDXGIDeviceManager::ResetDevice is slot 7.
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)Com.Slot(manager, 7))(manager, device, token), "ResetDevice");
            return new CardDevice(manager);
        }
        catch
        {
            Com.Release(ref manager);
            throw;
        }
    }

    public void Dispose() => Com.Release(ref _manager);

    private static class NativeMethods
    {
        [DllImport("mfplat.dll")]
        public static extern int MFCreateDXGIDeviceManager(uint* token, IntPtr* manager);
    }
}

/// <summary>
/// The screen's BGRA made NV12 by the graphics card's own video processor (ADR-0120), pixel for pixel at one of the halvings the card made:
/// BT.709 in video range, as <see cref="Nv12"/> makes it on the processor. The pointer is drawn as it is there, by <see cref="PointerDrawing"/>,
/// on the few pixels beneath it, which are the only ones read back. One for a display and its device; every call is made under the source's lock.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class CardConverter : IDisposable
{
    private const uint Nv12Format = 103;
    private const uint RenderTarget = 0x20, VideoEncoder = 0x400;

    private static readonly Guid _videoDeviceId = new("10ec4d5b-975a-4689-b9e4-d0aac30fe333");
    private static readonly Guid _videoContextId = new("61f21c45-3c0e-4a74-9cea-67100d9ad5e4");

    private readonly IntPtr _device, _context;
    private IntPtr _videoDevice, _videoContext, _enumerator, _processor, _input, _patch;
    private IntPtr _source;
    private int _level = -1, _width, _height;
    private Nv12Frame? _patchFrame;
    private uint _bind = RenderTarget | VideoEncoder;

    /// <summary>For <paramref name="device"/> and its <paramref name="context"/>, which outlive it.</summary>
    public CardConverter(IntPtr device, IntPtr context)
    {
        (_device, _context) = (device, context);
        try
        {
            _videoDevice = Com.Query(device, _videoDeviceId);
            _videoContext = Com.Query(context, _videoContextId);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Halving <paramref name="level"/> of <paramref name="mips"/> as a new texture of <paramref name="width"/> by <paramref name="height"/>,
    /// the pointer drawn on it where there is one.
    /// </summary>
    public CardFrame Convert(IntPtr mips, int level, int width, int height, PointerShape? pointer, int x, int y)
    {
        if (mips != _source || level != _level || width != _width || height != _height)
        {
            Prepare(mips, level, width, height);
        }

        IntPtr texture = Texture((uint)width, (uint)height, usage: 0, _bind, access: 0), output = IntPtr.Zero;
        try
        {
            // D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC: a 2D texture (1), its first level. ID3D11VideoDevice::CreateVideoProcessorOutputView is slot 9.
            uint* view = stackalloc uint[4] { 1, 0, 0, 0 };
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint*, IntPtr*, int>)Com.Slot(_videoDevice, 9))(_videoDevice, texture, _enumerator, view, &output), "CreateVideoProcessorOutputView");
            var stream = new Stream { Enable = 1, Input = _input };

            // ID3D11VideoContext::VideoProcessorBlt is slot 53.
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, uint, Stream*, int>)Com.Slot(_videoContext, 53))(_videoContext, _processor, output, 0, 1, &stream), "VideoProcessorBlt");
            if (pointer is not null)
            {
                Draw(texture, width, height, pointer, x, y, level);
            }

            var frame = new CardFrame(texture, width, height);
            texture = IntPtr.Zero;
            return frame;
        }
        finally
        {
            Com.Release(ref output);
            Com.Release(ref texture);
        }
    }

    /// <summary>The picture read back, for the tests, which hold it to the processor's own conversion.</summary>
    internal Nv12Frame Read(CardFrame frame)
    {
        IntPtr staging = Texture((uint)frame.Width, (uint)frame.Height, usage: 3, bind: 0, access: 0x20000);
        try
        {
            // ID3D11DeviceContext::CopyResource is slot 47.
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Com.Slot(_context, 47))(_context, staging, frame.Texture);
            var into = new Nv12Frame(frame.Width, frame.Height);
            Mapped mapped = Map(staging, 1);
            Planes(mapped, into, back: false);
            Unmap(staging);
            return into;
        }
        finally
        {
            Com.Release(ref staging);
        }
    }

    /// <summary>Lets go of the piece of the last picture that the pointer was drawn on.</summary>
    public void ForgetPatch()
    {
        Com.Release(ref _patch);
        if (_patchFrame is { } patch)
        {
            Array.Clear(patch.Bytes);
        }

        _patchFrame = null;
    }

    public void Dispose()
    {
        ForgetPatch();
        Com.Release(ref _input);
        Com.Release(ref _processor);
        Com.Release(ref _enumerator);
        Com.Release(ref _videoContext);
        Com.Release(ref _videoDevice);
        (_source, _level) = (IntPtr.Zero, -1);
    }

    private void Prepare(IntPtr mips, int level, int width, int height)
    {
        _source = IntPtr.Zero;
        Com.Release(ref _input);
        Com.Release(ref _processor);
        Com.Release(ref _enumerator);
        IntPtr made;

        // D3D11_VIDEO_PROCESSOR_CONTENT_DESC: progressive, a rate, the size in, a rate, the size out, for playback. ID3D11VideoDevice:
        // CreateVideoProcessorEnumerator slot 10, CreateVideoProcessor slot 4, CreateVideoProcessorInputView slot 8.
        uint* content = stackalloc uint[10] { 0, 10, 1, (uint)width, (uint)height, 10, 1, (uint)width, (uint)height, 0 };
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)Com.Slot(_videoDevice, 10))(_videoDevice, content, &made), "CreateVideoProcessorEnumerator");
        _enumerator = made;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr*, int>)Com.Slot(_videoDevice, 4))(_videoDevice, _enumerator, 0, &made), "CreateVideoProcessor");
        _processor = made;
        uint* view = stackalloc uint[4] { 0, 1, (uint)level, 0 };
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint*, IntPtr*, int>)Com.Slot(_videoDevice, 8))(_videoDevice, mips, _enumerator, view, &made), "CreateVideoProcessorInputView");
        _input = made;

        // ID3D11VideoContext: the output's target rectangle 13 and colour space 15 (BT.709 in 16 to 235); the stream's frames progressive 27,
        // its colour space 28 (full-range RGB), its source 30 and destination 31 (an odd last row or column left out, so nothing is scaled) and
        // nothing "improved" by the driver 37.
        int* whole = stackalloc int[4] { 0, 0, width, height };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int*, void>)Com.Slot(_videoContext, 13))(_videoContext, _processor, 1, whole);
        uint video = 0x4 | (1 << 4), screen = 0x4 | (2 << 4);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, void>)Com.Slot(_videoContext, 15))(_videoContext, _processor, &video);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, void>)Com.Slot(_videoContext, 27))(_videoContext, _processor, 0, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint*, void>)Com.Slot(_videoContext, 28))(_videoContext, _processor, 0, &screen);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, int*, void>)Com.Slot(_videoContext, 30))(_videoContext, _processor, 0, 1, whole);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, int*, void>)Com.Slot(_videoContext, 31))(_videoContext, _processor, 0, 1, whole);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, void>)Com.Slot(_videoContext, 37))(_videoContext, _processor, 0, 0);
        (_source, _level, _width, _height) = (mips, level, width, height);
    }

    // The pixels beneath the pointer copied out, drawn on and copied back; both corners even, as NV12's colour pairs need.
    private void Draw(IntPtr texture, int width, int height, PointerShape pointer, int x, int y, int level)
    {
        int scale = 1 << level;
        int left = Math.Max(0, (x >> level) & ~1), top = Math.Max(0, (y >> level) & ~1);
        int right = Math.Min(width, ((x >> level) + ((pointer.Width + scale - 1) >> level) + 1) & ~1);
        int bottom = Math.Min(height, ((y >> level) + ((pointer.Height + scale - 1) >> level) + 1) & ~1);
        if (right <= left || bottom <= top)
        {
            return;
        }

        (int w, int h) = (right - left, bottom - top);
        if (_patch == IntPtr.Zero || _patchFrame!.Width != w || _patchFrame.Height != h)
        {
            Com.Release(ref _patch);
            _patchFrame = new Nv12Frame(w, h);
            _patch = Texture((uint)w, (uint)h, usage: 3, bind: 0, access: 0x30000);
        }

        Copy(_patch, 0, 0, texture, left, top, w, h);
        Mapped mapped = MapOnceDrawn(_patch, 3);
        try
        {
            Planes(mapped, _patchFrame, back: false);
            PointerDrawing.Draw(_patchFrame, pointer, x - (left << level), y - (top << level), level);
            Planes(mapped, _patchFrame, back: true);
        }
        finally
        {
            Unmap(_patch);
        }

        Copy(texture, left, top, _patch, 0, 0, w, h);
    }

    // The brightness then the colour pairs, each row the card's own length apart, to or from the picture's own bytes.
    private static void Planes(Mapped mapped, Nv12Frame frame, bool back)
    {
        if (mapped.RowPitch < frame.Width)
        {
            throw new ComFailedException("the read-back rows are shorter than the picture");
        }

        int rows = frame.Height * 3 / 2;
        for (int row = 0; row < rows; row++)
        {
            var card = new Span<byte>(mapped.Data + ((long)row * mapped.RowPitch), frame.Width);
            Span<byte> own = frame.Bytes.AsSpan(row * frame.Width, frame.Width);
            if (back)
            {
                own.CopyTo(card);
            }
            else
            {
                card.CopyTo(own);
            }
        }
    }

    private IntPtr Texture(uint width, uint height, uint usage, uint bind, uint access)
    {
        IntPtr made;
        int result = Create(width, height, usage, bind, access, &made);
        if (result < 0 && bind == (RenderTarget | VideoEncoder))
        {
            // A driver that does not know a texture as an encoder's own input takes one that is only drawn on.
            _bind = RenderTarget;
            result = Create(width, height, usage, RenderTarget, access, &made);
        }

        Com.Check(result, "CreateTexture2D(video)");
        return made;
    }

    private int Create(uint width, uint height, uint usage, uint bind, uint access, IntPtr* made)
    {
        // D3D11_TEXTURE2D_DESC; ID3D11Device::CreateTexture2D is slot 5.
        uint* desc = stackalloc uint[11] { width, height, 1, 1, Nv12Format, 1, 0, usage, bind, access, 0 };
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr, IntPtr*, int>)Com.Slot(_device, 5))(_device, desc, IntPtr.Zero, made);
    }

    private void Copy(IntPtr to, int toX, int toY, IntPtr from, int left, int top, int width, int height)
    {
        // D3D11_BOX; ID3D11DeviceContext::CopySubresourceRegion is slot 46.
        uint* box = stackalloc uint[6] { (uint)left, (uint)top, 0, (uint)(left + width), (uint)(top + height), 1 };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, uint*, void>)Com.Slot(_context, 46))(_context, to, 0, (uint)toX, (uint)toY, 0, from, 0, box);
    }

    // ID3D11DeviceContext: Map slot 14 (1 to read, 3 to read and write), Unmap slot 15.
    // Waits for the card asleep: a plain Map has the driver turn over on the processor until the card is done, which on a moving screen was half of
    // what the recording cost (ADR-0120). A card that takes longer than this is waited for as Map waits.
    private Mapped MapOnceDrawn(IntPtr texture, int how)
    {
        // ID3D11DeviceContext::Flush is slot 111: a card that was not told to begin is never done.
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)Com.Slot(_context, 111))(_context);
        for (int waited = 0; waited < 20; waited++)
        {
            // D3D11_MAP_FLAG_DO_NOT_WAIT, answered with DXGI_ERROR_WAS_STILL_DRAWING until the card is done.
            Mapped mapped;
            int result = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Com.Slot(_context, 14))(_context, texture, 0, how, 0x100000, &mapped);
            if (result != unchecked((int)0x887A000A))
            {
                Com.Check(result, "Map");
                return mapped;
            }

            Thread.Sleep(1);
        }

        return Map(texture, how);
    }

    private Mapped Map(IntPtr texture, int how)
    {
        Mapped mapped;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Com.Slot(_context, 14))(_context, texture, 0, how, 0, &mapped), "Map(video)");
        return mapped;
    }

    private void Unmap(IntPtr texture) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Slot(_context, 15))(_context, texture, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped
    {
        public byte* Data;
        public uint RowPitch, DepthPitch;
    }

    // D3D11_VIDEO_PROCESSOR_STREAM.
    [StructLayout(LayoutKind.Sequential)]
    private struct Stream
    {
        public int Enable;
        public uint OutputIndex, InputFrameOrField, PastFrames, FutureFrames;
        public IntPtr Past, Input, Future, PastRight, InputRight, FutureRight;
    }
}
