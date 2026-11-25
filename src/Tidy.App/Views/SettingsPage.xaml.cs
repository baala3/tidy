using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Tidy.App.Services;
using Tidy.Core.Licensing;
using Tidy.Core.Scheduling;
using Tidy.Core.Settings;

namespace Tidy.App.Views;

public sealed partial class SettingsPage : Page
{
    /// <summary>False while the page sets its own controls, so that doesn't count as the user changing them.</summary>
    private bool _ready;

    /// <summary>Set before navigating here from the upgrade dialog's Enter Key, so the page opens ready for a paste.</summary>
    public static bool FocusKeyOnLoad { get; set; }

    public SettingsPage()
    {
        InitializeComponent();
        var settings = App.State.Settings;
        ThemeBox.SelectedIndex = (int)settings.Appearance;
        StaleBox.SelectedIndex = Math.Max(0, Array.IndexOf(AppSettings.StaleOptionsDays, settings.StaleDays));
        AutoCleanBox.SelectedIndex = (int)settings.AutoClean;
        LowSpaceSwitch.IsOn = settings.LowSpaceAlerts;
        ShowLastClean();
        UpdatesSwitch.IsOn = settings.CheckForUpdates;
        ShowLicense();
        if (App.License.Problem.Length > 0) ShowLicenseProblem("Your saved key doesn't unlock Pro", App.License.Problem, InfoBarSeverity.Warning);
        ScheduleStopped.IsOpen = settings.AutoCleanStoppedWithoutPro;
        _ready = true;
        Loaded += (_, _) =>
        {
            if (!FocusKeyOnLoad) return;
            FocusKeyOnLoad = false;
            FocusKey();
        };
    }

    /// <summary>Puts the cursor in the key box, or on Remove Key if this copy is Pro already.</summary>
    public void FocusKey()
    {
        if (KeyEntry.Visibility == Visibility.Visible) KeyBox.Focus(FocusState.Programmatic);
        else RemoveKeyButton.Focus(FocusState.Programmatic);
        KeyEntry.StartBringIntoView();
    }

    private void ShowLicense()
    {
        var state = App.License;
        var license = state.License;
        var paste = "Paste the key from your purchase email to unlock Pro. Tidy checks it on this PC, without going online.";
        EditionTitle.Text = license is not null ? "Tidy Pro" : state.IsTrial ? "Tidy Pro Trial" : "Tidy Free";
        EditionDetail.Text = license is not null
            ? $"Licensed to {license.Email}. Bought {license.Purchased.ToString("MMMM d, yyyy", CultureInfo.CurrentCulture)}, for Tidy {license.Major}."
            : state.IsTrial
            ? $"Every Pro feature is on for {DaysLeft(state.TrialDaysLeft)}, until {LocalDate(state.TrialEndsUtc!.Value)}. After that, scanning stays free and Pro is {LicenseState.Price}, paid once."
            : state.TrialEnded
            ? $"Your week of Pro ended on {LocalDate(state.TrialEndsUtc!.Value)}. Pro is {LicenseState.Price}, paid once. {paste}"
            : $"Pro is {LicenseState.Price}, paid once. {paste}";
        BuyButton.Visibility = KeyEntry.Visibility = license is null ? Visibility.Visible : Visibility.Collapsed;
        RemoveKeyButton.Visibility = license is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string DaysLeft(int days) => days == 1 ? "1 more day" : $"{days} more days";

    private static string LocalDate(DateTime utc) => utc.ToLocalTime().ToString("MMMM d", CultureInfo.CurrentCulture);

    private void ShowLicenseProblem(string title, string message, InfoBarSeverity severity)
    {
        LicenseProblem.Title = title;
        LicenseProblem.Message = message;
        LicenseProblem.Severity = severity;
        LicenseProblem.IsOpen = true;
    }

    private void OnBuyClick(object sender, RoutedEventArgs e) => Shell.OpenUrl(LicenseState.BuyUrl);

    private void OnKeyChanged(object sender, TextChangedEventArgs e)
    {
        UnlockButton.IsEnabled = KeyBox.Text.Trim().Length > 0;
        if (LicenseProblem.Severity == InfoBarSeverity.Error) LicenseProblem.IsOpen = false;
    }

    // A key can wrap across lines in an email, and a single-line box would keep only the first one.
    private async void OnKeyPaste(object sender, TextControlPasteEventArgs e)
    {
        e.Handled = true;
        var clipboard = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
        if (!clipboard.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
        var text = await clipboard.GetTextAsync();
        KeyBox.SelectedText = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        KeyBox.SelectionStart += KeyBox.SelectionLength;
        KeyBox.SelectionLength = 0;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || !UnlockButton.IsEnabled) return;
        e.Handled = true;
        Unlock();
    }

    private void OnUnlockClick(object sender, RoutedEventArgs e) => Unlock();

    private void Unlock()
    {
        if (App.License.Activate(KeyBox.Text) is { } problem)
        {
            ShowLicenseProblem("That key didn't unlock Pro", problem, InfoBarSeverity.Error);
            // So pasting the key again replaces it rather than adding to it.
            KeyBox.Focus(FocusState.Programmatic);
            KeyBox.SelectAll();
            return;
        }
        LicenseProblem.IsOpen = false;
        KeyBox.Text = "";
        ShowLicense();
        if (ScheduleStopped.IsOpen) ScheduleStopped.IsOpen = false;
        // The key box is gone now; keep focus in this card rather than let it fall to the next one.
        RemoveKeyButton.Focus(FocusState.Programmatic);
    }

    private async void OnRemoveKeyClick(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.ConfirmRemoveLicenseAsync(XamlRoot)) return;
        App.License.Remove();
        LicenseProblem.IsOpen = false;
        ShowLicense();
        if (!await App.State.EnforceEntitlementsAsync(App.License.IsPro)) return;
        _ready = false;
        AutoCleanBox.SelectedIndex = (int)App.State.Settings.AutoClean;
        _ready = true;
        ScheduleStopped.IsOpen = true;
        ShowLastClean();
    }

    private void OnScheduleStoppedClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (!App.State.Settings.AutoCleanStoppedWithoutPro) return;
        App.State.Settings.AutoCleanStoppedWithoutPro = false;
        App.State.SaveSettings();
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        App.State.Settings.Appearance = (AppearanceMode)ThemeBox.SelectedIndex;
        App.State.SaveSettings();
        App.Window.ApplyAppearance(App.State.Settings.Appearance);
    }

    private async void OnStaleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        App.State.Settings.StaleDays = AppSettings.StaleOptionsDays[StaleBox.SelectedIndex];
        App.State.SaveSettings();
        await App.State.ScanProjectsAsync();
    }

    private async void OnAutoCleanChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var settings = App.State.Settings;
        var before = settings.AutoClean;
        var schedule = (CleanSchedule)AutoCleanBox.SelectedIndex;
        if (schedule != CleanSchedule.Off && !await UpgradeDialog.AllowsAsync(XamlRoot, Feature.AutomaticCleaning))
        {
            _ready = false;
            AutoCleanBox.SelectedIndex = (int)before;
            _ready = true;
            return;
        }
        settings.AutoClean = schedule;
        if (schedule != CleanSchedule.Off) ScheduleStopped.IsOpen = false;
        await ApplyBackgroundTaskAsync(() =>
        {
            settings.AutoClean = before;
            AutoCleanBox.SelectedIndex = (int)before;
        });
    }

    private async void OnLowSpaceToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var settings = App.State.Settings;
        settings.LowSpaceAlerts = LowSpaceSwitch.IsOn;
        await ApplyBackgroundTaskAsync(() =>
        {
            settings.LowSpaceAlerts = !LowSpaceSwitch.IsOn;
            LowSpaceSwitch.IsOn = settings.LowSpaceAlerts;
        });
    }

    /// <summary>Saves the change and creates or removes the task to match. If that fails, the change is undone.</summary>
    private async Task ApplyBackgroundTaskAsync(Action undo)
    {
        AutoCleanBox.IsEnabled = LowSpaceSwitch.IsEnabled = false;
        var problem = await App.State.ApplyBackgroundTaskAsync();
        if (problem is not null)
        {
            _ready = false;
            undo();
            _ready = true;
        }
        App.State.SaveSettings();
        ScheduleProblem.Message = problem ?? "";
        ScheduleProblem.IsOpen = problem is not null;
        AutoCleanBox.IsEnabled = LowSpaceSwitch.IsEnabled = true;
        ShowLastClean();
    }

    private void ShowLastClean()
    {
        var settings = App.State.Settings;
        var last = BackgroundState.Load(App.State.Locations.TidyData).LastCleanUtc;
        LastCleanText.Visibility = settings.AutoClean == CleanSchedule.Off && last is null ? Visibility.Collapsed : Visibility.Visible;
        var parts = new List<string>
        {
            last is { } when ? $"Last automatic clean: {Day(when)}." : "No automatic clean yet. The first one runs within the hour.",
        };
        if (last is not null && ScheduledClean.DueUtc(settings.AutoClean, last) is { } due) parts.Add($"Next: {Day(due)}.");
        LastCleanText.Text = string.Join(" ", parts);
    }

    private static string Day(DateTime utc) => utc.ToLocalTime().ToString("MMMM d", CultureInfo.CurrentCulture);

    private void OnUpdatesToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready || App.State.Settings.CheckForUpdates == UpdatesSwitch.IsOn) return;
        App.State.Settings.CheckForUpdates = UpdatesSwitch.IsOn;
        App.State.SaveSettings();
        App.Updates.ApplySchedule();
    }
}
