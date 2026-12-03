using System.Drawing;

namespace Toesig.Agent.Core.Capture;

/// <summary>
/// A study room's picture (ADR-0084, ADR-0082 decision 5): only the visible parts of the study browsers' windows, everything else
/// black. The parts are worked out in the desktop's own coordinates as each window less every window above it, then scaled onto the
/// picture, which is never wider than it is sent at.
/// </summary>
public static class StudyMask
{
    /// <summary>What of <paramref name="target"/> is left once each of <paramref name="covers"/> is taken from it, as rectangles that do not overlap.</summary>
    public static List<Rectangle> Subtract(Rectangle target, IEnumerable<Rectangle> covers)
    {
        ArgumentNullException.ThrowIfNull(covers);
        var left = new List<Rectangle>();
        if (target.Width > 0 && target.Height > 0)
        {
            left.Add(target);
        }

        foreach (Rectangle cover in covers)
        {
            var next = new List<Rectangle>();
            foreach (Rectangle piece in left)
            {
                Rectangle overlap = Rectangle.Intersect(piece, cover);
                if (overlap.Width <= 0 || overlap.Height <= 0)
                {
                    next.Add(piece);
                    continue;
                }

                // Above, below, then left and right of the overlap within its band: four pieces at most, none overlapping.
                Add(next, Rectangle.FromLTRB(piece.Left, piece.Top, piece.Right, overlap.Top));
                Add(next, Rectangle.FromLTRB(piece.Left, overlap.Bottom, piece.Right, piece.Bottom));
                Add(next, Rectangle.FromLTRB(piece.Left, overlap.Top, overlap.Left, overlap.Bottom));
                Add(next, Rectangle.FromLTRB(overlap.Right, overlap.Top, piece.Right, overlap.Bottom));
            }

            left = next;
        }

        return left;
    }

    /// <summary>
    /// The parts of <paramref name="visible"/> (desktop coordinates) that fall on the display at <paramref name="display"/>, scaled onto a
    /// picture <paramref name="width"/> by <paramref name="height"/> of that display, each narrowed inward to whole pixels: a picture pixel
    /// at an edge, which mixes what lies on both sides of it, is blackened rather than show a sliver of a window that is not the browser.
    /// </summary>
    public static List<Rectangle> OntoPicture(IEnumerable<Rectangle> visible, Rectangle display, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(visible);
        var parts = new List<Rectangle>();
        if (display.Width <= 0 || display.Height <= 0)
        {
            return parts;
        }

        foreach (Rectangle part in visible)
        {
            Rectangle on = Rectangle.Intersect(part, display);
            if (on.Width <= 0 || on.Height <= 0)
            {
                continue;
            }

            int left = (int)Math.Ceiling((double)(on.Left - display.Left) * width / display.Width);
            int top = (int)Math.Ceiling((double)(on.Top - display.Top) * height / display.Height);
            int right = (int)Math.Floor((double)(on.Right - display.Left) * width / display.Width);
            int bottom = (int)Math.Floor((double)(on.Bottom - display.Top) * height / display.Height);
            Add(parts, Rectangle.FromLTRB(Math.Max(0, left), Math.Max(0, top), Math.Min(width, right), Math.Min(height, bottom)));
        }

        return parts;
    }

    /// <summary>What is visible in both <paramref name="before"/> and <paramref name="after"/>: a window that moved between them keeps only what it covered throughout.</summary>
    public static List<Rectangle> Both(IEnumerable<Rectangle> before, IReadOnlyCollection<Rectangle> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        var both = new List<Rectangle>();
        foreach (Rectangle first in before)
        {
            foreach (Rectangle second in after)
            {
                Add(both, Rectangle.Intersect(first, second));
            }
        }

        return both;
    }

    /// <summary>Blackens every pixel of a BGRA picture outside <paramref name="keep"/>, in place.</summary>
    public static void Blacken(Span<byte> bgra, int width, int height, IReadOnlyList<Rectangle> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);
        if (bgra.Length < width * height * 4)
        {
            throw new ArgumentException("the picture's size does not match its pixels");
        }

        for (int y = 0; y < height; y++)
        {
            Span<byte> row = bgra.Slice(y * width * 4, width * 4);
            int x = 0;
            while (x < width)
            {
                int kept = Kept(keep, x, y);
                if (kept > x)
                {
                    x = kept;
                    continue;
                }

                int next = NextKept(keep, x, y, width);
                for (int i = x; i < next; i++)
                {
                    row[i * 4] = 0;
                    row[(i * 4) + 1] = 0;
                    row[(i * 4) + 2] = 0;
                    row[(i * 4) + 3] = 255;
                }

                x = next;
            }
        }
    }

    private static void Add(List<Rectangle> into, Rectangle piece)
    {
        if (piece.Width > 0 && piece.Height > 0)
        {
            into.Add(piece);
        }
    }

    // The right edge of a kept part containing (x, y), or x when none does.
    private static int Kept(IReadOnlyList<Rectangle> keep, int x, int y)
    {
        int right = x;
        foreach (Rectangle part in keep)
        {
            if (y >= part.Top && y < part.Bottom && x >= part.Left && x < part.Right)
            {
                right = Math.Max(right, part.Right);
            }
        }

        return right;
    }

    // The nearest left edge of a kept part after x on row y, or the row's end.
    private static int NextKept(IReadOnlyList<Rectangle> keep, int x, int y, int width)
    {
        int next = width;
        foreach (Rectangle part in keep)
        {
            if (y >= part.Top && y < part.Bottom && part.Left > x && part.Left < next)
            {
                next = part.Left;
            }
        }

        return next;
    }
}
