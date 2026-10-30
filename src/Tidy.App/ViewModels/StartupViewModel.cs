using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tidy.App.Services;
using Tidy.Core.Licensing;
using Tidy.Core.Startup;

namespace Tidy.App.ViewModels;

public enum StartupFilter
{
    All,
    On,
    Off,
}

/// <summary>
/// Startup: what starts when you sign in, with what each one measurably uses. Each row's switch
/// is the one Task Manager, Settings or Task Scheduler has, so nothing is deleted and every
/// change can be undone there too. No speed-up is promised; only measured numbers are shown.
/// </summary>
public sealed partial class StartupViewModel : ObservableObject
{
    private readonly AppState _state;

    public static readonly IReadOnlyList<string> SortOptions = ["Most memory", "Most CPU", "Most at sign-in", "Name"];

    public BulkObservableCollection<StartupItemViewModel> Visible { get; } = [];

    [ObservableProperty] public partial StartupFilter Filter { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial int SortIndex { get; set; }

    [ObservableProperty] public partial bool IsResultOpen { get; set; }
    [ObservableProperty] public partial string ResultTitle { get; private set; } = "";
    [ObservableProperty] public partial string ResultMessage { get; private set; } = "";

    public StartupViewModel(AppState state)
    {
        _state = state;
        _state.Startup.CollectionChanged += OnItemsChanged;
        foreach (var row in _state.Startup) Watch(row);
        _state.PropertyChanged += (_, e) =>
        {
            // Measuring done: the costs the list is sorted by just arrived.
            if (e.PropertyName == nameof(AppState.IsMeasuringStartup) && !_state.IsMeasuringStartup) Rebuild();
            else if (e.PropertyName is nameof(AppState.IsScanningStartup) or nameof(AppState.IsMeasuringStartup) or nameof(AppState.StartupScannedUtc)
                or nameof(AppState.IsCheckingSignIn) or nameof(AppState.SignInRecords)) RaiseDerived();
        };
        Rebuild();
    }

    public bool IsScanning => _state.IsScanningStartup;
    public bool IsMeasuring => _state.IsMeasuringStartup;
    public bool IsCheckingSignIn => _state.IsCheckingSignIn;
    public bool IsBusy => IsScanning || IsMeasuring || IsCheckingSignIn;
    public bool HasItems => _state.Startup.Count > 0;
    public bool IsFirstScan => !HasItems && IsScanning;
    public bool NothingMatches => HasItems && Visible.Count == 0;
    public bool HasNothing => !HasItems && !IsScanning && _state.StartupScannedUtc is not null;
    public string SignInButtonText => _state.SignInRecords is null ? "Check Sign-in" : "Check Sign-in Again";

    public int AllCount => _state.Startup.Count;
    public int OnCount => _state.Startup.Count(i => i.IsEnabled);
    public int OffCount => AllCount - OnCount;

    public string Summary
    {
        get
        {
            if (!HasItems) return IsScanning ? "Scanning…" : _state.StartupScannedUtc is null ? "Not scanned yet" : "Nothing starts with Windows";
            var parts = new List<string> { $"{OnCount:N0} on", $"{OffCount:N0} off" };
            if (IsMeasuring) parts.Add($"measuring for {StartupCost.SampleLength.TotalSeconds:0} seconds…");
            else
            {
                var running = _state.Startup.Where(i => i.IsRunning).ToList();
                if (running.Count > 0) parts.Add($"{running.Count:N0} running, using {Format.Bytes(running.Sum(i => i.Running!.MemoryBytes))}");
            }
            return string.Join(" · ", parts);
        }
    }

    public Task ScanAsync() => _state.ScanStartupAsync();

    public async Task SetEnabledAsync(StartupItemViewModel row, bool enable)
    {
        var problem = await _state.SetStartupEnabledAsync(row, enable);
        if (problem is null)
        {
            IsResultOpen = false;
        }
        else
        {
            ResultTitle = enable ? $"{row.Name} wasn't turned on" : $"{row.Name} wasn't turned off";
            ResultMessage = problem;
            IsResultOpen = true;
        }
        RaiseDerived();
    }

    public async Task CheckSignInAsync()
    {
        var problem = await _state.CheckSignInAsync();
        if (problem is not null)
        {
            ResultTitle = "Couldn't read the sign-in records";
            ResultMessage = problem;
            IsResultOpen = true;
        }
        else if (!_state.Startup.Any(i => i.HasSignIn))
        {
            ResultTitle = "Windows has no sign-in records for these";
            ResultMessage = "Windows records what programs use in the first minutes after you sign in, but it kept nothing for the ones listed here.";
            IsResultOpen = true;
        }
        else
        {
            IsResultOpen = false;
        }
        Rebuild();
    }

    partial void OnFilterChanged(StartupFilter value) => Rebuild();
    partial void OnSearchTextChanged(string value) => Rebuild();
    partial void OnSortIndexChanged(int value) => Rebuild();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (StartupItemViewModel row in e.NewItems ?? Array.Empty<StartupItemViewModel>()) Watch(row);
        foreach (StartupItemViewModel row in e.OldItems ?? Array.Empty<StartupItemViewModel>()) Unwatch(row);
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var row in _state.Startup)
            {
                Unwatch(row);
                Watch(row);
            }
        }
        Rebuild();
    }

    private void Watch(StartupItemViewModel row)
    {
        row.PropertyChanged += OnRowChanged;
        row.SwitchRequested += OnSwitchRequested;
    }

    private void Unwatch(StartupItemViewModel row)
    {
        row.PropertyChanged -= OnRowChanged;
        row.SwitchRequested -= OnSwitchRequested;
    }

    // Turning an entry back on stays free, so going back to Free never strands what Pro turned off.
    private async void OnSwitchRequested(StartupItemViewModel row, bool enable)
    {
        if (!enable && !await Views.UpgradeDialog.AllowsAsync(App.Window.Content.XamlRoot, Feature.StartupSwitches)) return;
        await SetEnabledAsync(row, enable);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StartupItemViewModel.IsEnabled) or nameof(StartupItemViewModel.Running)) RaiseDerived();
    }

    private void Rebuild()
    {
        var query = SearchText.Trim();
        IEnumerable<StartupItemViewModel> shown = Filter switch
        {
            StartupFilter.All => _state.Startup,
            StartupFilter.On => _state.Startup.Where(i => i.IsEnabled),
            StartupFilter.Off => _state.Startup.Where(i => !i.IsEnabled),
            _ => throw new ArgumentOutOfRangeException(nameof(Filter)),
        };
        if (query.Length > 0)
        {
            shown = shown.Where(i => i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                i.Item.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        }
        var byName = StringComparer.CurrentCultureIgnoreCase;
        shown = SortIndex switch
        {
            1 => shown.OrderByDescending(i => i.SortableCpu).ThenBy(i => i.Name, byName),
            2 => shown.OrderByDescending(i => i.SortableSignIn).ThenBy(i => i.Name, byName),
            3 => shown.OrderBy(i => i.Name, byName),
            _ => shown.OrderByDescending(i => i.SortableMemory).ThenBy(i => i.Name, byName),
        };
        Visible.ReplaceAll(shown);
        RaiseDerived();
    }

    private void RaiseDerived()
    {
        foreach (var name in new[]
        {
            nameof(IsScanning), nameof(IsMeasuring), nameof(IsCheckingSignIn), nameof(IsBusy), nameof(HasItems), nameof(IsFirstScan),
            nameof(NothingMatches), nameof(HasNothing), nameof(SignInButtonText), nameof(AllCount), nameof(OnCount), nameof(OffCount), nameof(Summary),
        })
        {
            OnPropertyChanged(name);
        }
    }
}
