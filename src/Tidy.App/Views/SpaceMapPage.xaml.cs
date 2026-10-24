using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tidy.App.Services;
using Tidy.App.ViewModels;
using Tidy.Core.SpaceMap;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Tidy.App.Views;

public sealed partial class SpaceMapPage : Page
{
    private const string ChooseFolder = "Choose a folder…";

    public SpaceMapViewModel Vm { get; } = App.SpaceMap;

    private bool _syncing;

    public SpaceMapPage()
    {
        InitializeComponent();
        Treemap.Vm = Vm;
        Treemap.NodeClicked += node => Vm.Select(node);
        Treemap.NodeOpened += node => Vm.Open(node);
        Treemap.NodeMenu += (node, target, point) => MenuFor(node).ShowAt(target, point);
        Loaded += (_, _) =>
        {
            Vm.PropertyChanged += OnVmChanged;
            Vm.Rows.CollectionChanged += OnRowsChanged;
            Vm.RefreshTargets();
            FillTargets();
            Treemap.Render();
            RenderLegend();
            SyncSelection();
            Vm.StartAutomatically();
        };
        Unloaded += (_, _) =>
        {
            Vm.PropertyChanged -= OnVmChanged;
            Vm.Rows.CollectionChanged -= OnRowsChanged;
        };
        ActualThemeChanged += (_, _) => RenderLegend();
    }

    // x:Bind function bindings.
    public bool Not(bool value) => !value;

    public Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public bool HasTarget(SpaceTarget? target) => target is not null;

    public Visibility IsZero(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The arrow next to the column the tree is sorted by; none on the others.</summary>
    public string SortGlyph(SpaceSort sort, bool descending, int column) => (int)sort != column ? "" : descending ? "" : "";

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SpaceMapViewModel.Current):
            case nameof(SpaceMapViewModel.Links):
                Treemap.Render();
                RenderLegend();
                break;
            case nameof(SpaceMapViewModel.Selected):
                Treemap.ShowSelection(Vm.Selected);
                SyncSelection();
                break;
            case nameof(SpaceMapViewModel.Target):
                FillTargets();
                break;
            default:
                break;
        }
    }

    /// <summary>A rebuilt tree has new rows; keep the selected entry's row selected.</summary>
    private void OnRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) SyncSelection();
    }

    // MARK: Target

    private void FillTargets()
    {
        _syncing = true;
        TargetBox.ItemsSource = Vm.Targets.Cast<object>().Append(ChooseFolder).ToList();
        TargetBox.SelectedItem = Vm.Target;
        _syncing = false;
    }

    private async void OnTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (TargetBox.SelectedItem is SpaceTarget target)
        {
            if (target == Vm.Target) return;
            Vm.Target = target;
            if (!Vm.WillAskForPermission) await Vm.ScanAsync();
            return;
        }
        if (TargetBox.SelectedItem is string)
        {
            var folder = await PickFolderAsync();
            if (folder is null)
            {
                FillTargets();
                return;
            }
            var usable = Vm.UseFolder(folder);
            FillTargets();
            if (usable) await Vm.ScanAsync();
        }
    }

    private static async Task<string?> PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.State.OwnerWindow);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    // MARK: Scanning

    private async void OnScan(object sender, RoutedEventArgs e)
    {
        if (Vm.IsScanning) Vm.Stop();
        else await Vm.ScanAsync();
    }

    private async void OnFastScanFromNote(object sender, RoutedEventArgs e)
    {
        Vm.FastScan = true;
        await Vm.ScanAsync();
    }

    // MARK: Navigation

    private void OnUp(object sender, RoutedEventArgs e) => Vm.GoUp();

    private void OnUpAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (Vm.CanGoUp) Vm.GoUp();
    }

    private void OnCrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is SpaceCrumb crumb && crumb.Node != Vm.Current)
        {
            var from = Vm.Current;
            Vm.Open(crumb.Node);
            if (from is not null) Vm.Select(from.Ancestry().FirstOrDefault(n => n.Parent == crumb.Node));
        }
    }

    // MARK: Tree

    private void OnSortName(object sender, RoutedEventArgs e) => Vm.SortBy(SpaceSort.Name);
    private void OnSortSize(object sender, RoutedEventArgs e) => Vm.SortBy(SpaceSort.Size);
    private void OnSortFiles(object sender, RoutedEventArgs e) => Vm.SortBy(SpaceSort.Files);
    private void OnSortModified(object sender, RoutedEventArgs e) => Vm.SortBy(SpaceSort.Modified);

    private void OnRowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (Tree.SelectedItem is SpaceRowViewModel row) Vm.Select(row.Node);
    }

    /// <summary>Selects and shows the row of whatever the treemap selected.</summary>
    private void SyncSelection()
    {
        var row = Vm.Selected is { } node ? Vm.Rows.FirstOrDefault(r => r.Node == node) : null;
        _syncing = true;
        Tree.SelectedItem = row;
        _syncing = false;
        if (row is not null) Tree.ScrollIntoView(row);
    }

    private void OnChevron(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SpaceRowViewModel row }) Vm.Toggle(row);
    }

    private void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SpaceRowViewModel { Node.IsFolder: true } row }) Vm.Open(row.Node);
    }

    private void OnTreeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Tree.SelectedItem is not SpaceRowViewModel row) return;
        switch (e.Key)
        {
            case VirtualKey.Right when row.CanExpand:
                Vm.SetExpanded(row, true);
                e.Handled = true;
                break;
            case VirtualKey.Left when row.IsExpanded:
                Vm.SetExpanded(row, false);
                e.Handled = true;
                break;
            case VirtualKey.Left when row.Node.Parent is { } parent && parent != Vm.Current:
                Vm.Select(parent);
                e.Handled = true;
                break;
            case VirtualKey.Enter when row.Node.IsFolder:
                Vm.Open(row.Node);
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    private void OnLink(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SpaceRowViewModel { Link: { } link } }) SpaceMapViewModel.Follow(link);
    }

    private void OnRowContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: SpaceRowViewModel row }) return;
        args.Handled = true;
        var menu = MenuFor(row.Node);
        if (args.TryGetPosition(sender, out var point)) menu.ShowAt(sender, point);
        else menu.ShowAt((FrameworkElement)sender);
    }

    /// <summary>What can be done with an entry: look at it, never remove it here.</summary>
    private MenuFlyout MenuFor(SpaceNode node)
    {
        var menu = new MenuFlyout();
        if (node.IsFolder && node.HasChildren && node != Vm.Current) menu.Items.Add(Item("Open in Space Map", "", () => Vm.Open(node)));
        if (Vm.LinkOf(node) is { } link)
        {
            var text = link.Tag == SpaceMapLinks.RecycleBinTag ? "Open the Recycle Bin" : $"Open {link.Label} in Tidy";
            menu.Items.Add(Item(text, "", () => SpaceMapViewModel.Follow(link)));
        }
        if (node.Kind is not SpaceNodeKind.OtherUsedSpace)
        {
            var path = node.FullPath;
            menu.Items.Add(Item("Show in File Explorer", Glyphs.Folder, () => Shell.ShowInExplorer(path)));
            menu.Items.Add(Item("Copy path", "", () =>
            {
                var package = new DataPackage();
                package.SetText(path);
                Clipboard.SetContent(package);
            }));
        }
        return menu;
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        return item;
    }

    // MARK: Legend

    /// <summary>A key for the colors in the treemap: which of Tidy's pages each colored tile belongs to.</summary>
    private void RenderLegend()
    {
        Legend.Children.Clear();
        if (Vm.Current is not { } folder) return;
        var links = folder.Children
            .SelectMany(c => c.IsFolder ? c.Children.Prepend(c) : [c])
            .Where(n => n.AllocatedBytes > 0)
            .Select(Vm.LinkOf)
            .OfType<SpaceLink>()
            .DistinctBy(l => l.Tag)
            .ToList();
        Legend.Visibility = links.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var link in links)
        {
            var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            key.Children.Add(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = Brush(link.Brush), VerticalAlignment = VerticalAlignment.Center });
            key.Children.Add(new TextBlock { Text = link.Label, Style = (Style)Application.Current.Resources["CaptionSecondaryStyle"] });
            Legend.Children.Add(key);
        }
    }

    private Brush Brush(string key)
    {
        var theme = ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        return (Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[theme])[key];
    }
}
