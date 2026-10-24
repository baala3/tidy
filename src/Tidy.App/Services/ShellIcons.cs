using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Tidy.App.Services;

/// <summary>
/// File icons and thumbnails the way File Explorer draws them, from <c>IShellItemImageFactory</c>.
/// Works for programs, .ico files, Store logos, photos and videos alike, with transparency intact.
/// </summary>
public static class ShellIcons
{
    /// <summary>The icon as an image to show, read off the UI thread. Call it on the UI thread.</summary>
    public static async Task<ImageSource?> ImageAsync(string path, int size)
    {
        var pixels = await Task.Run(() => Pixels(path, size));
        if (pixels is null) return null;
        var bitmap = new WriteableBitmap(size, size);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            await stream.WriteAsync(pixels);
        }
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>
    /// A picture or video's thumbnail, as File Explorer shows it, fitting inside a square
    /// <paramref name="size"/> pixels wide with its shape kept. Null when Windows has none,
    /// for example a HEIC photo without the HEIF extension. Call it on the UI thread.
    /// </summary>
    public static async Task<ImageSource?> ThumbnailAsync(string path, int size)
    {
        var thumbnail = await Task.Run(() => ThumbnailPixels(path, size));
        if (thumbnail is not { } t) return null;
        var bitmap = new WriteableBitmap(t.Width, t.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            await stream.WriteAsync(t.Pixels);
        }
        bitmap.Invalidate();
        return bitmap;
    }

    private static (byte[] Pixels, int Width, int Height)? ThumbnailPixels(string path, int size)
    {
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory) != 0) return null;
        try
        {
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, SIIGBF_THUMBNAILONLY, out var bitmap) != 0) return null;
            try
            {
                if (GetObject(bitmap, Marshal.SizeOf<BitmapObject>(), out var info) == 0 || info.Width <= 0 || info.Height <= 0) return null;
                var height = Math.Abs(info.Height);
                if (ReadBitmap(bitmap, info.Width, height) is not { } pixels) return null;
                // Photo thumbnails often come back with every alpha byte zero: they have no
                // transparency, so show them opaque rather than not at all.
                var anyAlpha = false;
                for (var i = 3; i < pixels.Length && !anyAlpha; i += 4) anyAlpha = pixels[i] != 0;
                if (!anyAlpha)
                {
                    for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                }
                return (pixels, info.Width, height);
            }
            finally
            {
                DeleteObject(bitmap);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>Premultiplied BGRA pixels, top row first, or null when the shell has no icon.</summary>
    public static byte[]? Pixels(string path, int size)
    {
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory) != 0) return null;
        try
        {
            // Pictures (Store logos) as their content; programs and .ico files as their icon,
            // never a thumbnail of the file.
            var isPicture = Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";
            var flags = SIIGBF_BIGGERSIZEOK | (isPicture ? SIIGBF_THUMBNAILONLY : SIIGBF_ICONONLY);
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, flags, out var bitmap) != 0) return null;
            try
            {
                return ReadBitmap(bitmap, size, size);
            }
            finally
            {
                DeleteObject(bitmap);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    private static byte[]? ReadBitmap(IntPtr bitmap, int width, int height)
    {
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height, // negative: top-down rows
            Planes = 1,
            BitCount = 32,
        };
        var pixels = new byte[width * height * 4];
        var screen = GetDC(IntPtr.Zero);
        try
        {
            var lines = GetDIBits(screen, bitmap, 0, (uint)height, pixels, ref header, 0);
            return lines == height ? pixels : null;
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private const int SIIGBF_BIGGERSIZEOK = 0x1;
    private const int SIIGBF_ICONONLY = 0x4;
    private const int SIIGBF_THUMBNAILONLY = 0x8;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapObject
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public short Planes;
        public short BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory factory);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapInfoHeader info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int size, out BitmapObject bitmap);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
