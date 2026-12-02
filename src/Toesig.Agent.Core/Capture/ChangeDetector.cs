namespace Toesig.Agent.Core.Capture;

/// <summary>
/// Whether a display materially changed (ADR-0016), judged on a 160 by 90 greyscale plane of the frame, never on the full picture, by
/// the macOS agent's rule so a Windows computer streams no more and no less than a Mac: a cell counts as changed when its value moved
/// by 16 or more, and a frame is worth sending when at least 0.5% of cells changed (72 of 14,400). A clock ticking over is about 9
/// cells and never sends on its own; a notification banner is about 288 and always does. Compared with the last plane SENT, so drift
/// that builds up a cell at a time between sends is still drift the proctor has not seen.
/// </summary>
public sealed class ChangeDetector
{
    public const int PlaneWidth = 160;
    public const int PlaneHeight = 90;
    public const int CellDelta = 16;
    public const double MaterialFraction = 0.005;

    private byte[]? _sent;

    /// <summary>The fraction of cells that changed against the last plane sent; 1 when nothing has been sent since a start or a reset.</summary>
    public double Score(ReadOnlySpan<byte> plane)
    {
        if (_sent is null || _sent.Length != plane.Length || plane.IsEmpty)
        {
            return 1.0;
        }

        int changed = 0;
        for (int i = 0; i < plane.Length; i++)
        {
            int delta = plane[i] - _sent[i];
            if (delta >= CellDelta || delta <= -CellDelta)
            {
                changed++;
            }
        }

        return (double)changed / plane.Length;
    }

    public static bool IsMaterial(double score) => score >= MaterialFraction;

    /// <summary>Records the plane of a frame that was sent; called only once it is.</summary>
    public void Sent(ReadOnlySpan<byte> plane) => _sent = plane.ToArray();

    /// <summary>Forgets the last plane, so the next frame is sent whatever it shows: after a gap, a restart or a forced keyframe.</summary>
    public void Reset() => _sent = null;

    /// <summary>The score as the envelope's byte (ADR-0027): an ordering hint for the grid, stored nowhere.</summary>
    public static byte HeaderScore(double score) => (byte)Math.Clamp((int)Math.Round(score * 255, MidpointRounding.AwayFromZero), 0, 255);
}
