using System.Collections.Concurrent;
using Tidy.Core.Models;
using Tidy.Core.Platform;
using Tidy.Core.Safety;
using Tidy.Core.Scanning;

namespace Tidy.Core.Photos;

/// <summary>
/// Every picture and video in Documents, Desktop, Downloads, Videos, Music and Pictures,
/// Camera Roll and Screenshots included, with the look of each picture. Looks from earlier
/// scans are reused from the <see cref="PhotoIndex"/> in <paramref name="indexFolder"/>, so
/// only new and changed pictures are decoded. Cloud-only OneDrive files are never opened.
/// </summary>
public sealed class PhotoScanner(LargeFilePolicy policy, string indexFolder)
{
    /// <summary>Smaller pictures are icons, emoji and thumbnails.</summary>
    public const long DefaultMinimumBytes = 16 * 1024;

    public long MinimumBytes { get; init; } = DefaultMinimumBytes;

    public PhotoLibrary Scan(IProgress<PhotoScanProgress>? progress = null, CancellationToken cancellation = default)
    {
        var files = new LargeFileScanner(policy.WithPhotoFolders())
        {
            MinimumBytes = MinimumBytes,
            Kinds = new HashSet<LargeFileKind> { LargeFileKind.Image, LargeFileKind.Video },
        }.Scan(cancellation).ToList();
        files = WithoutSecondNames(files);

        var index = PhotoIndex.Load(indexFolder);
        var pictures = files.Where(f => f.Kind == LargeFileKind.Image).ToList();
        var looks = new ConcurrentDictionary<string, PhotoLook?>(PathUtil.Comparer);
        var toRead = new List<LargeFile>();
        foreach (var picture in pictures)
        {
            if (index.Find(picture.Path, picture.SizeBytes, picture.LastModifiedUtc) is { } known) looks[picture.Path] = known;
            else toRead.Add(picture);
        }

        var read = 0;
        progress?.Report(new PhotoScanProgress(0, toRead.Count));
        Parallel.ForEach(toRead, new ParallelOptions
        {
            CancellationToken = cancellation,
            // Leaves a core or two free, so the PC stays usable while a big library is read.
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2),
        }, picture =>
        {
            looks[picture.Path] = PhotoFingerprint.Read(picture.Path, cancellation);
            var done = Interlocked.Increment(ref read);
            if (done % 25 == 0 || done == toRead.Count) progress?.Report(new PhotoScanProgress(done, toRead.Count));
        });

        foreach (var picture in toRead)
        {
            if (looks.GetValueOrDefault(picture.Path) is { } look) index.Set(picture.Path, picture.SizeBytes, picture.LastModifiedUtc, look);
        }
        index.KeepOnly(pictures.Select(p => p.Path).ToHashSet(PathUtil.Comparer));
        try
        {
            index.Save(indexFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only costs time: the next scan reads these pictures again.
        }

        var media = files.Select(f => new MediaFile(f, looks.GetValueOrDefault(f.Path))).ToList();
        return new PhotoLibrary(media, ExactMessagingCopies(media, cancellation));
    }

    /// <summary>
    /// One entry per file on disk: a hard link is the same file under a second name, and
    /// removing it would free nothing. Only files of the same size can be one file.
    /// </summary>
    private static List<LargeFile> WithoutSecondNames(List<LargeFile> files)
    {
        var secondNames = new HashSet<string>(PathUtil.Comparer);
        foreach (var sameSize in files.GroupBy(f => f.SizeBytes).Where(g => g.Count() > 1))
        {
            var seen = new HashSet<FileIdentity>();
            foreach (var file in sameSize)
            {
                if (FileIdentity.Of(file.Path) is { } identity && !seen.Add(identity)) secondNames.Add(file.Path);
            }
        }
        return secondNames.Count == 0 ? files : files.Where(f => !secondNames.Contains(f.Path)).ToList();
    }

    /// <summary>
    /// Messaging app files with no look (videos, mostly) that hold exactly the same bytes as
    /// a file kept elsewhere. Same size first, then a full hash.
    /// </summary>
    private static List<PhotoGroup> ExactMessagingCopies(List<MediaFile> media, CancellationToken cancellation)
    {
        var groups = new List<PhotoGroup>();
        var bySize = media.Where(m => m.Look is null).GroupBy(m => m.File.SizeBytes);
        foreach (var sameSize in bySize)
        {
            var files = sameSize.ToList();
            if (files.Count < 2 || !files.Any(f => f.MessagingApp is not null) || !files.Any(f => f.MessagingApp is null)) continue;
            cancellation.ThrowIfCancellationRequested();
            var byContent = files
                .Select(f => (File: f, Hash: FileContent.FullHash(f.Path, cancellation)))
                .Where(x => x.Hash is not null)
                .GroupBy(x => x.Hash!, x => x.File);
            foreach (var same in byContent)
            {
                var originals = same.Where(f => f.MessagingApp is null).OrderBy(f => f, PhotoRanking.Instance).ToList();
                var copies = same.Where(f => f.MessagingApp is not null).OrderBy(f => f, PhotoRanking.Instance).ToList();
                if (originals.Count > 0 && copies.Count > 0) groups.Add(new PhotoGroup([originals[0], .. copies]));
            }
        }
        return groups;
    }
}
