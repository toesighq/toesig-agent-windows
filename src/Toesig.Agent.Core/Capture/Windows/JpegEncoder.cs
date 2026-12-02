using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Capture.Windows;

/// <summary>
/// JPEG through Windows Imaging Component, the codec Windows itself ships, with no package (ADR-0073): a picture's BGRA pixels in, the
/// file's bytes out, encoded in memory and written nowhere. The quality is the macOS agent's (0.6, or 0.35 reduced), given as 1 to 100.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class JpegEncoder
{
    private static readonly Guid _factoryClass = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid _factoryInterface = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid _jpegContainer = new("19e4a5aa-5662-4fc5-a0c0-1758028e1057");
    private static readonly Guid _bgr24 = new("6fddc324-4e03-4bfe-b185-3d77768dc90c");

    [ThreadStatic]
    private static IntPtr _factory;

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyBagEntry
    {
        public uint Type;
        public ushort VariantType;
        public ushort ClipboardFormat;
        public uint Hint;
        public IntPtr Name;
        public Guid Class;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)]
        public ushort Type;

        [FieldOffset(8)]
        public float Single;
    }

    /// <summary>The JPEG of a picture <paramref name="width"/> by <paramref name="height"/>, its rows <paramref name="stride"/> bytes apart.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height, int stride, int quality)
    {
        if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < (long)stride * (height - 1) + (width * 4))
        {
            throw new ArgumentException("the picture's size does not match its pixels");
        }

        // Windows' JPEG encoder takes 24-bit BGR; the alpha the screen does not have is dropped here.
        int rowBytes = width * 3;
        byte[] bgr = new byte[rowBytes * height];
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = bgra.Slice(y * stride, width * 4);
            Span<byte> outRow = bgr.AsSpan(y * rowBytes, rowBytes);
            for (int x = 0; x < width; x++)
            {
                outRow[x * 3] = row[x * 4];
                outRow[(x * 3) + 1] = row[(x * 4) + 1];
                outRow[(x * 3) + 2] = row[(x * 4) + 2];
            }
        }

        IntPtr factory = Factory();
        IntPtr stream = IntPtr.Zero, encoder = IntPtr.Zero, frame = IntPtr.Zero, bag = IntPtr.Zero;
        IntPtr name = Marshal.StringToCoTaskMemUni("ImageQuality");
        try
        {
            Com.Check(NativeMethods.CreateStreamOnHGlobal(IntPtr.Zero, 1, &stream), "CreateStreamOnHGlobal");

            Guid container = _jpegContainer;

            // IWICImagingFactory::CreateEncoder is slot 8.
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, IntPtr*, int>)Com.Slot(factory, 8))(factory, &container, null, &encoder), "CreateEncoder");

            // IWICBitmapEncoder: Initialize 3 (no cache, 2), CreateNewFrame 10, Commit 11.
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int>)Com.Slot(encoder, 3))(encoder, stream, 2), "IWICBitmapEncoder.Initialize");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, IntPtr*, int>)Com.Slot(encoder, 10))(encoder, &frame, &bag), "CreateNewFrame");

            // IPropertyBag2::Write is 4: the quality as a 4-byte float from 0 to 1.
            var entry = new PropertyBagEntry { Name = name };
            var value = new Variant { Type = 4, Single = Math.Clamp(quality, 1, 100) / 100f };
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, PropertyBagEntry*, Variant*, int>)Com.Slot(bag, 4))(bag, 1, &entry, &value), "IPropertyBag2.Write(ImageQuality)");

            // IWICBitmapFrameEncode: Initialize 3, SetSize 4, SetPixelFormat 6, WritePixels 10, Commit 12.
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Slot(frame, 3))(frame, bag), "IWICBitmapFrameEncode.Initialize");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Com.Slot(frame, 4))(frame, (uint)width, (uint)height), "SetSize");
            Guid format = _bgr24;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)Com.Slot(frame, 6))(frame, &format), "SetPixelFormat");
            if (format != _bgr24)
            {
                throw new ComFailedException("the JPEG encoder would not take 24-bit BGR");
            }

            fixed (byte* pixels = bgr)
            {
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, byte*, int>)Com.Slot(frame, 10))(frame, (uint)height, (uint)rowBytes, (uint)bgr.Length, pixels), "WritePixels");
            }

            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(frame, 12))(frame), "IWICBitmapFrameEncode.Commit");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(encoder, 11))(encoder), "IWICBitmapEncoder.Commit");
            return Read(stream);
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
            Com.Release(ref bag);
            Com.Release(ref frame);
            Com.Release(ref encoder);
            Com.Release(ref stream);
        }
    }

    // One imaging factory for each thread that encodes, made once with COM started on that thread once, and kept for the thread's
    // life. This relies on the capture loop's one thread doing every encode; encoding from pooled threads would keep one per thread.
    private static IntPtr Factory()
    {
        if (_factory == IntPtr.Zero)
        {
            _ = NativeMethods.CoInitializeEx(IntPtr.Zero, 0);
            IntPtr factory;
            Guid factoryClass = _factoryClass, factoryInterface = _factoryInterface;
            Com.Check(NativeMethods.CoCreateInstance(&factoryClass, IntPtr.Zero, 1, &factoryInterface, &factory), "CoCreateInstance(WICImagingFactory)");
            _factory = factory;
        }

        return _factory;
    }

    // IStream: Read is slot 3 and Seek is slot 5; the stream's position after the encoder's writes is its length.
    private static byte[] Read(IntPtr stream)
    {
        ulong length;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int, ulong*, int>)Com.Slot(stream, 5))(stream, 0, 1, &length), "IStream.Seek(current)");
        if (length == 0 || length > int.MaxValue)
        {
            throw new ComFailedException("the JPEG encoder wrote nothing");
        }

        ulong start;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int, ulong*, int>)Com.Slot(stream, 5))(stream, 0, 0, &start), "IStream.Seek(start)");
        byte[] bytes = new byte[(int)length];
        uint read;
        fixed (byte* buffer = bytes)
        {
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)Com.Slot(stream, 3))(stream, buffer, (uint)bytes.Length, &read), "IStream.Read");
        }

        return read == bytes.Length ? bytes : throw new ComFailedException("the JPEG could not be read back whole");
    }

    private static class NativeMethods
    {
        [DllImport("ole32.dll")]
        public static extern int CoInitializeEx(IntPtr reserved, uint model);

        [DllImport("ole32.dll")]
        public static extern int CoCreateInstance(Guid* classId, IntPtr outer, uint context, Guid* interfaceId, IntPtr* instance);

        [DllImport("ole32.dll")]
        public static extern int CreateStreamOnHGlobal(IntPtr memory, int deleteOnRelease, IntPtr* stream);
    }
}
