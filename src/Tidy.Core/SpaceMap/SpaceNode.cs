namespace Tidy.Core.SpaceMap;

public enum SpaceNodeKind : byte
{
    Folder,
    File,
    /// <summary>The files of one folder too small to list one by one, counted together.</summary>
    SmallFiles,
    /// <summary>Space the drive reports as used that no folder Tidy could read accounts for.</summary>
    OtherUsedSpace,
}

[Flags]
public enum SpaceNodeFlags : byte
{
    None = 0,
    /// <summary>A folder Tidy wasn't allowed to list, so its size is unknown.</summary>
    Unreadable = 1,
    /// <summary>Some or all of the contents are in the cloud only, taking no space here.</summary>
    CloudOnly = 2,
    /// <summary>Another name (hard link) of a file already counted elsewhere.</summary>
    SharedLink = 4,
}

/// <summary>
/// One folder or file on a space map. Sizes are what it takes on disk, not its length, so a
/// file whose contents are in OneDrive only counts as nothing. A folder's numbers add up
/// everything below it once <see cref="Aggregate"/> has run.
/// </summary>
public sealed class SpaceNode
{
    private static readonly SpaceNode[] NoChildren = [];

    public SpaceNode(string name, SpaceNodeKind kind)
    {
        Name = name;
        Kind = kind;
    }

    /// <summary>The entry's own name; the root holds the whole path it was scanned from.</summary>
    public string Name { get; }
    public SpaceNodeKind Kind { get; }
    public SpaceNodeFlags Flags { get; set; }
    public SpaceNode? Parent { get; private set; }
    public IReadOnlyList<SpaceNode> Children { get; private set; } = NoChildren;

    /// <summary>Bytes on disk.</summary>
    public long AllocatedBytes { get; set; }
    /// <summary>Bytes of content, wherever it is.</summary>
    public long LogicalBytes { get; set; }
    /// <summary>Content that is in the cloud only.</summary>
    public long CloudOnlyBytes { get; set; }
    /// <summary>Files at or below this node. A small-files node holds how many it stands for.</summary>
    public long FileCount { get; set; }
    public long FolderCount { get; set; }
    public long LastWriteTicks { get; set; }

    public bool IsFolder => Kind == SpaceNodeKind.Folder;
    public bool HasChildren => Children.Count > 0;
    public DateTime? LastWriteUtc => LastWriteTicks > 0 ? new DateTime(LastWriteTicks, DateTimeKind.Utc) : null;

    /// <summary>The path on disk; small-files and other-space nodes give their folder's.</summary>
    public string FullPath
    {
        get
        {
            if (Parent is null) return Name;
            if (Kind is SpaceNodeKind.SmallFiles or SpaceNodeKind.OtherUsedSpace) return Parent.FullPath;
            var parts = new Stack<string>();
            var node = this;
            while (node.Parent is not null)
            {
                parts.Push(node.Name);
                node = node.Parent;
            }
            return Path.Join([node.Name, .. parts]);
        }
    }

    /// <summary>The nodes from the root down to this one.</summary>
    public IReadOnlyList<SpaceNode> Ancestry()
    {
        var chain = new List<SpaceNode>();
        for (var node = this; node is not null; node = node.Parent) chain.Add(node);
        chain.Reverse();
        return chain;
    }

    public bool IsSameOrUnder(SpaceNode ancestor)
    {
        for (var node = this; node is not null; node = node.Parent)
        {
            if (node == ancestor) return true;
        }
        return false;
    }

    /// <summary>The child with this name, compared as Windows compares names.</summary>
    public SpaceNode? Child(string name) =>
        Children.FirstOrDefault(c => c.Kind is SpaceNodeKind.Folder or SpaceNodeKind.File && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    public void SetChildren(IReadOnlyList<SpaceNode> children)
    {
        foreach (var child in children) child.Parent = this;
        Children = children.Count == 0 ? NoChildren : children;
    }

    /// <summary>Adds up every folder's numbers from its children, without recursion so deep trees can't overflow the stack.</summary>
    public void Aggregate()
    {
        var order = new List<SpaceNode>();
        var pending = new Stack<SpaceNode>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            order.Add(node);
            foreach (var child in node.Children)
            {
                if (child.IsFolder) pending.Push(child);
            }
        }
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var folder = order[i];
            long allocated = 0, logical = 0, cloud = 0, files = 0, folders = 0, newest = folder.LastWriteTicks;
            foreach (var child in folder.Children)
            {
                allocated += child.AllocatedBytes;
                logical += child.LogicalBytes;
                cloud += child.CloudOnlyBytes;
                files += child.Kind == SpaceNodeKind.OtherUsedSpace ? 0 : child.FileCount;
                folders += child.IsFolder ? child.FolderCount + 1 : 0;
                newest = Math.Max(newest, child.LastWriteTicks);
            }
            folder.AllocatedBytes = allocated;
            folder.LogicalBytes = logical;
            folder.CloudOnlyBytes = cloud;
            folder.FileCount = files;
            folder.FolderCount = folders;
            folder.LastWriteTicks = newest;
        }
    }

    /// <summary>A file, as both scanners record one.</summary>
    public static SpaceNode NewFile(string name, long allocated, long logical, long lastWriteTicks, bool cloudOnly, bool sharedLink)
    {
        var flags = (cloudOnly ? SpaceNodeFlags.CloudOnly : 0) | (sharedLink ? SpaceNodeFlags.SharedLink : 0);
        return new SpaceNode(name, SpaceNodeKind.File)
        {
            AllocatedBytes = allocated,
            LogicalBytes = logical,
            CloudOnlyBytes = cloudOnly ? Math.Max(0, logical - allocated) : 0,
            FileCount = 1,
            LastWriteTicks = lastWriteTicks,
            Flags = flags,
        };
    }

    /// <summary>
    /// A folder's children: its subfolders, its largest files one by one, and the rest of its
    /// files counted together, so a folder of a hundred thousand tiny files stays one row.
    /// </summary>
    public static List<SpaceNode> WithFilesFolded(List<SpaceNode> folders, List<SpaceNode> files, int keep = ListedFilesPerFolder)
    {
        var children = folders;
        if (files.Count <= keep)
        {
            children.AddRange(files);
            return children;
        }
        files.Sort(static (a, b) => b.AllocatedBytes != a.AllocatedBytes ? b.AllocatedBytes.CompareTo(a.AllocatedBytes) : b.LogicalBytes.CompareTo(a.LogicalBytes));
        var rest = new SpaceNode("", SpaceNodeKind.SmallFiles);
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (i < keep)
            {
                children.Add(file);
                continue;
            }
            rest.AllocatedBytes += file.AllocatedBytes;
            rest.LogicalBytes += file.LogicalBytes;
            rest.CloudOnlyBytes += file.CloudOnlyBytes;
            rest.FileCount++;
            rest.LastWriteTicks = Math.Max(rest.LastWriteTicks, file.LastWriteTicks);
        }
        if (rest.CloudOnlyBytes > 0) rest.Flags |= SpaceNodeFlags.CloudOnly;
        children.Add(rest);
        return children;
    }

    /// <summary>How many of a folder's files are listed by name; the rest are counted together.</summary>
    public const int ListedFilesPerFolder = 100;
}

public enum SpaceScanMethod : byte
{
    /// <summary>Lists every folder, as File Explorer would. Needs no special rights.</summary>
    Folders,
    /// <summary>Reads the NTFS file table directly, with administrator rights.</summary>
    FileTable,
}

/// <summary>A finished scan of a drive or folder.</summary>
public sealed record SpaceMapResult(SpaceNode Root, SpaceScanMethod Method, TimeSpan Elapsed, int UnreadableFolders)
{
    /// <summary>
    /// For a whole drive, adds what the drive reports as used beyond what the scan found, so
    /// the map adds up to the drive. That is the file system's own records and anything in
    /// folders Tidy couldn't read.
    /// </summary>
    public static void AddOtherUsedSpace(SpaceNode root, long driveUsedBytes)
    {
        var missing = driveUsedBytes - root.AllocatedBytes;
        if (missing <= 0) return;
        root.SetChildren([.. root.Children, new SpaceNode("", SpaceNodeKind.OtherUsedSpace) { AllocatedBytes = missing }]);
        root.AllocatedBytes += missing;
    }
}

/// <summary>How far a scan got. A file table scan knows its <see cref="Fraction"/>; a folder scan can't.</summary>
public readonly record struct SpaceScanProgress(long Files, long Folders, long AllocatedBytes, double? Fraction = null);
