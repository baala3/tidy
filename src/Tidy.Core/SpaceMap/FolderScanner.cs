using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Tidy.Core.Cloud;

namespace Tidy.Core.SpaceMap;

/// <summary>
/// Maps a drive or folder by listing every folder, with no special rights. Several folders
/// are listed at once on an SSD, one or two at a time on a spinning disk. Each listing
/// returns sizes on disk and file IDs in large batches, so no file is opened unless it is
/// compressed, where only Windows knows its size on disk.
/// </summary>
/// <remarks>
/// Never follows a junction, symbolic link or mount point, so nothing is counted twice and a
/// link can't lead outside the scan. OneDrive folders are followed, but one whose listing is
/// only in the cloud is not, because listing it would make OneDrive download it.
/// </remarks>
public sealed class FolderScanner
{
    /// <summary>How many folders are listed at once; null picks by the kind of disk.</summary>
    public int? Workers { get; init; }

    public SpaceMapResult Scan(string root, IProgress<SpaceScanProgress>? progress, CancellationToken cancellation)
    {
        var clock = Stopwatch.StartNew();
        using var run = new Run(cancellation);
        var top = new SpaceNode(root, SpaceNodeKind.Folder);
        var workers = Workers ?? (Volumes.HasSeekPenalty(root) == true ? 2 : Math.Clamp(Environment.ProcessorCount, 4, 12));
        run.Push(new Pending(top, root));

        using var reporter = progress is null ? null : new Timer(_ => progress.Report(run.Progress), null, 100, 100);
        var threads = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(run.Work, cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try
        {
            // Wait for every worker even when cancelled: they stop at the next folder.
            Task.WaitAll(threads, CancellationToken.None);
        }
        catch (AggregateException e) when (e.InnerExceptions.All(i => i is OperationCanceledException))
        {
        }
        cancellation.ThrowIfCancellationRequested();

        top.Aggregate();
        progress?.Report(run.Progress);
        return new SpaceMapResult(top, SpaceScanMethod.Folders, clock.Elapsed, run.Unreadable);
    }

    private readonly record struct Pending(SpaceNode Node, string Path);

    /// <summary>One scan's shared state: folders waiting to be listed, and running totals.</summary>
    private sealed class Run(CancellationToken cancellation) : IDisposable
    {
        private readonly Stack<Pending> _pending = new();
        private readonly SemaphoreSlim _ready = new(0);
        private readonly FileIdSet _seen = new();
        private int _outstanding;
        private long _files;
        private long _folders;
        private long _bytes;
        private int _unreadable;
        private volatile bool _noFileIds;

        public void Dispose() => _ready.Dispose();

        public int Unreadable => _unreadable;
        public SpaceScanProgress Progress => new(Interlocked.Read(ref _files), Interlocked.Read(ref _folders), Interlocked.Read(ref _bytes));

        public void Push(Pending folder)
        {
            Interlocked.Increment(ref _outstanding);
            lock (_pending) _pending.Push(folder);
            _ready.Release();
        }

        public void Work()
        {
            // Placeholders show as what they are only to a thread that asks.
            using var view = CloudFiles.ExposePlaceholders();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                _ready.Wait(cancellation);
                Pending folder;
                lock (_pending)
                {
                    // Woken with nothing to do: every folder is listed.
                    if (!_pending.TryPop(out folder)) break;
                }
                try
                {
                    List(folder, buffer);
                }
                finally
                {
                    // The last folder is listed: wake one worker to stop, and it wakes the next.
                    if (Interlocked.Decrement(ref _outstanding) == 0) _ready.Release();
                }
            }
            // Pass the wake-up on to any worker still waiting.
            _ready.Release();
        }

        private void List(Pending folder, byte[] buffer)
        {
            cancellation.ThrowIfCancellationRequested();
            var folders = new List<SpaceNode>();
            var files = new List<SpaceNode>();
            using (var handle = OpenFolder(folder.Path))
            {
                if (handle.IsInvalid)
                {
                    folder.Node.Flags |= SpaceNodeFlags.Unreadable;
                    Interlocked.Increment(ref _unreadable);
                    return;
                }
                var withIds = !_noFileIds;
                var first = true;
                while (true)
                {
                    var infoClass = withIds ? FileIdExtdDirectoryInfo : FileFullDirectoryInfo;
                    if (!GetFileInformationByHandleEx(handle, infoClass, buffer, buffer.Length))
                    {
                        var error = Marshal.GetLastWin32Error();
                        // FAT and exFAT drives have no file IDs to list, or hard links to find.
                        if (first && withIds && error is ERROR_INVALID_PARAMETER or ERROR_INVALID_LEVEL or ERROR_NOT_SUPPORTED or ERROR_INVALID_FUNCTION)
                        {
                            _noFileIds = true;
                            withIds = false;
                            continue;
                        }
                        if (first && error != ERROR_NO_MORE_FILES)
                        {
                            folder.Node.Flags |= SpaceNodeFlags.Unreadable;
                            Interlocked.Increment(ref _unreadable);
                        }
                        break;
                    }
                    first = false;
                    ReadEntries(buffer, withIds, folder.Path, folders, files);
                }
            }

            Interlocked.Add(ref _files, files.Count);
            Interlocked.Add(ref _folders, 1);
            foreach (var child in folders)
            {
                if (child.Flags.HasFlag(SpaceNodeFlags.CloudOnly)) continue;
                Push(new Pending(child, Path.Join(folder.Path, child.Name)));
            }
            folder.Node.SetChildren(SpaceNode.WithFilesFolded(folders, files));
        }

        private void ReadEntries(byte[] buffer, bool withIds, string folderPath, List<SpaceNode> folders, List<SpaceNode> files)
        {
            var offset = 0;
            while (true)
            {
                var entry = buffer.AsSpan(offset);
                var next = BinaryPrimitives.ReadInt32LittleEndian(entry);
                var lastWrite = BinaryPrimitives.ReadInt64LittleEndian(entry[24..]);
                var length = BinaryPrimitives.ReadInt64LittleEndian(entry[40..]);
                var allocated = BinaryPrimitives.ReadInt64LittleEndian(entry[48..]);
                var attributes = (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(entry[56..]);
                var nameBytes = BinaryPrimitives.ReadInt32LittleEndian(entry[60..]);
                // The full listing has no tag field; it reports a reparse point's tag where extended attributes would go.
                var tag = BinaryPrimitives.ReadUInt32LittleEndian(entry[withIds ? 68.. : 64..]);
                var nameStart = withIds ? 88 : 68;
                var name = MemoryMarshal.Cast<byte, char>(entry.Slice(nameStart, nameBytes)).ToString();
                if (name is not ("." or ".."))
                {
                    var isReparse = (attributes & FileAttributes.ReparsePoint) != 0;
                    var isCloud = isReparse && CloudFiles.IsCloudTag(tag);
                    var ticks = lastWrite > 0 ? DateTime.FromFileTimeUtc(lastWrite).Ticks : 0;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        // Links, junctions and mount points lead somewhere already counted, or elsewhere.
                        if (!isReparse || isCloud)
                        {
                            var node = new SpaceNode(name, SpaceNodeKind.Folder) { LastWriteTicks = ticks };
                            // A cloud folder whose listing hasn't been downloaded has nothing on this PC.
                            if ((attributes & CloudFiles.RecallOnOpen) != 0) node.Flags |= SpaceNodeFlags.CloudOnly;
                            folders.Add(node);
                        }
                    }
                    else
                    {
                        var cloudOnly = (attributes & CloudFiles.NotFullyLocal) != 0;
                        if (!cloudOnly && NeedsOnDiskSize(attributes, tag)) allocated = OnDiskBytes(Path.Join(folderPath, name), allocated);
                        var shared = false;
                        if (withIds && allocated > 0)
                        {
                            var id = BinaryPrimitives.ReadInt64LittleEndian(entry[72..]) ^ (BinaryPrimitives.ReadInt64LittleEndian(entry[80..]) * unchecked((long)0x9E3779B97F4A7C15));
                            // A hard link's other names point at the same bytes; count them once.
                            if (!_seen.Add(id))
                            {
                                allocated = 0;
                                shared = true;
                            }
                        }
                        files.Add(SpaceNode.NewFile(name, allocated, length, ticks, cloudOnly, shared));
                        Interlocked.Add(ref _bytes, allocated);
                    }
                }
                if (next == 0) break;
                offset += next;
            }
        }
    }

    /// <summary>
    /// A folder listing reports a compressed file's full allocation, but Windows' own compression
    /// (CompactOS compresses much of Windows this way) stores far less. Ask for the real figure.
    /// </summary>
    private static bool NeedsOnDiskSize(FileAttributes attributes, uint tag) =>
        (attributes & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0 || tag is IO_REPARSE_TAG_WOF or IO_REPARSE_TAG_DEDUP;

    private static long OnDiskBytes(string path, long fallback)
    {
        var low = GetCompressedFileSizeW(@"\\?\" + path, out var high);
        return low == uint.MaxValue && Marshal.GetLastWin32Error() != 0 ? fallback : ((long)high << 32) | low;
    }

    private static SafeFileHandle OpenFolder(string path) =>
        // Opening the folder itself rather than what it points to keeps a cloud folder from fetching anything.
        CreateFileW(@"\\?\" + path, FILE_LIST_DIRECTORY | SYNCHRONIZE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);

    /// <summary>
    /// File IDs seen so far, spread over many small sets so the folder listers rarely wait on
    /// each other. Only needed during the scan.
    /// </summary>
    private sealed class FileIdSet
    {
        private readonly HashSet<long>[] _shards = Enumerable.Range(0, 64).Select(_ => new HashSet<long>()).ToArray();

        public bool Add(long id)
        {
            var shard = _shards[(int)((ulong)(id * unchecked((long)0x9E3779B97F4A7C15)) >> 58)];
            lock (shard) return shard.Add(id);
        }
    }

    private const int FileFullDirectoryInfo = 14;
    private const int FileIdExtdDirectoryInfo = 19;
    private const int ERROR_INVALID_FUNCTION = 1;
    private const int ERROR_NO_MORE_FILES = 18;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const int ERROR_INVALID_LEVEL = 124;
    private const int ERROR_NOT_SUPPORTED = 50;
    private const uint IO_REPARSE_TAG_DEDUP = 0x80000013;
    private const uint IO_REPARSE_TAG_WOF = 0x80000017;
    private const uint FILE_LIST_DIRECTORY = 0x0001;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint FILE_SHARE_DELETE = 4;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, byte[] buffer, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string path, out uint high);
}
