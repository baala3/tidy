using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Tidy.App.Services;
using Tidy.Core.Licensing;
using Tidy.Core.Platform;
using Tidy.Core.SpaceMap;
using Tidy.Core.WindowsCleanup;

namespace Tidy.App.ViewModels;

/// <summary>A drive or folder the Space Map can scan.</summary>
public sealed record SpaceTarget(string Path, string Label, bool IsDrive, bool IsNtfs)
{
    public override string ToString() => Label;
}

/// <summary>One step of the path to the folder shown.</summary>
public sealed record SpaceCrumb(SpaceNode Node, string Text)
{
    public override string ToString() => Text;
}

public enum SpaceSort
{
    Size,
    Name,
    Files,
    Modified,
}

/// <summary>
/// Where the space went on any drive or folder: a tree of the whole drive that opens folder by
/// folder, and beside it a treemap of the folder picked in it. It only shows; anything Tidy can
/// clean links to the page that cleans it.
/// </summary>
public sealed partial class SpaceMapViewModel : ObservableObject, IDisposable
{
    private readonly AppState _state;
    private readonly HashSet<SpaceNode> _expanded = [];
    private CancellationTokenSource? _scan;
    private SpaceMapLinks? _links;

    public SpaceMapViewModel(AppState state)
    {
        _state = state;
        App.License.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(LicenseState.IsPro)) return;
            OnPropertyChanged(nameof(FastScan));
            OnPropertyChanged(nameof(WillAskForPermission));
        };
        // What other pages found changes which entries link where.
        _state.TotalsChanged += (_, _) =>
        {
            _links = null;
            OnPropertyChanged(nameof(Links));
            if (Map is null) return;
            Rebuild();
            if (Selected is { } node) Details = DetailsFor(node);
        };
        RefreshTargets();
    }

    public void Dispose() => _scan?.Dispose();

    public ObservableCollection<SpaceTarget> Targets { get; } = [];
    public BulkObservableCollection<SpaceRowViewModel> Rows { get; } = [];
    public ObservableCollection<SpaceCrumb> Crumbs { get; } = [];

    [ObservableProperty] public partial SpaceTarget? Target { get; set; }
    [ObservableProperty] public partial SpaceMapResult? Map { get; private set; }
    /// <summary>The folder the treemap shows.</summary>
    [ObservableProperty] public partial SpaceNode? Current { get; private set; }
    /// <summary>The entry picked in the tree or the treemap: the folder shown, or something in it.</summary>
    [ObservableProperty] public partial SpaceNode? Selected { get; private set; }
    /// <summary>What the details below the treemap describe.</summary>
    [ObservableProperty] public partial SpaceRowViewModel? Details { get; private set; }
    [ObservableProperty] public partial bool IsScanning { get; private set; }
    [ObservableProperty] public partial string ProgressText { get; private set; } = "";
    [ObservableProperty] public partial double ProgressValue { get; private set; }
    [ObservableProperty] public partial bool IsProgressKnown { get; private set; }
    [ObservableProperty] public partial SpaceSort Sort { get; set; } = SpaceSort.Size;
    [ObservableProperty] public partial bool IsProblemOpen { get; set; }
    [ObservableProperty] public partial string Problem { get; private set; } = "";
    [ObservableProperty] public partial bool IsUnreadableNoteOpen { get; set; }

    /// <summary>Remembered across launches, but only ever on with Pro.</summary>
    public bool FastScan
    {
        get => _state.Settings.SpaceMapFastScan && App.License.Allows(Feature.FastScan);
        set
        {
            if (value && !App.License.Allows(Feature.FastScan))
            {
                // The box stays clear, and the page explains why.
                OnPropertyChanged();
                return;
            }
            if (_state.Settings.SpaceMapFastScan == value) return;
            _state.Settings.SpaceMapFastScan = value;
            _state.SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(WillAskForPermission));
        }
    }

    public SpaceMapLinks Links => _links ??= SpaceMapLinks.From(_state);

    /// <summary>A fast scan reads a whole NTFS drive's file table; a folder or another kind of drive is listed folder by folder.</summary>
    public bool CanFastScan => Target is { IsDrive: true, IsNtfs: true };
    public bool WillAskForPermission => FastScan && CanFastScan;
    public bool HasMap => Map is not null && !IsScanning;
    public bool IsEmpty => Map is null && !IsScanning;
    public bool CanGoUp => Current?.Parent is not null && !IsScanning;
    public string CurrentSize => Current is null ? "" : Format.Bytes(Current.AllocatedBytes);
    public string ScanButtonText => IsScanning ? "Stop" : "Scan";

    public string Summary
    {
        get
        {
            if (IsScanning) return "Scanning…";
            if (Map is not { } map) return "See what takes up space on any drive or folder";
            var root = map.Root;
            var where = Target is { IsDrive: true } drive ? $"used on {drive.Path[..2]}" : $"in {root.Name}";
            var counts = $"{Format.Count(Clamp(root.FileCount), "file", "files")} in {Format.Count(Clamp(root.FolderCount), "folder", "folders")}";
            var how = map.Method == SpaceScanMethod.FileTable ? "fast scan" : "scanned";
            return $"{Format.Bytes(root.AllocatedBytes)} {where} · {counts} · {how} in {Seconds(map.Elapsed)}";
        }
    }

    public string UnreadableNote
    {
        get
        {
            if (Map is not { UnreadableFolders: > 0 } map) return "";
            var folders = Format.Count(map.UnreadableFolders, "folder", "folders");
            var other = map.Root.Children.FirstOrDefault(c => c.Kind == SpaceNodeKind.OtherUsedSpace);
            var missing = other is null ? "" : $", so {Format.Bytes(other.AllocatedBytes)} of used space isn't in any folder";
            return CanFastScan
                ? $"Windows didn't let Tidy open {folders} without administrator permission{missing}. A fast scan reads them all."
                : $"Windows didn't let Tidy open {folders}{missing}.";
        }
    }

    // MARK: Targets

    /// <summary>Fixed and removable drives that are ready, the one holding the user's profile first.</summary>
    public void RefreshTargets()
    {
        var chosen = Targets.Where(t => !t.IsDrive).ToList();
        var profileDrive = Path.GetPathRoot(_state.Locations.Home) ?? @"C:\";
        var drives = DriveInfo.GetDrives()
            .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
            .OrderBy(d => !PathUtil.AreSame(d.Name, profileDrive))
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(DriveTarget)
            .OfType<SpaceTarget>();
        var previous = Target;
        Targets.Clear();
        foreach (var target in drives.Concat(chosen)) Targets.Add(target);
        Target = Targets.FirstOrDefault(t => previous is not null && PathUtil.AreSame(t.Path, previous.Path)) ?? Targets.FirstOrDefault();
    }

    private static SpaceTarget? DriveTarget(DriveInfo drive)
    {
        try
        {
            var letter = drive.Name[..2];
            var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? (drive.DriveType == DriveType.Removable ? "USB Drive" : "Local Disk") : drive.VolumeLabel;
            var used = Format.Bytes(drive.TotalSize - drive.TotalFreeSpace);
            return new SpaceTarget(drive.Name, $"{label} ({letter}) · {used} used", true, string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Adds a folder the user picked and makes it the target. False for one that isn't on a drive of this PC.</summary>
    public bool UseFolder(string folder)
    {
        if (PathUtil.Normalize(folder) is not { } path)
        {
            ShowProblem("The Space Map shows folders on this PC's own drives. That folder is on a network share or another computer.");
            return false;
        }
        var existing = Targets.FirstOrDefault(t => PathUtil.AreSame(t.Path, path));
        if (existing is null)
        {
            existing = new SpaceTarget(path, path, false, false);
            Targets.Add(existing);
        }
        Target = existing;
        return true;
    }

    partial void OnTargetChanged(SpaceTarget? value)
    {
        OnPropertyChanged(nameof(CanFastScan));
        OnPropertyChanged(nameof(WillAskForPermission));
    }

    // MARK: Scanning

    public void StartAutomatically()
    {
        // The first visit maps the profile drive, unless that would pop up a permission prompt unasked.
        if (Map is null && !IsScanning && !WillAskForPermission) _ = ScanAsync();
    }

    public void Stop() => _scan?.Cancel();

    public async Task ScanAsync()
    {
        if (Target is not { } target || IsScanning) return;
        _scan?.Dispose();
        _scan = new CancellationTokenSource();
        var cancel = _scan.Token;
        var fast = WillAskForPermission;
        IsProblemOpen = false;
        IsUnreadableNoteOpen = false;
        // Let the last map go before building the next; a big drive's map takes a lot of memory.
        Map = null;
        Current = null;
        Selected = null;
        Details = null;
        _expanded.Clear();
        Rows.ReplaceAll([]);
        Crumbs.Clear();
        IsScanning = true;
        ProgressValue = 0;
        IsProgressKnown = false;
        ProgressText = fast ? "Waiting for permission…" : $"Scanning {Where(target)}…";
        RaiseDerived();

        long driveUsed = 0;
        if (target.IsDrive)
        {
            try
            {
                driveUsed = DiskUsage.For(target.Path).UsedBytes;
            }
            catch (IOException)
            {
            }
        }
        var progress = new Progress<SpaceScanProgress>(p =>
        {
            if (cancel.IsCancellationRequested) return;
            if (p.Fraction is { } fraction)
            {
                ProgressText = $"Reading {Where(target)}'s file table… {Format.Percent(fraction)}";
                IsProgressKnown = true;
                ProgressValue = fraction * 100;
                return;
            }
            ProgressText = $"Scanning {Where(target)} · {Format.Count(Clamp(p.Files), "file", "files")} · {Format.Bytes(p.AllocatedBytes)}";
            IsProgressKnown = driveUsed > 0;
            ProgressValue = driveUsed > 0 ? Math.Min(100, 100.0 * p.AllocatedBytes / driveUsed) : 0;
        });

        try
        {
            SpaceMapResult? map;
            if (fast)
            {
                var outcome = await ElevatedMap.ScanAsync(target.Path, progress, cancel);
                map = outcome.Map;
                if (map is null && !cancel.IsCancellationRequested) ShowProblem(outcome.Problem ?? "The fast scan didn't finish.");
            }
            else
            {
                map = await Task.Run(() => new FolderScanner().Scan(target.Path, progress, cancel), cancel);
            }
            if (map is null || cancel.IsCancellationRequested) return;
            if (target.IsDrive && driveUsed > 0) SpaceMapResult.AddOtherUsedSpace(map.Root, driveUsed);
            Map = map;
            Show(map.Root);
            IsUnreadableNoteOpen = map.UnreadableFolders > 0;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowProblem(e.Message);
        }
        finally
        {
            IsScanning = false;
            ProgressText = "";
            RaiseDerived();
        }
    }

    private void ShowProblem(string problem)
    {
        Problem = problem;
        IsProblemOpen = true;
    }

    private SpaceRowViewModel DetailsFor(SpaceNode node) => new(node, 0, LinkOf(node), Map is { } map ? RootName(map.Root) : null);

    /// <summary>"Local Disk (C:)" for a drive, the full path for a folder.</summary>
    private string RootName(SpaceNode root) =>
        Target is { IsDrive: true } drive && PathUtil.AreSame(drive.Path, root.Name) ? drive.Label.Split(" · ")[0] : root.Name;

    private static string Where(SpaceTarget target) => target.IsDrive ? target.Path[..2] : Path.GetFileName(target.Path);

    // MARK: Navigation

    /// <summary>
    /// Picks an entry: a folder with something in it fills the treemap, anything else is
    /// outlined in its folder's. The tree opens the folders above it so its row shows, and
    /// <paramref name="expand"/> opens the folder's own row too.
    /// </summary>
    public void Show(SpaceNode node, bool expand = false) => Show(node.IsFolder && node.HasChildren ? node : node.Parent ?? node, node, expand);

    /// <summary>Shows the folder above, with the one just left picked in it.</summary>
    public void GoUp()
    {
        if (Current is { Parent: { } parent } from) Show(parent, from, expand: false);
    }

    private void Show(SpaceNode folder, SpaceNode node, bool expand)
    {
        var changed = false;
        for (var parent = node.Parent; parent?.Parent is not null; parent = parent.Parent) changed |= _expanded.Add(parent);
        if (expand && node.Parent is not null && node.HasChildren) changed |= _expanded.Add(node);
        if (folder != Current)
        {
            Current = folder;
            Crumbs.Clear();
            foreach (var step in folder.Ancestry()) Crumbs.Add(new SpaceCrumb(step, step.Parent is null ? RootName(step) : step.Name));
        }
        if (changed || Rows.Count == 0) Rebuild();
        Selected = node;
        Details = DetailsFor(node);
        RaiseDerived();
    }

    public void Toggle(SpaceRowViewModel row) => SetExpanded(row, !row.IsExpanded);

    /// <summary>Opens or closes a row in place, so the list keeps its scroll position.</summary>
    public void SetExpanded(SpaceRowViewModel row, bool expand)
    {
        if (!row.CanExpand || row.IsExpanded == expand) return;
        var index = Rows.IndexOf(row);
        if (index < 0) return;
        row.IsExpanded = expand;
        if (expand)
        {
            _expanded.Add(row.Node);
            var below = new List<SpaceRowViewModel>();
            AddRows(below, row.Node, row.Depth + 1);
            for (var i = 0; i < below.Count; i++) Rows.Insert(index + 1 + i, below[i]);
        }
        else
        {
            _expanded.Remove(row.Node);
            while (index + 1 < Rows.Count && Rows[index + 1].Depth > row.Depth) Rows.RemoveAt(index + 1);
        }
    }

    partial void OnSortChanged(SpaceSort value)
    {
        if (Map is not null) Rebuild();
    }

    public SpaceLink? LinkOf(SpaceNode node) => node.Kind is SpaceNodeKind.Folder or SpaceNodeKind.File ? Links.For(node.FullPath) : null;

    public static void Follow(SpaceLink link)
    {
        if (link.Tag == SpaceMapLinks.RecycleBinTag) Shell.OpenRecycleBin();
        else App.Window.NavigateTo(link.Tag);
    }

    private void Rebuild()
    {
        var rows = new List<SpaceRowViewModel>();
        if (Map is not null) AddRows(rows, Map.Root, 0);
        Rows.ReplaceAll(rows);
    }

    private void AddRows(List<SpaceRowViewModel> rows, SpaceNode folder, int depth)
    {
        foreach (var child in Sorted(folder.Children))
        {
            var row = new SpaceRowViewModel(child, depth, LinkOf(child)) { IsExpanded = _expanded.Contains(child) && child.HasChildren };
            rows.Add(row);
            if (row.IsExpanded) AddRows(rows, child, depth + 1);
        }
    }

    /// <summary>Children in the chosen order: largest, most files and newest first, names from A. The space no folder accounts for always comes last.</summary>
    public IEnumerable<SpaceNode> Sorted(IEnumerable<SpaceNode> children)
    {
        var ordered = Sort switch
        {
            SpaceSort.Size => children.OrderByDescending(c => c.AllocatedBytes),
            SpaceSort.Name => children.OrderBy(SpaceRowViewModel.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            SpaceSort.Files => children.OrderByDescending(c => c.FileCount),
            SpaceSort.Modified => children.OrderByDescending(c => c.LastWriteTicks),
            _ => throw new InvalidOperationException($"Unknown sort {Sort}."),
        };
        return ordered.OrderBy(c => c.Kind == SpaceNodeKind.OtherUsedSpace);
    }

    private static int Clamp(long count) => (int)Math.Min(int.MaxValue, count);

    private static string Seconds(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 0.1 ? "under 0.1 s"
        : elapsed.TotalSeconds < 10 ? elapsed.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s" : elapsed.TotalSeconds.ToString("0", CultureInfo.CurrentCulture) + " s";

    private void RaiseDerived()
    {
        foreach (var name in new[] { nameof(HasMap), nameof(IsEmpty), nameof(CanGoUp), nameof(CurrentSize), nameof(ScanButtonText), nameof(Summary), nameof(UnreadableNote), nameof(CanFastScan), nameof(WillAskForPermission) })
        {
            OnPropertyChanged(name);
        }
    }
}
