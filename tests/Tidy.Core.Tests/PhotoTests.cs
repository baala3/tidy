using Tidy.Core.Deletion;
using Tidy.Core.Models;
using Tidy.Core.Photos;
using Tidy.Core.Safety;
using Tidy.Core.Scanning;
using Windows.Graphics.Imaging;

namespace Tidy.Core.Tests;

public sealed class PhotoTests : IDisposable
{
    private const int Width = 1200;
    private const int Height = 900;
    private readonly FakeProfile _profile = new();
    private readonly List<string> _recycled = [];

    public void Dispose() => _profile.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private PhotoLibrary Scan() => new PhotoScanner(new LargeFilePolicy(_profile.Locations), _profile.Locations.TidyData).Scan(cancellation: Cancel);

    private FileDeleter Deleter() =>
        new(new DeletionSafetyPolicy(_profile.Locations), new LargeFilePolicy(_profile.Locations), LeftoverTests.NoLeftovers(_profile))
        {
            RecycleOverride = path =>
            {
                _recycled.Add(path);
                return null;
            },
        };

    /// <summary>Writes the scene for <paramref name="seed"/> to a picture under the fake profile.</summary>
    private string Photo(string relative, int seed, TestImages.Options? options = null, Func<byte[], byte[]>? edit = null)
    {
        var path = _profile.P(relative);
        var pixels = TestImages.Scene(seed, Width, Height);
        TestImages.Write(path, edit is null ? pixels : edit(pixels), Width, Height, options);
        return path;
    }

    private static byte[] SwapRedAndBlue(byte[] bgra)
    {
        var swapped = (byte[])bgra.Clone();
        for (var i = 0; i < swapped.Length; i += 4) (swapped[i], swapped[i + 2]) = (swapped[i + 2], swapped[i]);
        return swapped;
    }

    private static List<string> Names(PhotoGroup group) => group.Files.Select(f => f.File.Name).ToList();

    [Fact]
    public void GroupsResizedRecompressedAndRotatedCopiesAndKeepsTheLargest()
    {
        Photo(@"home\Pictures\beach.jpg", seed: 1);
        Photo(@"home\Downloads\beach small.jpg", seed: 1, new() { ScaledWidth = 800, ScaledHeight = 600, Quality = 0.6 });
        Photo(@"home\Desktop\beach turned.jpg", seed: 1, new() { Rotation = BitmapRotation.Clockwise90Degrees });
        // Stored sideways with an EXIF tag that turns it upright, the way phones save photos.
        Photo(@"home\Documents\beach phone.jpg", seed: 1, new() { Rotation = BitmapRotation.Clockwise270Degrees, ExifOrientation = 6, ScaledWidth = 900, ScaledHeight = 675 });
        Photo(@"home\Pictures\forest.jpg", seed: 2);

        var group = Assert.Single(PhotoGrouping.Similar(Scan(), PhotoSimilarity.Strict, Cancel));

        Assert.Equal(4, group.Files.Count);
        Assert.DoesNotContain("forest.jpg", Names(group));
        Assert.Equal(Width * Height, group.Keep.Look!.Pixels);
        Assert.Equal(@"Pictures", group.Keep.File.SourceLabel);
        Assert.Equal(group.Files.Skip(1).Sum(f => f.File.SizeBytes), group.ExtraBytes);
    }

    [Fact]
    public void ExifTurnedPhotosAreMeasuredUpright()
    {
        var path = Photo(@"home\Pictures\portrait.jpg", seed: 3, new() { ExifOrientation = 6 });

        var look = PhotoFingerprint.Read(path, Cancel)!;

        Assert.Equal((Height, Width), (look.Width, look.Height));
    }

    [Fact]
    public void UnrelatedPhotosStayApartAtEveryLevel()
    {
        for (var seed = 10; seed < 16; seed++) Photo($@"home\Pictures\scene{seed}.jpg", seed);
        var library = Scan();

        foreach (var level in Enum.GetValues<PhotoSimilarity>()) Assert.Empty(PhotoGrouping.Similar(library, level, Cancel));
    }

    [Fact]
    public void ARecoloredVersionIsOnlyGroupedWhenLoose()
    {
        Photo(@"home\Pictures\sunset.jpg", seed: 4);
        Photo(@"home\Pictures\sunset blue.jpg", seed: 4, edit: SwapRedAndBlue);
        var library = Scan();

        Assert.Empty(PhotoGrouping.Similar(library, PhotoSimilarity.Strict, Cancel));
        Assert.Empty(PhotoGrouping.Similar(library, PhotoSimilarity.Normal, Cancel));
        Assert.Equal(2, Assert.Single(PhotoGrouping.Similar(library, PhotoSimilarity.Loose, Cancel)).Files.Count);
    }

    [Fact]
    public void ACropIsGroupedFromNormal()
    {
        Photo(@"home\Pictures\city.jpg", seed: 5);
        Photo(@"home\Pictures\city cropped.jpg", seed: 5, new() { Crop = new BitmapBounds { X = 36, Y = 27, Width = 1128, Height = 846 } });

        Assert.Equal(2, Assert.Single(PhotoGrouping.Similar(Scan(), PhotoSimilarity.Normal, Cancel)).Files.Count);
    }

    [Fact]
    public void TheSharpestBurstShotIsKept()
    {
        Photo(@"home\Pictures\Camera Roll\burst 1.jpg", seed: 6, edit: p => TestImages.Blur(p, Width, Height, 3));
        Photo(@"home\Pictures\Camera Roll\burst 2.jpg", seed: 6);
        Photo(@"home\Pictures\Camera Roll\burst 3.jpg", seed: 6, edit: p => TestImages.Blur(p, Width, Height, 2));

        var group = Assert.Single(PhotoGrouping.Similar(Scan(), PhotoSimilarity.Strict, Cancel));

        Assert.Equal(["burst 2.jpg", "burst 3.jpg", "burst 1.jpg"], Names(group));
    }

    [Fact]
    public void NeverSuggestsKeepingAMessagingAppCopy()
    {
        // The WhatsApp copy is even the bigger file here; the one outside the app still wins.
        Photo(@"home\Pictures\party.jpg", seed: 7, new() { ScaledWidth = 1000, ScaledHeight = 750, Quality = 0.6 });
        Photo(@"home\Downloads\WhatsApp Image 2024-05-01 at 20.15.32.jpeg", seed: 7, new() { Quality = 0.95 });
        Photo(@"home\Pictures\WhatsApp Images\IMG-20240501-WA0003.jpg", seed: 7, new() { ScaledWidth = 800, ScaledHeight = 600 });
        Photo(@"home\Pictures\WhatsApp Images\IMG-20240502-WA0001.jpg", seed: 8);
        var library = Scan();

        var similar = Assert.Single(PhotoGrouping.Similar(library, PhotoSimilarity.Strict, Cancel));
        Assert.Equal("party.jpg", similar.Keep.File.Name);
        var messaging = Assert.Single(PhotoGrouping.MessagingCopies(library, PhotoSimilarity.Strict, Cancel));
        Assert.Equal("party.jpg", messaging.Keep.File.Name);
        Assert.All(messaging.Files.Skip(1), f => Assert.Equal("WhatsApp", f.MessagingApp));
    }

    [Fact]
    public void MessagingCopiesNeedAFileOutsideTheApp()
    {
        Photo(@"home\Downloads\Telegram Desktop\photo_2024-01-01_10-00-00.jpg", seed: 9);
        Photo(@"home\Downloads\Telegram Desktop\photo_2024-01-01_10-00-01.jpg", seed: 9, new() { ScaledWidth = 600, ScaledHeight = 450 });

        Assert.Empty(PhotoGrouping.MessagingCopies(Scan(), PhotoSimilarity.Strict, Cancel));
    }

    [Fact]
    public void FindsMessagingVideosWithTheSameBytes()
    {
        var bytes = new byte[300_000];
        new Random(1).NextBytes(bytes);
        Directory.CreateDirectory(_profile.P(@"home\Videos"));
        File.WriteAllBytes(_profile.P(@"home\Videos\holiday.mp4"), bytes);
        File.WriteAllBytes(_profile.P(@"home\Downloads\VID-20240101-WA0002.mp4"), bytes);
        var other = (byte[])bytes.Clone();
        other[1000] ^= 1;
        File.WriteAllBytes(_profile.P(@"home\Downloads\VID-20240101-WA0003.mp4"), other);

        var group = Assert.Single(PhotoGrouping.MessagingCopies(Scan(), PhotoSimilarity.Strict, Cancel));

        Assert.Equal(["holiday.mp4", "VID-20240101-WA0002.mp4"], Names(group));
    }

    [Fact]
    public void ListsOldScreenshotsOldestFirst()
    {
        var old = Photo(@"home\Pictures\Screenshots\Screenshot 2023-01-01 101010.png", seed: 20, new() { Encoder = BitmapEncoder.PngEncoderId });
        var older = Photo(@"home\Desktop\Screenshot_20220101.png", seed: 21, new() { Encoder = BitmapEncoder.PngEncoderId });
        Photo(@"home\Pictures\Screenshots\Screenshot 2026-01-01 101010.png", seed: 22, new() { Encoder = BitmapEncoder.PngEncoderId });
        Photo(@"home\Pictures\holiday.jpg", seed: 23);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-200));
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-400));

        var screenshots = PhotoGrouping.OldScreenshots(Scan(), DateTime.UtcNow.AddDays(-90));

        Assert.Equal([older, old], screenshots.Select(s => s.Path));
    }

    [Fact]
    public void CameraRollAndScreenshotsStayOutOfLargeFiles()
    {
        var bytes = new byte[6 * 1024 * 1024];
        Directory.CreateDirectory(_profile.P(@"home\Pictures\Camera Roll"));
        File.WriteAllBytes(_profile.P(@"home\Pictures\Camera Roll\clip.mp4"), bytes);

        Assert.Empty(new LargeFileScanner(new LargeFilePolicy(_profile.Locations)).Scan(Cancel));
        Assert.Single(new LargeFileScanner(new LargeFilePolicy(_profile.Locations).WithPhotoFolders()).Scan(Cancel));
    }

    [Fact]
    public void HardLinksAreOnePhoto()
    {
        var photo = Photo(@"home\Pictures\cat.jpg", seed: 24);
        FakeProfile.HardLink(_profile.P(@"home\Desktop\cat.jpg"), photo);

        Assert.Empty(PhotoGrouping.Similar(Scan(), PhotoSimilarity.Strict, Cancel));
    }

    [Fact]
    public void PlainPicturesAndIconsHaveNoLook()
    {
        var blank = _profile.P(@"home\Pictures\blank.png");
        TestImages.Write(blank, Enumerable.Repeat((byte)255, Width * Height * 4).ToArray(), Width, Height, new() { Encoder = BitmapEncoder.PngEncoderId });
        var icon = _profile.P(@"home\Pictures\icon.png");
        TestImages.Write(icon, TestImages.Scene(25, 64, 64), 64, 64, new() { Encoder = BitmapEncoder.PngEncoderId });
        File.WriteAllText(_profile.P(@"home\Pictures\fake.jpg"), new string('x', 20_000));

        Assert.Null(PhotoFingerprint.Read(blank, Cancel));
        Assert.Null(PhotoFingerprint.Read(icon, Cancel));
        Assert.Null(PhotoFingerprint.Read(_profile.P(@"home\Pictures\fake.jpg"), Cancel));
    }

    [Fact]
    public void ARescanReusesLooksFromTheIndex()
    {
        var photo = Photo(@"home\Pictures\dog.jpg", seed: 26);
        var first = Scan().Files.Single().Look!;

        var index = PhotoIndex.Load(_profile.Locations.TidyData);
        var info = new FileInfo(photo);
        Assert.Equal(first, index.Find(photo, info.Length, info.LastWriteTimeUtc), LookComparer.Instance);
        // A changed file is read again rather than trusted.
        File.SetLastWriteTimeUtc(photo, DateTime.UtcNow.AddDays(-1));
        Assert.Null(index.Find(photo, info.Length, new FileInfo(photo).LastWriteTimeUtc));
    }

    private sealed class LookComparer : IEqualityComparer<PhotoLook?>
    {
        public static readonly LookComparer Instance = new();

        public bool Equals(PhotoLook? a, PhotoLook? b) =>
            a is not null && b is not null && a.Width == b.Width && a.Height == b.Height && a.Sharpness == b.Sharpness &&
            a.PHashes.SequenceEqual(b.PHashes) && a.DHashes.SequenceEqual(b.DHashes) && a.Colors.SequenceEqual(b.Colors);

        public int GetHashCode(PhotoLook? look) => look?.Width ?? 0;
    }

    [Theory]
    [InlineData(@"C:\u\Downloads\IMG-20240101-WA0001.jpg", "WhatsApp")]
    [InlineData(@"C:\u\Downloads\VID-20240101-WA0012.mp4", "WhatsApp")]
    [InlineData(@"C:\u\Downloads\WhatsApp Image 2024-01-01 at 12.00.00.jpeg", "WhatsApp")]
    [InlineData(@"C:\u\Pictures\WhatsApp Images\holiday.jpg", "WhatsApp")]
    [InlineData(@"C:\u\Downloads\Telegram Desktop\holiday.jpg", "Telegram")]
    [InlineData(@"C:\u\Downloads\photo_2024-01-01_12-00-00.jpg", "Telegram")]
    [InlineData(@"C:\u\Downloads\signal-2024-01-01-120000.jpg", "Signal")]
    [InlineData(@"C:\u\Pictures\IMG_20240101_120000.jpg", null)]
    [InlineData(@"C:\u\Pictures\photo of whatsapp logo.jpg", null)]
    public void RecognizesMessagingAppFiles(string path, string? app) => Assert.Equal(app, MediaNames.MessagingApp(path));

    [Theory]
    [InlineData(@"C:\u\Pictures\Screenshots\anything.png", true)]
    [InlineData(@"C:\u\Desktop\Screenshot 2024-01-01 120000.png", true)]
    [InlineData(@"C:\u\Desktop\Screenshot_20240101-120000.png", true)]
    [InlineData(@"C:\u\Desktop\Screen Shot 2024-01-01 at 12.00.00.png", true)]
    [InlineData(@"C:\u\Pictures\holiday.png", false)]
    [InlineData(@"C:\u\Pictures\Screenshotting tips.png", false)]
    public void RecognizesScreenshots(string path, bool expected) => Assert.Equal(expected, MediaNames.IsScreenshot(path));

    // MARK: Removing

    private static PhotoRemoval RemovalOf(string path, string? keep)
    {
        var info = new FileInfo(path);
        return new PhotoRemoval(path, info.Length, info.LastWriteTimeUtc, keep);
    }

    [Fact]
    public void RemovesALookAlikeWhileTheOneKeptIsHere()
    {
        var keep = Photo(@"home\Pictures\a.jpg", seed: 30);
        var extra = Photo(@"home\Pictures\Camera Roll\a small.jpg", seed: 30, new() { ScaledWidth = 600, ScaledHeight = 450 });

        var result = Deleter().RunPhotos([RemovalOf(extra, keep)], IntPtr.Zero, null);

        Assert.Equal([extra], _recycled);
        Assert.Equal(new FileInfo(extra).Length, result.FreedBytes);
    }

    [Fact]
    public void LeavesAPhotoThatChangedSinceTheScan()
    {
        var keep = Photo(@"home\Pictures\a.jpg", seed: 31);
        var extra = Photo(@"home\Pictures\b.jpg", seed: 31);
        var removal = RemovalOf(extra, keep);
        File.SetLastWriteTimeUtc(extra, DateTime.UtcNow.AddMinutes(5));

        var result = Deleter().RunPhotos([removal], IntPtr.Zero, null);

        Assert.Empty(_recycled);
        Assert.Contains("changed since", Assert.Single(result.Failures).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void NeverRemovesAPhotoWhoseKeeperIsGone()
    {
        var keep = Photo(@"home\Pictures\a.jpg", seed: 32);
        var extra = Photo(@"home\Pictures\b.jpg", seed: 32);
        var removal = RemovalOf(extra, keep);
        File.Delete(keep);

        var result = Deleter().RunPhotos([removal], IntPtr.Zero, null);

        Assert.Empty(_recycled);
        Assert.Contains("no longer on this PC", Assert.Single(result.Failures).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void NeverRemovesThePhotoItKeeps()
    {
        var photo = Photo(@"home\Pictures\a.jpg", seed: 33);

        Deleter().RunPhotos([RemovalOf(photo, photo)], IntPtr.Zero, null);

        Assert.Empty(_recycled);
    }

    [Fact]
    public void RemovesAScreenshotWithNothingToKeep()
    {
        var screenshot = Photo(@"home\Pictures\Screenshots\Screenshot 2023-01-01 101010.png", seed: 34, new() { Encoder = BitmapEncoder.PngEncoderId });

        Deleter().RunPhotos([RemovalOf(screenshot, null)], IntPtr.Zero, null);

        Assert.Equal([screenshot], _recycled);
    }

    [Fact]
    public void PhotosStayInsideThePersonalFolders()
    {
        var keep = Photo(@"home\Pictures\a.jpg", seed: 35);
        var outside = Photo(@"home\AppData\Local\Packages\WhatsApp\a.jpg", seed: 35);
        var excluded = Photo(@"home\Pictures\Lightroom\a.jpg", seed: 35);

        Deleter().RunPhotos([RemovalOf(outside, keep), RemovalOf(excluded, keep)], IntPtr.Zero, null);

        Assert.Empty(_recycled);
    }

    [Fact]
    public void LargeFilesStillCannotRemoveFromCameraRoll()
    {
        var clip = Photo(@"home\Pictures\Camera Roll\a.jpg", seed: 36);

        Deleter().Run([clip], DeletionKind.LargeFile, IntPtr.Zero, null);

        Assert.Empty(_recycled);
    }
}
