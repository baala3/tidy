using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Tidy.Core.Cloud;

namespace Tidy.Core.SpaceMap;

/// <summary>
/// The NTFS Master File Table, read straight from the drive the way WizTree does. One
/// sequential read sees every file's name, folder and size on disk, which is far faster than
/// listing folders. Opening the drive itself needs administrator rights, so this only runs
/// in Tidy's elevated helper. It only reads.
/// </summary>
/// <remarks>
/// A file with several names (hard links) is listed under each, and its bytes counted once,
/// under the first. Sizes are the clusters each stream really occupies, so holes in sparse,
/// compressed and online-only files count as nothing. Files the file table keeps inside their
/// own record take no space of their own, as Windows counts them.
/// </remarks>
public sealed class FileTable
{
    private const int RootRecord = 5;
    private const long ReferenceMask = 0x0000_FFFF_FFFF_FFFF;

    [Flags]
    private enum RecordFlags : byte
    {
        InUse = 1,
        Folder = 2,
    }

    private readonly int[] _parent;
    private readonly string?[] _names;
    private readonly long[] _allocated;
    private readonly long[] _logical;
    private readonly long[] _written;
    private readonly uint[] _reparseTags;
    private readonly RecordFlags[] _flags;
    /// <summary>Every name of a file after its first: hard links in other folders, or under other names.</summary>
    private readonly List<(int Record, int Parent, string Name)> _links = [];
    private readonly int _clusterSize;

    public FileTable(long records, int clusterSize)
    {
        if (records is < 0 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(records));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(clusterSize);
        _clusterSize = clusterSize;
        var count = (int)records;
        _parent = new int[count];
        _names = new string?[count];
        _allocated = new long[count];
        _logical = new long[count];
        _written = new long[count];
        _reparseTags = new uint[count];
        _flags = new RecordFlags[count];
    }

    public int Count => _flags.Length;

    /// <summary>Reads the file table of the NTFS drive at <paramref name="root"/>, such as <c>C:\</c>.</summary>
    public static SpaceMapResult Scan(string root, IProgress<SpaceScanProgress>? progress, CancellationToken cancellation)
    {
        var clock = Stopwatch.StartNew();
        using var volume = new Volume(root);
        var table = volume.ReadTable(progress, cancellation);
        var top = table.Build(root);
        top.Aggregate();
        return new SpaceMapResult(top, SpaceScanMethod.FileTable, clock.Elapsed, 0);
    }

    /// <summary>
    /// Takes in one file record whose sector checks <see cref="Fixup"/> has already undone.
    /// An extension record's sizes and names count for the record it extends.
    /// </summary>
    public void Read(ReadOnlySpan<byte> record, long number)
    {
        if (record.Length < 48 || BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x454C4946) return; // "FILE"
        var headerFlags = BinaryPrimitives.ReadUInt16LittleEndian(record[0x16..]);
        if ((headerFlags & 1) == 0) return;
        var baseRecord = (long)(BinaryPrimitives.ReadUInt64LittleEndian(record[0x20..]) & ReferenceMask);
        var target = baseRecord != 0 ? baseRecord : number;
        if (target < 0 || target >= Count) return;
        var index = (int)target;
        if (baseRecord == 0)
        {
            _flags[index] |= RecordFlags.InUse;
            if ((headerFlags & 2) != 0) _flags[index] |= RecordFlags.Folder;
        }

        var used = Math.Min(record.Length, (int)BinaryPrimitives.ReadUInt32LittleEndian(record[0x18..]));
        var offset = (int)BinaryPrimitives.ReadUInt16LittleEndian(record[0x14..]);
        while (offset + 16 <= used)
        {
            var attribute = record[offset..used];
            var type = BinaryPrimitives.ReadUInt32LittleEndian(attribute);
            if (type is 0xFFFFFFFF or 0) break;
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(attribute[4..]);
            if (length < 16 || length > attribute.Length) break;
            attribute = attribute[..length];
            var resident = attribute[8] == 0;
            var named = attribute[9] != 0;
            switch (type)
            {
                case 0x10 when resident && Value(attribute) is { Length: >= 0x10 } info: // $STANDARD_INFORMATION
                    _written[index] = BinaryPrimitives.ReadInt64LittleEndian(info[0x08..]);
                    break;
                case 0x30 when resident && Value(attribute) is { Length: >= 0x42 } name: // $FILE_NAME
                    var space = name[0x41];
                    var chars = name[0x40];
                    // The 8.3 short name only repeats a long one.
                    if (space == 2 || name.Length < 0x42 + chars * 2) break;
                    var text = MemoryMarshal.Cast<byte, char>(name.Slice(0x42, chars * 2)).ToString();
                    var parent = (int)Math.Min(int.MaxValue, (long)(BinaryPrimitives.ReadUInt64LittleEndian(name) & ReferenceMask));
                    if (_names[index] is null)
                    {
                        _names[index] = text;
                        _parent[index] = parent;
                    }
                    else if (parent != _parent[index] || !string.Equals(text, _names[index], StringComparison.OrdinalIgnoreCase))
                    {
                        _links.Add((index, parent, text));
                    }
                    break;
                case 0x80 when resident: // $DATA kept inside the record: no space of its own
                    if (!named && attribute.Length >= 0x18) _logical[index] += BinaryPrimitives.ReadUInt32LittleEndian(attribute[0x10..]);
                    break;
                case 0x80 when attribute.Length >= 0x40:
                    // What a stream takes is the clusters its runs really occupy. The allocated size
                    // it states counts holes too, and $BadClus states the size of the whole drive.
                    _allocated[index] += UsedClusters(attribute) * _clusterSize;
                    // Only a stream's first piece carries its length.
                    if (!named && BinaryPrimitives.ReadInt64LittleEndian(attribute[0x10..]) == 0) _logical[index] += BinaryPrimitives.ReadInt64LittleEndian(attribute[0x30..]);
                    break;
                case 0xC0 when resident && Value(attribute) is { Length: >= 4 } reparse: // $REPARSE_POINT
                    _reparseTags[index] = BinaryPrimitives.ReadUInt32LittleEndian(reparse);
                    break;
                default:
                    break;
            }
            offset += length;
        }
    }

    private static ReadOnlySpan<byte> Value(ReadOnlySpan<byte> attribute)
    {
        if (attribute.Length < 0x18) return default;
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(attribute[0x10..]);
        var start = BinaryPrimitives.ReadUInt16LittleEndian(attribute[0x14..]);
        return start + (long)length <= attribute.Length ? attribute.Slice(start, length) : default;
    }

    /// <summary>
    /// Undoes NTFS's torn-write protection: the last two bytes of every sector were swapped for
    /// a check number when written, and the real bytes kept in the record's header. False when
    /// the record is damaged or was only partly written.
    /// </summary>
    public static bool Fixup(Span<byte> record)
    {
        if (record.Length < 8) return false;
        var arrayOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);
        var arrayCount = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
        if (arrayCount < 2 || arrayOffset + arrayCount * 2 > record.Length) return false;
        var stride = record.Length / (arrayCount - 1);
        var check = BinaryPrimitives.ReadUInt16LittleEndian(record[arrayOffset..]);
        for (var i = 1; i < arrayCount; i++)
        {
            var end = i * stride - 2;
            if (BinaryPrimitives.ReadUInt16LittleEndian(record[end..]) != check) return false;
            record.Slice(arrayOffset + i * 2, 2).CopyTo(record[end..]);
        }
        return true;
    }

    /// <summary>The folder tree, from the root folder's record down.</summary>
    public SpaceNode Build(string rootName)
    {
        // Each folder's children, in record order: a count per parent, then one flat array.
        var starts = new int[Count + 1];
        for (var i = 0; i < Count; i++)
        {
            if (IsChild(i)) starts[_parent[i] + 1]++;
        }
        for (var i = 0; i < Count; i++) starts[i + 1] += starts[i];
        var children = new int[starts[Count]];
        var filled = (int[])starts.Clone();
        for (var i = 0; i < Count; i++)
        {
            if (IsChild(i)) children[filled[_parent[i]]++] = i;
        }

        // A file's other names, by the folder each is in. Folders can't have more than one.
        var links = new Dictionary<int, List<(int File, string Name)>>();
        foreach (var (file, parent, name) in _links)
        {
            if (!IsChild(file) || (_flags[file] & RecordFlags.Folder) != 0 || !IsLiveFolder(parent)) continue;
            if (!links.TryGetValue(parent, out var list)) links[parent] = list = [];
            list.Add((file, name));
        }

        var root = new SpaceNode(rootName, SpaceNodeKind.Folder);
        if (Count <= RootRecord) return root;
        var pending = new Stack<(int Record, SpaceNode Node)>();
        pending.Push((RootRecord, root));
        while (pending.Count > 0)
        {
            var (record, node) = pending.Pop();
            var folders = new List<SpaceNode>();
            var files = new List<SpaceNode>();
            for (var c = starts[record]; c < starts[record + 1]; c++)
            {
                var child = children[c];
                var written = Written(child);
                var cloud = CloudFiles.IsCloudTag(_reparseTags[child]);
                if ((_flags[child] & RecordFlags.Folder) != 0)
                {
                    var folder = new SpaceNode(_names[child]!, SpaceNodeKind.Folder) { LastWriteTicks = written };
                    // A cloud folder whose listing was never downloaded has nothing here.
                    if (cloud && starts[child] == starts[child + 1]) folder.Flags |= SpaceNodeFlags.CloudOnly;
                    folders.Add(folder);
                    pending.Push((child, folder));
                }
                else
                {
                    var cloudOnly = cloud && _allocated[child] < _logical[child];
                    files.Add(SpaceNode.NewFile(_names[child]!, _allocated[child], _logical[child], written, cloudOnly, false));
                }
            }
            if (links.TryGetValue(record, out var linked))
            {
                foreach (var (file, name) in linked) files.Add(SpaceNode.NewFile(name, 0, _logical[file], Written(file), false, true));
            }
            node.SetChildren(SpaceNode.WithFilesFolded(folders, files));
        }
        return root;
    }

    /// <summary>A live, named record whose parent is a live folder. The root is its own parent; it isn't its own child.</summary>
    private bool IsChild(int record)
    {
        if (record == RootRecord || (_flags[record] & RecordFlags.InUse) == 0 || _names[record] is null) return false;
        var parent = _parent[record];
        return parent != record && IsLiveFolder(parent);
    }

    private bool IsLiveFolder(int record) =>
        record >= 0 && record < Count && (_flags[record] & (RecordFlags.InUse | RecordFlags.Folder)) == (RecordFlags.InUse | RecordFlags.Folder);

    private long Written(int record) => _written[record] > 0 ? DateTime.FromFileTimeUtc(_written[record]).Ticks : 0;

    /// <summary>Clusters a non-resident attribute's runs place on the drive; holes take none.</summary>
    internal static long UsedClusters(ReadOnlySpan<byte> attribute)
    {
        long used = 0;
        foreach (var run in Runs(attribute))
        {
            if (run.Lcn >= 0) used += run.Clusters;
        }
        return used;
    }

    /// <summary>Clusters of a non-resident attribute: where each run of them starts on the drive, or -1 for a hole.</summary>
    internal readonly record struct Run(long Vcn, long Lcn, long Clusters);

    /// <summary>Decodes an attribute's run list, which NTFS packs as variable-length deltas.</summary>
    internal static List<Run> Runs(ReadOnlySpan<byte> attribute)
    {
        var runs = new List<Run>();
        var vcn = BinaryPrimitives.ReadInt64LittleEndian(attribute[0x10..]);
        var position = (int)BinaryPrimitives.ReadUInt16LittleEndian(attribute[0x20..]);
        long lcn = 0;
        while (position < attribute.Length && attribute[position] != 0)
        {
            var header = attribute[position];
            var lengthSize = header & 0x0F;
            var offsetSize = header >> 4;
            if (lengthSize == 0 || lengthSize > 8 || offsetSize > 8 || position + 1 + lengthSize + offsetSize > attribute.Length) break;
            long clusters = 0;
            for (var i = 0; i < lengthSize; i++) clusters |= (long)attribute[position + 1 + i] << (8 * i);
            long delta = 0;
            for (var i = 0; i < offsetSize; i++) delta |= (long)attribute[position + 1 + lengthSize + i] << (8 * i);
            // The offset is signed: extend its top bit.
            if (offsetSize is > 0 and < 8 && (attribute[position + lengthSize + offsetSize] & 0x80) != 0) delta |= -1L << (8 * offsetSize);
            lcn += delta;
            runs.Add(new Run(vcn, offsetSize == 0 ? -1 : lcn, clusters));
            vcn += clusters;
            position += 1 + lengthSize + offsetSize;
        }
        return runs;
    }

    /// <summary>An attribute in a fixed-up record, or empty when it has none of that type and no name.</summary>
    internal static ReadOnlySpan<byte> FindUnnamed(ReadOnlySpan<byte> record, uint wanted)
    {
        var used = Math.Min(record.Length, (int)BinaryPrimitives.ReadUInt32LittleEndian(record[0x18..]));
        var offset = (int)BinaryPrimitives.ReadUInt16LittleEndian(record[0x14..]);
        while (offset + 16 <= used)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(record[offset..]);
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(record[(offset + 4)..]);
            if (type is 0xFFFFFFFF or 0 || length < 16 || offset + length > used) break;
            if (type == wanted && record[offset + 9] == 0) return record.Slice(offset, length);
            offset += length;
        }
        return default;
    }

    /// <summary>The drive opened for reading its file table.</summary>
    private sealed class Volume : IDisposable
    {
        private readonly SafeFileHandle _handle;
        private readonly int _clusterSize;
        private readonly int _recordSize;
        private readonly long _tableBytes;
        private readonly long _tableStart;

        public Volume(string root)
        {
            var drive = Path.GetPathRoot(root);
            if (drive is null || drive.Length < 2 || drive[1] != ':' || !char.IsAsciiLetter(drive[0])) throw new ArgumentException("Not a drive.", nameof(root));
            _handle = CreateFileW(@"\\.\" + drive[..2], GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (_handle.IsInvalid) throw new IOException($"Couldn't open {drive[..2]} for reading ({Marshal.GetLastPInvokeErrorMessage()}).");
            var data = new byte[96];
            if (!DeviceIoControl(_handle, FSCTL_GET_NTFS_VOLUME_DATA, IntPtr.Zero, 0, data, data.Length, out _, IntPtr.Zero))
            {
                _handle.Dispose();
                throw new IOException($"{drive[..2]} isn't an NTFS drive.");
            }
            _clusterSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(44));
            _recordSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(48));
            _tableBytes = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(56));
            _tableStart = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(64));
            if (_clusterSize <= 0 || _recordSize is < 512 or > 65536) throw new IOException("The drive's file table has a layout Tidy doesn't know.");
        }

        public void Dispose() => _handle.Dispose();

        public FileTable ReadTable(IProgress<SpaceScanProgress>? progress, CancellationToken cancellation)
        {
            var runs = TableRuns();
            var total = _tableBytes / _recordSize;
            var table = new FileTable(total, _clusterSize);
            // Big sequential reads, a whole number of clusters and of records.
            var chunkClusters = Math.Max(1, 4 * 1024 * 1024 / _clusterSize);
            var buffer = new byte[chunkClusters * _clusterSize];
            long records = 0;
            var lastReport = Stopwatch.StartNew();
            foreach (var run in runs)
            {
                for (long done = 0; done < run.Clusters; done += chunkClusters)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var clusters = (int)Math.Min(chunkClusters, run.Clusters - done);
                    var first = (run.Vcn + done) * _clusterSize / _recordSize;
                    if (first >= total) break;
                    var span = buffer.AsSpan(0, clusters * _clusterSize);
                    if (run.Lcn < 0 || !ReadExactly(span, (run.Lcn + done) * _clusterSize)) continue;
                    for (var at = 0; at + _recordSize <= span.Length; at += _recordSize)
                    {
                        var number = first + at / _recordSize;
                        if (number >= total) break;
                        var record = span.Slice(at, _recordSize);
                        if (Fixup(record)) table.Read(record, number);
                        records++;
                    }
                    if (progress is not null && lastReport.ElapsedMilliseconds >= 100)
                    {
                        progress.Report(new SpaceScanProgress(records, 0, 0, (double)records / total));
                        lastReport.Restart();
                    }
                }
            }
            return table;
        }

        /// <summary>Where the file table itself lies on the drive, from its own record and any extension records.</summary>
        private List<Run> TableRuns()
        {
            var zero = ReadRecordAt(_tableStart * _clusterSize) ?? throw new IOException("The drive's file table couldn't be read.");
            var data = FindUnnamed(zero, 0x80);
            if (data.IsEmpty || data[8] == 0) throw new IOException("The drive's file table couldn't be read.");
            var runs = Runs(data);

            // A very fragmented file table continues its run list in records named by its attribute list.
            var list = FindUnnamed(zero, 0x20);
            if (!list.IsEmpty && list[8] == 0)
            {
                var entries = Value(list);
                for (var at = 0; at + 0x1A <= entries.Length;)
                {
                    var type = BinaryPrimitives.ReadUInt32LittleEndian(entries[at..]);
                    var size = BinaryPrimitives.ReadUInt16LittleEndian(entries[(at + 4)..]);
                    var record = (long)(BinaryPrimitives.ReadUInt64LittleEndian(entries[(at + 0x10)..]) & ReferenceMask);
                    if (size == 0) break;
                    if (type == 0x80 && record != 0 && TableOffset(runs, record * _recordSize) is { } offset && ReadRecordAt(offset) is { } extension)
                    {
                        var piece = FindUnnamed(extension, 0x80);
                        if (!piece.IsEmpty && piece[8] != 0) runs.AddRange(Runs(piece));
                    }
                    at += size;
                }
                runs = runs.DistinctBy(r => r.Vcn).OrderBy(r => r.Vcn).ToList();
            }
            return runs;
        }

        private long? TableOffset(List<Run> runs, long tableByte)
        {
            var vcn = tableByte / _clusterSize;
            foreach (var run in runs)
            {
                if (vcn >= run.Vcn && vcn < run.Vcn + run.Clusters && run.Lcn >= 0) return (run.Lcn + vcn - run.Vcn) * _clusterSize + tableByte % _clusterSize;
            }
            return null;
        }

        /// <summary>One record at a byte offset on the drive, read through the whole cluster around it.</summary>
        private byte[]? ReadRecordAt(long offset)
        {
            var cluster = offset / _clusterSize * _clusterSize;
            var length = (int)Math.Max(_clusterSize, offset - cluster + _recordSize);
            length = (length + _clusterSize - 1) / _clusterSize * _clusterSize;
            var buffer = new byte[length];
            if (!ReadExactly(buffer, cluster)) return null;
            var record = buffer.AsSpan((int)(offset - cluster), _recordSize).ToArray();
            return Fixup(record) ? record : null;
        }

        private bool ReadExactly(Span<byte> buffer, long offset)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                var n = RandomAccess.Read(_handle, buffer[read..], offset + read);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }
    }

    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;
    private const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
