using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Core.Video.Windows;

/// <summary>
/// Windows' hardware H.264 encoder (ADR-0089 decision 3), as Media Foundation offers it: the graphics vendor's transform, called through
/// COM's own tables with no package (ADR-0073), as the capture source calls DirectX. Each hardware encoder Windows lists is tried in turn
/// until one starts, since a listed one may not (the probe found one that would not, on a card driving no display). It is set as the Mac's
/// is: High profile at level 5.1, low latency with no B pictures, keyframes only when asked (a GOP size of 0) and peak-constrained rate
/// control at half the ceiling with a peak of 85% of it. Frames are NV12 in ordinary memory or, for an encoder opened on the display's own
/// graphics card (ADR-0120), the card's textures, of which nothing is copied through the processor.
/// </summary>
/// <remarks>
/// A hardware encoder works by events: it says when it can take a frame and when it has a picture. One thread waits on its events and
/// does what each asks; a frame given while the encoder cannot take one waits in the one place there is, and a newer frame replaces it, so
/// the picture sent is always the newest and nothing queues. Every call into the encoder but the wait on its events is made under one lock. Closing ends the stream,
/// shuts the encoder down (which ends the thread's wait) and releases everything; nothing is written anywhere, and pictures are handed on
/// and dropped.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationH264 : ILiveVideoEncoding, IRecordingEncoding
{
    private const int MediaFoundationVersion = 0x00020070;
    private const uint HardwareOnly = 0x4 | 0x40;
    private const uint NeedInput = 601, HaveOutput = 602, EventError = 1;
    private const uint SetDevice = 0x2, BeginStreaming = 0x10000000, EndStreaming = 0x10000001, StartOfStream = 0x10000003;
    private const int StreamChange = unchecked((int)0xC00D6D61);
    private const int Shutdown = unchecked((int)0xC00D3E85);
    private const uint ProvidesSamples = 0x100;

    private static readonly Guid _video = new(0x73646976, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    private static readonly Guid _h264 = new(0x34363248, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    private static readonly Guid _nv12 = new(0x3231564E, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    private static readonly Guid _encoders = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    private static readonly Guid _transform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid _eventGenerator = new("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d");
    private static readonly Guid _codecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    private static readonly Guid _shutdown = new("97ec2ea4-0e42-4937-97ac-9d6d328824e1");
    private static readonly Guid _asyncUnlock = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    private static readonly Guid _lowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid _texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid _majorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid _subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid _frameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid _frameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid _pixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid _interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid _averageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid _profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static readonly Guid _level = new("96f66574-11c5-4015-8666-bff516436da7");
    private static readonly Guid _stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid _matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    private static readonly Guid _range = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    private static readonly Guid _primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    private static readonly Guid _transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    private static readonly Guid _rateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    private static readonly Guid _meanBitrate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    private static readonly Guid _maxBitrate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465");
    private static readonly Guid _gopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private static readonly Guid _bPictures = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    private static readonly Guid _forceKeyframe = new("398c1b98-8353-475a-9ef2-8f265d260345");

    private readonly Lock _gate = new();
    private readonly Action<byte[], long> _output;
    private readonly Action<string> _failed;
    private readonly int _width, _height;
    private readonly Thread _events;
    private readonly byte[] _spare;
    private CardFrame? _spareCard;
    private IntPtr _manager;
    private IntPtr _activate, _encoder, _generator, _codec;
    private int _credits;
    private long? _waiting;
    private bool _keyframeAsked;
    private volatile bool _closing;
    private int _failedOnce;
    private bool _started;
    private bool _released;

    private MediaFoundationH264(IntPtr activate, IntPtr encoder, IntPtr generator, IntPtr codec, int width, int height, bool onCard, Action<byte[], long> output, Action<string> failed)
    {
        OnCard = onCard;
        (_activate, _encoder, _generator, _codec, _width, _height, _output, _failed) = (activate, encoder, generator, codec, width, height, output, failed);
        _spare = onCard ? [] : new byte[width * height * 3 / 2];
        _events = new Thread(Events) { IsBackground = true, Name = "Toesig live video encoder" };
    }

    /// <summary>The friendly name of the encoder that started, for the agent's log.</summary>
    public string Name { get; private set; } = "";

    /// <summary>Whether its frames are the graphics card's textures rather than bytes in memory.</summary>
    public bool OnCard { get; }

    /// <summary>
    /// The first hardware encoder that starts, at <paramref name="width"/> by <paramref name="height"/> (each even) and
    /// <paramref name="fps"/> frames a second under <paramref name="ceiling"/> bits a second; null, with why, when none will. Each picture
    /// goes to <paramref name="output"/> as Annex B with its time; a failure after the start goes once to <paramref name="failed"/>. With
    /// <paramref name="card"/>, only one that takes its frames on that card.
    /// </summary>
    public static MediaFoundationH264? Open(int width, int height, int fps, int ceiling, Action<byte[], long> output, Action<string> failed, out string? why, CardDevice? card = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(failed);
        why = null;
        if (width < 2 || height < 2 || width % 2 != 0 || height % 2 != 0 || fps < 1 || ceiling < 1)
        {
            why = "live video's size, frame rate or ceiling is out of range";
            return null;
        }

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

        IntPtr* activates = null;
        uint count = 0;
        string? last = null;
        try
        {
            var input = new TypeInfo { Major = _video, Sub = _nv12 };
            var produced = new TypeInfo { Major = _video, Sub = _h264 };
            Guid category = _encoders;
            int listed = NativeMethods.MFTEnumEx(category, HardwareOnly, &input, &produced, &activates, &count);
            if (listed < 0 || count == 0)
            {
                why = listed < 0 ? $"Windows would not list its H.264 encoders (0x{listed:X8})" : "this computer has no hardware H.264 encoder";
                _ = NativeMethods.MFShutdown();
                return null;
            }

            for (uint i = 0; i < count; i++)
            {
                IntPtr activate = activates[i];
                MediaFoundationH264? opened = TryOne(activate, width, height, fps, ceiling, output, failed, card, out last);
                if (opened is not null)
                {
                    activates[i] = IntPtr.Zero;
                    return opened;
                }
            }

            why = $"no hardware H.264 encoder would start ({last})";
            _ = NativeMethods.MFShutdown();
            return null;
        }
        finally
        {
            for (uint i = 0; i < count; i++)
            {
                IntPtr left = activates[i];
                Com.Release(ref left);
            }

            if (activates is not null)
            {
                Marshal.FreeCoTaskMem((IntPtr)activates);
            }
        }
    }

    /// <summary>
    /// Why this computer cannot make live video, or null when an encoder started (and was closed again) at <paramref name="width"/> by
    /// <paramref name="height"/>, the size live video sends its main display at.
    /// </summary>
    public static string? Check(int width, int height)
    {
        using MediaFoundationH264? encoder = Open(width, height, LiveVideoController.MostFramesPerSecond, LiveVideoController.MostBitsPerSecond, (_, _) => { }, _ => { }, out string? why);
        return why;
    }

    /// <summary>
    /// A frame to encode, at <paramref name="time"/> in units of 100 nanoseconds (each later than the last); a keyframe when asked. Never
    /// blocks: a frame the encoder cannot take yet waits, replaced by any newer one.
    /// </summary>
    public void Encode(Nv12Frame frame, long time, bool keyframe) => Encode((IVideoFrame)frame, time, keyframe);

    /// <summary>The same for a frame in memory or on the card, whichever this encoder was opened for; it shares the card's while it needs it.</summary>
    public void Encode(IVideoFrame frame, long time, bool keyframe)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var memory = frame as Nv12Frame;
        var card = frame as CardFrame;
        if (OnCard ? card is null : memory is null)
        {
            throw new ArgumentException("the frame is not where the encoder was opened to read it", nameof(frame));
        }

        if (frame.Width != _width || frame.Height != _height)
        {
            throw new ArgumentException("the frame is not the size the encoder was opened at", nameof(frame));
        }

        lock (_gate)
        {
            if (_closing || _encoder == IntPtr.Zero)
            {
                return;
            }

            _keyframeAsked |= keyframe;
            if (_credits > 0)
            {
                Feed(memory?.Bytes, card, time);
            }
            else
            {
                // Copied, since the caller makes its next frame in the same memory; a frame already waiting is replaced.
                memory?.Bytes.CopyTo(_spare, 0);
                _spareCard?.Dispose();
                _spareCard = card?.Share();
                _waiting = time;
            }
        }
    }

    /// <summary>
    /// Stops the encoder and releases it, safe from any thread: from its own event thread (a failure handled there) the release is left to
    /// that thread's end, which the shutdown brings at once.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            _waiting = null;
            _spareCard?.Dispose();
            _spareCard = null;
            if (_encoder != IntPtr.Zero && _started)
            {
                _ = Message(EndStreaming);
            }

            // Shutting the encoder down ends the event thread's wait with "shut down"; an encoder without the interface is shut down by
            // the object that made it.
            if (_encoder != IntPtr.Zero && Marshal.QueryInterface(_encoder, in _shutdown, out IntPtr shutdown) >= 0)
            {
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(shutdown, 3))(shutdown);
                Com.Release(ref shutdown);
            }
            else if (_activate != IntPtr.Zero)
            {
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_activate, 34))(_activate);
            }
        }

        if (Thread.CurrentThread == _events)
        {
            return;
        }

        if (!_events.IsAlive || _events.Join(TimeSpan.FromSeconds(2)))
        {
            Release();
        }

        // An encoder that will not end its own wait: the thread is left to end with the process, and nothing is released under it.
    }

    private void Release()
    {
        lock (_gate)
        {
            if (_released)
            {
                return;
            }

            _released = true;
            Array.Clear(_spare);
            Com.Release(ref _codec);
            Com.Release(ref _generator);
            Com.Release(ref _encoder);
            Com.Release(ref _manager);
            if (_activate != IntPtr.Zero)
            {
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_activate, 34))(_activate);
                Com.Release(ref _activate);
            }

            _ = NativeMethods.MFShutdown();
        }
    }

    private static MediaFoundationH264? TryOne(IntPtr activate, int width, int height, int fps, int ceiling, Action<byte[], long> output, Action<string> failed, CardDevice? card, out string? why)
    {
        IntPtr encoder = IntPtr.Zero, attributes = IntPtr.Zero, generator = IntPtr.Zero, codec = IntPtr.Zero;
        why = null;
        try
        {
            Guid iid = _transform;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(activate, 33))(activate, &iid, &encoder), "ActivateObject");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Slot(encoder, 8))(encoder, &attributes), "GetAttributes");
            Com.Check(SetUInt32(attributes, _asyncUnlock, 1), "unlock");
            _ = SetUInt32(attributes, _lowLatency, 1);
            if (card is not null)
            {
                // Before the types: an encoder of another card refuses it here, and the next one is tried.
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, int>)Com.Slot(encoder, 23))(encoder, SetDevice, (nuint)card.Manager), "the display's card");
            }

            codec = Com.Query(encoder, _codecApi);

            // Before the types, as encoders read them when the stream is set up. B pictures are refused by some encoders; low latency
            // already rules them out.
            Com.Check(SetVariant(codec, _lowLatency, 11, ushort.MaxValue), "low latency");
            Com.Check(SetVariant(codec, _rateControl, 19, 1), "peak-constrained rate control");
            Com.Check(SetVariant(codec, _meanBitrate, 19, (uint)(ceiling / 2)), "mean bit rate");
            Com.Check(SetVariant(codec, _maxBitrate, 19, (uint)(ceiling * 85L / 100)), "peak bit rate");
            Com.Check(SetVariant(codec, _gopSize, 19, 0), "keyframes only when asked");
            _ = SetVariant(codec, _bPictures, 19, 0);

            IntPtr produced = NewType(), taken = NewType();
            try
            {
                Describe(produced, _h264, width, height, fps);
                Com.Check(SetUInt32(produced, _averageBitrate, (uint)(ceiling / 2)), "bit rate");
                Com.Check(SetUInt32(produced, _profile, 100), "High profile");
                Com.Check(SetUInt32(produced, _level, 51), "level 5.1");
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Com.Slot(encoder, 16))(encoder, 0, produced, 0), "SetOutputType");
                Describe(taken, _nv12, width, height, fps);
                Com.Check(SetUInt32(taken, _stride, (uint)width), "stride");
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Com.Slot(encoder, 15))(encoder, 0, taken, 0), "SetInputType");
            }
            finally
            {
                Com.Release(ref produced);
                Com.Release(ref taken);
            }

            generator = Com.Query(encoder, _eventGenerator);
            var opened = new MediaFoundationH264(activate, encoder, generator, codec, width, height, card is not null, output, failed);
            if (card is not null)
            {
                // Held for as long as the encoder is, whoever made it is done with it.
                opened._manager = card.Manager;
                _ = Marshal.AddRef(opened._manager);
            }

            opened.Name = Text(activate, new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3"));
            Com.Check(opened.Message(BeginStreaming), "begin streaming");
            Com.Check(opened.Message(StartOfStream), "start of stream");
            opened._started = true;
            opened._events.Start();
            encoder = generator = codec = IntPtr.Zero;
            return opened;
        }
        catch (ComFailedException problem)
        {
            why = problem.Message;
            return null;
        }
        finally
        {
            Com.Release(ref attributes);
            if (encoder != IntPtr.Zero)
            {
                Com.Release(ref codec);
                Com.Release(ref generator);
                Com.Release(ref encoder);
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(activate, 34))(activate);
            }
        }
    }

    // A video type: its subtype, size, rate, square pixels, progressive and BT.709 in video range, as the frames are converted.
    private static void Describe(IntPtr type, Guid subtype, int width, int height, int fps)
    {
        Com.Check(SetGuid(type, _majorType, _video), "major type");
        Com.Check(SetGuid(type, _subtype, subtype), "subtype");
        Com.Check(SetUInt64(type, _frameSize, ((ulong)width << 32) | (uint)height), "frame size");
        Com.Check(SetUInt64(type, _frameRate, ((ulong)fps << 32) | 1), "frame rate");
        Com.Check(SetUInt64(type, _pixelAspect, (1UL << 32) | 1), "pixel aspect");
        Com.Check(SetUInt32(type, _interlace, 2), "progressive");
        _ = SetUInt32(type, _matrix, 1);
        _ = SetUInt32(type, _range, 2);
        _ = SetUInt32(type, _primaries, 2);
        _ = SetUInt32(type, _transfer, 5);
    }

    // The encoder's events, on their own thread until it is shut down: a frame when it can take one, a picture when it has one. A close
    // made from this thread is finished here, once the wait it ends returns.
    private void Events()
    {
        try
        {
            Loop();
        }
        finally
        {
            if (_closing)
            {
                Release();
            }
        }
    }

    private void Loop()
    {
        while (true)
        {
            IntPtr happened = IntPtr.Zero;
            int got = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Slot(_generator, 3))(_generator, 0, &happened);
            if (got < 0)
            {
                if (got != Shutdown && !_closing)
                {
                    Fail($"the encoder's events ended (0x{got:X8})");
                }

                return;
            }

            uint type;
            int status;
            try
            {
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Com.Slot(happened, 33))(happened, &type), "event type");
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Com.Slot(happened, 35))(happened, &status), "event status");
            }
            catch (ComFailedException problem)
            {
                Fail(problem.Message);
                return;
            }
            finally
            {
                Com.Release(ref happened);
            }

            if (status < 0 || type == EventError)
            {
                Fail($"the encoder failed (0x{status:X8})");
                return;
            }

            (byte[] Picture, long Time)? made = null;
            try
            {
                lock (_gate)
                {
                    if (_closing)
                    {
                        continue;
                    }

                    if (type == NeedInput)
                    {
                        _credits++;
                        if (_waiting is { } time)
                        {
                            _waiting = null;
                            using CardFrame? card = _spareCard;
                            _spareCard = null;
                            Feed(OnCard ? null : _spare, card, time);
                        }
                    }
                    else if (type == HaveOutput)
                    {
                        made = Collect();
                    }
                }
            }
            catch (ComFailedException problem)
            {
                Fail(problem.Message);
                return;
            }

            // Handed on outside the lock, so whatever takes it may ask for a keyframe, or close the encoder, without waiting on it; nothing it
            // throws may end this thread, and with it the process.
            if (made is { } picture)
            {
                try
                {
                    _output(picture.Picture, picture.Time);
                }
#pragma warning disable CA1031 // Whatever the taker throws is a failure of live video, said once; never a crash of the agent.
                catch (Exception problem)
#pragma warning restore CA1031
                {
                    Fail($"a picture could not be handed on ({problem.GetType().Name})");
                    return;
                }
            }
        }
    }

    // One frame into the encoder, under the gate, with a credit the encoder gave; a keyframe asked for since the last is asked for now.
    private void Feed(byte[]? frame, CardFrame? card, long time)
    {
        _credits--;
        if (_keyframeAsked)
        {
            _keyframeAsked = false;
            _ = SetVariant(_codec, _forceKeyframe, 19, 1);
        }

        IntPtr buffer = IntPtr.Zero, sample = IntPtr.Zero;
        try
        {
            buffer = card is null ? Memory(frame!) : OfCard(card);
            Com.Check(NativeMethods.MFCreateSample(&sample), "MFCreateSample");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Slot(sample, 42))(sample, buffer), "AddBuffer");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Slot(sample, 36))(sample, time), "SetSampleTime");
            int taken = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Com.Slot(_encoder, 24))(_encoder, 0, sample, 0);
            if (taken < 0)
            {
                // The encoder did not take it, so it still wants a frame: the credit is its again, or input would stop here.
                _credits++;
                throw new ComFailedException("ProcessInput", taken);
            }
        }
        finally
        {
            Com.Release(ref sample);
            Com.Release(ref buffer);
        }
    }

    // A frame from memory, copied into a buffer of the encoder's.
    private static IntPtr Memory(byte[] frame)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            Com.Check(NativeMethods.MFCreateMemoryBuffer((uint)frame.Length, &buffer), "MFCreateMemoryBuffer");
            byte* at;
            uint most, current;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(buffer, 3))(buffer, &at, &most, &current), "Lock");
            try
            {
                // Never past what the buffer says it holds, whatever was asked of it.
                if (most < frame.Length)
                {
                    throw new ComFailedException("the encoder's buffer is smaller than the frame");
                }

                frame.AsSpan().CopyTo(new Span<byte>(at, frame.Length));
            }
            finally
            {
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(buffer, 4))(buffer);
            }

            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Slot(buffer, 6))(buffer, (uint)frame.Length), "SetCurrentLength");
            return buffer;
        }
        catch
        {
            Com.Release(ref buffer);
            throw;
        }
    }

    // A frame on the card as a buffer that holds a reference to it until the encoder has read it.
    private static IntPtr OfCard(CardFrame frame)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            Guid iid = _texture2D;
            Com.Check(NativeMethods.MFCreateDXGISurfaceBuffer(&iid, frame.Texture, 0, 0, &buffer), "MFCreateDXGISurfaceBuffer");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Slot(buffer, 6))(buffer, (uint)(frame.Width * frame.Height * 3 / 2)), "SetCurrentLength");
            return buffer;
        }
        catch
        {
            Com.Release(ref buffer);
            throw;
        }
    }

    // A picture out of the encoder, under the gate, as Annex B with its time; a change of the encoder's own type is taken, and gives none.
    private (byte[] Picture, long Time)? Collect()
    {
        StreamInfo info;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, StreamInfo*, int>)Com.Slot(_encoder, 7))(_encoder, 0, &info), "GetOutputStreamInfo");
        var data = new OutputBuffer();
        if ((info.Flags & ProvidesSamples) == 0)
        {
            IntPtr buffer = IntPtr.Zero, made = IntPtr.Zero;
            try
            {
                Com.Check(NativeMethods.MFCreateMemoryBuffer(Math.Max(info.Size, (uint)(_width * _height * 3 / 2)), &buffer), "MFCreateMemoryBuffer");
                Com.Check(NativeMethods.MFCreateSample(&made), "MFCreateSample");
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Slot(made, 42))(made, buffer), "AddBuffer");
                data.Sample = made;
                made = IntPtr.Zero;
            }
            finally
            {
                Com.Release(ref made);
                Com.Release(ref buffer);
            }
        }

        uint status;
        int result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, OutputBuffer*, uint*, int>)Com.Slot(_encoder, 25))(_encoder, 0, 1, &data, &status);
        try
        {
            if (result == StreamChange)
            {
                IntPtr renewed = IntPtr.Zero;
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Com.Slot(_encoder, 14))(_encoder, 0, 0, &renewed), "GetOutputAvailableType");
                try
                {
                    Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Com.Slot(_encoder, 16))(_encoder, 0, renewed, 0), "SetOutputType");
                }
                finally
                {
                    Com.Release(ref renewed);
                }

                return null;
            }

            Com.Check(result, "ProcessOutput");
            long time = 0;
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Com.Slot(data.Sample, 35))(data.Sample, &time);
            IntPtr whole = IntPtr.Zero;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Slot(data.Sample, 41))(data.Sample, &whole), "ConvertToContiguousBuffer");
            try
            {
                byte* at;
                uint most, length;
                Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(whole, 3))(whole, &at, &most, &length), "Lock");
                try
                {
                    // Never past what the buffer says it holds.
                    return (new Span<byte>(at, (int)Math.Min(length, most)).ToArray(), time);
                }
                finally
                {
                    _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(whole, 4))(whole);
                }
            }
            finally
            {
                Com.Release(ref whole);
            }
        }
        finally
        {
            Com.Release(ref data.Sample);
            Com.Release(ref data.Events);
        }
    }

    // Said once, from the thread pool: whoever is told may close the encoder, which they must not do on its own event thread's stack.
    private void Fail(string detail)
    {
        if (!_closing && Interlocked.Exchange(ref _failedOnce, 1) == 0)
        {
            _ = ThreadPool.QueueUserWorkItem(_ => _failed(detail));
        }
    }

    private int Message(uint message) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, int>)Com.Slot(_encoder, 23))(_encoder, message, 0);

    private static IntPtr NewType()
    {
        IntPtr type;
        Com.Check(NativeMethods.MFCreateMediaType(&type), "MFCreateMediaType");
        return type;
    }

    // ICodecAPI::SetValue (slot 9) with a VARIANT of one kind: VT_UI4 (19) or VT_BOOL (11).
    private static int SetVariant(IntPtr codec, Guid api, ushort kind, uint value)
    {
        byte* variant = stackalloc byte[24];
        new Span<byte>(variant, 24).Clear();
        *(ushort*)variant = kind;
        *(uint*)(variant + 8) = value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, int>)Com.Slot(codec, 9))(codec, &api, variant);
    }

    // IMFAttributes: SetUINT32 slot 21, SetUINT64 slot 22, SetGUID slot 24, GetAllocatedString slot 13.
    private static int SetUInt32(IntPtr attributes, Guid key, uint value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Com.Slot(attributes, 21))(attributes, &key, value);

    private static int SetUInt64(IntPtr attributes, Guid key, ulong value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Com.Slot(attributes, 22))(attributes, &key, value);

    private static int SetGuid(IntPtr attributes, Guid key, Guid value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Slot(attributes, 24))(attributes, &key, &value);

    private static string Text(IntPtr attributes, Guid key)
    {
        char* text;
        uint length;
        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char**, uint*, int>)Com.Slot(attributes, 13))(attributes, &key, &text, &length) < 0)
        {
            return "an unnamed encoder";
        }

        string name = new(text, 0, (int)Math.Min(length, 200));
        Marshal.FreeCoTaskMem((IntPtr)text);
        return name;
    }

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
        public static extern int MFCreateDXGISurfaceBuffer(Guid* iid, IntPtr texture, uint part, int bottomUp, IntPtr* buffer);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateSample(IntPtr* sample);
    }
}
