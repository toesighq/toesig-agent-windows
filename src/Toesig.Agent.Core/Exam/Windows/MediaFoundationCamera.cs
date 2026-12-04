using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Core.Exam.Windows;

/// <summary>
/// The exam camera's pictures on Windows (ADR-0092 decisions 1 and 2): the first video capture device Windows lists, read through Media
/// Foundation's source reader in its own format, NV12, YUY2 or 32-bit colour, the smallest it offers at least 480 pixels wide at its
/// lowest frame rate of at least five a second; only a camera that offers none of the three is read through the reader's own conversion.
/// A thread of its own reads the camera and keeps the newest frame with the format it came in, converting nothing; a grab turns that one
/// frame into colour, scales it and encodes it as a JPEG with the stills' encoder. Every row read is held to the frame's real bounds, and a
/// camera that changes its format mid-exam is read in the new one or, if this agent does not read it, said to have failed. Each opening
/// has its own state, so a reader still finishing from the last can touch nothing of the next. Listing the cameras opens none. Nothing is
/// kept: each frame is replaced by the next and the last is released when the camera closes.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationCamera : ICameraSource, IDisposable
{
    /// <summary>The largest picture read: a camera whose smallest is larger is refused, rather than converted at every look.</summary>
    public const int MostPixels = 1920 * 1080;

    private const int MediaFoundationVersion = 0x00020070;
    private const uint FirstVideoStream = 0xFFFFFFFC;
    private const uint ReaderError = 0x1;
    private const uint EndOfStream = 0x2;
    private const uint NativeTypeChanged = 0x10;
    private const uint CurrentTypeChanged = 0x20;
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int SmallestWidth = 480;
    private const double LowestRate = 5;
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(5);

    // A camera that has given no frame for this long has stopped, whatever it says: its last picture is never sent again as if live.
    private static readonly TimeSpan _stale = TimeSpan.FromSeconds(10);

    private static readonly Guid _sourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid _videoCapture = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid _friendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid _mediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");
    private static readonly Guid _videoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid _majorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid _subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid _frameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid _frameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid _defaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid _video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid _nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    private static readonly Guid _yuy2 = new("32595559-0000-0010-8000-00aa00389b71");
    private static readonly Guid _rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid _buffer2D2 = new("33ae5ea6-4316-436f-8ddd-d73d22f829ec");

    private readonly Func<IntPtr, (IntPtr Reader, IntPtr Source, string Name, string? Why)> _make;
    private readonly Guid? _forced;
    private readonly Lock _gate = new();
    private Session? _session;
    private Task? _finishing;

    private MediaFoundationCamera(Func<IntPtr, (IntPtr Reader, IntPtr Source, string Name, string? Why)> make, Guid? forced)
    {
        _make = make;
        _forced = forced;
    }

    /// <summary>The camera this computer lists first, opened only when <see cref="Open"/> is called.</summary>
    public static MediaFoundationCamera ForThisComputer() => new(FirstDevice, null);

    /// <summary>A video file read as a camera would be, through the same reader, for the tests: no camera is opened. Read in
    /// <paramref name="format"/> when one is given, else through the reader's conversion to colour, as a camera with no format of its
    /// own the agent reads.</summary>
    internal static MediaFoundationCamera ForFile(string path, CameraFormat? format) =>
        new(attributes => FromFile(path, attributes), format switch { CameraFormat.Nv12 => _nv12, CameraFormat.Yuy2 => _yuy2, CameraFormat.Rgb32 => _rgb32, _ => null });

    /// <summary>The names of the cameras Windows lists, opening none; null, with why, when they cannot be listed. Asked before the student
    /// is asked about a camera, so a computer with none is not asked (ADR-0094).</summary>
    public static IReadOnlyList<string>? Cameras(out string? why)
    {
        if (Start() is { } notStarted)
        {
            why = notStarted;
            return null;
        }

        try
        {
            why = List(out IntPtr* activates, out uint count);
            if (why is not null)
            {
                return null;
            }

            var names = new List<string>();
            for (uint i = 0; i < count; i++)
            {
                names.Add(Text(activates[i], _friendlyName));
                Com.Release(ref activates[i]);
            }

            Marshal.FreeCoTaskMem((IntPtr)activates);
            return names;
        }
        finally
        {
            _ = NativeMethods.MFShutdown();
        }
    }

    /// <summary>Whether the camera is open: reading, or closed but not yet let go of, which a release must not take for stopped.</summary>
    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _session is not null || _finishing is { IsCompleted: false };
            }
        }
    }

    /// <summary>The camera's name as Windows gives it, once it has opened, for the agent's log.</summary>
    public string Name
    {
        get
        {
            lock (_gate)
            {
                return _session?.Name ?? "no camera open";
            }
        }
    }

    /// <summary>The format the camera is being read in, for the tests: its own, or what the reader converts it to; none when not open.</summary>
    internal CameraFormat? ReadingIn
    {
        get
        {
            lock (_gate)
            {
                return _session?.Geometry.Format;
            }
        }
    }

    /// <summary>Opens the camera and starts reading it: null when it is reading, else why not, in fixed words.</summary>
    public string? Open()
    {
        lock (_gate)
        {
            if (_session is not null)
            {
                return null;
            }

            if (Start() is { } notStarted)
            {
                return notStarted;
            }

            IntPtr attributes = IntPtr.Zero;
            IntPtr reader = IntPtr.Zero, source = IntPtr.Zero;
            string name = "a camera";
            string? why;
            Geometry geometry = default;
            try
            {
                // The reader may convert, which it does only when asked for a format the camera does not give.
                Com.Check(NativeMethods.MFCreateAttributes(&attributes, 1), "MFCreateAttributes");
                Com.Check(SetUInt32(attributes, _videoProcessing, 1), "the reader's conversion");
                (reader, source, name, why) = _make(attributes);
                if (why is null)
                {
                    (geometry, why) = Configure(reader, _forced);
                }
            }
            catch (ComFailedException failure)
            {
                why = $"the camera could not be set up ({failure.Message})";
            }
            finally
            {
                Com.Release(ref attributes);
            }

            if (why is not null)
            {
                Shut(ref source);
                Com.Release(ref reader);
                _ = NativeMethods.MFShutdown();
                return why;
            }

            var session = new Session(reader, source, name, geometry);
            session.Thread = new Thread(() => Read(session)) { IsBackground = true, Name = "exam camera" };
            session.Thread.Start();
            _session = session;
            return null;
        }
    }

    /// <summary>
    /// The newest frame as a JPEG at most <paramref name="maxWidth"/> pixels wide, or null when none has come; throws when the camera has
    /// failed or is not open, so a camera that stopped never sends its last picture as if it were live.
    /// </summary>
    public byte[]? Grab(int maxWidth, int quality)
    {
        Session session;
        lock (_gate)
        {
            session = _session ?? throw new InvalidOperationException("the camera is not open");
        }

        IntPtr sample;
        Geometry geometry;
        lock (session.Gate)
        {
            if (session.Failed is { } failed)
            {
                throw new InvalidOperationException(failed);
            }

            if (session.Latest == IntPtr.Zero)
            {
                return null;
            }

            if (Environment.TickCount64 - session.LatestAt > (long)_stale.TotalMilliseconds)
            {
                throw new InvalidOperationException("the camera stopped giving pictures");
            }

            sample = session.Latest;
            geometry = session.LatestGeometry;
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Com.Slot(sample, 1))(sample);
        }

        // Media Foundation kept running while the frame is read, whatever a close does meanwhile (each start is matched by its own shutdown).
        if (Start() is { } notStarted)
        {
            Com.Release(ref sample);
            throw new InvalidOperationException(notStarted);
        }

        try
        {
            byte[] bgra = CameraPixels.ToBgra(geometry.Format, Packed(sample, geometry), geometry.Width, geometry.Height);
            Picture sized = Picture.Scaled(bgra, geometry.Width, geometry.Height, geometry.Width * 4, Math.Min(maxWidth, geometry.Width));
            return JpegEncoder.Encode(sized.Pixels, sized.Width, sized.Height, sized.Width * 4, quality);
        }
        finally
        {
            Com.Release(ref sample);
            _ = NativeMethods.MFShutdown();
        }
    }

    /// <summary>
    /// Stops reading and closes the camera: safe from any thread and when it is closed. It waits at most a few seconds for the camera to
    /// let go; one that never does is left to finish on its own, holding nothing this camera's next opening uses.
    /// </summary>
    public void Close()
    {
        Session? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
        }

        if (session is null)
        {
            return;
        }

        lock (session.Gate)
        {
            session.Closing = true;
        }

        Task finishing = Task.Run(() => Finish(session));
        lock (_gate)
        {
            _finishing = finishing;
        }

        _ = finishing.Wait(_patience + TimeSpan.FromSeconds(1));
    }

    public void Dispose() => Close();

    /// <summary>
    /// Whether every row of a frame read through a lock lies inside the buffer the lock gave: <paramref name="rows"/> rows of
    /// <paramref name="row"/> bytes, the first at <paramref name="first"/>, each <paramref name="pitch"/> bytes from the last (negative
    /// when stored bottom first, which only colour may be), in a buffer of <paramref name="length"/> bytes at <paramref name="start"/>.
    /// </summary>
    internal static bool RowsFit(long first, long pitch, int rows, int row, long start, long length, CameraFormat format)
    {
        if (rows <= 0 || row <= 0 || length <= 0 || Math.Abs(pitch) < row || (pitch < 0 && format != CameraFormat.Rgb32))
        {
            return false;
        }

        long last = first + ((rows - 1) * pitch);
        long lowest = Math.Min(first, last), end = Math.Max(first, last) + row;
        return lowest >= start && end <= start + length;
    }

    // What the camera's format must be for this agent to read it: one of its three, even where the format pairs pixels, and no larger
    // than the largest picture read.
    internal static bool Readable(CameraFormat format, int width, int height) =>
        width > 0 && height > 0 && width <= 1920 && height <= 1920 && (long)width * height <= MostPixels
        && (format is not (CameraFormat.Nv12 or CameraFormat.Yuy2) || width % 2 == 0) && (format != CameraFormat.Nv12 || height % 2 == 0);

    // A session's camera let go: its source shut down, so a read waiting for the next frame returns; its reader thread waited for; then
    // what it held released. A reader that never returns is never released from under it, and what it holds is left to the process's end.
    private static void Finish(Session session)
    {
        IntPtr source = session.Source;
        Shut(ref source);
        if (session.Thread is { } thread && !thread.Join(_patience))
        {
            return;
        }

        IntPtr latest, reader = session.Reader;
        lock (session.Gate)
        {
            latest = session.Latest;
            session.Latest = IntPtr.Zero;
        }

        Com.Release(ref latest);
        Com.Release(ref reader);
        _ = NativeMethods.MFShutdown();
    }

    // The camera's frames, one after another, the newest kept with the format it came in and the one before released. A change of the
    // camera's format is read again before the frame that carries it is kept; a failure or the stream's end is said for the next grab.
    private static void Read(Session session)
    {
        bool initialised = NativeMethods.CoInitializeEx(IntPtr.Zero, 0) >= 0;
        try
        {
            while (!session.Closing)
            {
                uint actual, flags;
                long time;
                IntPtr sample = IntPtr.Zero;

                // IMFSourceReader::ReadSample, slot 9: waits for the next frame.
                int result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Com.Slot(session.Reader, 9))(session.Reader, FirstVideoStream, 0, &actual, &flags, &time, &sample);
                if (session.Closing)
                {
                    Com.Release(ref sample);
                    return;
                }

                string? failed = result < 0 ? $"reading the camera failed (0x{result:X8})"
                    : (flags & EndOfStream) != 0 ? "the camera's stream ended"
                    : (flags & ReaderError) != 0 ? "the camera reported an error"
                    : null;
                if (failed is null && (flags & (NativeTypeChanged | CurrentTypeChanged)) != 0)
                {
                    (Geometry changed, string? unreadable) = Current(session.Reader);
                    if (unreadable is null)
                    {
                        session.Geometry = changed;
                    }
                    else
                    {
                        failed = $"the camera changed its format: {unreadable}";
                    }
                }

                if (failed is not null)
                {
                    Com.Release(ref sample);
                    lock (session.Gate)
                    {
                        session.Failed = failed;
                    }

                    return;
                }

                if (sample == IntPtr.Zero)
                {
                    // A stream tick or a gap: nothing to keep, and a camera that sends only these is not read at full speed.
                    Thread.Sleep(10);
                    continue;
                }

                IntPtr old;
                lock (session.Gate)
                {
                    if (session.Closing)
                    {
                        old = sample;
                    }
                    else
                    {
                        old = session.Latest;
                        session.Latest = sample;
                        session.LatestGeometry = session.Geometry;
                        session.LatestAt = Environment.TickCount64;
                    }
                }

                Com.Release(ref old);
            }
        }
        finally
        {
            if (initialised)
            {
                NativeMethods.CoUninitialize();
            }
        }
    }

    // The camera's own format chosen, or the reader's conversion asked for (always, when the tests force a format); then what the reader
    // will give read back.
    private static (Geometry Geometry, string? Why) Configure(IntPtr reader, Guid? forced)
    {
        var offered = new List<(IntPtr Type, Guid Sub, int Width, int Height, double Rate)>();
        try
        {
            for (uint i = 0; i < 512; i++)
            {
                IntPtr type;

                // IMFSourceReader::GetNativeMediaType, slot 5.
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Com.Slot(reader, 5))(reader, FirstVideoStream, i, &type) < 0)
                {
                    break;
                }

                (int width, int height) = Pair(type, _frameSize);
                (int numerator, int denominator) = Pair(type, _frameRate);
                offered.Add((type, GuidOf(type, _subtype), width, height, denominator > 0 ? numerator / (double)denominator : 0));
            }

            List<(IntPtr Type, Guid Sub, int Width, int Height, double Rate)> sized = [.. offered.Where(o => o.Width > 0 && o.Height > 0 && (long)o.Width * o.Height <= MostPixels && o.Width <= 1920 && o.Height <= 1920)];
            if (sized.Count == 0)
            {
                return (default, offered.Count == 0 ? "the camera offers no picture" : "the camera offers no picture small enough to read");
            }

            Guid[] own = [_nv12, _yuy2, _rgb32];
            List<(IntPtr Type, Guid Sub, int Width, int Height, double Rate)> readable = [.. sized.Where(o => own.Contains(o.Sub))];
            bool converting = forced is not null || readable.Count == 0;
            (IntPtr Type, Guid Sub, int Width, int Height, double Rate) chosen = Choose(converting ? sized : readable);

            // IMFSourceReader::SetCurrentMediaType, slot 7: the camera's own format; then, where the reader is to convert, colour.
            int set = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, IntPtr, int>)Com.Slot(reader, 7))(reader, FirstVideoStream, null, chosen.Type);
            if (set >= 0 && converting)
            {
                IntPtr wanted;
                Com.Check(NativeMethods.MFCreateMediaType(&wanted), "MFCreateMediaType");
                try
                {
                    _ = SetGuid(wanted, _majorType, _video);
                    _ = SetGuid(wanted, _subtype, forced ?? _rgb32);
                    set = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, IntPtr, int>)Com.Slot(reader, 7))(reader, FirstVideoStream, null, wanted);
                }
                finally
                {
                    Com.Release(ref wanted);
                }
            }

            return set < 0 ? (default, $"the camera would not take the format chosen (0x{set:X8})") : Current(reader);
        }
        finally
        {
            foreach ((IntPtr type, _, _, _, _) in offered)
            {
                IntPtr release = type;
                Com.Release(ref release);
            }
        }
    }

    // What each frame will be (IMFSourceReader::GetCurrentMediaType, slot 6), or why this agent does not read it.
    private static (Geometry Geometry, string? Why) Current(IntPtr reader)
    {
        IntPtr current;
        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Slot(reader, 6))(reader, FirstVideoStream, &current) < 0)
        {
            return (default, "the camera would not say the format it gives");
        }

        try
        {
            Guid sub = GuidOf(current, _subtype);
            (int width, int height) = Pair(current, _frameSize);
            CameraFormat? format = sub == _nv12 ? CameraFormat.Nv12 : sub == _yuy2 ? CameraFormat.Yuy2 : sub == _rgb32 ? CameraFormat.Rgb32 : null;
            if (format is not { } known || !Readable(known, width, height))
            {
                return (default, "the camera gives a picture this agent does not read");
            }

            // The rows' order, for a buffer read without its rows' places: colour is stored bottom first unless its stride says it is not, as
            // Media Foundation's default for colour is; the other formats are always top first.
            uint stride;
            Guid key = _defaultStride;
            bool stated = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Com.Slot(current, 7))(current, &key, &stride) >= 0;
            return (new Geometry(known, width, height, known == CameraFormat.Rgb32 && (!stated || (int)stride < 0)), null);
        }
        finally
        {
            Com.Release(ref current);
        }
    }

    // The smallest at least 480 pixels wide, else the widest; then its lowest frame rate of at least five a second, else its fastest.
    internal static (IntPtr Type, Guid Sub, int Width, int Height, double Rate) Choose(List<(IntPtr Type, Guid Sub, int Width, int Height, double Rate)> formats)
    {
        List<(IntPtr Type, Guid Sub, int Width, int Height, double Rate)> wide = [.. formats.Where(f => f.Width >= SmallestWidth)];
        int width = wide.Count > 0 ? wide.Min(f => f.Width) : formats.Max(f => f.Width);
        List<(IntPtr Type, Guid Sub, int Width, int Height, double Rate)> sized = [.. formats.Where(f => f.Width == width)];
        int height = sized.Min(f => f.Height);
        sized = [.. sized.Where(f => f.Height == height)];
        List<(IntPtr Type, Guid Sub, int Width, int Height, double Rate)> brisk = [.. sized.Where(f => f.Rate >= LowestRate)];
        return brisk.Count > 0 ? brisk.MinBy(f => f.Rate) : sized.MaxBy(f => f.Rate);
    }

    // A frame's bytes, tightly packed with its rows top first. Through IMF2DBuffer2 where the buffer has it, which gives each row's place
    // and the buffer's real length, every row checked to lie inside it; else as one block of at least the frame's size, its rows in the
    // order the format's stride gives. A frame that does not hold its picture is refused, never read past.
    private static byte[] Packed(IntPtr sample, Geometry geometry)
    {
        IntPtr buffer;

        // IMFSample::ConvertToContiguousBuffer, slot 41.
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Slot(sample, 41))(sample, &buffer), "ConvertToContiguousBuffer");
        try
        {
            CameraFormat format = geometry.Format;
            int row = format switch { CameraFormat.Nv12 => geometry.Width, CameraFormat.Yuy2 => geometry.Width * 2, _ => geometry.Width * 4 };
            int rows = format == CameraFormat.Nv12 ? geometry.Height * 3 / 2 : geometry.Height;
            byte[] packed = new byte[(long)row * rows];
            IntPtr flat = IntPtr.Zero;
            Guid planar = _buffer2D2;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(buffer, 0))(buffer, &planar, &flat) >= 0)
            {
                try
                {
                    byte* first, start;
                    int pitch;
                    uint length;

                    // IMF2DBuffer2::Lock2DSize, slot 10, to read (1); IMF2DBuffer::Unlock2D, slot 4.
                    Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int, byte**, int*, byte**, uint*, int>)Com.Slot(flat, 10))(flat, 1, &first, &pitch, &start, &length), "Lock2DSize");
                    try
                    {
                        if (!RowsFit((long)first, pitch, rows, row, (long)start, length, format))
                        {
                            throw new ComFailedException("the camera frame does not hold its picture");
                        }

                        for (int y = 0; y < rows; y++)
                        {
                            new ReadOnlySpan<byte>(first + ((long)y * pitch), row).CopyTo(packed.AsSpan(y * row, row));
                        }
                    }
                    finally
                    {
                        _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(flat, 4))(flat);
                    }

                    return packed;
                }
                finally
                {
                    Com.Release(ref flat);
                }
            }

            byte* data;
            uint most, filled;

            // IMFMediaBuffer: Lock slot 3, Unlock slot 4.
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(buffer, 3))(buffer, &data, &most, &filled), "Lock");
            try
            {
                if (filled < packed.Length)
                {
                    throw new ComFailedException("the camera frame does not hold its picture");
                }

                for (int y = 0; y < rows; y++)
                {
                    int from = geometry.BottomUp ? rows - 1 - y : y;
                    new ReadOnlySpan<byte>(data + ((long)from * row), row).CopyTo(packed.AsSpan(y * row, row));
                }
            }
            finally
            {
                _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(buffer, 4))(buffer);
            }

            return packed;
        }
        finally
        {
            Com.Release(ref buffer);
        }
    }

    private static string? Start()
    {
        try
        {
            int started = NativeMethods.MFStartup(MediaFoundationVersion, 0);
            return started < 0 ? $"Media Foundation would not start (0x{started:X8})" : null;
        }
        catch (DllNotFoundException)
        {
            return "Media Foundation is not on this computer";
        }
    }

    // The video capture devices Windows lists, each an IMFActivate that opens nothing until it is activated: null, or why they could not
    // be listed (and none is given).
    private static string? List(out IntPtr* activates, out uint count)
    {
        activates = null;
        count = 0;
        IntPtr attributes;
        Com.Check(NativeMethods.MFCreateAttributes(&attributes, 1), "MFCreateAttributes");
        try
        {
            Com.Check(SetGuid(attributes, _sourceType, _videoCapture), "the cameras' kind");
            IntPtr* listedActivates = null;
            uint listedCount = 0;
            int listed;
            try
            {
                listed = NativeMethods.MFEnumDeviceSources(attributes, &listedActivates, &listedCount);
            }
            catch (DllNotFoundException)
            {
                return "Media Foundation is not on this computer";
            }

            if (listed < 0)
            {
                return $"Windows would not list its cameras (0x{listed:X8})";
            }

            activates = listedActivates;
            count = listedCount;
            return null;
        }
        finally
        {
            Com.Release(ref attributes);
        }
    }

    // The first camera opened (IMFActivate::ActivateObject, slot 33) and a reader made over it; the rest are released unopened.
    private static (IntPtr Reader, IntPtr Source, string Name, string? Why) FirstDevice(IntPtr attributes)
    {
        if (List(out IntPtr* activates, out uint count) is { } why)
        {
            return (IntPtr.Zero, IntPtr.Zero, "", why);
        }

        IntPtr source = IntPtr.Zero;
        string name = "a camera";
        int activated = 0;
        try
        {
            if (count == 0)
            {
                return (IntPtr.Zero, IntPtr.Zero, "", "this computer has no camera");
            }

            name = Text(activates[0], _friendlyName);
            Guid wanted = _mediaSource;
            activated = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(activates[0], 33))(activates[0], &wanted, &source);
        }
        finally
        {
            for (uint i = 0; i < count; i++)
            {
                Com.Release(ref activates[i]);
            }

            Marshal.FreeCoTaskMem((IntPtr)activates);
        }

        if (activated < 0)
        {
            return (IntPtr.Zero, IntPtr.Zero, name, activated == AccessDenied ? "Windows refused the camera to this agent" : $"the camera would not open (0x{activated:X8})");
        }

        IntPtr reader;
        int made = NativeMethods.MFCreateSourceReaderFromMediaSource(source, attributes, &reader);
        if (made < 0)
        {
            Shut(ref source);
            return (IntPtr.Zero, IntPtr.Zero, name, $"the camera could not be read (0x{made:X8})");
        }

        return (reader, source, name, null);
    }

    // A file opened as a media source (IMFSourceResolver::CreateObjectFromURL, slot 3), so the reader is made over a source as a camera's
    // is, and closing it shuts that source down as a camera's is shut down.
    private static (IntPtr Reader, IntPtr Source, string Name, string? Why) FromFile(string path, IntPtr attributes)
    {
        IntPtr resolver, found = IntPtr.Zero, source = IntPtr.Zero;
        Com.Check(NativeMethods.MFCreateSourceResolver(&resolver), "MFCreateSourceResolver");
        try
        {
            uint kind;
            fixed (char* url = path)
            {
                int resolved = ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, uint*, IntPtr*, int>)Com.Slot(resolver, 3))(resolver, url, 1, IntPtr.Zero, &kind, &found);
                if (resolved < 0)
                {
                    return (IntPtr.Zero, IntPtr.Zero, "a video file", $"the file could not be read (0x{resolved:X8})");
                }
            }

            source = Com.Query(found, _mediaSource);
        }
        finally
        {
            Com.Release(ref found);
            Com.Release(ref resolver);
        }

        IntPtr reader;
        int made = NativeMethods.MFCreateSourceReaderFromMediaSource(source, attributes, &reader);
        if (made < 0)
        {
            Shut(ref source);
            return (IntPtr.Zero, IntPtr.Zero, "a video file", $"the file could not be read (0x{made:X8})");
        }

        return (reader, source, "a video file", null);
    }

    // IMFMediaSource::Shutdown, slot 12, then released.
    private static void Shut(ref IntPtr source)
    {
        if (source != IntPtr.Zero)
        {
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(source, 12))(source);
            Com.Release(ref source);
        }
    }

    // IMFAttributes: GetUINT64 slot 8, GetGUID slot 10, GetAllocatedString slot 13, SetUINT32 slot 21, SetGUID slot 24.
    private static (int High, int Low) Pair(IntPtr attributes, Guid key)
    {
        ulong value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Com.Slot(attributes, 8))(attributes, &key, &value) < 0
            ? (0, 0)
            : ((int)Math.Min(value >> 32, int.MaxValue), (int)Math.Min(value & 0xFFFFFFFF, int.MaxValue));
    }

    private static Guid GuidOf(IntPtr attributes, Guid key)
    {
        Guid value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Slot(attributes, 10))(attributes, &key, &value) < 0 ? Guid.Empty : value;
    }

    private static int SetUInt32(IntPtr attributes, Guid key, uint value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Com.Slot(attributes, 21))(attributes, &key, value);

    private static int SetGuid(IntPtr attributes, Guid key, Guid value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Slot(attributes, 24))(attributes, &key, &value);

    private static string Text(IntPtr attributes, Guid key)
    {
        char* text;
        uint length;
        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char**, uint*, int>)Com.Slot(attributes, 13))(attributes, &key, &text, &length) < 0)
        {
            return "an unnamed camera";
        }

        string name = new(text, 0, (int)Math.Min(length, 200));
        Marshal.FreeCoTaskMem((IntPtr)text);
        return name;
    }

    // How a frame is laid out: its format, its size and, for a buffer read without its rows' places, whether its rows run bottom first.
    private readonly record struct Geometry(CameraFormat Format, int Width, int Height, bool BottomUp);

    // One opening's state, which only its own reader thread and the grabs of that opening touch.
    private sealed class Session(IntPtr reader, IntPtr source, string name, Geometry geometry)
    {
        public Lock Gate { get; } = new();

        public IntPtr Reader { get; } = reader;

        public IntPtr Source { get; } = source;

        public string Name { get; } = name;

        // The format frames come in now: the reader thread's alone.
        public Geometry Geometry { get; set; } = geometry;

        // Under Gate: the newest frame and the format it came in, why the camera failed, and whether it is closing.
        public IntPtr Latest { get; set; }

        public Geometry LatestGeometry { get; set; }

        public long LatestAt { get; set; }

        public string? Failed { get; set; }

        public volatile bool Closing;

        public Thread? Thread { get; set; }
    }

    private static class NativeMethods
    {
        [DllImport("mfplat.dll")]
        public static extern int MFStartup(int version, int flags);

        [DllImport("mfplat.dll")]
        public static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        public static extern int MFCreateAttributes(IntPtr* attributes, uint initialSize);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateMediaType(IntPtr* type);

        [DllImport("mf.dll")]
        public static extern int MFEnumDeviceSources(IntPtr attributes, IntPtr** activates, uint* count);

        [DllImport("mfreadwrite.dll")]
        public static extern int MFCreateSourceReaderFromMediaSource(IntPtr source, IntPtr attributes, IntPtr* reader);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateSourceResolver(IntPtr* resolver);

        [DllImport("ole32.dll")]
        public static extern int CoInitializeEx(IntPtr reserved, uint model);

        [DllImport("ole32.dll")]
        public static extern void CoUninitialize();
    }
}
