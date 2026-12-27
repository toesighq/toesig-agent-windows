using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Exam;

namespace Toesig.Agent.Tests;

/// <summary>
/// Sound for the tests: a tone they make, and Windows' own decoder over what the agent's encoder made of it (W57-S2-AC1), through a file in
/// the temporary folder that holds nothing but that tone and is deleted at once. Nothing here opens a microphone.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class TestSound
{
    /// <summary>Ten whole waves in a frame of 1,024 samples at 48 kHz.</summary>
    public const double Hertz = 468.75;

    private const uint FirstAudio = 0xFFFFFFFD;

    /// <summary><paramref name="count"/> samples of the tone, beginning <paramref name="from"/> samples into it.</summary>
    public static short[] Tone(int count, long from = 0) =>
        [.. Enumerable.Range(0, count).Select(i => (short)Math.Round(0.5 * short.MaxValue * Math.Sin(2 * Math.PI * Hertz * (from + i) / SoundFrames.SampleRate)))];

    /// <summary>The pitch of <paramref name="samples"/>, from how often they cross zero upwards.</summary>
    public static double Pitch(ReadOnlySpan<short> samples, int rate)
    {
        int first = -1, last = -1, crossings = 0;
        for (int i = 1; i < samples.Length; i++)
        {
            if (samples[i - 1] < 0 && samples[i] >= 0)
            {
                first = first < 0 ? i : first;
                last = i;
                crossings++;
            }
        }

        return crossings < 2 ? 0 : (crossings - 1) * (double)rate / (last - first);
    }

    /// <summary>What Windows' own decoder makes of <paramref name="adts"/>: its samples, the rate and the channels.</summary>
    public static (short[] Samples, int Rate, int Channels) Decode(byte[] adts)
    {
        string path = Path.Combine(Path.GetTempPath(), "toesig-tone-" + Guid.NewGuid().ToString("N") + ".aac");
        File.WriteAllBytes(path, adts);
        IntPtr reader = IntPtr.Zero, wanted = IntPtr.Zero, given = IntPtr.Zero;
        Com.Check(NativeMethods.MFStartup(0x00020070, 0), "MFStartup");
        try
        {
            Com.Check(NativeMethods.MFCreateSourceReaderFromURL(path, IntPtr.Zero, &reader), "MFCreateSourceReaderFromURL");
            Com.Check(NativeMethods.MFCreateMediaType(&wanted), "MFCreateMediaType");
            Set(wanted, new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), new Guid(0x73647561, 0, 0x10, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71));
            Set(wanted, new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), new Guid(1, 0, 0x10, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71));
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Com.Slot(reader, 7))(reader, FirstAudio, IntPtr.Zero, wanted), "SetCurrentMediaType");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Slot(reader, 6))(reader, FirstAudio, &given), "GetCurrentMediaType");
            int rate = Get(given, new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba")), channels = Get(given, new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a"));
            var samples = new List<short>();
            while (Next(reader, samples))
            {
            }

            return ([.. samples], rate, channels);
        }
        finally
        {
            Com.Release(ref given);
            Com.Release(ref wanted);
            Com.Release(ref reader);
            _ = NativeMethods.MFShutdown();
            File.Delete(path);
        }
    }

    private static bool Next(IntPtr reader, List<short> samples)
    {
        uint stream, flags;
        long at;
        IntPtr sample = IntPtr.Zero, whole = IntPtr.Zero;
        try
        {
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Com.Slot(reader, 9))(reader, FirstAudio, 0, &stream, &flags, &at, &sample), "ReadSample");
            if (sample != IntPtr.Zero)
            {
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Slot(sample, 41))(sample, &whole), "ConvertToContiguousBuffer");
                byte* bytes;
                uint most, length;
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(whole, 3))(whole, &bytes, &most, &length), "Lock");
                samples.AddRange(MemoryMarshal.Cast<byte, short>(new ReadOnlySpan<byte>(bytes, (int)length)));
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(whole, 4))(whole);
            }

            // The end of the stream, or an error on it.
            return (flags & 0x3) == 0;
        }
        finally
        {
            Com.Release(ref whole);
            Com.Release(ref sample);
        }
    }

    private static void Set(IntPtr attributes, Guid key, Guid value) =>
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Slot(attributes, 24))(attributes, &key, &value), "SetGUID");

    private static int Get(IntPtr attributes, Guid key)
    {
        uint value;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Com.Slot(attributes, 7))(attributes, &key, &value), "GetUINT32");
        return (int)value;
    }

    private static class NativeMethods
    {
        [DllImport("mfplat.dll")]
        public static extern int MFStartup(int version, int flags);

        [DllImport("mfplat.dll")]
        public static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        public static extern int MFCreateMediaType(IntPtr* type);

        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        public static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr attributes, IntPtr* reader);
    }
}
