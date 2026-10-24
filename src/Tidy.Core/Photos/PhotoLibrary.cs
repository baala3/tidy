using Tidy.Core.Models;

namespace Tidy.Core.Photos;

/// <summary>
/// A picture or video in the personal folders. <see cref="Look"/> is null for videos and
/// for pictures Windows can't read or that are too plain to compare.
/// </summary>
public sealed record MediaFile(LargeFile File, PhotoLook? Look)
{
    public string Path => File.Path;

    /// <summary>"WhatsApp", "Telegram" or "Signal" when one of them saved it.</summary>
    public string? MessagingApp { get; } = MediaNames.MessagingApp(File.Path);

    public bool IsScreenshot { get; } = File.Kind == LargeFileKind.Image && MediaNames.IsScreenshot(File.Path);
}

/// <summary>
/// Pictures that look alike, best first. Every other one looks like <see cref="Keep"/>,
/// which is the one Tidy suggests keeping.
/// </summary>
public sealed record PhotoGroup(IReadOnlyList<MediaFile> Files)
{
    public MediaFile Keep => Files[0];

    /// <summary>The space every file but the one kept takes.</summary>
    public long ExtraBytes => Files.Skip(1).Sum(f => f.File.SizeBytes);
}

/// <summary>
/// Everything a photo scan found: every picture and video, and the messaging app copies
/// whose bytes match a file elsewhere (videos, which have no look to compare by).
/// </summary>
public sealed record PhotoLibrary(IReadOnlyList<MediaFile> Files, IReadOnlyList<PhotoGroup> ExactMessagingCopies)
{
    public static readonly PhotoLibrary Empty = new([], []);

    /// <summary>The library without files that are gone, and without groups left with one file.</summary>
    public PhotoLibrary Without(IReadOnlySet<string> removed)
    {
        var copies = ExactMessagingCopies
            // A group that lost the file it keeps is no longer a group.
            .Where(g => !removed.Contains(g.Keep.Path))
            .Select(g => g with { Files = g.Files.Where(f => !removed.Contains(f.Path)).ToList() })
            .Where(g => g.Files.Count > 1)
            .ToList();
        return new PhotoLibrary(Files.Where(f => !removed.Contains(f.Path)).ToList(), copies);
    }
}

public readonly record struct PhotoScanProgress(int PhotosRead, int PhotosToRead);
