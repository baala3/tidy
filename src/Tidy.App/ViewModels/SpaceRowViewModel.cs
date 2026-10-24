using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Tidy.App.Services;
using Tidy.Core.Models;
using Tidy.Core.SpaceMap;

namespace Tidy.App.ViewModels;

/// <summary>One line of the Space Map's folder tree: an entry, indented by how deep it sits below the folder shown.</summary>
public sealed partial class SpaceRowViewModel(SpaceNode node, int depth, SpaceLink? link) : ObservableObject
{
    public const double BarWidth = 56;

    public SpaceNode Node { get; } = node;
    public int Depth { get; } = depth;
    public SpaceLink? Link { get; } = link;

    [ObservableProperty] public partial bool IsExpanded { get; set; }

    public string Name => DisplayName(Node);
    public bool CanExpand => Node.IsFolder && Node.HasChildren;
    public Visibility ChevronVisibility => CanExpand ? Visibility.Visible : Visibility.Collapsed;
    public string Chevron => IsExpanded ? "" : "";
    public string ExpandLabel => IsExpanded ? $"Collapse {Name}" : $"Expand {Name}";
    public Thickness Indent => new(Depth * 20, 0, 0, 0);
    public string Glyph => GlyphFor(Node);
    public bool HasLink => Link is not null;
    public string LinkText => Link?.Label ?? "";
    public string LinkTooltip => Link?.Tag == SpaceMapLinks.RecycleBinTag ? "Open the Recycle Bin" : $"Open {Link?.Label} in Tidy";

    public string SizeText => Node.Flags.HasFlag(SpaceNodeFlags.Unreadable) ? "" : Format.Bytes(Node.AllocatedBytes);
    public string FilesText => Node.Kind switch
    {
        SpaceNodeKind.Folder or SpaceNodeKind.SmallFiles => Node.FileCount.ToString("N0", System.Globalization.CultureInfo.CurrentCulture),
        SpaceNodeKind.File or SpaceNodeKind.OtherUsedSpace => "",
        _ => throw new ArgumentOutOfRangeException(nameof(Node)),
    };
    public string ModifiedText => Node.LastWriteUtc is { } t && Node.Kind != SpaceNodeKind.OtherUsedSpace ? Format.Age(t, DateTime.UtcNow) : "";

    /// <summary>Its share of the folder it sits in.</summary>
    public double Share => Node.Parent is { AllocatedBytes: > 0 } parent ? (double)Node.AllocatedBytes / parent.AllocatedBytes : 0;
    public double ShareWidth => Math.Max(Share > 0 ? 2 : 0, Share * BarWidth);
    public string ShareText => Node.Parent is null ? "" : Format.Percent(Share);

    /// <summary>A short note after the name for entries whose size needs explaining.</summary>
    public string Note
    {
        get
        {
            if (Node.Flags.HasFlag(SpaceNodeFlags.Unreadable)) return "Couldn't open";
            if (Node.Flags.HasFlag(SpaceNodeFlags.SharedLink)) return "Counted under its other name";
            if (Node.Kind == SpaceNodeKind.Folder && Node.Flags.HasFlag(SpaceNodeFlags.CloudOnly) && !Node.HasChildren) return "Online only";
            if (Node.CloudOnlyBytes > 0) return Node.AllocatedBytes == 0 ? "Online only" : $"{Format.Bytes(Node.CloudOnlyBytes)} online only";
            return "";
        }
    }

    public string Tooltip => Node.Kind switch
    {
        SpaceNodeKind.OtherUsedSpace => OtherUsedSpaceExplanation,
        SpaceNodeKind.SmallFiles => $"{Name} in {Node.FullPath}, too small to list one by one",
        SpaceNodeKind.Folder or SpaceNodeKind.File => Node.FullPath,
        _ => throw new ArgumentOutOfRangeException(nameof(Node)),
    };

    public const string OtherUsedSpaceExplanation =
        "Space the drive reports as used that isn't in any folder Tidy could read: the file system's own records, and folders it wasn't allowed to open.";

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(Chevron));
        OnPropertyChanged(nameof(ExpandLabel));
    }

    public static string DisplayName(SpaceNode node) => node.Kind switch
    {
        SpaceNodeKind.Folder or SpaceNodeKind.File => node.Name,
        SpaceNodeKind.SmallFiles => Format.Count((int)Math.Min(int.MaxValue, node.FileCount), "smaller file", "smaller files"),
        SpaceNodeKind.OtherUsedSpace => "Other used space",
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };

    public static string GlyphFor(SpaceNode node) => node.Kind switch
    {
        SpaceNodeKind.Folder => node.Flags.HasFlag(SpaceNodeFlags.Unreadable) ? "" : node.Flags.HasFlag(SpaceNodeFlags.CloudOnly) ? Glyphs.OneDrive : Glyphs.Folder,
        SpaceNodeKind.File => Glyphs.ForFile(LargeFile.KindFor(node.Name)),
        SpaceNodeKind.SmallFiles => "",
        SpaceNodeKind.OtherUsedSpace => "",
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };
}
