using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tidy.App.Services;
using Tidy.App.ViewModels;
using Tidy.Core.SpaceMap;

namespace Tidy.App.Views;

/// <summary>
/// A squarified treemap of one folder: every entry is a tile with an area in proportion to its
/// size on disk. Folders large enough show what's inside them one level down. Entries another
/// page of Tidy knows take that page's color from the Overview.
/// </summary>
public sealed class SpaceTreemap : Grid
{
    private const double Gap = 2;
    private const double HeaderHeight = 22;
    private const double MinTile = 3;

    private readonly Canvas _canvas = new();
    private readonly Dictionary<SpaceNode, Border> _tiles = [];
    private Border? _selectedTile;

    public SpaceTreemap()
    {
        Children.Add(_canvas);
        SizeChanged += (_, _) => Render();
        ActualThemeChanged += (_, _) => Render();
        // Tiles are drawn to fit; nothing spills outside the map.
        SizeChanged += (_, e) => _canvas.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
    }

    public SpaceMapViewModel? Vm { get; set; }

    /// <summary>A tile was clicked: select it.</summary>
    public event Action<SpaceNode>? NodeClicked;
    /// <summary>A folder's tile was double-clicked: open it.</summary>
    public event Action<SpaceNode>? NodeOpened;
    /// <summary>A tile was right-clicked: show its menu at the point given.</summary>
    public event Action<SpaceNode, UIElement, Windows.Foundation.Point>? NodeMenu;

    public void Render()
    {
        _canvas.Children.Clear();
        _tiles.Clear();
        _selectedTile = null;
        if (Vm?.Current is not { } folder || ActualWidth < 8 || ActualHeight < 8) return;
        Layout(folder, new TileRect(0, 0, ActualWidth, ActualHeight), nested: false);
        ShowSelection(Vm.Selected);
    }

    /// <summary>Moves the selection outline without drawing everything again.</summary>
    public void ShowSelection(SpaceNode? node)
    {
        if (_selectedTile is not null) _selectedTile.BorderBrush = null;
        _selectedTile = null;
        // A selected entry too deep to have its own tile outlines the tile that holds it.
        for (var n = node; n is not null; n = n.Parent)
        {
            if (_tiles.TryGetValue(n, out var tile))
            {
                tile.BorderBrush = Brush("TextPrimaryBrush");
                _selectedTile = tile;
                break;
            }
        }
    }

    private void Layout(SpaceNode folder, TileRect bounds, bool nested)
    {
        var entries = Vm!.Sorted(folder.Children).Where(c => c.AllocatedBytes > 0).OrderByDescending(c => c.AllocatedBytes).ToList();
        var rects = TreemapLayout.Squarify(entries.Select(e => e.AllocatedBytes).ToList(), bounds);
        for (var i = 0; i < entries.Count; i++)
        {
            var r = rects[i];
            var inner = new TileRect(r.X + Gap / 2, r.Y + Gap / 2, r.Width - Gap, r.Height - Gap);
            if (inner.Width < MinTile || inner.Height < MinTile) continue;
            AddTile(entries[i], inner, nested);
        }
    }

    private void AddTile(SpaceNode node, TileRect rect, bool nested)
    {
        var link = Vm!.LinkOf(node);
        var known = link is not null;
        // Only top-level folders show their contents, and only when there's room for a header and a few tiles.
        var opensUp = !nested && node.IsFolder && node.HasChildren && !known && rect.Width >= 90 && rect.Height >= 64;

        var tile = new Border
        {
            Width = rect.Width,
            Height = rect.Height,
            CornerRadius = new CornerRadius(nested ? 3 : 5),
            BorderThickness = new Thickness(2),
            Background = known ? Brush(link!.Brush) : Brush(Fill(node, nested, opensUp)),
            IsHitTestVisible = true,
        };
        Canvas.SetLeft(tile, rect.X);
        Canvas.SetTop(tile, rect.Y);
        ToolTipService.SetToolTip(tile, Tooltip(node, link));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, $"{SpaceRowViewModel.DisplayName(node)}, {Format.Bytes(node.AllocatedBytes)}");

        var text = Label(node, rect, known, opensUp);
        if (text is not null) tile.Child = text;
        tile.PointerEntered += (_, _) =>
        {
            if (tile != _selectedTile) tile.BorderBrush = Brush("TextTertiaryBrush");
        };
        tile.PointerExited += (_, _) =>
        {
            if (tile != _selectedTile) tile.BorderBrush = null;
        };
        tile.Tapped += (_, e) =>
        {
            e.Handled = true;
            NodeClicked?.Invoke(node);
        };
        tile.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            if (node.IsFolder) NodeOpened?.Invoke(node);
        };
        tile.RightTapped += (_, e) =>
        {
            e.Handled = true;
            NodeMenu?.Invoke(node, tile, e.GetPosition(tile));
        };
        _canvas.Children.Add(tile);
        _tiles[node] = tile;

        if (opensUp) Layout(node, new TileRect(rect.X + 3, rect.Y + HeaderHeight, rect.Width - 6, rect.Height - HeaderHeight - 3), nested: true);
    }

    private static string Fill(SpaceNode node, bool nested, bool opensUp) => node.Kind switch
    {
        SpaceNodeKind.Folder => opensUp ? "SpaceMapGroupBrush" : nested ? "SpaceMapNestedFolderBrush" : "SpaceMapFolderBrush",
        SpaceNodeKind.File or SpaceNodeKind.SmallFiles => "SpaceMapFileBrush",
        SpaceNodeKind.OtherUsedSpace => "SpaceMapOtherBrush",
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };

    /// <summary>Name and size where they fit; just the name in a folder's header strip.</summary>
    private FrameworkElement? Label(SpaceNode node, TileRect rect, bool known, bool header)
    {
        if (rect.Width < 46 || rect.Height < 20) return null;
        var foreground = known ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush("TextPrimaryBrush");
        var secondary = known ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)) : Brush("TextSecondaryBrush");
        var name = new TextBlock
        {
            Text = SpaceRowViewModel.DisplayName(node),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = foreground,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        var size = new TextBlock { Text = Format.Bytes(node.AllocatedBytes), FontSize = 12, Foreground = secondary, TextWrapping = TextWrapping.NoWrap };
        if (header)
        {
            var strip = new Grid { Margin = new Thickness(6, 2, 6, 0), VerticalAlignment = VerticalAlignment.Top, ColumnSpacing = 6, Height = HeaderHeight - 4 };
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            strip.Children.Add(name);
            Grid.SetColumn(size, 1);
            strip.Children.Add(size);
            return strip;
        }
        var panel = new StackPanel { Margin = new Thickness(6, 4, 6, 4), Spacing = 0 };
        panel.Children.Add(name);
        if (rect.Height >= 38) panel.Children.Add(size);
        return panel;
    }

    private static string Tooltip(SpaceNode node, SpaceLink? link)
    {
        var share = node.Parent is { AllocatedBytes: > 0 } parent ? $" · {Format.Percent((double)node.AllocatedBytes / parent.AllocatedBytes)} of {SpaceRowViewModel.DisplayName(parent)}" : "";
        var lines = new List<string> { SpaceRowViewModel.DisplayName(node), Format.Bytes(node.AllocatedBytes) + share };
        lines.Add(node.Kind == SpaceNodeKind.OtherUsedSpace ? SpaceRowViewModel.OtherUsedSpaceExplanation : node.FullPath);
        if (link is not null) lines.Add(link.Tag == SpaceMapLinks.RecycleBinTag ? "Empty it from the Recycle Bin." : $"Tidy's {link.Label} page can clean this.");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>A brush for whichever theme the map is showing right now.</summary>
    private Brush Brush(string key)
    {
        var theme = ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        return (Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[theme])[key];
    }
}
