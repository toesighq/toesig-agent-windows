using System.Buffers.Binary;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S5-AC4) @ac(W35-S5-AC7) What the Windows source does with a picture once it has one, shown on pictures this test draws and
/// never on a screen (the boundary holds in tests too): scaling to the send width, the plane change is judged on, and the JPEG that goes
/// in the envelope, made by Windows' own codec. Listing the displays reads no pixel.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CapturePictureTests
{
    public static void Run(Harness h)
    {
        h.Section("a picture is scaled to the send width by averaging, its height in proportion (ADR-0067)");

        byte[] halves = Drawn(1600, 900, (x, _) => x < 800 ? (byte)0 : (byte)200);
        Picture scaled = Picture.Scaled(halves, 1600, 900, 1600 * 4, 800);
        h.Expect(scaled.Width == 800 && scaled.Height == 450, "1,600 by 900 made 800 wide is 800 by 450");
        h.Expect(scaled.Pixels[0] == 0 && scaled.Pixels[((450 * 800) - 1) * 4] == 200, "each half keeps its own level");
        h.Equal(scaled.Pixels[3], (byte)255, "and the picture is opaque");
        byte[] stripes = Drawn(4, 1, (x, _) => x % 2 == 0 ? (byte)0 : (byte)200);
        h.Equal(Picture.Scaled(stripes, 4, 1, 16, 2).Pixels[0], (byte)100, "two pixels made one are their average, not either of them");
        h.Equal(Picture.Scaled(halves, 1600, 900, 1600 * 4, 3000).Width, 1600, "and nothing is made wider than it is");
        byte[] padded = new byte[(1600 * 4 + 64) * 900];
        for (int y = 0; y < 900; y++)
        {
            halves.AsSpan(y * 1600 * 4, 1600 * 4).CopyTo(padded.AsSpan(y * ((1600 * 4) + 64)));
        }

        h.Expect(Picture.Scaled(padded, 1600, 900, (1600 * 4) + 64, 800).Pixels.AsSpan().SequenceEqual(scaled.Pixels), "rows the graphics card pads are read by their pitch, not their width");

        h.Section("the plane change is judged on is the picture's brightness, 160 by 90 (ADR-0016)");

        byte[] plane = scaled.Greyscale(ChangeDetector.PlaneWidth, ChangeDetector.PlaneHeight);
        h.Equal(plane.Length, 160 * 90, "160 by 90 cells");
        h.Expect(plane[0] == 0 && plane[159] == 200, "dark on the left and light on the right, as drawn");
        byte[] striped = Drawn(320, 180, (x, _) => x % 2 == 0 ? (byte)0 : (byte)200);
        h.Expect(new Picture(striped, 320, 180).Greyscale(ChangeDetector.PlaneWidth, ChangeDetector.PlaneHeight).All(cell => cell == 100), "each cell is the average of every pixel it covers, so fine detail is not lost between samples");

        h.Section("the JPEG is made in memory by Windows' own codec, at the size asked (W35-S5-AC7)");

        byte[] jpeg = JpegEncoder.Encode(scaled.Pixels, scaled.Width, scaled.Height, scaled.Width * 4, CaptureLoop.Quality);
        h.Expect(jpeg.Length > 4 && jpeg[0] == 0xFF && jpeg[1] == 0xD8 && jpeg[^2] == 0xFF && jpeg[^1] == 0xD9, "it is a whole JPEG, from its start marker to its end");
        h.Expect(Size(jpeg) == (800, 450), "and says it is 800 by 450");
        byte[] busy = Drawn(800, 450, (x, y) => (byte)((x * 7) ^ (y * 13)));
        int fine = JpegEncoder.Encode(busy, 800, 450, 3200, CaptureLoop.Quality).Length;
        int coarse = JpegEncoder.Encode(busy, 800, 450, 3200, CaptureLoop.ReducedQuality).Length;
        h.Expect(coarse < fine, "a lower quality makes a smaller file, which is what the loop's reductions rely on");
        h.Expect(Throws(() => JpegEncoder.Encode(new byte[10], 800, 450, 3200, 60)), "pixels that do not fill the size are refused, never read past");

        Picture narrowed = scaled.Narrowed(400);
        h.Expect(narrowed.Width == 400 && narrowed.Height == 225 && narrowed.Pixels[0] == 0 && narrowed.Pixels[((225 * 400) - 1) * 4] == 200, "a picture made narrower again for the envelope keeps its proportion and its levels");

        h.Section("the frame is halved on the card to the smallest halving still at least the send width (ADR-0082 decision 3)");

        h.Expect(DesktopDuplicationSource.Level(2560, 800) == 1 && DesktopDuplicationSource.Level(1920, 800) == 1, "2,560 and 1,920 wide halve once for 800, to 1,280 and 960");
        h.Expect(DesktopDuplicationSource.Level(3840, 800) == 2 && DesktopDuplicationSource.Level(3200, 1600) == 1, "3,840 halves twice for 800, and 3,200 once for 1,600");
        h.Expect(DesktopDuplicationSource.Level(1600, 1600) == 0 && DesktopDuplicationSource.Level(1366, 1600) == 0, "and a frame no wider than the send width is read as it is");

        h.Section("what Windows answers decides what is handed back, never an old picture as current (ADR-0082 decision 2)");

        const int timeout = unchecked((int)0x887A0027), lost = unchecked((int)0x887A0026), denied = unchecked((int)0x80070005), removed = unchecked((int)0x887A0005), other = unchecked((int)0x80004005);
        h.Equal(DesktopDuplicationSource.Decide(timeout, 0, true, 800, 800), FrameAction.UseKept, "no change, with a picture kept at this width: the kept picture, as unchanged");
        h.Equal(DesktopDuplicationSource.Decide(timeout, 0, true, 800, 1600), FrameAction.RereadCopy, "no change at a new width: the copy on the card read again at that width");
        h.Equal(DesktopDuplicationSource.Decide(timeout, 0, true, null, 800), FrameAction.RereadCopy, "no change after a discard: the copy read again, made new");
        h.Equal(DesktopDuplicationSource.Decide(timeout, 0, false, null, 800), FrameAction.NoPictureYet, "no change and nothing copied yet: no picture, never a blank one");
        h.Equal(DesktopDuplicationSource.Decide(0, 0, false, null, 800), FrameAction.NoPictureYet, "a first frame before anything was drawn reads blank and is not made a picture (found on the owner's computer, D128)");
        h.Equal(DesktopDuplicationSource.Decide(0, 0, true, 800, 800), FrameAction.UseKept, "a frame where only the pointer moved: the kept picture");
        h.Equal(DesktopDuplicationSource.Decide(0, 0, true, 800, 1600), FrameAction.RereadCopy, "and at a new width, the copy read again");
        h.Equal(DesktopDuplicationSource.Decide(0, 12345, true, 800, 800), FrameAction.CopyNew, "a frame with something drawn: copied and made new, whatever was kept");
        h.Expect(DesktopDuplicationSource.Decide(lost, 0, true, 800, 800) == FrameAction.Interrupted && DesktopDuplicationSource.Decide(denied, 0, true, 800, 800) == FrameAction.Interrupted, "access lost or denied (a locked screen, the secure desktop): an interruption, whatever was kept");
        h.Equal(DesktopDuplicationSource.Decide(removed, 0, true, 800, 800), FrameAction.ResetDevice, "a graphics card removed or reset: everything on it closed and opened again");
        h.Equal(DesktopDuplicationSource.Decide(other, 0, true, 800, 800), FrameAction.Failed, "any other failure: a failure, never the kept picture");

        h.Section("the displays this computer lists, if it has any, are at most four, numbered from 0 with the primary first (ADR-0024)");

        using var source = new DesktopDuplicationSource(new StudyBrowsers(_ => false));
        IReadOnlyList<DisplayInfo> displays = source.Displays();
        h.Expect(displays.Count <= 4 && displays.Select(d => d.Index).SequenceEqual(Enumerable.Range(0, displays.Count)), "at most four, numbered from 0 (this computer lists " + displays.Count + ")");
        h.Expect(displays.All(d => d.WidthPx > 0 && d.HeightPx > 0) && (displays.Count == 0 || displays[0].IsPrimary == displays.Any(d => d.IsPrimary)) && displays.Count(d => d.IsPrimary) <= 1, "each with a size, the primary first when there is one, and never two called primary");
        // Asked of a display that does not exist, so that if the refusal ever went the check would fail on the missing display and still capture nothing.
        h.Expect(Throws<NoStudyWindowException>(() => source.Capture(99, CaptureScope.StudyWindows, 800)), "a study room is a gap until its windows can be masked (W35-S5-AC6), and never the desktop");
    }

    private static byte[] Drawn(int width, int height, Func<int, int, byte> level)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte value = level(x, y);
                int at = ((y * width) + x) * 4;
                pixels[at] = value;
                pixels[at + 1] = value;
                pixels[at + 2] = value;
                pixels[at + 3] = 255;
            }
        }

        return pixels;
    }

    // The size a JPEG's start-of-frame segment gives.
    private static (int Width, int Height) Size(byte[] jpeg)
    {
        int at = 2;
        while (at + 9 < jpeg.Length && jpeg[at] == 0xFF)
        {
            byte marker = jpeg[at + 1];
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2));
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                return (BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 7)), BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 5)));
            }

            at += 2 + length;
        }

        return (0, 0);
    }

    private static bool Throws(Action action) => Throws<ArgumentException>(action);

    private static bool Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
#pragma warning disable CA1031 // Any other exception is this check failing, said as such rather than ending the suite.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}
