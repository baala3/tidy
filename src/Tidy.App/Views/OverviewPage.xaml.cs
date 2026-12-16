using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tidy.App.Services;
using Tidy.App.ViewModels;

namespace Tidy.App.Views;

/// <summary>
/// Where the space went: a gauge for the whole drive, what is safe to clean right now, then a
/// table row per category. Each byte is counted once. Caches live in AppData, projects and large
/// files in the user's own folders, and Large Files skips project folders and OneDrive's synced
/// files, which have a row of their own. WSL and Docker disks sit in AppData folders no cache
/// entry names. So the rows never overlap.
/// </summary>
public sealed partial class OverviewPage : Page
{
    private enum Status { Safe, ReviewFirst, Neutral }

    private sealed record Segment(string Key, string Title, string Subtitle, long Bytes, string TileBrush, string Glyph, string? Tag,
        string StatusText, Status Status, long? SafeBytes, IReadOnlyList<ItemViewModel>? Cleanable);

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _cleaning;

    // Below this content width the summary cards stack and the table drops its Safe to Clean
    // column, which the card above already totals, so category names keep their room.
    private const double NarrowWidth = 860;
    private bool _narrow;

    public OverviewPage()
    {
        InitializeComponent();
        AddColumns(TableHeader);
        GaugeTrack.Data = Arc(1);
        Loaded += (_, _) =>
        {
            App.State.TotalsChanged += OnTotalsChanged;
            App.State.PropertyChanged += OnStateChanged;
            _clock.Tick += OnClockTick;
            _clock.Start();
            Render();
        };
        Unloaded += (_, _) =>
        {
            App.State.TotalsChanged -= OnTotalsChanged;
            App.State.PropertyChanged -= OnStateChanged;
            _clock.Tick -= OnClockTick;
            _clock.Stop();
        };
        ActualThemeChanged += (_, _) => Render();
    }

    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < NarrowWidth;
        if (narrow == _narrow) return;
        _narrow = narrow;
        Grid.SetRow(SafeCard, narrow ? 1 : 0);
        Grid.SetColumn(SafeCard, narrow ? 0 : 1);
        Grid.SetColumnSpan(SafeCard, narrow ? 2 : 1);
        Grid.SetColumnSpan(DiskCard, narrow ? 2 : 1);
        TableHeader.ColumnDefinitions.Clear();
        AddColumns(TableHeader);
        TableHeader.Children[2].Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        Render();
    }

    private void OnTotalsChanged(object? sender, EventArgs e) => Render();
    private void OnStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Render();
    private void OnClockTick(object? sender, object e) => Render();

    private void Render()
    {
        var state = App.State;
        var disk = state.Disk;
        var scanning = state.IsScanningEverything || state.IsScanningCaches || state.IsScanningProjects || state.IsScanningLargeFiles || state.IsScanningDuplicates || state.IsScanningApps || state.IsScanningInstallers || state.IsScanningLeftovers || state.IsScanningOneDrive || state.IsScanningVirtualDisks || state.IsCheckingWindows;

        ScanIcon.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible;
        ScanRing.IsActive = scanning;
        ScanAllText.Text = scanning ? "Scanning…" : "Scan Everything";
        ScanAllButton.IsEnabled = !scanning;
        var lastScan = new[] { state.CachesScannedUtc, state.ProjectsScannedUtc, state.LargeFilesScannedUtc, state.DuplicatesScannedUtc, state.AppsScannedUtc, state.InstallersScannedUtc, state.LeftoversScannedUtc, state.OneDriveScannedUtc }.Where(t => t is not null).Max();
        ScannedText.Text = scanning ? "Scanning one category at a time…"
            : lastScan is { } t ? $"Scanned {Format.RelativeTime(t, DateTime.UtcNow)}" : "Not scanned yet";

        var usedFraction = disk.TotalBytes > 0 ? (double)disk.UsedBytes / disk.TotalBytes : 0;
        GaugeFill.Data = usedFraction > 0 ? Arc(usedFraction) : null;
        GaugeText.Text = Format.Percent(usedFraction);
        DriveText.Text = $"Disk used on {disk.Drive}";
        UsedText.Text = Format.Bytes(disk.UsedBytes);
        TotalText.Text = $"  of {Format.Bytes(disk.TotalBytes)}";
        FreeText.Text = $"{Format.Bytes(disk.FreeBytes)} free";

        var safeCaches = SafeItems(state.AppCacheItems);
        var safeDev = SafeItems(state.DevToolItems);
        var safeBytes = safeCaches.Concat(safeDev).Sum(i => i.SizeBytes);
        SafeText.Text = Format.Bytes(safeBytes);
        CleanSafeButton.IsEnabled = safeBytes > 0 && !_cleaning;
        SafeNote.Text = _cleaning ? "Cleaning…"
            : safeBytes > 0 ? "App caches and dev tool leftovers that rebuild themselves. They go to the Recycle Bin, so anything can come back."
            : "Nothing safe to clean yet. Scan Everything to look again.";

        var caches = state.AppCachesBytes;
        var dev = state.DevToolsBytes;
        var large = state.LargeFilesBytes;
        var apps = state.AppsBytes;
        var oneDrive = state.OneDriveBytes;
        var disks = state.VirtualDisksBytes;
        var windows = state.WindowsBytes;
        var known = caches + dev + large + apps + oneDrive + disks + windows;
        var everythingElse = Math.Max(0, disk.UsedBytes - known);

        var rows = new List<Segment>
        {
            CleanSegment("caches", "App Caches", state.AppCacheItems, safeCaches, state.CachesScannedUtc, state.IsScanningCaches, "ChartAppCachesTileBrush", Glyphs.AppCaches),
            CleanSegment("dev", "Dev Tools", state.DevToolItems, safeDev, state.ProjectsScannedUtc, state.IsScanningDevTools, "ChartDevToolsTileBrush", Glyphs.DevTools),
            WindowsSegment(),
        };
        if (state.VirtualDisks.Count > 0)
        {
            rows.Add(new("wsl", "WSL & Docker", VirtualDisksSubtitle(), disks, "ChartVirtualDisksTileBrush", Glyphs.VirtualDisks, "wsl",
                state.VirtualDisksReclaimableBytes > 0 ? "Review first" : "Nothing to give back", state.VirtualDisksReclaimableBytes > 0 ? Status.ReviewFirst : Status.Neutral, null, null));
        }
        rows.Add(ReviewSegment("large", "Large Files", LargeSubtitle(), large, state.LargeFiles.Count, state.LargeFilesScannedUtc, "ChartLargeFilesTileBrush", Glyphs.LargeFiles));
        rows.Add(ReviewSegment("apps", "Apps", AppsSubtitle(), apps, state.Apps.Count, state.AppsScannedUtc, "ChartAppsTileBrush", Glyphs.Apps));
        if (state.HasOneDrive)
        {
            rows.Add(ReviewSegment("onedrive", "OneDrive", OneDriveSubtitle(), oneDrive, state.OneDriveFiles.Count, state.OneDriveScannedUtc, "ChartOneDriveTileBrush", Glyphs.OneDrive));
        }
        rows.Add(new("else", "Everything else", "Windows, your documents and photos, and files Tidy doesn't sort",
            everythingElse, "ChartEverythingElseBrush", Glyphs.Ellipsis, "spacemap", "Not sorted", Status.Neutral, null, null));

        CategoryRows.Children.Clear();
        foreach (var row in rows)
        {
            CategoryRows.Children.Add(new Rectangle { Height = 1, Fill = Brush("BorderSubtleBrush") });
            CategoryRows.Children.Add(Row(row));
        }

        RecycleText.Text = state.RecycleBinBytes > 0
            ? $"{Format.Bytes(state.RecycleBinBytes)} of the used space is already in the Recycle Bin. Emptying it frees that space."
            : "The Recycle Bin is empty.";
    }

    /// <summary>The rows a Clean page would tick by default: Safe to Clean, and nothing in use.</summary>
    private static List<ItemViewModel> SafeItems(IEnumerable<ItemViewModel> items) => items.Where(i => i.IsSafe && !i.IsBlocked).ToList();

    private static Segment CleanSegment(string key, string title, System.Collections.ObjectModel.ObservableCollection<ItemViewModel> items, List<ItemViewModel> safe,
        DateTime? scanned, bool scanning, string tileBrush, string glyph)
    {
        var bytes = items.Sum(i => i.SizeBytes);
        if (items.Count == 0)
        {
            var text = scanning ? "Scanning…" : scanned is null ? "Not scanned" : "Nothing to clean";
            return new(key, title, scanning ? "Scanning…" : scanned is null ? "Not scanned yet" : "Nothing to clean", 0, tileBrush, glyph, key, text, Status.Neutral, null, null);
        }
        var subtitle = Format.Count(items.Count, "item", "items");
        return safe.Count > 0
            ? new(key, title, subtitle, bytes, tileBrush, glyph, key, "Safe", Status.Safe, safe.Sum(i => i.SizeBytes), safe)
            : new(key, title, subtitle, bytes, tileBrush, glyph, key, "Check first", Status.ReviewFirst, null, null);
    }

    private static Segment WindowsSegment()
    {
        var state = App.State;
        var (subtitle, status, kind) = state.IsCheckingWindows ? ("Checking…", "Checking…", Status.Neutral)
            : state.WindowsCheckedUtc is null ? ("Needs administrator permission", "Not checked", Status.Neutral)
            : state.WindowsBytes > 0 ? ("Update leftovers and crash dumps", "Safe", Status.Safe)
            : ("Nothing to clean", "Nothing to clean", Status.Neutral);
        return new("windows", "Windows", subtitle, state.WindowsBytes, "ChartWindowsTileBrush", Glyphs.Windows, "windows", status, kind,
            kind == Status.Safe ? state.WindowsBytes : null, null);
    }

    private static Segment ReviewSegment(string key, string title, string subtitle, long bytes, int count, DateTime? scanned, string tileBrush, string glyph) =>
        count > 0
            ? new(key, title, subtitle, bytes, tileBrush, glyph, key, "Review first", Status.ReviewFirst, null, null)
            : new(key, title, subtitle, bytes, tileBrush, glyph, key, scanned is null ? "Not scanned" : "Nothing found", Status.Neutral, null, null);

    private static string LargeSubtitle()
    {
        var state = App.State;
        if (state.LargeFiles.Count == 0)
        {
            return state.IsScanningLargeFiles ? "Scanning…" : state.LargeFilesScannedUtc is null ? "Not scanned yet" : "No files over 5 MB";
        }
        return Format.Count(state.LargeFiles.Count, "file over 5 MB", "files over 5 MB");
    }

    private static string VirtualDisksSubtitle()
    {
        var reclaimable = App.State.VirtualDisksReclaimableBytes;
        return reclaimable > 0 ? $"{Format.Bytes(reclaimable)} can be given back" : "Nothing known to give back";
    }

    private static string OneDriveSubtitle()
    {
        var state = App.State;
        if (state.OneDriveFiles.Count == 0)
        {
            return state.IsScanningOneDrive ? "Scanning…" : state.OneDriveScannedUtc is null ? "Not scanned yet" : "Nothing to free up";
        }
        return $"{Format.Count(state.OneDriveFiles.Count, "file", "files")} you can keep online only";
    }

    private static string AppsSubtitle()
    {
        var state = App.State;
        if (state.Apps.Count == 0) return state.IsScanningApps ? "Scanning…" : state.AppsScannedUtc is null ? "Not scanned yet" : "No apps found";
        var parts = new List<string>();
        var extras = state.Apps.Count(a => a.IsPreinstalled);
        var unused = state.IsLaunchTrackingEnabled ? state.Apps.Count(a => a.IsUnused) : 0;
        if (extras > 0) parts.Add(Format.Count(extras, "preinstalled extra", "preinstalled extras"));
        if (unused > 0) parts.Add($"{unused:N0} not opened in {ViewModels.AppViewModel.UnusedDays} days");
        return parts.Count > 0 ? string.Join(" · ", parts) : Format.Count(state.Apps.Count, "app", "apps");
    }

    /// <summary>The table's columns, shared by the header and every row so they line up.</summary>
    private void AddColumns(Grid grid)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_narrow ? 120 : 150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_narrow ? 0 : 110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
    }

    private Grid Row(Segment segment)
    {
        var grid = new Grid { Padding = new Thickness(20, 12, 20, 12), ColumnSpacing = 12, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        AddColumns(grid);

        var name = new Grid { ColumnSpacing = 14 };
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        name.Children.Add(new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center,
            Background = Brush(segment.TileBrush),
            Child = new FontIcon { Glyph = segment.Glyph, FontSize = 16, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
        });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = segment.Title, Style = (Style)Application.Current.Resources["RowTitleStyle"] });
        text.Children.Add(new TextBlock { Text = segment.Subtitle, Style = (Style)Application.Current.Resources["CaptionSecondaryStyle"], TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        name.Children.Add(text);
        grid.Children.Add(name);

        var (fill, fore) = segment.Status switch
        {
            Status.Safe => ("StatusSafeFillBrush", "StatusSafeTextBrush"),
            Status.ReviewFirst => ("StatusCheckFillBrush", "StatusCheckTextBrush"),
            _ => ("FillSecondaryBrush", "TextSecondaryBrush"),
        };
        var chip = new Border
        {
            Padding = new Thickness(8, 1, 8, 2), CornerRadius = (CornerRadius)Application.Current.Resources["TagCornerRadius"], VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brush(fill),
            Child = new TextBlock { Text = segment.StatusText, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush(fore) },
        };
        Grid.SetColumn(chip, 1);
        grid.Children.Add(chip);

        var safe = new TextBlock
        {
            Text = segment.SafeBytes is { } bytes ? Format.Bytes(bytes) : "–", Style = (Style)Application.Current.Resources["SizeTextStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (segment.SafeBytes is null) safe.Foreground = Brush("TextTertiaryBrush");
        Grid.SetColumn(safe, 2);
        if (!_narrow) grid.Children.Add(safe);

        var size = new TextBlock
        {
            Text = Format.Bytes(segment.Bytes), Foreground = Brush("TextSecondaryBrush"), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(size, FontNumeralAlignment.Tabular);
        Grid.SetColumn(size, 3);
        grid.Children.Add(size);

        if (segment.Tag is not { } tag) return grid;

        // Safe rows clean right here, after the usual review dialog; the others open their page.
        var clean = segment.Cleanable is { Count: > 0 };
        var action = new Button
        {
            Content = clean ? "Clean" : segment.Key == "else" ? "Explore" : segment.Status == Status.ReviewFirst ? "Review" : "Open",
            Style = (Style)Application.Current.Resources[clean ? "PrimaryButtonStyle" : "SecondaryButtonStyle"],
            MinHeight = 30, CornerRadius = new CornerRadius(15), Padding = new Thickness(14, 0, 14, 0), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !clean || !_cleaning,
        };
        AutomationPropertiesHelper.Name(action, $"{action.Content} {segment.Title}");
        action.Click += async (_, _) =>
        {
            if (clean) await CleanAsync([segment.Cleanable!]);
            else App.Window.NavigateTo(tag);
        };
        // The row navigates on a tap; a tap on its button must not do that as well.
        action.Tapped += (_, e) => e.Handled = true;
        Grid.SetColumn(action, 4);
        grid.Children.Add(action);

        AutomationPropertiesHelper.Name(grid, $"{segment.Title}, {Format.Bytes(segment.Bytes)}, {segment.StatusText}");
        grid.PointerEntered += (_, _) => grid.Background = Brush("SurfaceCardHoverBrush");
        grid.PointerExited += (_, _) => grid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        grid.Tapped += (_, _) => App.Window.NavigateTo(tag);
        grid.IsTabStop = true;
        grid.KeyDown += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, grid) && e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space) App.Window.NavigateTo(tag);
        };
        return grid;
    }

    /// <summary>The top half of a ring, from the left end clockwise over the top, filled to <paramref name="fraction"/>.</summary>
    private static PathGeometry Arc(double fraction)
    {
        const double cx = 70, cy = 77, r = 56;
        var angle = Math.PI * Math.Clamp(fraction, 0, 1);
        var figure = new PathFigure { StartPoint = new(cx - r, cy), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = new(cx - r * Math.Cos(angle), cy - r * Math.Sin(angle)),
            Size = new(r, r), SweepDirection = SweepDirection.Clockwise, IsLargeArc = false,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    /// <summary>A brush for whichever theme this page is showing right now.</summary>
    private Brush Brush(string key)
    {
        var theme = ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        return (Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[theme])[key];
    }

    private async void OnScanEverything(object sender, RoutedEventArgs e) => await App.State.ScanEverythingAsync();

    private async void OnCleanSafe(object sender, RoutedEventArgs e) =>
        await CleanAsync([SafeItems(App.State.AppCacheItems), SafeItems(App.State.DevToolItems)]);

    /// <summary>
    /// Cleans each category on its own, as its Clean page would, so History keeps one entry per
    /// page. One review dialog covers them all.
    /// </summary>
    private async Task CleanAsync(IReadOnlyList<IReadOnlyList<ItemViewModel>> categories)
    {
        var all = categories.SelectMany(c => c).ToList();
        if (all.Count == 0 || _cleaning) return;
        if (!await ConfirmDialog.ConfirmCleanAsync(XamlRoot, all)) return;
        _cleaning = true;
        ResultBar.IsOpen = false;
        Render();
        long freed = 0;
        int removed = 0, failures = 0;
        try
        {
            foreach (var items in categories.Where(c => c.Count > 0))
            {
                var result = await App.State.CleanAsync(items);
                freed += result.FreedBytes;
                removed += result.Removed.Count;
                failures += result.Failures.Count;
            }
        }
        finally
        {
            _cleaning = false;
            Render();
        }
        ResultBar.Severity = failures > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        ResultBar.Title = removed > 0 ? $"Freed {Format.Bytes(freed)}" : "Nothing was moved";
        ResultBar.Message = (removed > 0 ? $"Moved {Format.Count(removed, "item", "items")} to the Recycle Bin. You can restore anything from there." : "Tidy left everything where it was.")
            + (failures > 0 ? $" {Format.Count(failures, "item was", "items were")} left alone; its page says why." : "");
        ResultBar.IsOpen = true;
    }

    private void OnOpenRecycleBin(object sender, RoutedEventArgs e) => Shell.OpenRecycleBin();
}

internal static class AutomationPropertiesHelper
{
    public static void Name(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
}
