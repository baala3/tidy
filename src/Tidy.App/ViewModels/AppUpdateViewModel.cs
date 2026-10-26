using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Tidy.App.Services;
using Tidy.Core.AppUpdates;

namespace Tidy.App.ViewModels;

public enum AppUpdateStatus
{
    Ready,
    Waiting,
    Downloading,
    Installing,
    Updated,
    Failed,
}

public sealed partial class AppUpdateViewModel(AppUpdate update) : ObservableObject
{
    public AppUpdate Update { get; } = update;

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial ImageSource? Icon { get; private set; }
    [ObservableProperty] public partial AppUpdateStatus Status { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    /// <summary>The same app in the Apps list, when Tidy lists it there.</summary>
    public AppViewModel? App { get; private set; }

    /// <summary>One installed app: the same package can be installed for the user and for everyone.</summary>
    public string Key => $"{Update.PackageId}|{string.Join(",", Update.InstalledCodes)}";
    public string Name => Update.Name;
    public bool IsOffered => Update.IsOffered;
    public bool CanSelect => IsOffered && Status is AppUpdateStatus.Ready or AppUpdateStatus.Failed;
    public bool UpdatesItself => Update.IsOffered && Update.SelfUpdate != SelfUpdate.None;
    public bool NeedsAdministrator => Update.IsOffered && Update.NeedsAdministrator;
    public bool IsRunning => App?.App.IsRunning == true;
    public bool HasNoIcon => Icon is null;
    public Uri? ReleaseNotesUri => Uri.TryCreate(Update.ReleaseNotesUrl, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri : null;
    public bool HasReleaseNotes => ReleaseNotesUri is not null && Status == AppUpdateStatus.Ready;
    public bool HasStatus => Status != AppUpdateStatus.Ready;
    public bool IsUpdated => Status == AppUpdateStatus.Updated;
    public bool IsWorking => Status is AppUpdateStatus.Downloading or AppUpdateStatus.Installing;

    /// <summary>"AutoHotkey Foundation LLC · 2.0.30 → 2.0.31".</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (Update.Publisher.Length > 0) parts.Add(Update.Publisher);
            parts.Add($"{Update.InstalledVersion} → {Update.AvailableVersion}");
            // The usual source goes without saying; another one, like a company's, is worth showing.
            if (!Update.Source.Equals("winget", StringComparison.OrdinalIgnoreCase)) parts.Add($"from {Update.Source}");
            return string.Join(" · ", parts);
        }
    }

    public string Explanation =>
        Update.NotOfferedReason
        ?? (Update.SelfUpdate switch
        {
            SelfUpdate.App => "It updates itself, so it isn't picked. Update it here if it's behind.",
            SelfUpdate.Store => "The Microsoft Store keeps it up to date, so it isn't picked.",
            SelfUpdate.None => null,
            _ => throw new ArgumentOutOfRangeException(nameof(Update)),
        })
        ?? (IsRunning ? "Open now. Its installer may close it, so save your work first." : "");

    public bool HasExplanation => Explanation.Length > 0;

    public string Problem { get; private set; } = "";

    public void Link(AppViewModel? app)
    {
        App = app;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(Explanation));
        OnPropertyChanged(nameof(HasExplanation));
        // The list is short, and the link can arrive after the row was first shown.
        LoadIcon();
    }

    public void SetWaiting() => Set(AppUpdateStatus.Waiting, "Waiting…");

    public void SetProgress(UpdateProgress progress)
    {
        switch (progress.Stage)
        {
            case UpdateStage.Waiting:
                Set(AppUpdateStatus.Waiting, "Starting…");
                break;
            case UpdateStage.Downloading:
                Set(AppUpdateStatus.Downloading, progress.Fraction is { } done
                    ? $"Downloading {(done * 100).ToString("0", CultureInfo.CurrentCulture)}%"
                    : "Downloading…");
                break;
            case UpdateStage.Installing:
                Set(AppUpdateStatus.Installing, "Installing…");
                break;
            case UpdateStage.Finishing:
                Set(AppUpdateStatus.Installing, "Finishing…");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(progress));
        }
    }

    public void SetResult(AppUpdateResult result)
    {
        Problem = result.Problem ?? "";
        if (result.Updated)
        {
            IsSelected = false;
            Set(AppUpdateStatus.Updated, result.NeedsRestart ? "Updated, restart to finish" : "Updated");
        }
        else
        {
            Set(AppUpdateStatus.Failed, "Not updated");
        }
    }

    private void Set(AppUpdateStatus status, string text)
    {
        Status = status;
        StatusText = text;
    }

    partial void OnStatusChanged(AppUpdateStatus value)
    {
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(HasReleaseNotes));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(IsUpdated));
        OnPropertyChanged(nameof(IsWorking));
    }

    private bool _iconRequested;

    /// <summary>Loads the app's icon from its Apps row the first time its row is shown.</summary>
    public async void LoadIcon()
    {
        if (_iconRequested || App?.App.IconPath is not { } path) return;
        _iconRequested = true;
        Icon = await ShellIcons.ImageAsync(path, 64);
        OnPropertyChanged(nameof(HasNoIcon));
    }
}
