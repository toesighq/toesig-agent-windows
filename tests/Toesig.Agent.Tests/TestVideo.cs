using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Tests;

/// <summary>
/// A short video the exam camera's tests read as a camera would be read, so no camera is opened (the boundary holds in tests too): written
/// through Media Foundation's sink writer as H.264 in MP4, each frame in four coloured quarters, red top left, blue top right, green
/// bottom left and white bottom right, so a picture turned or mirrored on its way shows.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class TestVideo
{
    private static readonly Guid _majorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid _subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid _frameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid _frameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid _aspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid _interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid _bitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid _stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid _video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid _h264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid _rgb32 = new("00000016-0000-0010-8000-00aa00389b71");


    /// <summary>The colours of the quarters, top left, top right, bottom left and bottom right, as red, green and blue.</summary>
    public static readonly (byte R, byte G, byte B)[] Quarters = [(255, 0, 0), (0, 0, 255), (0, 255, 0), (255, 255, 255)];

    /// <summary>Writes <paramref name="frames"/> frames at five a second to <paramref name="path"/> as H.264 in MP4: null when written, else why not.</summary>
    public static string? Write(string path, int width, int height, int frames)
    {
        try
        {
            if (MFStartup(0x00020070, 0) is var started && started < 0)
            {
                return $"Media Foundation would not start (0x{started:X8})";
            }
        }
        catch (DllNotFoundException)
        {
            return "Media Foundation is not on this computer";
        }

        IntPtr writer = IntPtr.Zero, output = IntPtr.Zero, input = IntPtr.Zero;
        try
        {
            if (MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, &writer) is var made && made < 0)
            {
                return $"the sink writer would not start (0x{made:X8})";
            }

            output = Type(_h264, width, height);
            Set(output, _bitrate, 1_000_000);
            uint stream;
            if (Call(writer, 3, output, &stream) is var added && added < 0)
            {
                return $"no H.264 encoder would take the stream (0x{added:X8})";
            }

            input = Type(_rgb32, width, height);
            Set(input, _stride, (uint)(width * 4));
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(writer, 4))(writer, stream, input, IntPtr.Zero) is var typed && typed < 0)
            {
                return $"the writer would not take the frames' format (0x{typed:X8})";
            }

            Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 5))(writer), "BeginWriting");
            for (int i = 0; i < frames; i++)
            {
                Check(Frame(writer, stream, width, height, i), "WriteSample");
            }

            Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 11))(writer), "Finalize");
            return null;
        }
        catch (InvalidOperationException failure)
        {
            return failure.Message;
        }
        finally
        {
            Release(input);
            Release(output);
            Release(writer);
            _ = MFShutdown();
        }
    }

    /// <summary>
    /// Writes <paramref name="frames"/> frames at five a second to <paramref name="path"/> as YUY2 stored as it is, in an AVI file written
    /// here byte by byte, so it is read in a camera's own format with nothing to decode, as a webcam's frames are.
    /// </summary>
    public static void WriteUncompressed(string path, int width, int height, int frames)
    {
        int size = width * height * 2;
        byte[] frame = new byte[size];
        fixed (byte* at = frame)
        {
            Quartered(at, width, height, yuy2: true);
        }

        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(file);
        void Tag(string tag) => writer.Write(System.Text.Encoding.ASCII.GetBytes(tag));
        int movi = 4 + (frames * (8 + size));
        int hdrl = 4 + (8 + 56) + (8 + 4 + (8 + 56) + (8 + 40));
        Tag("RIFF");
        writer.Write(4 + (8 + hdrl) + (8 + movi) + (8 + (frames * 16)));
        Tag("AVI ");
        Tag("LIST");
        writer.Write(hdrl);
        Tag("hdrl");
        Tag("avih");
        writer.Write(56);
        foreach (int value in new[] { 200_000, size * 5, 0, 0x10, frames, 0, 1, size, width, height, 0, 0, 0, 0 })
        {
            writer.Write(value);
        }

        Tag("LIST");
        writer.Write(4 + (8 + 56) + (8 + 40));
        Tag("strl");
        Tag("strh");
        writer.Write(56);
        Tag("vids");
        Tag("YUY2");
        foreach (int value in new[] { 0, 0, 0, 1, 5, 0, frames, size, -1, size })
        {
            writer.Write(value);
        }

        foreach (short value in new short[] { 0, 0, (short)width, (short)height })
        {
            writer.Write(value);
        }

        Tag("strf");
        writer.Write(40);
        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write((short)16);
        Tag("YUY2");
        foreach (int value in new[] { size, 0, 0, 0, 0 })
        {
            writer.Write(value);
        }

        Tag("LIST");
        writer.Write(movi);
        long moviAt = file.Position;
        Tag("movi");
        var offsets = new List<int>();
        for (int i = 0; i < frames; i++)
        {
            offsets.Add((int)(file.Position - moviAt));
            Tag("00db");
            writer.Write(size);
            writer.Write(frame);
        }

        Tag("idx1");
        writer.Write(frames * 16);
        foreach (int offset in offsets)
        {
            Tag("00db");
            writer.Write(0x10);
            writer.Write(offset);
            writer.Write(size);
        }
    }

    // One frame of four quarters, top row first, at its time and for its fifth of a second (in 100-nanosecond units): 32-bit colour, or
    // YUY2 in BT.601's video range.
    private static int Frame(IntPtr writer, uint stream, int width, int height, int index)
    {
        uint length = (uint)(width * height * 4);
        IntPtr buffer = IntPtr.Zero, sample = IntPtr.Zero;
        try
        {
            Check(MFCreateMemoryBuffer(length, &buffer), "MFCreateMemoryBuffer");
            byte* data;
            uint most, current;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &most, &current), "Lock");
            Quartered(data, width, height, yuy2: false);

            _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(buffer, 6))(buffer, length), "SetCurrentLength");
            Check(MFCreateSample(&sample), "MFCreateSample");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buffer), "AddBuffer");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 36))(sample, index * 2_000_000L), "SetSampleTime");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 38))(sample, 2_000_000L), "SetSampleDuration");

            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Slot(writer, 6))(writer, stream, sample);
        }
        finally
        {
            Release(sample);
            Release(buffer);
        }
    }

    // The four quarters, top row first: 32-bit colour, or YUY2 in BT.601's video range in its usual integer form (brightness for each of
    // two pixels, one pair of colours for both).
    private static void Quartered(byte* data, int width, int height, bool yuy2)
    {
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x += yuy2 ? 2 : 1)
            {
                (byte r, byte g, byte b) = Quarters[((y < height / 2) ? 0 : 2) + ((x < width / 2) ? 0 : 1)];
                if (yuy2)
                {
                    byte luma = (byte)((((66 * r) + (129 * g) + (25 * b) + 128) >> 8) + 16);
                    byte blue = (byte)((((-38 * r) - (74 * g) + (112 * b) + 128) >> 8) + 128), red = (byte)((((112 * r) - (94 * g) - (18 * b) + 128) >> 8) + 128);
                    byte* pair = data + (((y * width) + x) * 2);
                    (pair[0], pair[1], pair[2], pair[3]) = (luma, blue, luma, red);
                }
                else
                {
                    byte* at = data + (((y * width) + x) * 4);
                    (at[0], at[1], at[2], at[3]) = (b, g, r, 255);
                }
            }
        }
    }

    private static IntPtr Type(Guid subtype, int width, int height)
    {
        IntPtr type;
        Check(MFCreateMediaType(&type), "MFCreateMediaType");
        Set(type, _majorType, _video);
        Set(type, _subtype, subtype);
        Set(type, _frameSize, ((ulong)width << 32) | (uint)height);
        Set(type, _frameRate, (5UL << 32) | 1);
        Set(type, _aspect, (1UL << 32) | 1);
        Set(type, _interlace, 2);
        return type;
    }

    // IMFAttributes: SetUINT32 slot 21, SetUINT64 slot 22, SetGUID slot 24.
    private static void Set(IntPtr attributes, Guid key, uint value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value), "SetUINT32");

    private static void Set(IntPtr attributes, Guid key, ulong value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &key, value), "SetUINT64");

    private static void Set(IntPtr attributes, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value), "SetGUID");

    // IMFSinkWriter::AddStream, slot 3.
    private static int Call(IntPtr writer, int slot, IntPtr type, uint* stream) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Slot(writer, slot))(writer, type, stream);

    private static void* Slot(IntPtr instance, int place) => (*(void***)instance)[place];

    private static void Release(IntPtr instance)
    {
        if (instance != IntPtr.Zero)
        {
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(instance, 2))(instance);
        }
    }

    private static void Check(int result, string call)
    {
        if (result < 0)
        {
            throw new InvalidOperationException($"{call} failed (0x{result:X8})");
        }
    }

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    private static extern int MFCreateMediaType(IntPtr* type);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateMemoryBuffer(uint length, IntPtr* buffer);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateSample(IntPtr* sample);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    private static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, IntPtr* writer);
}
