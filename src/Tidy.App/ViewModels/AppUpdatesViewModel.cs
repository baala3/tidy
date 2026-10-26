using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tidy.App.Services;

namespace Tidy.App.ViewModels;

/// <summary>
/// Updates for installed apps, through winget. Only exact matches can be picked, apps that
/// update themselves start unpicked, and every update is confirmed first.
/// </summary>
public sealed partial class AppUpdatesViewModel : ObservableObject
{
    private readonly AppState _state;

    public BulkObservableCollection<AppUpdateViewModel> Visible { get; } = [];

    [ObservableProperty] public partial bool IsUpdating { get; private set; }
    [ObservableProperty] public partial string Progress { get; private set; } = "";

    [ObservableProperty] public partial bool IsResultOpen { get; set; }
    [ObservableProperty] public partial string ResultTitle { get; private set; } = "";
    [ObservableProperty] public partial string ResultMessage { get; private set; } = "";
    [ObservableProperty] public partial bool ResultHasFailures { get; private set; }
    public ObservableCollection<AppProblem> ResultFailures { get; } = [];

    public AppUpdatesViewModel(AppState state)
    {
        _state = state;
        _state.AppUpdates.CollectionChanged += OnUpdatesChanged;
        foreach (var row in _state.AppUpdates) row.PropertyChanged += OnRowChanged;
        _state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.IsCheckingAppUpdates) or nameof(AppState.AppUpdatesCheckedUtc)
                or nameof(AppState.IsWingetMissing) or nameof(AppState.AppUpdatesProblem)) RaiseDerived();
        };
        Rebuild();
    }

    public bool IsChecking => _state.IsCheckingAppUpdates;
    public bool IsBusy => IsChecking || IsUpdating;
    public bool HasChecked => _state.AppUpdatesCheckedUtc is not null;
    public bool HasUpdates => Visible.Count > 0;
    public bool IsFirstCheck => !HasChecked && IsChecking && !IsWingetMissing;
    public bool IsWingetMissing => _state.IsWingetMissing;
    public bool HasProblem => _state.AppUpdatesProblem is not null && !IsChecking;
    public string ProblemText => _state.AppUpdatesProblem ?? "";
    public bool IsUpToDate => HasChecked && !IsChecking && !HasUpdates && !IsWingetMissing;
    public bool ShowList => HasUpdates && !IsWingetMissing;

    private IEnumerable<AppUpdateViewModel> Offered => _state.AppUpdates.Where(u => u.CanSelect);
    private IEnumerable<AppUpdateViewModel> Selected => Offered.Where(u => u.IsSelected);
    public int SelectedCount => Selected.Count();
    public bool HasOffered => Offered.Any();
    public bool CanUpdate => SelectedCount > 0 && !IsBusy && !IsWingetMissing;
    public string UpdateButtonText => IsUpdating ? Progress
        : SelectedCount == 0 ? "Update Selected"
        : $"Update {Format.Count(SelectedCount, "App", "Apps")}";

    public string Summary
    {
        get
        {
            if (IsWingetMissing) return "winget isn't available";
            if (!HasChecked) return IsChecking ? "Checking…" : "Not checked yet";
            // Rows just updated stay, marked Updated, until the next check.
            var all = _state.AppUpdates.Where(u => !u.IsUpdated).ToList();
            if (all.Count == 0) return IsChecking ? "Checking…" : "Everything is up to date";
            var parts = new List<string> { Format.Count(all.Count, "update", "updates") };
            var themselves = all.Count(u => u.IsOffered && u.UpdatesItself);
            if (themselves > 0) parts.Add($"{themselves:N0} update themselves");
            var admin = all.Count(u => u.NeedsAdministrator);
            if (admin > 0) parts.Add($"{admin:N0} need admin");
            var notOffered = all.Count(u => !u.IsOffered);
            if (notOffered > 0) parts.Add($"{notOffered:N0} can't be updated here");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Checked when every update that can be picked is.</summary>
    public bool? SelectAllState
    {
        get
        {
            var offered = Offered.ToList();
            if (offered.Count == 0) return false;
            var selected = offered.Count(u => u.IsSelected);
            return selected == 0 ? false : selected == offered.Count ? true : null;
        }
    }

    public void ToggleAll()
    {
        var select = SelectAllState != true;
        foreach (var row in Offered) row.IsSelected = select;
    }

    /// <summary>The first time the view opens, ask winget.</summary>
    public Task CheckIfNeverCheckedAsync() => HasChecked || IsChecking ? Task.CompletedTask : CheckAsync();

    public Task CheckAsync() => _state.CheckAppUpdatesAsync();

    public IReadOnlyList<AppUpdateViewModel> SelectedUpdates() => Selected.ToList();

    public async Task UpdateAsync(IReadOnlyList<AppUpdateViewModel> rows)
    {
        IsUpdating = true;
        IsResultOpen = false;
        RaiseDerived();
        try
        {
            var results = await _state.UpdateAppsAsync(rows, (index, row) =>
            {
                Progress = $"Updating {index + 1} of {rows.Count}…";
                RaiseDerived();
            });
            var updated = results.Where(r => r.Updated).ToList();
            ResultFailures.Clear();
            foreach (var failed in results.Where(r => !r.Updated)) ResultFailures.Add(new AppProblem(failed.Update.Name, failed.Problem ?? ""));
            ResultHasFailures = ResultFailures.Count > 0;
            var restart = updated.Count(r => r.NeedsRestart);
            ResultTitle = updated.Count == 0 ? "Nothing was updated" : $"Updated {Format.Count(updated.Count, "app", "apps")}";
            ResultMessage = updated.Count == 0
                ? "The reasons are below."
                : (ResultHasFailures ? "Some apps weren't updated." : "")
                    + (restart > 0 ? $" Restart your PC to finish updating {(restart == 1 ? "one of them" : $"{restart} of them")}." : "");
            ResultMessage = ResultMessage.Trim();
            IsResultOpen = true;
        }
        finally
        {
            IsUpdating = false;
            Progress = "";
            RaiseDerived();
        }
    }

    private void OnUpdatesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (AppUpdateViewModel row in e.NewItems ?? Array.Empty<AppUpdateViewModel>()) row.PropertyChanged += OnRowChanged;
        foreach (AppUpdateViewModel row in e.OldItems ?? Array.Empty<AppUpdateViewModel>()) row.PropertyChanged -= OnRowChanged;
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var row in _state.AppUpdates) row.PropertyChanged += OnRowChanged;
        }
        Rebuild();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppUpdateViewModel.IsSelected) or nameof(AppUpdateViewModel.Status)) RaiseDerived();
    }

    /// <summary>What can be updated first, then what updates itself, then what can't be updated here.</summary>
    private void Rebuild()
    {
        Visible.ReplaceAll(_state.AppUpdates
            .OrderBy(u => !u.IsOffered)
            .ThenBy(u => u.UpdatesItself)
            .ThenBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase));
        RaiseDerived();
    }

    private void RaiseDerived()
    {
        foreach (var name in new[]
        {
            nameof(IsChecking), nameof(IsBusy), nameof(HasChecked), nameof(HasUpdates), nameof(IsFirstCheck), nameof(IsWingetMissing),
            nameof(HasProblem), nameof(ProblemText), nameof(IsUpToDate), nameof(ShowList), nameof(SelectedCount), nameof(HasOffered),
            nameof(CanUpdate), nameof(UpdateButtonText), nameof(Summary), nameof(SelectAllState),
        })
        {
            OnPropertyChanged(name);
        }
    }
}
