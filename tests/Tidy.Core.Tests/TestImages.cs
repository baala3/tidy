using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace Tidy.Core.Tests;

/// <summary>Writes picture files with Windows' own encoders, from made-up scenes that depend on a seed.</summary>
internal static class TestImages
{
    /// <summary>A scene of soft blobs and hard-edged shapes: smooth areas and edges, like a photo.</summary>
    public static byte[] Scene(int seed, int width, int height)
    {
        var random = new Random(seed);
        var pixels = new float[width * height * 3];
        var background = new[] { random.Next(40, 200), random.Next(40, 200), random.Next(40, 200) };
        for (var i = 0; i < width * height; i++)
        {
            for (var c = 0; c < 3; c++) pixels[i * 3 + c] = background[c];
        }
        for (var blob = 0; blob < 14; blob++)
        {
            double cx = random.NextDouble() * width, cy = random.NextDouble() * height;
            var radius = (0.08 + random.NextDouble() * 0.25) * Math.Min(width, height);
            var color = new[] { random.Next(256), random.Next(256), random.Next(256) };
            var hard = blob % 3 == 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / radius;
                    var weight = hard ? (d < 1 ? 0.85 : 0) : Math.Exp(-d * d * 2);
                    if (weight < 0.01) continue;
                    var i = (y * width + x) * 3;
                    for (var c = 0; c < 3; c++) pixels[i + c] = (float)(pixels[i + c] * (1 - weight) + color[c] * weight);
                }
            }
        }
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            // A little grain, like a camera sensor's, so files compress to photo-like sizes.
            var grain = random.Next(-8, 9);
            bgra[i * 4] = (byte)Math.Clamp(pixels[i * 3 + 2] + grain, 0, 255);
            bgra[i * 4 + 1] = (byte)Math.Clamp(pixels[i * 3 + 1] + grain, 0, 255);
            bgra[i * 4 + 2] = (byte)Math.Clamp(pixels[i * 3] + grain, 0, 255);
            bgra[i * 4 + 3] = 255;
        }
        return bgra;
    }

    /// <summary>Blurs a scene: a burst shot where the camera moved.</summary>
    public static byte[] Blur(byte[] bgra, int width, int height, int radius)
    {
        var result = new byte[bgra.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 4; c++)
                {
                    int sum = 0, count = 0;
                    for (var dx = -radius; dx <= radius; dx++)
                    {
                        var sx = Math.Clamp(x + dx, 0, width - 1);
                        sum += bgra[(y * width + sx) * 4 + c];
                        count++;
                    }
                    result[(y * width + x) * 4 + c] = (byte)(sum / count);
                }
            }
        }
        return result;
    }

    public sealed record Options
    {
        public Guid Encoder { get; init; } = BitmapEncoder.JpegEncoderId;
        public double Quality { get; init; } = 0.9;
        public uint? ScaledWidth { get; init; }
        public uint? ScaledHeight { get; init; }
        public BitmapBounds? Crop { get; init; }
        public BitmapRotation Rotation { get; init; } = BitmapRotation.None;
        /// <summary>The EXIF orientation tag: 6 means "turn a quarter clockwise to show".</summary>
        public ushort? ExifOrientation { get; init; }
    }

    public static void Write(string path, byte[] bgra, int width, int height, Options? options = null)
    {
        options ??= new Options();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite))
        using (var stream = file.AsRandomAccessStream())
        {
            var settings = new List<KeyValuePair<string, BitmapTypedValue>>();
            if (options.Encoder == BitmapEncoder.JpegEncoderId)
            {
                settings.Add(new("ImageQuality", new BitmapTypedValue(options.Quality, Windows.Foundation.PropertyType.Single)));
            }
            var encoder = BitmapEncoder.CreateAsync(options.Encoder, stream, settings).AsTask().GetAwaiter().GetResult();
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
            if (options.ScaledWidth is { } w) encoder.BitmapTransform.ScaledWidth = w;
            if (options.ScaledHeight is { } h) encoder.BitmapTransform.ScaledHeight = h;
            if (options.Crop is { } crop) encoder.BitmapTransform.Bounds = crop;
            encoder.BitmapTransform.Rotation = options.Rotation;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            if (options.ExifOrientation is { } orientation)
            {
                encoder.BitmapProperties.SetPropertiesAsync([new("System.Photo.Orientation", new BitmapTypedValue(orientation, Windows.Foundation.PropertyType.UInt16))])
                    .AsTask().GetAwaiter().GetResult();
            }
            encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
