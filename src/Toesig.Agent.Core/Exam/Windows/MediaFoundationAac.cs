using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Core.Exam.Windows;

/// <summary>
/// Windows' own AAC encoder (W57-S2, ADR-0088, D291): Media Foundation's transform, called through COM's own tables with no package
/// (ADR-0073), as the live video encoder is. It takes 48 kHz, mono, 16 bits and gives AAC-LC at 96 kbps with the ADTS header it writes
/// itself. It works in step: samples in, and whatever it has made out, on the caller's thread. Nothing is written anywhere, and nothing it
/// made is kept here.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationAac : ISoundEncoder
{
    private const int MediaFoundationVersion = 0x00020070;
    private const uint InStep = 0x1, SortedAndFiltered = 0x40;
    private const uint BeginStreaming = 0x10000000, EndStreaming = 0x10000001, StartOfStream = 0x10000003;
    private const int NeedsMore = unchecked((int)0xC00D6D72);
    private const uint ProvidesSamples = 0x100;
    private const long HundredNanosecondsPerSecond = 10_000_000;

    private static readonly Guid _audio = new(0x73647561, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    private static readonly Guid _aac = new(0x00001610, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    private static readonly Guid _pcm = new(0x00000001, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    private static readonly Guid _encoders = new("91c64bd0-f91e-4d8c-9276-db248279d975");
    private static readonly Guid _transform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid _majorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid _subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid _bitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private static readonly Guid _samplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid _channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid _averageBytes = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    private static readonly Guid _blockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    private static readonly Guid _aacPayloadType = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188");
    private static readonly Guid _aacProfileLevel = new("7632f0e6-9538-4d61-acda-ea29c8c14456");

    private IntPtr _activate;
    private IntPtr _encoder;
    private uint _outputSize;
    private bool _providesSamples;
    private long _samples;

    private MediaFoundationAac(IntPtr activate, IntPtr encoder) => (_activate, _encoder) = (activate, encoder);

    /// <summary>The encoder, ready; null, with why, when this Windows has none or it will not take the format.</summary>
    public static MediaFoundationAac? Open(out string? why)
    {
        try
        {
            int started = NativeMethods.MFStartup(MediaFoundationVersion, 0);
            if (started < 0)
            {
                why = $"Media Foundation would not start (0x{started:X8})";
                return null;
            }
        }
        catch (DllNotFoundException)
        {
            why = "Media Foundation is not on this computer";
            return null;
        }

        MediaFoundationAac? opened = null;
        try
        {
            opened = First(out why);
            return opened;
        }
        finally
        {
            if (opened is null)
            {
                _ = NativeMethods.MFShutdown();
            }
        }
    }

    /// <summary>
    /// Why this Windows cannot make the sound, or null when it can: the encoder opened, given a quarter of a second of silence of the
    /// program's own and what it made read as the relay reads it. No microphone is involved.
    /// </summary>
    public static string? Check()
    {
        using MediaFoundationAac? encoder = Open(out string? why);
        if (encoder is null)
        {
            return why;
        }

        int frames = 0;
        string? problem = null;
        try
        {
            encoder.Encode(
                new short[SoundFrames.SampleRate / 4],
                made =>
                {
                    int read = SoundFrames.Count(made, out string? wrong);
                    frames += read;
                    problem ??= wrong;
                });
        }
        catch (MicrophoneFailedException failure)
        {
            return failure.Message;
        }

        return problem is not null ? $"the encoder's frames do not read: {problem}" : frames == 0 ? "the encoder made nothing" : null;
    }

    public void Encode(ReadOnlySpan<short> samples, SoundMade made)
    {
        ArgumentNullException.ThrowIfNull(made);
        ObjectDisposedException.ThrowIf(_encoder == IntPtr.Zero, this);
        if (samples.IsEmpty)
        {
            return;
        }

        try
        {
            Give(MemoryMarshal.AsBytes(samples), samples.Length);
            while (Collect(made))
            {
            }
        }
        catch (ComFailedException problem)
        {
            throw new MicrophoneFailedException($"the sound could not be encoded (0x{problem.Result:X8})");
        }
    }

    public void Dispose()
    {
        if (_encoder == IntPtr.Zero)
        {
            return;
        }

        _ = Message(EndStreaming);
        Com.Release(ref _encoder);
        _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_activate, 34))(_activate);
        Com.Release(ref _activate);
        _ = NativeMethods.MFShutdown();
    }

    // The first encoder Windows lists that takes the format.
    private static MediaFoundationAac? First(out string? why)
    {
        IntPtr* activates = null;
        uint count = 0;
        string? last = null;
        try
        {
            var input = new TypeInfo { Major = _audio, Sub = _pcm };
            var output = new TypeInfo { Major = _audio, Sub = _aac };
            int listed = NativeMethods.MFTEnumEx(_encoders, InStep | SortedAndFiltered, &input, &output, &activates, &count);
            if (listed < 0 || count == 0)
            {
                why = listed < 0 ? $"Windows would not list its AAC encoders (0x{listed:X8})" : "this Windows has no AAC encoder";
                return null;
            }

            for (uint i = 0; i < count; i++)
            {
                if (TryOne(activates[i], out last) is { } opened)
                {
                    activates[i] = IntPtr.Zero;
                    why = null;
                    return opened;
                }
            }

            why = $"no AAC encoder of Windows' would start ({last})";
            return null;
        }
        finally
        {
            for (uint i = 0; i < count; i++)
            {
                Com.Release(ref activates[i]);
            }

            if (activates is not null)
            {
                Marshal.FreeCoTaskMem((IntPtr)activates);
            }
        }
    }

    private static MediaFoundationAac? TryOne(IntPtr activate, out string? why)
    {
        IntPtr encoder = IntPtr.Zero, produced = IntPtr.Zero, taken = IntPtr.Zero;
        try
        {
            Guid iid = _transform;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(activate, 33))(activate, &iid, &encoder), "ActivateObject");

            produced = Describe(_aac, SoundFrames.BytesPerSecond);
            Com.Check(SetUInt32(produced, _aacPayloadType, 1), "ADTS frames");
            Com.Check(SetUInt32(produced, _aacProfileLevel, 0x29), "AAC-LC");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Com.Slot(encoder, 16))(encoder, 0, produced, 0), "SetOutputType");

            taken = Describe(_pcm, SoundFrames.SampleRate * sizeof(short));
            Com.Check(SetUInt32(taken, _blockAlignment, sizeof(short)), "block alignment");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Com.Slot(encoder, 15))(encoder, 0, taken, 0), "SetInputType");

            StreamInfo info;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, StreamInfo*, int>)Com.Slot(encoder, 7))(encoder, 0, &info), "GetOutputStreamInfo");
            var opened = new MediaFoundationAac(activate, encoder) { _outputSize = info.Size, _providesSamples = (info.Flags & ProvidesSamples) != 0 };
            Com.Check(opened.Message(BeginStreaming), "begin streaming");
            Com.Check(opened.Message(StartOfStream), "start of stream");
            encoder = IntPtr.Zero;
            why = null;
            return opened;
        }
        catch (ComFailedException problem)
        {
            why = problem.Message;
            return null;
        }
        finally
        {
            Com.Release(ref produced);
            Com.Release(ref taken);
            if (encoder != IntPtr.Zero)
            {
                Com.Release(ref encoder);
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(activate, 34))(activate);
            }
        }
    }

    // An audio type at the protocol's rate, mono and 16 bits, with the bytes a second given.
    private static IntPtr Describe(Guid subtype, int bytesPerSecond)
    {
        IntPtr type;
        Com.Check(NativeMethods.MFCreateMediaType(&type), "MFCreateMediaType");
        try
        {
            Com.Check(SetGuid(type, _majorType, _audio), "major type");
            Com.Check(SetGuid(type, _subtype, subtype), "subtype");
            Com.Check(SetUInt32(type, _bitsPerSample, 16), "bits a sample");
            Com.Check(SetUInt32(type, _samplesPerSecond, SoundFrames.SampleRate), "sample rate");
            Com.Check(SetUInt32(type, _channels, SoundFrames.Channels), "channels");
            Com.Check(SetUInt32(type, _averageBytes, (uint)bytesPerSecond), "bytes a second");
            return type;
        }
        catch (ComFailedException)
        {
            Com.Release(ref type);
            throw;
        }
    }

    // Samples into the encoder, copied into memory of its own, with the time they begin at in the encoder's units since it opened.
    private void Give(ReadOnlySpan<byte> bytes, int samples)
    {
        IntPtr buffer = IntPtr.Zero, sample = IntPtr.Zero;
        try
        {
            Com.Check(NativeMethods.MFCreateMemoryBuffer((uint)bytes.Length, &buffer), "MFCreateMemoryBuffer");
            byte* at;
            uint most, current;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(buffer, 3))(buffer, &at, &most, &current), "Lock");
            try
            {
                // Never past what the buffer says it holds, whatever was asked of it.
                if (most < bytes.Length)
                {
                    throw new ComFailedException("the encoder's buffer is smaller than the sound");
                }

                bytes.CopyTo(new Span<byte>(at, bytes.Length));
            }
            finally
            {
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(buffer, 4))(buffer);
            }

            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Slot(buffer, 6))(buffer, (uint)bytes.Length), "SetCurrentLength");
            Com.Check(NativeMethods.MFCreateSample(&sample), "MFCreateSample");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Slot(sample, 42))(sample, buffer), "AddBuffer");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Slot(sample, 36))(sample, _samples * HundredNanosecondsPerSecond / SoundFrames.SampleRate), "SetSampleTime");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Slot(sample, 38))(sample, samples * HundredNanosecondsPerSecond / SoundFrames.SampleRate), "SetSampleDuration");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Com.Slot(_encoder, 24))(_encoder, 0, sample, 0), "ProcessInput");
            _samples += samples;
        }
        finally
        {
            Com.Release(ref sample);
            Com.Release(ref buffer);
        }
    }

    // One piece out of the encoder, handed on; false when it wants more sound first.
    private bool Collect(SoundMade made)
    {
        var data = new OutputBuffer();
        if (!_providesSamples)
        {
            IntPtr buffer = IntPtr.Zero, own = IntPtr.Zero;
            try
            {
                Com.Check(NativeMethods.MFCreateMemoryBuffer(_outputSize, &buffer), "MFCreateMemoryBuffer");
                Com.Check(NativeMethods.MFCreateSample(&own), "MFCreateSample");
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Slot(own, 42))(own, buffer), "AddBuffer");
                data.Sample = own;
                own = IntPtr.Zero;
            }
            finally
            {
                Com.Release(ref own);
                Com.Release(ref buffer);
            }
        }

        uint status;
        int result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, OutputBuffer*, uint*, int>)Com.Slot(_encoder, 25))(_encoder, 0, 1, &data, &status);
        IntPtr whole = IntPtr.Zero;
        try
        {
            if (result == NeedsMore)
            {
                return false;
            }

            Com.Check(result, "ProcessOutput");
            if (data.Sample == IntPtr.Zero)
            {
                return false;
            }

            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Slot(data.Sample, 41))(data.Sample, &whole), "ConvertToContiguousBuffer");
            byte* at;
            uint most, length;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(whole, 3))(whole, &at, &most, &length), "Lock");
            try
            {
                if (length > 0)
                {
                    // Never past what the buffer says it holds.
                    made(new ReadOnlySpan<byte>(at, (int)Math.Min(length, most)));
                }
            }
            finally
            {
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(whole, 4))(whole);
            }

            return true;
        }
        finally
        {
            Com.Release(ref whole);
            Com.Release(ref data.Sample);
            Com.Release(ref data.Events);
        }
    }

    private int Message(uint message) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, int>)Com.Slot(_encoder, 23))(_encoder, message, 0);

    // IMFAttributes: SetUINT32 slot 21, SetGUID slot 24.
    private static int SetUInt32(IntPtr attributes, Guid key, uint value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Com.Slot(attributes, 21))(attributes, &key, value);

    private static int SetGuid(IntPtr attributes, Guid key, Guid value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Slot(attributes, 24))(attributes, &key, &value);

    [StructLayout(LayoutKind.Sequential)]
    private struct TypeInfo
    {
        public Guid Major, Sub;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamInfo
    {
        public uint Flags, Size, Alignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputBuffer
    {
        public uint Stream;
        public IntPtr Sample;
        public uint Status;
        public IntPtr Events;
    }

    private static class NativeMethods
    {
        [DllImport("mfplat.dll")]
        public static extern int MFStartup(int version, int flags);

        [DllImport("mfplat.dll")]
        public static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        public static extern int MFTEnumEx(Guid category, uint flags, TypeInfo* input, TypeInfo* output, IntPtr** activates, uint* count);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateMediaType(IntPtr* type);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateMemoryBuffer(uint length, IntPtr* buffer);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateSample(IntPtr* sample);
    }
}
