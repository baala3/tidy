using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace Tidy.Core.Photos;

/// <summary>
/// Reads a picture with Windows' own codecs (WIC), so HEIC and camera RAW files work where
/// the PC has their extensions, and works out its <see cref="PhotoLook"/>. Never writes.
/// </summary>
public static class PhotoFingerprint
{
    /// <summary>Pictures smaller than this on either side are icons and stickers, not photos.</summary>
    public const int MinimumSide = 128;

    /// <summary>The picture is decoded at this size, which is plenty for hashes and sharpness.</summary>
    private const int WorkingSize = 256;

    private const int HashSize = 32;

    /// <summary>A plain picture (a blank page, a solid color) has nothing to compare by.</summary>
    private const double MinimumContrast = 3.0;

    /// <summary>The look of the picture at <paramref name="path"/>, or null when Windows can't read it or it is too plain to compare.</summary>
    public static PhotoLook? Read(string path, CancellationToken cancellation = default)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var stream = file.AsRandomAccessStream();
            var decoder = BitmapDecoder.CreateAsync(stream).AsTask(cancellation).GetAwaiter().GetResult();
            int width = (int)decoder.OrientedPixelWidth, height = (int)decoder.OrientedPixelHeight;
            if (width < MinimumSide || height < MinimumSide) return null;

            // The decoder scales before it turns the picture, so the target is in stored pixels.
            var scale = Math.Min(1.0, (double)WorkingSize / Math.Max(width, height));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            using var bitmap = decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(cancellation).GetAwaiter().GetResult();
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyToBuffer(pixels.AsBuffer());
            return Compute(pixels, bitmap.PixelWidth, bitmap.PixelHeight, width, height);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // No codec for it, a damaged file, or one that is locked or gone.
            return null;
        }
    }

    /// <summary>The look of BGRA pixels <paramref name="w"/> by <paramref name="h"/>, from a picture of the full size given.</summary>
    private static PhotoLook? Compute(byte[] bgra, int w, int h, int fullWidth, int fullHeight)
    {
        var gray = Channel(bgra, w, h, 0.114f, 0.587f, 0.299f);
        var small = Resize(gray, w, h, HashSize, HashSize);
        if (StandardDeviation(small) < MinimumContrast) return null;
        var pHashes = new ulong[4];
        var dHashes = new ulong[4];
        var turned = small;
        for (var turn = 0; turn < 4; turn++)
        {
            pHashes[turn] = PHash(turned);
            dHashes[turn] = DHash(turned);
            turned = TurnClockwise(turned, HashSize);
        }
        return new PhotoLook(fullWidth, fullHeight, Sharpness(gray, w, h), pHashes, dHashes, Colors(bgra, w, h));
    }

    /// <summary>
    /// The average blue-difference and red-difference (Cb, Cr) of each cell in a 4×4 grid,
    /// row by row. The hashes see only brightness, so this is what tells a recolored
    /// picture from the original.
    /// </summary>
    private static byte[] Colors(byte[] bgra, int w, int h)
    {
        var cb = Resize(Channel(bgra, w, h, 0.5f, -0.331264f, -0.168736f, offset: 128), w, h, PhotoLook.ColorGrid, PhotoLook.ColorGrid);
        var cr = Resize(Channel(bgra, w, h, -0.081312f, -0.418688f, 0.5f, offset: 128), w, h, PhotoLook.ColorGrid, PhotoLook.ColorGrid);
        var colors = new byte[cb.Length * 2];
        for (var i = 0; i < cb.Length; i++)
        {
            colors[i * 2] = (byte)Math.Clamp(Math.Round(cb[i]), 0, 255);
            colors[i * 2 + 1] = (byte)Math.Clamp(Math.Round(cr[i]), 0, 255);
        }
        return colors;
    }

    /// <summary>A weighted sum of blue, green and red. Transparent pixels count as white, the way a viewer shows them on a page.</summary>
    private static float[] Channel(byte[] bgra, int w, int h, float blue, float green, float red, float offset = 0)
    {
        var channel = new float[w * h];
        var white = (blue + green + red) * 255 + offset;
        for (var i = 0; i < channel.Length; i++)
        {
            var alpha = bgra[i * 4 + 3] / 255f;
            var value = blue * bgra[i * 4] + green * bgra[i * 4 + 1] + red * bgra[i * 4 + 2] + offset * alpha;
            // Premultiplied: the color is already scaled by alpha, so add the white showing through.
            channel[i] = value + white * (1 - alpha);
        }
        return channel;
    }

    /// <summary>Area-averaged resize: every source pixel counts, weighted by how much of it falls in each target pixel.</summary>
    internal static float[] Resize(float[] source, int w, int h, int targetW, int targetH)
    {
        var target = new float[targetW * targetH];
        var sx = (double)w / targetW;
        var sy = (double)h / targetH;
        for (var ty = 0; ty < targetH; ty++)
        {
            double y0 = ty * sy, y1 = y0 + sy;
            for (var tx = 0; tx < targetW; tx++)
            {
                double x0 = tx * sx, x1 = x0 + sx;
                double sum = 0, weight = 0;
                for (var y = (int)y0; y < Math.Min(h, (int)Math.Ceiling(y1)); y++)
                {
                    var wy = Math.Min(y + 1, y1) - Math.Max(y, y0);
                    for (var x = (int)x0; x < Math.Min(w, (int)Math.Ceiling(x1)); x++)
                    {
                        var wx = Math.Min(x + 1, x1) - Math.Max(x, x0);
                        sum += source[y * w + x] * wx * wy;
                        weight += wx * wy;
                    }
                }
                target[ty * targetW + tx] = (float)(weight > 0 ? sum / weight : 0);
            }
        }
        return target;
    }

    private static float[] TurnClockwise(float[] square, int n)
    {
        var turned = new float[n * n];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++) turned[x * n + (n - 1 - y)] = square[y * n + x];
        }
        return turned;
    }

    /// <summary>
    /// The lowest 8×8 frequencies of a 32×32 DCT, each set when above their median. Changes
    /// that leave the overall picture alone (resizing, recompressing, slight color shifts)
    /// barely move these.
    /// </summary>
    private static ulong PHash(float[] square)
    {
        const int n = HashSize, k = 8;
        var cos = Cosines.Value;
        // Rows first, then columns, keeping only the first k frequencies of each.
        var rows = new double[n * k];
        for (var y = 0; y < n; y++)
        {
            for (var u = 0; u < k; u++)
            {
                double sum = 0;
                for (var x = 0; x < n; x++) sum += square[y * n + x] * cos[u * n + x];
                rows[y * k + u] = sum;
            }
        }
        var coefficients = new double[k * k];
        for (var v = 0; v < k; v++)
        {
            for (var u = 0; u < k; u++)
            {
                double sum = 0;
                for (var y = 0; y < n; y++) sum += rows[y * k + u] * cos[v * n + y];
                coefficients[v * k + u] = sum;
            }
        }
        // The first coefficient is the overall brightness, which says nothing about the picture.
        var median = coefficients.Skip(1).Order().ElementAt((k * k - 1) / 2);
        ulong hash = 0;
        for (var i = 0; i < k * k; i++)
        {
            if (coefficients[i] > median) hash |= 1UL << i;
        }
        return hash;
    }

    private static readonly Lazy<double[]> Cosines = new(() =>
    {
        const int n = HashSize;
        var cos = new double[8 * n];
        for (var u = 0; u < 8; u++)
        {
            for (var x = 0; x < n; x++) cos[u * n + x] = Math.Cos((2 * x + 1) * u * Math.PI / (2 * n));
        }
        return cos;
    });

    /// <summary>Whether each of 8×8 cells is brighter than the one to its right: the picture's gradients.</summary>
    private static ulong DHash(float[] square)
    {
        var grid = Resize(square, HashSize, HashSize, 9, 8);
        ulong hash = 0;
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                if (grid[y * 9 + x] > grid[y * 9 + x + 1]) hash |= 1UL << (y * 8 + x);
            }
        }
        return hash;
    }

    /// <summary>How much fine detail the picture has: the variance of its Laplacian. Blurry shots score low.</summary>
    private static float Sharpness(float[] gray, int w, int h)
    {
        if (w < 3 || h < 3) return 0;
        double sum = 0, squares = 0;
        var count = 0;
        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                double laplacian = gray[i - w] + gray[i + w] + gray[i - 1] + gray[i + 1] - 4 * gray[i];
                sum += laplacian;
                squares += laplacian * laplacian;
                count++;
            }
        }
        var mean = sum / count;
        return (float)(squares / count - mean * mean);
    }

    private static double StandardDeviation(float[] values)
    {
        var mean = values.Average();
        return Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
    }
}
