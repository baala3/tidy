namespace Tidy.Core.SpaceMap;

/// <summary>
/// A space map as bytes, so the elevated helper can hand one to the app. Nodes are written
/// root first, each folder followed by its children; folder totals are worked out again on
/// reading rather than trusted.
/// </summary>
public static class SpaceMapFormat
{
    private const int Magic = 0x314D5354; // "TSM1"

    public static void Write(BinaryWriter writer, SpaceMapResult map)
    {
        writer.Write(Magic);
        writer.Write((byte)map.Method);
        writer.Write(map.Elapsed.Ticks);
        writer.Write(map.UnreadableFolders);
        var pending = new Stack<SpaceNode>();
        pending.Push(map.Root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            writer.Write((byte)node.Kind);
            writer.Write((byte)node.Flags);
            writer.Write(node.LastWriteTicks);
            switch (node.Kind)
            {
                case SpaceNodeKind.Folder:
                    writer.Write(node.Name);
                    writer.Write(node.Children.Count);
                    // Pushed in reverse so they come off the stack, and out to the reader, in order.
                    for (var i = node.Children.Count - 1; i >= 0; i--) pending.Push(node.Children[i]);
                    break;
                case SpaceNodeKind.File:
                case SpaceNodeKind.SmallFiles:
                case SpaceNodeKind.OtherUsedSpace:
                    writer.Write(node.Name);
                    writer.Write(node.AllocatedBytes);
                    writer.Write(node.LogicalBytes);
                    writer.Write(node.CloudOnlyBytes);
                    writer.Write(node.FileCount);
                    break;
            }
        }
    }

    public static SpaceMapResult Read(BinaryReader reader)
    {
        if (reader.ReadInt32() != Magic) throw new InvalidDataException("Not a space map.");
        var method = (SpaceScanMethod)reader.ReadByte();
        var elapsed = TimeSpan.FromTicks(reader.ReadInt64());
        var unreadable = reader.ReadInt32();

        // Each open folder, with how many children it still expects and those read so far.
        var open = new Stack<(SpaceNode Folder, int Expected, List<SpaceNode> Children)>();
        SpaceNode? root = null;
        while (root is null || open.Count > 0)
        {
            var node = ReadNode(reader, out var childCount);
            if (root is null) root = node;
            else open.Peek().Children.Add(node);
            if (node.IsFolder) open.Push((node, childCount, new List<SpaceNode>(Math.Min(childCount, 4096))));
            // Close every folder that now has all its children.
            while (open.Count > 0 && open.Peek().Children.Count == open.Peek().Expected)
            {
                var (folder, _, children) = open.Pop();
                folder.SetChildren(children);
            }
        }
        if (!root.IsFolder) throw new InvalidDataException("A space map starts with a folder.");
        root.Aggregate();
        return new SpaceMapResult(root, method, elapsed, unreadable);
    }

    private static SpaceNode ReadNode(BinaryReader reader, out int childCount)
    {
        var kind = (SpaceNodeKind)reader.ReadByte();
        var flags = (SpaceNodeFlags)reader.ReadByte();
        var written = reader.ReadInt64();
        childCount = 0;
        switch (kind)
        {
            case SpaceNodeKind.Folder:
                var folder = new SpaceNode(reader.ReadString(), kind) { Flags = flags, LastWriteTicks = written };
                childCount = reader.ReadInt32();
                if (childCount < 0) throw new InvalidDataException("A folder can't have fewer than no children.");
                return folder;
            case SpaceNodeKind.File:
            case SpaceNodeKind.SmallFiles:
            case SpaceNodeKind.OtherUsedSpace:
                return new SpaceNode(reader.ReadString(), kind)
                {
                    Flags = flags,
                    LastWriteTicks = written,
                    AllocatedBytes = reader.ReadInt64(),
                    LogicalBytes = reader.ReadInt64(),
                    CloudOnlyBytes = reader.ReadInt64(),
                    FileCount = reader.ReadInt64(),
                };
            default:
                throw new InvalidDataException($"Unknown kind of space map entry {(byte)kind}.");
        }
    }
}
