using System.Numerics;
using Tidy.Core.Models;

namespace Tidy.Core.Photos;

/// <summary>
/// Orders look-alike files best first, so the first is the one to keep: not a messaging app
/// copy, the most pixels, no "(1)" or "- Copy" in its name, kept somewhere other than
/// Downloads or the Desktop, the sharpest, the biggest file, the oldest, the shortest path.
/// </summary>
public sealed class PhotoRanking : IComparer<MediaFile>
{
    public static readonly PhotoRanking Instance = new();

    public int Compare(MediaFile? a, MediaFile? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return 1;
        if (b is null) return -1;
        int c;
        if ((c = (a.MessagingApp is not null).CompareTo(b.MessagingApp is not null)) != 0) return c;
        if ((c = (b.Look?.Pixels ?? 0).CompareTo(a.Look?.Pixels ?? 0)) != 0) return c;
        if ((c = DuplicateGroup.HasCopyMarker(a.File.Name).CompareTo(DuplicateGroup.HasCopyMarker(b.File.Name))) != 0) return c;
        if ((c = SourceRank(a.File.SourceLabel).CompareTo(SourceRank(b.File.SourceLabel))) != 0) return c;
        // Burst shots sit side by side in one folder, so by here sharpness is what tells them apart.
        if ((c = (b.Look?.Sharpness ?? 0).CompareTo(a.Look?.Sharpness ?? 0)) != 0) return c;
        if ((c = b.File.SizeBytes.CompareTo(a.File.SizeBytes)) != 0) return c;
        if ((c = a.File.LastModifiedUtc.CompareTo(b.File.LastModifiedUtc)) != 0) return c;
        if ((c = a.Path.Length.CompareTo(b.Path.Length)) != 0) return c;
        return StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
    }

    private static int SourceRank(string label) => label switch
    {
        "Downloads" => 2,
        "Desktop" => 1,
        _ => 0,
    };
}

/// <summary>Sorts a photo library into the groups each photo view shows.</summary>
public static class PhotoGrouping
{
    /// <summary>
    /// Pictures that look alike at <paramref name="level"/>. The best picture not yet in a group
    /// gathers every other one that looks like it, so each picture in a group looks like the
    /// one kept, rather than only like a neighbor of a neighbor.
    /// </summary>
    public static IReadOnlyList<PhotoGroup> Similar(PhotoLibrary library, PhotoSimilarity level, CancellationToken cancellation = default)
    {
        var pictures = library.Files.Where(f => f.Look is not null).ToList();
        return Gather(pictures, pictures, level, cancellation);
    }

    /// <summary>
    /// Messaging app copies of files kept elsewhere: pictures that look like one outside the
    /// app's folders, and videos with the same bytes. The file outside is always the one kept.
    /// </summary>
    public static IReadOnlyList<PhotoGroup> MessagingCopies(PhotoLibrary library, PhotoSimilarity level, CancellationToken cancellation = default)
    {
        var pictures = library.Files.Where(f => f.Look is not null).ToList();
        var originals = pictures.Where(f => f.MessagingApp is null).ToList();
        var copies = pictures.Where(f => f.MessagingApp is not null).ToList();
        return [.. Gather(originals, copies, level, cancellation), .. library.ExactMessagingCopies];
    }

    /// <summary>Screenshots last changed before <paramref name="olderThanUtc"/>, oldest first.</summary>
    public static IReadOnlyList<MediaFile> OldScreenshots(PhotoLibrary library, DateTime olderThanUtc) =>
        library.Files.Where(f => f.IsScreenshot && f.File.LastModifiedUtc < olderThanUtc).OrderBy(f => f.File.LastModifiedUtc).ToList();

    /// <summary>
    /// Goes through <paramref name="keepers"/> best first; each gathers the files from
    /// <paramref name="candidates"/> that look like it and aren't in a group yet.
    /// </summary>
    private static List<PhotoGroup> Gather(List<MediaFile> keepers, List<MediaFile> candidates, PhotoSimilarity level, CancellationToken cancellation)
    {
        var tree = new HashTree();
        for (var i = 0; i < candidates.Count; i++) tree.Add(candidates[i].Look!.PHashes[0], i);
        var taken = new HashSet<MediaFile>(ReferenceEqualityComparer.Instance);
        var radius = PhotoLook.MaxPHashDistance(level);
        var groups = new List<PhotoGroup>();
        foreach (var keeper in keepers.Order(PhotoRanking.Instance))
        {
            cancellation.ThrowIfCancellationRequested();
            if (taken.Contains(keeper)) continue;
            var look = keeper.Look!;
            var members = look.PHashes
                .SelectMany(hash => tree.Within(hash, radius))
                .Distinct()
                .Select(i => candidates[i])
                .Where(c => !ReferenceEquals(c, keeper) && !taken.Contains(c) && look.LooksLike(c.Look!, level))
                .Order(PhotoRanking.Instance)
                .ToList();
            if (members.Count == 0) continue;
            taken.Add(keeper);
            taken.UnionWith(members);
            groups.Add(new PhotoGroup([keeper, .. members]));
        }
        return groups;
    }

    /// <summary>
    /// A BK-tree over 64-bit hashes: finds every hash within a number of differing bits
    /// without comparing against all of them.
    /// </summary>
    private sealed class HashTree
    {
        private sealed class Node(ulong hash, int id)
        {
            public ulong Hash { get; } = hash;
            public List<int> Ids { get; } = [id];
            public Dictionary<int, Node> Children { get; } = [];
        }

        private Node? _root;

        public void Add(ulong hash, int id)
        {
            if (_root is null)
            {
                _root = new Node(hash, id);
                return;
            }
            var node = _root;
            while (true)
            {
                var distance = BitOperations.PopCount(node.Hash ^ hash);
                if (distance == 0)
                {
                    node.Ids.Add(id);
                    return;
                }
                if (!node.Children.TryGetValue(distance, out var child))
                {
                    node.Children[distance] = new Node(hash, id);
                    return;
                }
                node = child;
            }
        }

        public IEnumerable<int> Within(ulong hash, int radius)
        {
            if (_root is null) yield break;
            var pending = new Stack<Node>();
            pending.Push(_root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                var distance = BitOperations.PopCount(node.Hash ^ hash);
                if (distance <= radius)
                {
                    foreach (var id in node.Ids) yield return id;
                }
                foreach (var (edge, child) in node.Children)
                {
                    if (edge >= distance - radius && edge <= distance + radius) pending.Push(child);
                }
            }
        }
    }
}
