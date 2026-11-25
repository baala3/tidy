using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Tidy.Core.SpaceMap;
using Tidy.Core.WindowsCleanup;

namespace Tidy.Core.Tests;

[Collection(ElevatedHelperCollection.Name)]
public sealed partial class SpaceMapTests : IDisposable
{
    private readonly FakeProfile _profile = new();
    private readonly Func<string, Task<ElevatedSession.Launched>> _launch = ElevatedSession.Launch;
    private readonly Func<string, IProgress<SpaceScanProgress>, CancellationToken, SpaceMapResult> _mapDrive = ElevatedHelper.MapDrive;

    public void Dispose()
    {
        ElevatedSession.Launch = _launch;
        ElevatedHelper.MapDrive = _mapDrive;
        _profile.Dispose();
    }

    private static SpaceMapResult ScanFolder(string path) =>
        new FolderScanner { Workers = 4 }.Scan(path, null, TestContext.Current.CancellationToken);

    // MARK: Treemap

    [Fact]
    public void TilesFillTheAreaInProportionWithoutOverlapping()
    {
        long[] sizes = [500, 250, 120, 80, 30, 15, 4, 1];
        var bounds = new TileRect(10, 20, 400, 300);

        var tiles = TreemapLayout.Squarify(sizes, bounds);

        var total = sizes.Sum();
        for (var i = 0; i < sizes.Length; i++)
        {
            Assert.Equal(bounds.Area * sizes[i] / total, tiles[i].Area, 3);
            Assert.InRange(tiles[i].X, bounds.X - 1e-9, bounds.X + bounds.Width);
            Assert.InRange(tiles[i].Y, bounds.Y - 1e-9, bounds.Y + bounds.Height);
            Assert.True(tiles[i].X + tiles[i].Width <= bounds.X + bounds.Width + 1e-6);
            Assert.True(tiles[i].Y + tiles[i].Height <= bounds.Y + bounds.Height + 1e-6);
            for (var j = 0; j < i; j++)
            {
                var overlapX = Math.Min(tiles[i].X + tiles[i].Width, tiles[j].X + tiles[j].Width) - Math.Max(tiles[i].X, tiles[j].X);
                var overlapY = Math.Min(tiles[i].Y + tiles[i].Height, tiles[j].Y + tiles[j].Height) - Math.Max(tiles[i].Y, tiles[j].Y);
                Assert.False(overlapX > 1e-6 && overlapY > 1e-6, $"tiles {i} and {j} overlap");
            }
        }
        // The largest tile starts in the top left, and stays close to square.
        Assert.Equal((bounds.X, bounds.Y), (tiles[0].X, tiles[0].Y));
        Assert.InRange(Math.Max(tiles[0].Width / tiles[0].Height, tiles[0].Height / tiles[0].Width), 1, 2);
    }

    [Fact]
    public void EmptyEntriesGetNoTile()
    {
        var tiles = TreemapLayout.Squarify([10, 0, 0], new TileRect(0, 0, 100, 50));

        Assert.Equal(new TileRect(0, 0, 100, 50), tiles[0]);
        Assert.Equal(0, tiles[1].Area);
        Assert.Equal(0, tiles[2].Area);
        Assert.All(TreemapLayout.Squarify([0, 0], new TileRect(0, 0, 100, 50)), t => Assert.Equal(0, t.Area));
    }

    // MARK: Folder scan

    [Fact]
    public void AddsUpFoldersFromTheirFiles()
    {
        _profile.File(@"map\Games\big.pak", 300_000);
        _profile.File(@"map\Games\Saves\one.sav", 5_000);
        _profile.File(@"map\Docs\note.txt", 10);
        Directory.CreateDirectory(_profile.P(@"map\Empty"));

        var map = ScanFolder(_profile.P("map"));

        var root = map.Root;
        Assert.Equal(_profile.P("map"), root.Name);
        Assert.Equal(3, root.FileCount);
        Assert.Equal(4, root.FolderCount);
        Assert.Equal(300_000 + 5_000 + 10, root.LogicalBytes);
        var games = root.Child("Games")!;
        Assert.Equal(_profile.P(@"map\Games"), games.FullPath);
        Assert.Equal(2, games.FileCount);
        Assert.Equal(games.Child("big.pak")!.AllocatedBytes + games.Child("Saves")!.AllocatedBytes, games.AllocatedBytes);
        // Sizes on disk: the big file fills whole clusters.
        Assert.True(games.Child("big.pak")!.AllocatedBytes >= 300_000);
        Assert.Equal(root.Children.Sum(c => c.AllocatedBytes), root.AllocatedBytes);
        Assert.Equal(0, map.UnreadableFolders);
        Assert.Empty(root.Child("Empty")!.Children);
    }

    [Fact]
    public void CountsAHardLinkedFileOnce()
    {
        var original = _profile.File(@"map\a\data.bin", 200_000);
        var link = _profile.P(@"map\b\data.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Assert.True(CreateHardLinkW(link, original, IntPtr.Zero));

        var root = ScanFolder(_profile.P("map")).Root;

        var a = root.Child("a")!.Child("data.bin")!;
        var b = root.Child("b")!.Child("data.bin")!;
        Assert.True(a.AllocatedBytes + b.AllocatedBytes >= 200_000);
        Assert.Equal(0, Math.Min(a.AllocatedBytes, b.AllocatedBytes));
        Assert.True((a.AllocatedBytes == 0 ? a : b).Flags.HasFlag(SpaceNodeFlags.SharedLink));
        // Both names are still files in their folders.
        Assert.Equal(2, root.FileCount);
    }

    [Fact]
    public void DoesNotFollowJunctions()
    {
        _profile.File(@"elsewhere\huge.bin", 500_000);
        _profile.File(@"map\real.txt", 100);
        Junction(_profile.P(@"map\link"), _profile.P("elsewhere"));

        var root = ScanFolder(_profile.P("map")).Root;

        Assert.Null(root.Child("link"));
        Assert.True(root.AllocatedBytes < 500_000);
    }

    [Fact]
    public void ListsTheLargestFilesAndCountsTheRestTogether()
    {
        for (var i = 0; i < SpaceNode.ListedFilesPerFolder + 20; i++) _profile.File($@"map\many\f{i:D3}.txt", 10 + i * 100);

        var many = ScanFolder(_profile.P("map")).Root.Child("many")!;

        Assert.Equal(SpaceNode.ListedFilesPerFolder + 1, many.Children.Count);
        var rest = Assert.Single(many.Children, c => c.Kind == SpaceNodeKind.SmallFiles);
        Assert.Equal(20, rest.FileCount);
        Assert.Equal(SpaceNode.ListedFilesPerFolder + 20, many.FileCount);
        // The ones listed by name are the largest.
        Assert.NotNull(many.Child($"f{SpaceNode.ListedFilesPerFolder + 19:D3}.txt"));
        Assert.Null(many.Child("f000.txt"));
        Assert.Equal(_profile.P(@"map\many"), rest.FullPath);
    }

    [Fact]
    public void AddsTheSpaceNoFolderAccountsFor()
    {
        _profile.File(@"map\a.bin", 8192);
        var map = ScanFolder(_profile.P("map"));
        var found = map.Root.AllocatedBytes;

        SpaceMapResult.AddOtherUsedSpace(map.Root, found + 1_000_000);

        Assert.Equal(found + 1_000_000, map.Root.AllocatedBytes);
        Assert.Equal(1_000_000, Assert.Single(map.Root.Children, c => c.Kind == SpaceNodeKind.OtherUsedSpace).AllocatedBytes);
        Assert.Equal(1, map.Root.FileCount);
    }

    [Fact]
    public void StopsWhenCancelled()
    {
        _profile.File(@"map\a\b\c.txt", 10);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new FolderScanner().Scan(_profile.P("map"), null, cancel.Token));
    }

    // MARK: Format

    [Fact]
    public void ARoundTripKeepsEveryNode()
    {
        for (var i = 0; i < SpaceNode.ListedFilesPerFolder + 3; i++) _profile.File($@"map\many\{i}.txt", 100 + i);
        _profile.File(@"map\deep\er\still\file.bin", 70_000);
        Directory.CreateDirectory(_profile.P(@"map\empty"));
        var map = ScanFolder(_profile.P("map"));
        SpaceMapResult.AddOtherUsedSpace(map.Root, map.Root.AllocatedBytes + 4096);

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true)) SpaceMapFormat.Write(writer, map);
        stream.Position = 0;
        var copy = SpaceMapFormat.Read(new BinaryReader(stream));

        Assert.Equal(map.Method, copy.Method);
        Assert.Equal(map.Elapsed, copy.Elapsed);
        Assert.Equal(Describe(map.Root), Describe(copy.Root));
        Assert.Equal(stream.Length, stream.Position);
    }

    private static string Describe(SpaceNode node)
    {
        var text = new StringBuilder();
        void Walk(SpaceNode n, int depth)
        {
            text.AppendLine($"{new string(' ', depth)}{n.Kind} {n.Name} {n.AllocatedBytes} {n.LogicalBytes} {n.CloudOnlyBytes} {n.FileCount} {n.FolderCount} {n.LastWriteTicks} {n.Flags}");
            foreach (var child in n.Children) Walk(child, depth + 1);
        }
        Walk(node, 0);
        return text.ToString();
    }

    // MARK: File table

    [Fact]
    public void ReadsRunListsWithBackwardJumpsAndHoles()
    {
        var attribute = new byte[0x48 + 16];
        BinaryPrimitives.WriteUInt16LittleEndian(attribute.AsSpan(0x20), 0x48);
        // 16 clusters at 256, 8 clusters 16 back (at 240), a 4-cluster hole, then 2 at 240 + 0x1000.
        byte[] runs = [0x21, 0x10, 0x00, 0x01, 0x11, 0x08, 0xF0, 0x01, 0x04, 0x21, 0x02, 0x00, 0x10, 0x00];
        runs.CopyTo(attribute, 0x48);

        var decoded = FileTable.Runs(attribute);

        Assert.Equal(
        [
            new FileTable.Run(0, 256, 16),
            new FileTable.Run(16, 240, 8),
            new FileTable.Run(24, -1, 4),
            new FileTable.Run(28, 240 + 0x1000, 2),
        ], decoded);
    }

    [Fact]
    public void UndoesSectorChecksAndRejectsTornRecords()
    {
        var record = new RecordBuilder(30).Name("a.txt", 5).Data(12288, 10_000).Build();
        Assert.Equal(0x5A5A, BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(510)));

        var torn = (byte[])record.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(torn.AsSpan(1022), 0x1234);

        Assert.True(FileTable.Fixup(record));
        Assert.Equal(RecordBuilder.SectorEnd, BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(510)));
        Assert.False(FileTable.Fixup(torn));
    }

    [Fact]
    public void BuildsTheTreeFromTheFileTable()
    {
        var table = new FileTable(40, 4096);
        Add(table, 5, new RecordBuilder(5).Folder().Name(".", 5));
        Add(table, 30, new RecordBuilder(30).Folder().Name("Games", 5));
        Add(table, 31, new RecordBuilder(31).Name("big.pak", 30).Data(1 << 20, 1_000_000));
        // Kept inside its record: no space of its own.
        Add(table, 32, new RecordBuilder(32).Name("tiny.txt", 30).ResidentData(300));
        // A long name and its 8.3 short name; only the long one counts.
        Add(table, 33, new RecordBuilder(33).Name("LONGNA~1.TXT", 5, space: 2).Name("Long name.txt", 5, space: 1).Data(8192, 8000));
        // Compressed: its runs leave holes, so it takes less than it holds.
        Add(table, 34, new RecordBuilder(34).Name("packed.log", 5).Data(16384, 60_000));
        // Hard linked into two folders: listed in both, counted once, under its first name.
        Add(table, 35, new RecordBuilder(35).Name("shared.dll", 30).Name("shared.dll", 36).Data(4096, 4000));
        Add(table, 36, new RecordBuilder(36).Folder().Name("Other", 5));
        // Online only: OneDrive's tag, and no clusters on the drive.
        Add(table, 37, new RecordBuilder(37).Reparse(0x9000601A).Name("cloud.mp4", 5).Data(0, 5_000_000));
        // A deleted file, and one whose folder is gone, aren't on the map.
        Add(table, 38, new RecordBuilder(38).Name("deleted.txt", 30).Data(4096, 10).NotInUse());
        Add(table, 39, new RecordBuilder(39).Name("orphan.txt", 20).Data(4096, 10));

        var root = table.Build(@"D:\");
        root.Aggregate();

        Assert.Equal(@"D:\", root.Name);
        var games = root.Child("Games")!;
        Assert.Equal((1 << 20) + 4096, games.AllocatedBytes);
        Assert.Equal(0, games.Child("tiny.txt")!.AllocatedBytes);
        Assert.Equal(300, games.Child("tiny.txt")!.LogicalBytes);
        Assert.Null(games.Child("deleted.txt"));
        Assert.NotNull(root.Child("Long name.txt"));
        Assert.Null(root.Child("LONGNA~1.TXT"));
        Assert.Equal(16384, root.Child("packed.log")!.AllocatedBytes);
        Assert.Equal(4096, games.Child("shared.dll")!.AllocatedBytes);
        var link = root.Child("Other")!.Child("shared.dll")!;
        Assert.Equal(0, link.AllocatedBytes);
        Assert.True(link.Flags.HasFlag(SpaceNodeFlags.SharedLink));
        var cloud = root.Child("cloud.mp4")!;
        Assert.Equal(0, cloud.AllocatedBytes);
        Assert.Equal(5_000_000, cloud.CloudOnlyBytes);
        Assert.Null(root.Child("orphan.txt"));
        Assert.Equal((1 << 20) + 4096 + 8192 + 16384, root.AllocatedBytes);
        Assert.Equal(7, root.FileCount);
        Assert.Equal(2, root.FolderCount);
    }

    [Fact]
    public void CountsOnlyTheClustersAStreamOccupies()
    {
        var table = new FileTable(40, 4096);
        Add(table, 5, new RecordBuilder(5).Folder().Name(".", 5));
        // $BadClus:$Bad says it's as big as the drive, but it's one hole; it isn't marked sparse.
        Add(table, 8, new RecordBuilder(8).Name("$BadClus", 5).Data(0, 0, streamName: "$Bad", statedAllocated: 1L << 40));
        // A folder OneDrive hasn't listed yet.
        Add(table, 30, new RecordBuilder(30).Folder().Reparse(0x9000001A).Name("Shared", 5));
        // A file whose first bit of extended attributes once read as "recall on open" isn't online only.
        Add(table, 31, new RecordBuilder(31).Attributes(0x00040000).Name("local.bin", 5).Data(8192, 8000));

        var root = table.Build(@"D:");
        root.Aggregate();

        Assert.Equal(0, root.Child("$BadClus")!.AllocatedBytes);
        Assert.True(root.Child("Shared")!.Flags.HasFlag(SpaceNodeFlags.CloudOnly));
        Assert.Equal(SpaceNodeFlags.None, root.Child("local.bin")!.Flags);
        Assert.Equal(8192, root.AllocatedBytes);
    }

    [Fact]
    public void AddsAnExtensionRecordToTheFileItExtends()
    {
        var table = new FileTable(40, 4096);
        Add(table, 5, new RecordBuilder(5).Folder().Name(".", 5));
        Add(table, 30, new RecordBuilder(30).Name("fragmented.vhdx", 5).Data(1 << 20, 1 << 20));
        // A named stream kept in a second record, which says which record it belongs to.
        Add(table, 31, new RecordBuilder(31).ExtensionOf(30).Data(65536, 65536, streamName: "Zone"));

        var root = table.Build(@"D:\");
        root.Aggregate();

        Assert.Equal((1 << 20) + 65536, Assert.Single(root.Children).AllocatedBytes);
    }

    private static void Add(FileTable table, long number, RecordBuilder builder)
    {
        var record = builder.Build();
        Assert.True(FileTable.Fixup(record));
        table.Read(record, number);
    }

    /// <summary>Writes a 1 KB NTFS file record, sector checks included, as Windows lays them out.</summary>
    private sealed class RecordBuilder(long number)
    {
        public const ushort SectorEnd = 0xBEEF;
        private readonly List<byte[]> _attributes = [];
        private ushort _flags = 1;
        private long _base;
        private uint _attributesValue = 0x20;

        public RecordBuilder Folder()
        {
            _flags |= 2;
            return this;
        }

        public RecordBuilder NotInUse()
        {
            _flags = (ushort)(_flags & ~1);
            return this;
        }

        public RecordBuilder ExtensionOf(long record)
        {
            _base = record;
            return this;
        }

        public RecordBuilder Attributes(uint value)
        {
            _attributesValue = value;
            return this;
        }

        public RecordBuilder Reparse(uint tag)
        {
            var value = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(value, tag);
            _attributes.Add(Resident(0xC0, value));
            return this;
        }

        public RecordBuilder Name(string name, long parent, byte space = 1)
        {
            var value = new byte[0x42 + name.Length * 2];
            BinaryPrimitives.WriteInt64LittleEndian(value, parent | (1L << 48));
            value[0x40] = (byte)name.Length;
            value[0x41] = space;
            Encoding.Unicode.GetBytes(name).CopyTo(value, 0x42);
            _attributes.Add(Resident(0x30, value));
            return this;
        }

        public RecordBuilder ResidentData(int length)
        {
            _attributes.Add(Resident(0x80, new byte[length]));
            return this;
        }

        /// <summary>A stream with <paramref name="onDisk"/> bytes of clusters on the drive, and a hole for the rest of its length.</summary>
        public RecordBuilder Data(long onDisk, long length, string? streamName = null, long? statedAllocated = null)
        {
            const int cluster = 4096;
            var nameBytes = streamName is null ? [] : Encoding.Unicode.GetBytes(streamName);
            var header = 0x40;
            var runsAt = Align(header + nameBytes.Length);
            var attribute = new byte[Align(runsAt + 13 + 9 + 1)];
            var clusters = onDisk / cluster;
            var total = Math.Max(clusters, (length + cluster - 1) / cluster);
            BinaryPrimitives.WriteUInt32LittleEndian(attribute, 0x80);
            BinaryPrimitives.WriteInt32LittleEndian(attribute.AsSpan(4), attribute.Length);
            attribute[8] = 1;
            attribute[9] = (byte)(streamName?.Length ?? 0);
            BinaryPrimitives.WriteUInt16LittleEndian(attribute.AsSpan(0x0A), (ushort)header);
            BinaryPrimitives.WriteInt64LittleEndian(attribute.AsSpan(0x18), Math.Max(0, total - 1));
            BinaryPrimitives.WriteUInt16LittleEndian(attribute.AsSpan(0x20), (ushort)runsAt);
            BinaryPrimitives.WriteInt64LittleEndian(attribute.AsSpan(0x28), statedAllocated ?? total * cluster);
            BinaryPrimitives.WriteInt64LittleEndian(attribute.AsSpan(0x30), length);
            BinaryPrimitives.WriteInt64LittleEndian(attribute.AsSpan(0x38), length);
            nameBytes.CopyTo(attribute, header);
            var at = runsAt;
            if (clusters > 0)
            {
                // Eight bytes of length, four of offset: the clusters at 0x40.
                attribute[at++] = 0x48;
                BinaryPrimitives.WriteInt64LittleEndian(attribute.AsSpan(at), clusters);
                BinaryPrimitives.WriteInt32LittleEndian(attribute.AsSpan(at + 8), 0x40);
                at += 12;
            }
            var hole = (statedAllocated ?? total * cluster) / cluster - clusters;
            if (hole > 0)
            {
                attribute[at++] = 0x08;
                BinaryPrimitives.WriteInt64LittleEndian(attribute.AsSpan(at), hole);
            }
            _attributes.Add(attribute);
            return this;
        }

        private static byte[] Resident(uint type, byte[] value)
        {
            var attribute = new byte[Align(0x18 + value.Length)];
            BinaryPrimitives.WriteUInt32LittleEndian(attribute, type);
            BinaryPrimitives.WriteInt32LittleEndian(attribute.AsSpan(4), attribute.Length);
            BinaryPrimitives.WriteInt32LittleEndian(attribute.AsSpan(0x10), value.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(attribute.AsSpan(0x14), 0x18);
            value.CopyTo(attribute, 0x18);
            return attribute;
        }

        private static int Align(int n) => (n + 7) & ~7;

        public byte[] Build()
        {
            var info = new byte[0x48];
            BinaryPrimitives.WriteInt64LittleEndian(info.AsSpan(0x08), new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc());
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(0x20), _attributesValue);
            var attributes = _base == 0 ? [Resident(0x10, info), .. _attributes] : _attributes;

            var record = new byte[1024];
            Encoding.ASCII.GetBytes("FILE").CopyTo(record, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 0x30);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), 3);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x14), 0x38);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x16), _flags);
            BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(0x20), _base == 0 ? 0 : _base | (1L << 48));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x2C), (uint)number);
            var at = 0x38;
            foreach (var attribute in attributes)
            {
                attribute.CopyTo(record, at);
                at += attribute.Length;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(at), 0xFFFFFFFF);
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(0x18), at + 8);
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(0x1C), 1024);

            // Each sector's last two bytes go into the update array; the check number takes their place.
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x30), 0x5A5A);
            for (var sector = 1; sector <= 2; sector++)
            {
                var end = sector * 512 - 2;
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(end), SectorEnd);
                record.AsSpan(end, 2).CopyTo(record.AsSpan(0x30 + sector * 2));
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(end), 0x5A5A);
            }
            return record;
        }
    }

    // MARK: Elevated helper

    [Fact]
    public async Task FastScanComesBackFromTheHelper()
    {
        _profile.File(@"map\Games\big.pak", 300_000);
        _profile.File(@"map\note.txt", 10);
        var folder = _profile.P("map");
        string? asked = null;
        ElevatedHelper.MapDrive = (drive, progress, cancel) =>
        {
            asked = drive;
            progress.Report(new SpaceScanProgress(10, 0, 0, 0.5));
            return new FolderScanner().Scan(folder, null, cancel);
        };
        RunHelperInProcess();
        var reports = new List<SpaceScanProgress>();

        var outcome = await ElevatedMap.ScanAsync(folder, new SynchronousProgress(reports.Add), TestContext.Current.CancellationToken);

        Assert.Null(outcome.Problem);
        Assert.Equal(folder[..2] + @"\", asked);
        Assert.Equal(folder, outcome.Map!.Root.Name);
        Assert.Equal(2, outcome.Map.Root.FileCount);
        Assert.Equal(0.5, Assert.Single(reports).Fraction);
    }

    [Fact]
    public async Task TheHelperSaysWhyItCouldNotReadTheDrive()
    {
        ElevatedHelper.MapDrive = (_, _, _) => throw new IOException("Z: isn't an NTFS drive.");
        RunHelperInProcess();

        var outcome = await ElevatedMap.ScanAsync(@"Z:\", null, TestContext.Current.CancellationToken);

        Assert.Null(outcome.Map);
        Assert.Equal("Z: isn't an NTFS drive.", outcome.Problem);
    }

    [Theory]
    [InlineData(@"C:\Users")]
    [InlineData("C")]
    [InlineData("1:")]
    [InlineData(@"\\server\share")]
    public void TheHelperMapsOnlyAWholeDrive(string target)
    {
        var mapped = false;
        ElevatedHelper.MapDrive = (_, _, _) =>
        {
            mapped = true;
            throw new InvalidOperationException();
        };

        Assert.Equal(3, ElevatedHelper.Run(["pipe", Environment.ProcessId.ToString(), ElevatedHelper.Map, target], new NoHandlers()));
        Assert.Equal(3, ElevatedHelper.Run(["pipe", Environment.ProcessId.ToString(), ElevatedHelper.Map, "C:", "D:"], new NoHandlers()));
        Assert.False(mapped);
    }

    private static void RunHelperInProcess() =>
        ElevatedSession.Launch = arguments =>
        {
            var args = Arguments().Matches(arguments).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value).ToList();
            Assert.Equal(ElevatedHelper.Argument, args[0]);
            var exited = Task.Run(() => ElevatedHelper.Run(args.Skip(1).ToList(), new NoHandlers()));
            return Task.FromResult(new ElevatedSession.Launched(null, exited));
        };

    [GeneratedRegex("\"([^\"]*)\"|\\S+")]
    private static partial Regex Arguments();

    private sealed class NoHandlers : ICleanupHandlers
    {
        public long? Measure(string key, string volume) => throw new UnreachableException();

        public string? Purge(string key, string volume, Action<long> freedSoFar, out long freed) => throw new UnreachableException();
    }

    private sealed class SynchronousProgress(Action<SpaceScanProgress> report) : IProgress<SpaceScanProgress>
    {
        public void Report(SpaceScanProgress value) => report(value);
    }

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.True(Directory.Exists(link), "couldn't make a junction");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);
}
