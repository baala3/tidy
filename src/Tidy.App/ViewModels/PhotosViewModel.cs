using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tidy.App.Services;
using Tidy.Core.Deletion;
using Tidy.Core.Photos;
using Tidy.Core.Platform;

namespace Tidy.App.ViewModels;

/// <summary>
/// What Similar Photos, Messaging Apps and Screenshots share: one photo scan behind them all,
/// nothing picked until the user picks it, and every removal going to the Recycle Bin.
/// </summary>
public abstract partial class PhotoListViewModel : ObservableObject
{
    protected AppState State { get; }

    [ObservableProperty] public partial bool IsCleaning { get; private set; }
    [ObservableProperty] public partial bool IsGrouping { get; private set; }
    [ObservableProperty] public partial bool IsResultOpen { get; set; }
    [ObservableProperty] public partial string ResultTitle { get; private set; } = "";
    [ObservableProperty] public partial string ResultMessage { get; private set; } = "";
    [ObservableProperty] public partial bool ResultHasFailures { get; private set; }
    public ObservableCollection<CleanFailure> ResultFailures { get; } = [];

    protected PhotoListViewModel(AppState state)
    {
        State = state;
        State.PropertyChanged += OnStateChanged;
    }

    /// <summary>How History names cleans from this view.</summary>
    protected abstract string PageName { get; }

    /// <summary>"photo" or "screenshot", for counts.</summary>
    protected abstract (string One, string Many) Noun { get; }

    protected abstract bool HasItems { get; }
    public abstract string Summary { get; }
    protected abstract int SelectedCount { get; }
    protected abstract long SelectedBytes { get; }
    public abstract IReadOnlyList<PhotoRemoval> SelectedRemovals();
    public abstract IEnumerable<PhotoViewModel> AllPhotos { get; }

    /// <summary>Works out what to show from the latest scan. Runs when the scan or a setting changes.</summary>
    protected abstract Task RebuildAsync();

    public bool IsScanning => State.IsScanningPhotos;
    public bool IsBusy => IsScanning || IsCleaning;
    public bool IsFirstScan => !HasItems && (IsScanning || IsGrouping);
    public bool IsEmpty => !HasItems && !IsScanning && !IsGrouping && State.PhotosScannedUtc is not null;
    public bool HasContent => HasItems;
    public bool CanRecycle => SelectedCount > 0 && !IsBusy;
    public string RecycleButtonText => SelectedCount == 0
        ? "Move to Recycle Bin"
        : $"Move to Recycle Bin ({Format.Bytes(SelectedBytes)})";

    /// <summary>"Reading 120 of 4,000 photos…" while the first scan decodes pictures.</summary>
    public string ProgressText
    {
        get
        {
            var p = State.PhotosProgress;
            return p.PhotosToRead == 0
                ? "Looking for photos in Documents, Desktop, Downloads, Videos, Music and Pictures…"
                : $"Reading {p.PhotosRead:N0} of {Format.Count(p.PhotosToRead, "photo", "photos")}…";
        }
    }

    /// <summary>Scans once, the first time one of the photo views opens.</summary>
    public void EnsureScanned()
    {
        if (State.PhotosScannedUtc is null && !State.IsScanningPhotos) _ = State.ScanPhotosAsync();
    }

    public Task ScanAsync() => State.ScanPhotosAsync();

    public async Task RecycleAsync(IReadOnlyList<PhotoRemoval> removals)
    {
        IsCleaning = true;
        RaiseDerived();
        try
        {
            var result = await State.RecyclePhotosAsync(removals, PageName);
            ResultFailures.Clear();
            foreach (var failure in result.Failures) ResultFailures.Add(failure);
            ResultHasFailures = result.Failures.Count > 0;
            ResultTitle = result.Removed.Count == 0 ? "Nothing was moved" : $"Freed {Format.Bytes(result.FreedBytes)}";
            ResultMessage = result.Removed.Count == 0
                ? $"Tidy left every {Noun.One} where it was. The reasons are below."
                : $"Moved {Format.Count(result.Removed.Count, Noun.One, Noun.Many)} to the Recycle Bin.";
            IsResultOpen = true;
        }
        finally
        {
            IsCleaning = false;
            RaiseDerived();
        }
    }

    protected async Task RunRebuildAsync()
    {
        IsGrouping = true;
        RaiseDerived();
        try
        {
            await RebuildAsync();
        }
        finally
        {
            IsGrouping = false;
            RaiseDerived();
        }
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.Photos):
                _ = RunRebuildAsync();
                break;
            case nameof(AppState.PhotoSimilarity):
                OnSimilarityChanged();
                break;
            case nameof(AppState.IsScanningPhotos) or nameof(AppState.PhotosProgress) or nameof(AppState.PhotosScannedUtc):
                RaiseDerived();
                break;
        }
    }

    protected virtual void OnSimilarityChanged()
    {
    }

    protected virtual IEnumerable<string> DerivedProperties => [];

    protected void RaiseDerived()
    {
        foreach (var name in new[]
        {
            nameof(IsScanning), nameof(IsBusy), nameof(IsFirstScan), nameof(IsEmpty), nameof(HasContent),
            nameof(CanRecycle), nameof(RecycleButtonText), nameof(ProgressText), nameof(Summary),
        }.Concat(DerivedProperties))
        {
            OnPropertyChanged(name);
        }
    }
}

public enum PhotoGroupsMode
{
    Similar,
    Messaging,
}

/// <summary>
/// Similar Photos, or Messaging Apps: groups of look-alikes, each with the one Tidy suggests
/// keeping first. "Select extra photos" picks every photo but one in each group.
/// </summary>
public sealed partial class PhotoGroupsViewModel : PhotoListViewModel
{
    public static readonly IReadOnlyList<string> SimilarityOptions = ["Strict", "Normal", "Loose"];
    public static readonly IReadOnlyList<string> SortOptions = ["Most space", "Most photos", "Newest"];

    private List<PhotoGroupViewModel> _groups = [];
    private int _rebuilds;

    public PhotoGroupsViewModel(AppState state, PhotoGroupsMode mode) : base(state)
    {
        Mode = mode;
        _ = RunRebuildAsync();
    }

    public PhotoGroupsMode Mode { get; }

    public BulkObservableCollection<PhotoGroupViewModel> Visible { get; } = [];

    [ObservableProperty] public partial int SortIndex { get; set; }

    /// <summary>Shared by Similar Photos and Messaging Apps: changing it on one regroups both.</summary>
    public int SimilarityIndex
    {
        get => (int)State.PhotoSimilarity;
        set => State.PhotoSimilarity = (PhotoSimilarity)Math.Clamp(value, 0, SimilarityOptions.Count - 1);
    }

    public string SimilarityHelp => State.PhotoSimilarity switch
    {
        PhotoSimilarity.Strict => "Strict: the same photo resized, recompressed or turned.",
        PhotoSimilarity.Normal => "Normal: also small crops and edits, and burst shots.",
        PhotoSimilarity.Loose => "Loose: also recolored versions and shots of the same scene. Look closely before you pick.",
        _ => throw new ArgumentOutOfRangeException(nameof(SimilarityIndex)),
    };

    protected override string PageName => Mode switch
    {
        PhotoGroupsMode.Similar => "Similar Photos",
        PhotoGroupsMode.Messaging => "Messaging Apps",
        _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
    };

    protected override (string One, string Many) Noun => ("file", "files");
    protected override bool HasItems => _groups.Count > 0;
    protected override int SelectedCount => _groups.Sum(g => g.SelectedCount);
    protected override long SelectedBytes => _groups.Sum(g => g.SelectedBytes);
    public override IEnumerable<PhotoViewModel> AllPhotos => _groups.SelectMany(g => g);
    public override IReadOnlyList<PhotoRemoval> SelectedRemovals() => _groups.SelectMany(g => g.Removals()).ToList();

    public override string Summary
    {
        get
        {
            if (IsScanning) return State.PhotosScannedUtc is null ? "Reading your photos…" : "Scanning again…";
            if (_groups.Count == 0)
            {
                return State.PhotosScannedUtc is null ? "Not scanned yet" : Mode switch
                {
                    PhotoGroupsMode.Similar => "No photos look alike",
                    PhotoGroupsMode.Messaging => "No messaging app copies found",
                    _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
                };
            }
            var bytes = Format.Bytes(_groups.Sum(g => g.ExtraBytes));
            return Mode switch
            {
                PhotoGroupsMode.Similar => $"{Format.Count(_groups.Count, "group", "groups")} of look-alikes · {bytes} in extra photos",
                PhotoGroupsMode.Messaging => $"{Format.Count(_groups.Sum(g => g.Count - 1), "copy", "copies")} also kept elsewhere · {bytes}",
                _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
            };
        }
    }

    public string SelectExtrasText => Mode switch
    {
        PhotoGroupsMode.Similar => "Select extra photos",
        PhotoGroupsMode.Messaging => "Select messaging app copies",
        _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
    };

    public string SelectExtrasHelp => Mode switch
    {
        PhotoGroupsMode.Similar => "Picks every photo except the one marked Keep: the most pixels, then the sharpest, never a messaging app's copy. One photo of each group always stays.",
        PhotoGroupsMode.Messaging => "Picks the copies WhatsApp, Telegram and Signal saved. The file marked Keep, outside the app's folders, always stays.",
        _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
    };

    public string EmptyTitle => Mode switch
    {
        PhotoGroupsMode.Similar => "No look-alikes",
        PhotoGroupsMode.Messaging => "No messaging app copies",
        _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
    };

    public string EmptyMessage => Mode switch
    {
        PhotoGroupsMode.Similar => "No two photos in Documents, Desktop, Downloads, Videos, Music or Pictures look alike at this setting. Try Normal or Loose to widen the search.",
        PhotoGroupsMode.Messaging => "No photo or video saved by WhatsApp, Telegram or Signal matches a file kept elsewhere on this PC.",
        _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
    };

    /// <summary>Checked when every group has all its extras picked, mixed when some are.</summary>
    public bool? SelectExtrasState
    {
        get
        {
            if (_groups.Count == 0) return false;
            if (_groups.All(g => g.AllExtrasSelected)) return true;
            return SelectedCount == 0 ? false : null;
        }
    }

    public void ToggleExtras()
    {
        var select = SelectExtrasState != true;
        foreach (var group in _groups)
        {
            if (select) group.SelectExtras();
            else group.ClearSelection();
        }
    }

    protected override IEnumerable<string> DerivedProperties =>
        [nameof(SelectExtrasState), nameof(SimilarityHelp)];

    partial void OnSortIndexChanged(int value) => Show();

    protected override void OnSimilarityChanged()
    {
        OnPropertyChanged(nameof(SimilarityIndex));
        _ = RunRebuildAsync();
    }

    protected override async Task RebuildAsync()
    {
        var rebuild = ++_rebuilds;
        var library = State.Photos;
        var level = State.PhotoSimilarity;
        var mode = Mode;
        var groups = await Task.Run(() => mode switch
        {
            PhotoGroupsMode.Similar => PhotoGrouping.Similar(library, level),
            PhotoGroupsMode.Messaging => PhotoGrouping.MessagingCopies(library, level),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        });
        // A newer scan or setting already started its own rebuild.
        if (rebuild != _rebuilds) return;
        var selected = AllPhotos.Where(p => p.IsSelected).Select(p => p.Path).ToHashSet(PathUtil.Comparer);
        _groups = groups.Select(g => new PhotoGroupViewModel(g, selected, RaiseDerived)).ToList();
        Show();
    }

    private void Show()
    {
        IEnumerable<PhotoGroupViewModel> shown = SortIndex switch
        {
            1 => _groups.OrderByDescending(g => g.Count).ThenByDescending(g => g.ExtraBytes),
            2 => _groups.OrderByDescending(g => g.NewestUtc),
            _ => _groups.OrderByDescending(g => g.ExtraBytes),
        };
        Visible.ReplaceAll(shown);
        RaiseDerived();
    }
}

public sealed record ScreenshotAge(string Label, int Days);

/// <summary>Screenshots nobody has touched in a while. Nothing is picked until the user picks it.</summary>
public sealed partial class ScreenshotsViewModel : PhotoListViewModel
{
    public static readonly IReadOnlyList<ScreenshotAge> AgeOptions =
    [
        new("Over 1 month old", 30), new("Over 3 months old", 90), new("Over 6 months old", 180),
        new("Over 1 year old", 365), new("Any age", 0),
    ];

    private const int DefaultAgeIndex = 1;

    public ScreenshotsViewModel(AppState state) : base(state) => _ = RunRebuildAsync();

    public BulkObservableCollection<PhotoViewModel> Visible { get; } = [];

    [ObservableProperty] public partial int AgeIndex { get; set; } = DefaultAgeIndex;

    protected override string PageName => "Screenshots";
    protected override (string One, string Many) Noun => ("screenshot", "screenshots");
    protected override bool HasItems => Visible.Count > 0;
    protected override int SelectedCount => Visible.Count(p => p.IsSelected);
    protected override long SelectedBytes => Visible.Where(p => p.IsSelected).Sum(p => p.SizeBytes);
    public override IEnumerable<PhotoViewModel> AllPhotos => Visible;
    public override IReadOnlyList<PhotoRemoval> SelectedRemovals() => Visible.Where(p => p.IsSelected).Select(p => p.RemovalNextTo(null)).ToList();

    public override string Summary
    {
        get
        {
            if (IsScanning) return State.PhotosScannedUtc is null ? "Reading your photos…" : "Scanning again…";
            if (Visible.Count == 0) return State.PhotosScannedUtc is null ? "Not scanned yet" : "No old screenshots";
            return $"{Format.Count(Visible.Count, "screenshot", "screenshots")} · {Format.Bytes(Visible.Sum(p => p.SizeBytes))}";
        }
    }

    public string EmptyMessage => AgeOptions[AgeIndex].Days == 0
        ? "No screenshots in Documents, Desktop, Downloads, Videos, Music or Pictures."
        : $"No screenshot in Documents, Desktop, Downloads, Videos, Music or Pictures is {AgeOptions[AgeIndex].Label.ToLowerInvariant()}.";

    /// <summary>Checked when every screenshot shown is picked, mixed when some are.</summary>
    public bool? SelectAllState
    {
        get
        {
            var selected = SelectedCount;
            if (selected == 0) return false;
            return selected == Visible.Count ? true : null;
        }
    }

    public void ToggleAll()
    {
        var select = SelectAllState != true;
        foreach (var photo in Visible) photo.IsSelected = select;
    }

    protected override IEnumerable<string> DerivedProperties => [nameof(SelectAllState), nameof(EmptyMessage)];

    partial void OnAgeIndexChanged(int value) => _ = RunRebuildAsync();

    protected override Task RebuildAsync()
    {
        var days = AgeOptions[Math.Clamp(AgeIndex, 0, AgeOptions.Count - 1)].Days;
        var cutoff = days == 0 ? DateTime.MaxValue : DateTime.UtcNow.AddDays(-days);
        var selected = Visible.Where(p => p.IsSelected).Select(p => p.Path).ToHashSet(PathUtil.Comparer);
        var screenshots = PhotoGrouping.OldScreenshots(State.Photos, cutoff)
            .Select(f => new PhotoViewModel(f, null, RaiseDerived) { IsSelected = selected.Contains(f.Path) })
            .ToList();
        Visible.ReplaceAll(screenshots);
        return Task.CompletedTask;
    }
}
