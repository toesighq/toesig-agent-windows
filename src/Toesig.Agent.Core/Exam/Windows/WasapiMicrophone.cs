using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Core.Exam.Windows;

/// <summary>
/// The computer's microphone on Windows (W57-S3, D290): the one Windows gives by default, read through Windows' own audio interface in
/// shared mode, through COM's own tables with no package (ADR-0073), as the camera is. Windows makes 48 kHz, mono, 16 bits from whatever
/// the device gives. It is never opened as a call: the default is asked for in the ordinary role and no category is set, since a call makes
/// Windows turn other sound down, which would tell a child the moment a teacher listens (ADR-0028). Nothing unmutes it, turns it up or
/// chooses another. Its name is never asked for. Opened, read and closed on one thread, which has a COM apartment of its own meanwhile.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WasapiMicrophone : IMicrophoneSource
{
    private const int Capture = 1, Ordinary = 0, Active = 1, Shared = 0;
    private const uint ConvertsFormat = 0x80000000, ConvertsWell = 0x08000000;
    private const uint Silent = 0x2;
    private const int BufferEmpty = 0x08890001;
    private const uint AnyContext = 0x17;
    private const long OneSecond = 10_000_000;

    private static readonly Guid _enumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid _enumerator = new("a95664d2-9614-4f35-a746-de8db63617e6");
    private static readonly Guid _audioClient = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
    private static readonly Guid _captureClient = new("c8adbd64-e71e-48a0-a4de-185c395cd317");

    private IntPtr _client;
    private IntPtr _capture;
    private bool _apartment;
    private bool _started;
    private short[] _silence = [];

    /// <summary>
    /// How many microphones Windows lists as active, opening none; null, with why, when they cannot be listed. Whatever Windows lists as
    /// a capture device counts, a line in or a virtual cable too.
    /// </summary>
    public static int? Count(out string? why)
    {
        bool apartment = NativeMethods.CoInitializeEx(IntPtr.Zero, 0) >= 0;
        IntPtr enumerator = IntPtr.Zero, list = IntPtr.Zero;
        try
        {
            enumerator = Enumerator();
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int, uint, IntPtr*, int>)Com.Slot(enumerator, 3))(enumerator, Capture, Active, &list), "EnumAudioEndpoints");
            uint count;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Com.Slot(list, 3))(list, &count), "GetCount");
            why = null;
            return (int)count;
        }
        catch (ComFailedException problem)
        {
            why = $"0x{problem.Result:X8}";
            return null;
        }
        finally
        {
            Com.Release(ref list);
            Com.Release(ref enumerator);
            if (apartment)
            {
                NativeMethods.CoUninitialize();
            }
        }
    }

    public void Open()
    {
        _apartment = NativeMethods.CoInitializeEx(IntPtr.Zero, 0) >= 0;
        IntPtr enumerator = IntPtr.Zero, device = IntPtr.Zero;
        try
        {
            enumerator = Enumerator();
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Com.Slot(enumerator, 4))(enumerator, Capture, Ordinary, &device), "GetDefaultAudioEndpoint");
            Guid wanted = _audioClient;
            IntPtr client;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Com.Slot(device, 3))(device, &wanted, AnyContext, IntPtr.Zero, &client), "Activate");
            _client = client;

            var format = new WaveFormat
            {
                Tag = 1,
                Channels = SoundFrames.Channels,
                SamplesPerSecond = SoundFrames.SampleRate,
                BytesPerSecond = SoundFrames.SampleRate * SoundFrames.Channels * sizeof(short),
                BlockAlign = SoundFrames.Channels * sizeof(short),
                BitsPerSample = 16,
            };
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, WaveFormat*, Guid*, int>)Com.Slot(_client, 3))(_client, Shared, ConvertsFormat | ConvertsWell, OneSecond, 0, &format, null), "Initialize");
            wanted = _captureClient;
            IntPtr capture;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(_client, 14))(_client, &wanted, &capture), "GetService");
            _capture = capture;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_client, 10))(_client), "Start");
            _started = true;
        }
        catch (ComFailedException problem)
        {
            throw new MicrophoneFailedException(MicrophoneCopy.For(problem.Result));
        }
        finally
        {
            Com.Release(ref device);
            Com.Release(ref enumerator);
        }
    }

    public int Read(SoundHeard heard)
    {
        ArgumentNullException.ThrowIfNull(heard);
        ObjectDisposedException.ThrowIf(_capture == IntPtr.Zero, this);
        return Drain(_capture, ref _silence, heard);
    }

    // Every packet waiting, each given back before the next is taken, and never more than Windows' own buffer holds: a driver that always has
    // another packet would otherwise keep its reader here, where a stop is not seen. What is left is the next turn's.
    internal static int Drain(IntPtr capture, ref short[] silence, SoundHeard heard)
    {
        int packets = 0;
        for (long taking = 0; taking < SoundFrames.SampleRate; packets++)
        {
            byte* data;
            uint frames, flags;
            int taken = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, ulong*, ulong*, int>)Com.Slot(capture, 3))(capture, &data, &frames, &flags, null, null);
            if (taken < 0)
            {
                throw new MicrophoneFailedException(MicrophoneCopy.For(taken));
            }

            if (taken == BufferEmpty || frames == 0)
            {
                return packets;
            }

            taking += frames;
            try
            {
                // A packet marked silent is silence, whatever its memory still holds from before.
                if ((flags & Silent) != 0)
                {
                    if (silence.Length < frames)
                    {
                        silence = new short[frames];
                    }

                    heard(silence.AsSpan(0, (int)frames));
                }
                else
                {
                    heard(new ReadOnlySpan<short>(data, (int)frames));
                }
            }
            finally
            {
                taken = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Slot(capture, 4))(capture, frames);
            }

            if (taken < 0)
            {
                throw new MicrophoneFailedException(MicrophoneCopy.For(taken));
            }
        }

        return packets;
    }

    public void Close()
    {
        if (_started)
        {
            _started = false;
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_client, 11))(_client);
        }

        Com.Release(ref _capture);
        Com.Release(ref _client);
        if (_apartment)
        {
            _apartment = false;
            NativeMethods.CoUninitialize();
        }
    }

    private static IntPtr Enumerator()
    {
        Guid made = _enumeratorClass, wanted = _enumerator;
        IntPtr enumerator;
        Com.Check(NativeMethods.CoCreateInstance(&made, IntPtr.Zero, AnyContext, &wanted, &enumerator), "the list of sound devices");
        return enumerator;
    }

    // WAVEFORMATEX, which is packed.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSecond, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, Extra;
    }

    private static class NativeMethods
    {
        [DllImport("ole32.dll")]
        public static extern int CoInitializeEx(IntPtr reserved, uint how);

        [DllImport("ole32.dll")]
        public static extern void CoUninitialize();

        [DllImport("ole32.dll")]
        public static extern int CoCreateInstance(Guid* made, IntPtr outer, uint context, Guid* wanted, IntPtr* instance);
    }
}
