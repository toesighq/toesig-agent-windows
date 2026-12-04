using System.Diagnostics;
using System.Drawing;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Exam.Windows;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S11-AC1) The exam camera's pictures on Windows (ADR-0092 decisions 1 and 2): a frame in NV12, YUY2 or 32-bit colour turned into
/// colour in BT.601's video range; the camera's own format chosen as the smallest at least 480 pixels wide at its lowest frame rate of at
/// least five a second; the cameras listed, opening none; and the reader's whole path, from the newest frame to a JPEG at most 480 pixels
/// wide, on a video the test writes, read in each of the three formats and through the reader's own conversion, since no test may open the
/// real camera. In CI, whose runners have no Media Foundation, the camera says so in words and nothing fails.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class MediaFoundationCameraTests
{
    private static readonly Guid _nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    private static readonly Guid _yuy2 = new("32595559-0000-0010-8000-00aa00389b71");

    public static void Run(Harness h)
    {
        Converted(h);
        Chosen(h);
        Bounded(h);
        Read(h);
    }

    private static void Bounded(Harness h)
    {
        h.Section("every row of a camera frame read only inside the buffer Windows gave, and a camera whose pictures are too large refused (the security review of the camera)");

        // The review's cases: the frame's format changed under a stored geometry, so the rows it says would run past the buffer.
        h.Expect(!MediaFoundationCamera.RowsFit(0, 1280, 720, 640, 0, 640 * 480 * 2, CameraFormat.Nv12), "NV12 640 by 480 read from a buffer that now holds YUY2 at that size: refused, its rows running past the buffer's end");
        h.Expect(!MediaFoundationCamera.RowsFit(0, 2560, 480, 2560, 0, 640 * 360 * 4, CameraFormat.Rgb32), "colour 640 by 480 read from a buffer holding 640 by 360: refused");
        h.Expect(MediaFoundationCamera.RowsFit(0, 640, 720, 640, 0, 640 * 720, CameraFormat.Nv12) && MediaFoundationCamera.RowsFit(1000, 640, 720, 640, 1000, 640 * 720, CameraFormat.Nv12), "a frame that fills its buffer exactly is read");
        h.Expect(!MediaFoundationCamera.RowsFit(1000, 640, 720, 640, 1000, (640 * 720) - 1, CameraFormat.Nv12), "and one byte short is refused");
        long bottom = 2560L * 479;
        h.Expect(MediaFoundationCamera.RowsFit(bottom, -2560, 480, 2560, 0, 2560 * 480, CameraFormat.Rgb32) && !MediaFoundationCamera.RowsFit(bottom + 1, -2560, 480, 2560, 0, 2560 * 480, CameraFormat.Rgb32), "colour stored bottom first is read inside its buffer, and refused a byte past it");
        h.Expect(!MediaFoundationCamera.RowsFit(640 * 719, -640, 720, 640, 0, 640 * 720, CameraFormat.Nv12) && !MediaFoundationCamera.RowsFit(0, 640, 720, 1280, 0, 640 * 720 * 4, CameraFormat.Nv12), "a frame of brightness and colour planes stored bottom first, or rows shorter than its picture, is refused");

        h.Expect(MediaFoundationCamera.Readable(CameraFormat.Yuy2, 640, 480) && MediaFoundationCamera.Readable(CameraFormat.Nv12, 1920, 1080) && MediaFoundationCamera.Readable(CameraFormat.Rgb32, 1080, 1920), "pictures up to 1920 by 1080, either way round, are read");
        h.Expect(!MediaFoundationCamera.Readable(CameraFormat.Nv12, 3840, 2160) && !MediaFoundationCamera.Readable(CameraFormat.Yuy2, 2000, 1000) && !MediaFoundationCamera.Readable(CameraFormat.Nv12, 641, 480) && !MediaFoundationCamera.Readable(CameraFormat.Nv12, 640, 481), "larger pictures are refused rather than converted at every look, and sizes their format cannot hold are refused too");

        using MediaFoundationCamera unopened = MediaFoundationCamera.ForFile("nothing.mp4", CameraFormat.Nv12);
        bool threw = false;
        try
        {
            _ = unopened.Grab(480, 60);
        }
        catch (InvalidOperationException failure) when (failure.Message == "the camera is not open")
        {
            threw = true;
        }

        h.Expect(threw, "a grab from a camera not open says so, never a picture and never nothing, so a camera shut under a look is noticed");
    }

    private static void Converted(Harness h)
    {
        h.Section("a camera's frame turned into colour in BT.601's video range, as a webcam's YUV is, one frame at a time (W35-S11-AC1, ADR-0092 decision 2)");

        // Red as BT.601's video range writes it (brightness 81, blue difference 90, red 240), and a brighter pixel sharing its colour pair.
        byte[] nv12 = [81, 235, 81, 235, 90, 240];
        byte[]? fromNv12 = Converted(CameraFormat.Nv12, nv12, 2, 2);
        h.Expect(fromNv12 is not null && Near(fromNv12, 0, 255, 0, 0) && Near(fromNv12, 1, 255, 179, 178) && Near(fromNv12, 2, 255, 0, 0) && fromNv12[3] == 255, "NV12: red read as red and the pixel beside it, brighter with the same colour pair, as pink: one colour pair for each two by two block, each pixel opaque");
        byte[] yuy2 = [16, 128, 235, 128];
        byte[]? fromYuy2 = Converted(CameraFormat.Yuy2, yuy2, 2, 1);
        h.Expect(fromYuy2 is not null && Near(fromYuy2, 0, 0, 0, 0) && Near(fromYuy2, 1, 255, 255, 255), "YUY2: black and white, two pixels to four bytes");
        byte[] rgb32 = [10, 20, 30, 0, 40, 50, 60, 0];
        byte[]? fromRgb32 = Converted(CameraFormat.Rgb32, rgb32, 2, 1);
        h.Expect(fromRgb32 is not null && fromRgb32.SequenceEqual(new byte[] { 10, 20, 30, 255, 40, 50, 60, 255 }), "32-bit colour: copied as it is, its unused byte made opaque");
        h.Expect(Throws(() => CameraPixels.ToBgra(CameraFormat.Nv12, nv12, 4, 4)) && Throws(() => CameraPixels.ToBgra(CameraFormat.Yuy2, yuy2, 3, 1)) && Throws(() => CameraPixels.ToBgra(CameraFormat.Rgb32, rgb32, 0, 1)), "a frame whose size does not match its bytes, or that cannot be in its format, is refused rather than read past its end");
    }

    private static void Chosen(Harness h)
    {
        h.Section("the camera's own format: the smallest at least 480 pixels wide, else the widest, at its lowest frame rate of at least five a second (ADR-0092 decision 1)");

        static (IntPtr, Guid, int, int, double) F(int width, int height, double rate) => (IntPtr.Zero, _yuy2, width, height, rate);
        h.Expect(MediaFoundationCamera.Choose([F(1280, 720, 30), F(640, 480, 30), F(640, 480, 5), F(640, 480, 15), F(320, 240, 30)]) is (_, _, 640, 480, 5), "the smallest at least 480 wide, at its lowest rate of five or more: no more is moved than is used");
        h.Expect(MediaFoundationCamera.Choose([F(640, 360, 30), F(640, 480, 30)]) is (_, _, 640, 360, 30), "of two that wide, the shorter");
        h.Expect(MediaFoundationCamera.Choose([F(640, 480, 2), F(640, 480, 30)]) is (_, _, 640, 480, 30), "a rate under five a second is passed over for one at least five");
        h.Expect(MediaFoundationCamera.Choose([F(640, 480, 1), F(640, 480, 2)]) is (_, _, 640, 480, 2), "and where every rate is under five, the fastest");
        h.Expect(MediaFoundationCamera.Choose([F(320, 240, 30), F(176, 144, 15)]) is (_, _, 320, 240, 30), "a camera with nothing 480 wide gives its widest");
        h.Expect(MediaFoundationCamera.Choose([(IntPtr.Zero, _nv12, 640, 480, 30), F(640, 480, 30)]) is (_, _, 640, 480, 30), "whichever of its own formats it is in");
    }

    private static void Read(Harness h)
    {
        h.Section("the reader's path, from the newest frame to a JPEG at most 480 pixels wide, on a video the test writes, opening no camera (W35-S11-AC1, ADR-0092)");

        IReadOnlyList<string>? cameras = MediaFoundationCamera.Cameras(out string? why);
        if (cameras is null && Ci())
        {
            h.Expect(why == "Media Foundation is not on this computer", $"this runner has no Media Foundation, and says so in words without failing ({why}); the reader's own checks need a computer with it");
            return;
        }

        h.Expect(cameras is not null, $"the cameras Windows lists are asked for, opening none ({cameras?.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? why} listed)");
        string folder = Path.Combine(Path.GetTempPath(), "toesig-camera-video-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            string compressed = Path.Combine(folder, "quarters.mp4"), plain = Path.Combine(folder, "quarters.avi");
            string? notWritten = TestVideo.Write(compressed, 640, 480, 150);
            TestVideo.WriteUncompressed(plain, 640, 480, 150);
            h.Expect(notWritten is null, $"a video of four coloured quarters is written for the camera to read, compressed and as YUY2 stored as it is ({notWritten ?? "written"})");
            if (notWritten is not null)
            {
                return;
            }

            foreach ((string path, CameraFormat? format, CameraFormat readIn, string how) in new (string, CameraFormat?, CameraFormat, string)[]
            {
                (plain, null, CameraFormat.Yuy2, "read in its own format, YUY2, with nothing converted, as a webcam's frames are"),
                (compressed, CameraFormat.Nv12, CameraFormat.Nv12, "decoded to NV12"),
                (compressed, CameraFormat.Yuy2, CameraFormat.Yuy2, "decoded and converted to YUY2"),
                (compressed, null, CameraFormat.Rgb32, "through the reader's own conversion to colour, as a camera with no format of its own the agent reads"),
            })
            {
                using MediaFoundationCamera camera = MediaFoundationCamera.ForFile(path, format);
                string? opened = camera.Open();
                CameraFormat? readingIn = camera.ReadingIn;
                byte[]? jpeg = First(camera, opened);
                List<string> faults = Faults(jpeg);
                h.Expect(opened is null && readingIn == readIn && faults.Count == 0, $"{how}: read in {readIn}, the newest frame as a JPEG 480 by 360, each quarter its own colour, the right way up and round" + (opened is null ? "" : $" (not opened: {opened})") + (readingIn == readIn ? "" : $" (read in {readingIn})") + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults)));

                bool ended = false;
                var waited = Stopwatch.StartNew();
                while (!ended && waited.Elapsed < TimeSpan.FromSeconds(15))
                {
                    try
                    {
                        _ = camera.Grab(480, 60);
                        Thread.Sleep(20);
                    }
                    catch (InvalidOperationException failure) when (failure.Message == "the camera's stream ended")
                    {
                        ended = true;
                    }
                }

                h.Expect(ended, $"{how}: once its stream has ended, a grab says the camera failed, never giving its last picture again as if it were live");
                camera.Close();
                h.Expect(!camera.IsOpen, $"{how}: and closed, it is closed");
            }

            using MediaFoundationCamera reading = MediaFoundationCamera.ForFile(compressed, null);
            byte[]? early = First(reading, reading.Open());
            var closing = Stopwatch.StartNew();
            reading.Close();
            h.Expect(early is not null && !reading.IsOpen && closing.Elapsed < TimeSpan.FromSeconds(3), $"closed while its reader is still reading, it lets go within moments: its source shut down and its reader ended ({closing.ElapsedMilliseconds} ms)");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The first picture a camera gives, within five seconds; null when none comes or it fails first.
    private static byte[]? First(MediaFoundationCamera camera, string? opened)
    {
        var waited = Stopwatch.StartNew();
        while (opened is null && waited.Elapsed < TimeSpan.FromSeconds(5))
        {
            try
            {
                if (camera.Grab(480, 60) is { } jpeg)
                {
                    return jpeg;
                }
            }
            catch (Exception failure) when (failure is InvalidOperationException or Toesig.Agent.Core.Capture.Windows.ComFailedException)
            {
                return null;
            }

            Thread.Sleep(2);
        }

        return null;
    }

    // Each way the JPEG differs from the video's frame: its size, and each quarter's colour at its middle.
    private static List<string> Faults(byte[]? jpeg)
    {
        if (jpeg is null)
        {
            return ["no picture came"];
        }

        using var stream = new MemoryStream(jpeg);
        using var picture = new Bitmap(stream);
        var faults = new List<string>();
        if (picture.Width != 480 || picture.Height != 360)
        {
            faults.Add($"{picture.Width} by {picture.Height}");
            return faults;
        }

        (int X, int Y)[] middles = [(120, 90), (360, 90), (120, 270), (360, 270)];
        for (int quarter = 0; quarter < 4; quarter++)
        {
            Color seen = picture.GetPixel(middles[quarter].X, middles[quarter].Y);
            (byte r, byte g, byte b) = TestVideo.Quarters[quarter];
            if (Math.Abs(seen.R - r) > 60 || Math.Abs(seen.G - g) > 60 || Math.Abs(seen.B - b) > 60)
            {
                faults.Add($"quarter {quarter + 1} is {seen.R},{seen.G},{seen.B}, not {r},{g},{b}");
            }
        }

        return faults;
    }

    private static bool Near(byte[] bgra, int pixel, int r, int g, int b, int tolerance = 3) =>
        Math.Abs(bgra[(pixel * 4) + 2] - r) <= tolerance && Math.Abs(bgra[(pixel * 4) + 1] - g) <= tolerance && Math.Abs(bgra[pixel * 4] - b) <= tolerance;

    // A frame converted, or null when the conversion ran off the end of its buffer, so a check fails by its own name.
    private static byte[]? Converted(CameraFormat format, byte[] frame, int width, int height)
    {
        try
        {
            return CameraPixels.ToBgra(format, frame, width, height);
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
    }

    // Whether it refused its input, rather than running off the end of a buffer.
    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (IndexOutOfRangeException)
        {
            return false;
        }
    }

    // Where the harness also counts a skip as a failure: CI set to anything but "false" or "0".
    private static bool Ci() => Environment.GetEnvironmentVariable("CI") is { Length: > 0 } ci && ci != "false" && ci != "0";
}
