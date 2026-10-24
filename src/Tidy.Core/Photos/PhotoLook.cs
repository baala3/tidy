using System.Numerics;

namespace Tidy.Core.Photos;

/// <summary>How close two photos have to look to count as the same picture.</summary>
public enum PhotoSimilarity
{
    /// <summary>The same photo resized, recompressed or rotated.</summary>
    Strict,
    /// <summary>Also small crops and edits, and burst shots taken a moment apart.</summary>
    Normal,
    /// <summary>Also shots of the same scene with more change between them.</summary>
    Loose,
}

/// <summary>
/// What a photo looks like, boiled down to a few numbers: its size in pixels (as shown,
/// after EXIF rotation), how sharp it is, perceptual hashes of the picture turned each of
/// the four ways, and its colors on a coarse grid. Two photos look alike when their hashes
/// differ in few bits and their colors are close.
/// </summary>
public sealed record PhotoLook(int Width, int Height, float Sharpness, ulong[] PHashes, ulong[] DHashes, byte[] Colors)
{
    /// <summary><see cref="Colors"/> holds a Cb and a Cr for each cell of a grid this many cells square.</summary>
    public const int ColorGrid = 4;

    public long Pixels => (long)Width * Height;

    /// <summary>Whether <paramref name="other"/> looks like this photo at <paramref name="level"/>, turned any way.</summary>
    public bool LooksLike(PhotoLook other, PhotoSimilarity level)
    {
        var (pLimit, dLimit, aspectLimit, colorLimit) = Limits(level);
        for (var turn = 0; turn < 4; turn++)
        {
            if (BitOperations.PopCount(PHashes[turn] ^ other.PHashes[0]) > pLimit) continue;
            if (BitOperations.PopCount(DHashes[turn] ^ other.DHashes[0]) > dLimit) continue;
            // A quarter turn swaps width and height.
            var (w, h) = turn % 2 == 0 ? (Width, Height) : (Height, Width);
            var aspect = (double)w / h;
            var otherAspect = (double)other.Width / other.Height;
            if (Math.Abs(Math.Log(aspect / otherAspect)) > aspectLimit) continue;
            if (ColorDistance(other, turn) <= colorLimit) return true;
        }
        return false;
    }

    /// <summary>The average gap in Cb and Cr between matching cells, with this photo turned clockwise <paramref name="turn"/> times.</summary>
    internal double ColorDistance(PhotoLook other, int turn)
    {
        const int n = ColorGrid;
        var total = 0;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                // Where cell (x, y) of the turned picture was before turning.
                var (sx, sy) = (turn % 4) switch
                {
                    0 => (x, y),
                    1 => (y, n - 1 - x),
                    2 => (n - 1 - x, n - 1 - y),
                    _ => (n - 1 - y, x),
                };
                var mine = (sy * n + sx) * 2;
                var theirs = (y * n + x) * 2;
                total += Math.Abs(Colors[mine] - other.Colors[theirs]) + Math.Abs(Colors[mine + 1] - other.Colors[theirs + 1]);
            }
        }
        return total / (2.0 * n * n);
    }

    /// <summary>The largest pHash distance any level accepts, for narrowing candidates.</summary>
    public static int MaxPHashDistance(PhotoSimilarity level) => Limits(level).PHash;

    /// <summary>
    /// Bits that may differ in the pHash and dHash, how far the shapes may differ (as a log
    /// of the aspect ratios), and how far the colors may drift. Measured against resized,
    /// recompressed, cropped and rotated copies, and against unrelated photos, in PhotoTests.
    /// </summary>
    private static (int PHash, int DHash, double Aspect, double Color) Limits(PhotoSimilarity level) => level switch
    {
        PhotoSimilarity.Strict => (6, 8, 0.03, 4),
        PhotoSimilarity.Normal => (10, 14, 0.12, 10),
        PhotoSimilarity.Loose => (14, 20, 0.25, 255),
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };
}
