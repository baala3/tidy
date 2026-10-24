using Tidy.Core.Platform;

namespace Tidy.Core.Photos;

/// <summary>
/// Looks worked out in earlier scans, kept in Tidy's own folder so a rescan only reads
/// photos that are new or changed. An entry counts only while the file has the same size
/// and modified time. Holds no pictures, only the numbers in <see cref="PhotoLook"/>.
/// </summary>
public sealed class PhotoIndex
{
    private const string FileName = "photo-index.bin";
    // Bump when the hashes change, so old entries are worked out again.
    private const int Version = 1;

    private readonly Dictionary<string, Entry> _entries;

    private PhotoIndex(Dictionary<string, Entry> entries) => _entries = entries;

    public static PhotoIndex Empty() => new(new Dictionary<string, Entry>(PathUtil.Comparer));

    public int Count => _entries.Count;

    public PhotoLook? Find(string path, long size, DateTime modifiedUtc) =>
        _entries.TryGetValue(path, out var entry) && entry.Size == size && entry.ModifiedUtc == modifiedUtc ? entry.Look : null;

    public void Set(string path, long size, DateTime modifiedUtc, PhotoLook look) => _entries[path] = new Entry(size, modifiedUtc, look);

    /// <summary>Forgets every photo not in <paramref name="paths"/>: gone, moved, or no longer scanned.</summary>
    public void KeepOnly(IReadOnlySet<string> paths)
    {
        foreach (var path in _entries.Keys.Where(p => !paths.Contains(p)).ToList()) _entries.Remove(path);
    }

    public static PhotoIndex Load(string folder)
    {
        try
        {
            using var reader = new BinaryReader(File.OpenRead(Path.Combine(folder, FileName)));
            if (reader.ReadInt32() != Version) return Empty();
            var count = reader.ReadInt32();
            var entries = new Dictionary<string, Entry>(count, PathUtil.Comparer);
            for (var i = 0; i < count; i++)
            {
                var path = reader.ReadString();
                var size = reader.ReadInt64();
                var modified = new DateTime(reader.ReadInt64(), DateTimeKind.Utc);
                var width = reader.ReadInt32();
                var height = reader.ReadInt32();
                var sharpness = reader.ReadSingle();
                var pHashes = new ulong[4];
                var dHashes = new ulong[4];
                for (var t = 0; t < 4; t++) pHashes[t] = reader.ReadUInt64();
                for (var t = 0; t < 4; t++) dHashes[t] = reader.ReadUInt64();
                var colors = reader.ReadBytes(PhotoLook.ColorGrid * PhotoLook.ColorGrid * 2);
                if (colors.Length != PhotoLook.ColorGrid * PhotoLook.ColorGrid * 2) throw new EndOfStreamException();
                entries[path] = new Entry(size, modified, new PhotoLook(width, height, sharpness, pHashes, dHashes, colors));
            }
            return new PhotoIndex(entries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException or FormatException)
        {
            // Missing or damaged: every photo is simply read again.
            return Empty();
        }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, FileName);
        var temp = file + ".tmp";
        using (var writer = new BinaryWriter(File.Create(temp)))
        {
            writer.Write(Version);
            writer.Write(_entries.Count);
            foreach (var (path, entry) in _entries)
            {
                writer.Write(path);
                writer.Write(entry.Size);
                writer.Write(entry.ModifiedUtc.Ticks);
                writer.Write(entry.Look.Width);
                writer.Write(entry.Look.Height);
                writer.Write(entry.Look.Sharpness);
                foreach (var hash in entry.Look.PHashes) writer.Write(hash);
                foreach (var hash in entry.Look.DHashes) writer.Write(hash);
                writer.Write(entry.Look.Colors);
            }
        }
        File.Move(temp, file, overwrite: true);
    }

    private sealed record Entry(long Size, DateTime ModifiedUtc, PhotoLook Look);
}
