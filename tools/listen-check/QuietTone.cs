using System.Runtime.InteropServices;
using Microsoft.Win32;

/// <summary>
/// A tone hardly anybody would hear, played through Windows' default output and measured where Windows has mixed it (its loopback), so a
/// change Windows makes to other sound is seen as a number. Only the tone's own pitch is measured, and nothing is kept. It is played by a
/// process of its own, as what a child is listening to is, since Windows never turns a program's sound down for its own call.
/// </summary>
internal sealed unsafe class QuietTone : IDisposable
{
    private const double Hertz = 1_000;
    private const double Amplitude = 0.004;
    private const int Rate = 48_000;
    private static readonly Guid _enumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid _renderClient = new("f294acfc-3146-4483-a7bf-addca7c260e2");
    private static readonly Guid _captureClient = new("c8adbd64-e71e-48a0-a4de-185c395cd317");
    private static readonly PropertyKey _formFactor = new() { Set = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), Id = 0 };
    private readonly System.Diagnostics.Process _playing;

    public QuietTone()
    {
        IMMDevice device = Default(0, 0);
        Check(device.OpenPropertyStore(0, out IPropertyStore store), "the output's kind");
        PropertyKey key = _formFactor;
        Check(store.GetValue(ref key, out PropVariant value), "the output's kind");
        Kind = value.Number switch { 1 => "speakers", 3 => "headphones", 5 => "a headset", 9 => "a display", uint other => $"an output of kind {other}" };
        _playing = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--play") { RedirectStandardInput = true, UseShellExecute = false })!;
    }

    /// <summary>What kind of output it is, never its name.</summary>
    public string Kind { get; }

    public static string DuckingPreference() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Multimedia\Audio", "UserDuckingPreference", null) switch
        {
            0 => "mutes other sound",
            1 => "turns other sound down by 80%",
            2 => "turns other sound down by 50%",
            3 => "does nothing",
            _ => "not set, which is down by 80%",
        };

    /// <summary>The tone's level in decibels under full scale, over the time given.</summary>
    public double Level(TimeSpan time)
    {
        IAudioClient client = Client(Default(0, 0));
        WaveFormat format = Format();
        Check(client.Initialize(0, 0x00020000 | 0x80000000 | 0x08000000, 10_000_000, 0, ref format, IntPtr.Zero), "the loopback");
        Guid iid = _captureClient;
        Check(client.GetService(ref iid, out object service), "the loopback");
        var capture = (IAudioCaptureClient)service;
        Check(client.Start(), "the loopback");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double real = 0, imaginary = 0;
        long count = 0;
        while (clock.Elapsed < time)
        {
            Thread.Sleep(20);
            while (capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr.Zero, IntPtr.Zero) == 0 && frames > 0)
            {
                if ((flags & 2) == 0)
                {
                    float* samples = (float*)data;
                    for (uint i = 0; i < frames; i++, count++)
                    {
                        double angle = 2 * Math.PI * Hertz * count / Rate;
                        real += samples[i] * Math.Cos(angle);
                        imaginary += samples[i] * Math.Sin(angle);
                    }
                }

                _ = capture.ReleaseBuffer(frames);
            }
        }

        _ = client.Stop();
        Marshal.ReleaseComObject(capture);
        Marshal.ReleaseComObject(client);
        return count == 0 ? double.NegativeInfinity : 20 * Math.Log10(2 * Math.Sqrt((real * real) + (imaginary * imaginary)) / count);
    }

    /// <summary>The tone's level over the last second of a call, its microphone and its sound both opened as one, which the agent never does.</summary>
    public double DuringACall(TimeSpan time)
    {
        IAudioClient2 microphone = Called(1), sound = Called(0);
        Thread.Sleep(time - TimeSpan.FromSeconds(1));
        double level = Level(TimeSpan.FromSeconds(1));
        foreach (IAudioClient2 client in new[] { microphone, sound })
        {
            _ = client.Stop();
            Marshal.ReleaseComObject(client);
        }

        return level;
    }

    private static IAudioClient2 Called(int flow)
    {
        IMMDevice device = Default(flow, 2);
        Guid iid = typeof(IAudioClient2).GUID;
        Check(device.Activate(ref iid, 0x17, IntPtr.Zero, out object made), "the call");
        var client = (IAudioClient2)made;
        var properties = new ClientProperties { Size = (uint)sizeof(ClientProperties), Offload = 0, Category = 3, Options = 0 };
        Check(client.SetClientProperties(ref properties), "the call's category");
        WaveFormat format = Format();
        Check(client.Initialize(0, 0x80000000 | 0x08000000, 10_000_000, 0, ref format, IntPtr.Zero), "the call");
        Check(client.Start(), "the call");
        return client;
    }

    public void Dispose()
    {
        // The player ends when its input does, so it never outlives this one, however this one ends.
        _playing.StandardInput.Close();
        _ = _playing.WaitForExit(2_000);
        _playing.Dispose();
    }

    private static IMMDevice Default(int flow, int role)
    {
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(_enumeratorClass)!)!;
        Check(enumerator.GetDefaultAudioEndpoint(flow, role, out IMMDevice device), "the default device");
        return device;
    }

    private static IAudioClient Client(IMMDevice device)
    {
        Guid iid = typeof(IAudioClient).GUID;
        Check(device.Activate(ref iid, 0x17, IntPtr.Zero, out object client), "the device");
        return (IAudioClient)client;
    }

    // 32-bit samples, so a tone this quiet still has all its shape.
    private static WaveFormat Format() => new() { Tag = 3, Channels = 1, SamplesPerSecond = Rate, BytesPerSecond = Rate * 4, BlockAlign = 4, BitsPerSample = 32 };

    private static void Check(int result, string what)
    {
        if (result < 0)
        {
            throw new InvalidOperationException($"{what} failed (0x{result:X8})");
        }
    }

    /// <summary>Plays the tone until the program's input ends: the player's own process.</summary>
    public static void Play()
    {
        using var ended = new ManualResetEventSlim();
        _ = Task.Run(() =>
        {
            _ = Console.In.ReadToEnd();
            ended.Set();
        });
        IAudioClient client = Client(Default(0, 0));
        WaveFormat format = Format();
        Check(client.Initialize(0, 0x80000000 | 0x08000000, 2_000_000, 0, ref format, IntPtr.Zero), "the tone");
        Check(client.GetBufferSize(out uint size), "the tone");
        Guid iid = _renderClient;
        Check(client.GetService(ref iid, out object service), "the tone");
        var render = (IAudioRenderClient)service;
        long at = 0;
        bool started = false;
        while (!ended.IsSet)
        {
            Check(client.GetCurrentPadding(out uint waiting), "the tone");
            uint room = size - waiting;
            if (room > 0 && render.GetBuffer(room, out IntPtr data) >= 0)
            {
                float* samples = (float*)data;
                for (uint i = 0; i < room; i++, at++)
                {
                    // Faded in over a quarter of a second, so it never clicks.
                    samples[i] = (float)(Amplitude * Math.Min(1.0, at / (Rate / 4.0)) * Math.Sin(2 * Math.PI * Hertz * at / Rate));
                }

                _ = render.ReleaseBuffer(room, 0);
            }

            if (!started)
            {
                started = true;
                Check(client.Start(), "the tone");
            }

            Thread.Sleep(30);
        }

        _ = client.Stop();
        Marshal.ReleaseComObject(render);
        Marshal.ReleaseComObject(client);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Set;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Kind, A, B, C;
        public uint Number;
        public uint High;
        public IntPtr Rest;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSecond, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientProperties
    {
        public uint Size;
        public int Offload, Category, Options;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long buffer, long period, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, ref WaveFormat format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long usual, out long least);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2
    {
        [PreserveSig] int Initialize(int mode, uint flags, long buffer, long period, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, ref WaveFormat format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long usual, out long least);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ref ClientProperties properties);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr position, IntPtr counter);
        [PreserveSig] int ReleaseBuffer(uint frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }
}
