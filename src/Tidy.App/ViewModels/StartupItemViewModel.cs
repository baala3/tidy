using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Tidy.App.Services;
using Tidy.Core.Models;
using Tidy.Core.Startup;

namespace Tidy.App.ViewModels;

public sealed partial class StartupItemViewModel(StartupItem item) : ObservableObject
{
    public StartupItem Item { get; private set; } = item;

    [ObservableProperty] public partial bool IsEnabled { get; private set; } = item.IsEnabled;
    /// <summary>Being turned on or off right now.</summary>
    [ObservableProperty] public partial bool IsSwitching { get; set; }
    [ObservableProperty] public partial RunningCost? Running { get; private set; }
    [ObservableProperty] public partial SignInCost? AtSignIn { get; private set; }
    [ObservableProperty] public partial bool IsMeasured { get; private set; }
    [ObservableProperty] public partial ImageSource? Icon { get; private set; }

    /// <summary>
    /// What the row's switch shows. The switch is bound two-way to this, so a recycled row can
    /// never apply one item's switch to another: setting it only asks for a change, and the
    /// switch follows <see cref="IsEnabled"/> once Windows has made it.
    /// </summary>
    public bool IsOn
    {
        get => IsEnabled;
        set
        {
            if (value == IsEnabled || IsSwitching) return;
            if (SwitchRequested is { } request) request(this, value);
            // Until then, or if nobody listens, the switch shows what's true.
            OnPropertyChanged();
        }
    }

    /// <summary>The user flipped the switch: turn the entry on (true) or off (false).</summary>
    public event Action<StartupItemViewModel, bool>? SwitchRequested;

    public string Id => Item.Id;
    public string Name => Item.Name;
    public bool IsSafe => Item.Safety == SafetyLevel.Safe;
    public bool IsCheckFirst => Item.Safety == SafetyLevel.CheckFirst;
    public string Explanation => Item.Explanation;
    public bool HasNoIcon => Icon is null;
    public bool CanSwitch => !IsSwitching;
    public string SwitchName => $"{Name} starts with Windows";
    public string SwitchToolTip => Item.ForEveryone ? "Starts for everyone on this PC, so Windows asks for administrator permission" : "";

    public string SourceText => Item.Source switch
    {
        StartupSource.Registry => "Registry",
        StartupSource.StartupFolder => "Startup folder",
        StartupSource.StoreApp => "Store app",
        StartupSource.ScheduledTask => "Scheduled task",
        _ => throw new ArgumentOutOfRangeException(nameof(Item)),
    };

    /// <summary>"Valve Corporation · Registry · For everyone · Added Mar 3, 2026".</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (Item.Publisher.Length > 0) parts.Add(Item.Publisher);
            parts.Add(SourceText);
            if (Item.ForEveryone) parts.Add("For everyone on this PC");
            if (!IsEnabled && Item.TurnedOffUtc is { } off) parts.Add("Turned off " + Date(off));
            else if (Item.AddedUtc is { } added) parts.Add("Added " + Date(added));
            return string.Join(" · ", parts);
        }
    }

    public string CommandToolTip => Item.Command;

    /// <summary>"312 MB", or "Not running" once measured.</summary>
    public string MemoryText => Running is { } cost ? Format.Bytes(cost.MemoryBytes) : IsMeasured ? "Not running" : "Measuring…";
    public bool IsRunning => Running is not null;

    /// <summary>"0.4% CPU · 3 processes", averaged over the sample.</summary>
    public string CpuText => Running is { } cost
        ? $"{Format.Percent(cost.CpuFraction)} CPU" + (cost.Processes > 1 ? $" · {cost.Processes} processes" : "")
        : "";

    public bool HasSignIn => AtSignIn is not null;

    /// <summary>"At last sign-in: 1.2 s of CPU, 38 MB read from disk".</summary>
    public string SignInText => AtSignIn is { } cost
        ? $"At last sign-in: {Seconds(cost.CpuMilliseconds)} of CPU, {Format.Bytes(cost.DiskBytes)} read from disk"
        : "";

    public long SortableMemory => Running?.MemoryBytes ?? -1;
    public double SortableCpu => Running?.CpuFraction ?? -1;
    public long SortableSignIn => AtSignIn is { } cost ? cost.CpuMilliseconds : -1;

    public void Update(StartupItem item)
    {
        Item = item;
        IsEnabled = item.IsEnabled;
        OnPropertyChanged(string.Empty);
    }

    public void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        Item = Item with { IsEnabled = enabled, TurnedOffUtc = enabled ? null : DateTime.UtcNow };
        OnPropertyChanged(nameof(Subtitle));
    }

    public void SetRunning(RunningCost? cost)
    {
        Running = cost;
        IsMeasured = true;
        OnPropertyChanged(nameof(MemoryText));
        OnPropertyChanged(nameof(CpuText));
        OnPropertyChanged(nameof(IsRunning));
    }

    public void SetSignIn(SignInCost? cost)
    {
        AtSignIn = cost;
        OnPropertyChanged(nameof(HasSignIn));
        OnPropertyChanged(nameof(SignInText));
    }

    partial void OnIsSwitchingChanged(bool value) => OnPropertyChanged(nameof(CanSwitch));

    partial void OnIsEnabledChanged(bool value) => OnPropertyChanged(nameof(IsOn));

    private bool _iconRequested;

    /// <summary>Loads the program's own icon the first time its row is shown.</summary>
    public async void LoadIcon()
    {
        if (_iconRequested || Item.IconPath is not { } path) return;
        _iconRequested = true;
        Icon = await ShellIcons.ImageAsync(path, 64);
        OnPropertyChanged(nameof(HasNoIcon));
    }

    private static string Date(DateTime utc) => utc.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture);

    private static string Seconds(long milliseconds) =>
        milliseconds < 100 ? $"{milliseconds} ms" : (milliseconds / 1000.0).ToString(milliseconds < 10_000 ? "0.0" : "0", CultureInfo.CurrentCulture) + " s";
}
