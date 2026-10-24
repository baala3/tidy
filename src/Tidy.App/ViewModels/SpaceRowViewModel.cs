using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Tidy.App.Services;
using Tidy.Core.Models;
using Tidy.Core.SpaceMap;

namespace Tidy.App.ViewModels;

/// <summary>One line of the Space Map's folder tree, indented by how deep it sits on the drive; also what the details below the treemap show.</summary>
public sealed partial class SpaceRowViewModel(SpaceNode node, int depth, SpaceLink? link, string? rootName = null) : ObservableObject
{
    public SpaceNode Node { get; } = node;
    public int Depth { get; } = depth;
    public SpaceLink? Link { get; } = link;

    [ObservableProperty] public partial bool IsExpanded { get; set; }

    public string Name => NameOf(Node);
    public bool CanExpand => Node.IsFolder && Node.HasChildren;
    public Visibility ChevronVisibility => CanExpand ? Visibility.Visible : Visibility.Collapsed;
    public string Chevron => IsExpanded ? "" : "";
    public string ExpandLabel => IsExpanded ? $"Collapse {Name}" : $"Expand {Name}";
    public Thickness Indent => new(Depth * 16, 0, 0, 0);
    public string Glyph => GlyphFor(Node);
    public bool HasLink => Link is not null;
    public string LinkActionText => Link?.Tag == SpaceMapLinks.RecycleBinTag ? "Open the Recycle Bin" : $"Open {Link?.Label}";
    public bool HasPath => Node.Kind != SpaceNodeKind.OtherUsedSpace;

    public string SizeText => Node.Flags.HasFlag(SpaceNodeFlags.Unreadable) ? "" : Format.Bytes(Node.AllocatedBytes);
    /// <summary>Where it is, or what it is when it isn't anywhere.</summary>
    public string Location => Node.Kind == SpaceNodeKind.OtherUsedSpace ? OtherUsedSpaceExplanation : Node.FullPath;

    /// <summary>"12,345 files · 38% of Users · changed 3 days ago", and why its size is what it is.</summary>
    public string Facts
    {
        get
        {
            var facts = new List<string>();
            if (Node.Kind is SpaceNodeKind.Folder or SpaceNodeKind.SmallFiles) facts.Add(Format.Count((int)Math.Min(int.MaxValue, Node.FileCount), "file", "files"));
            if (Node.Parent is { AllocatedBytes: > 0 } parent) facts.Add($"{Format.Percent((double)Node.AllocatedBytes / parent.AllocatedBytes)} of {NameOf(parent)}");
            if (Node.LastWriteUtc is { } t && Node.Kind != SpaceNodeKind.OtherUsedSpace) facts.Add("changed " + Format.Age(t, DateTime.UtcNow));
            if (Note is { Length: > 0 } note) facts.Add(note);
            return string.Join(" · ", facts);
        }
    }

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

    /// <summary>The scanned drive goes by its label, "OS (C:)", when the map knows it.</summary>
    private string NameOf(SpaceNode node) => node.Parent is null && rootName is not null ? rootName : DisplayName(node);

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
