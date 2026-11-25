using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tidy.App.Services;
using Tidy.Core.Licensing;

namespace Tidy.App.Views;

/// <summary>
/// What a Free user sees on a Pro action: what it does, the price, and how to get Pro. It only
/// ever answers a click, never appears on launch, and everything Tidy found stays visible.
/// </summary>
public static class UpgradeDialog
{
    /// <summary>True if this copy may use <paramref name="feature"/>; otherwise explains Pro and returns false.</summary>
    public static async Task<bool> AllowsAsync(XamlRoot root, Feature feature)
    {
        if (App.License.Allows(feature)) return true;
        await ShowAsync(root, feature);
        return false;
    }

    private static async Task ShowAsync(XamlRoot root, Feature feature)
    {
        var (title, what) = Describe(feature);
        var resources = Application.Current.Resources;
        var content = new StackPanel { Spacing = 12, MaxWidth = 440 };
        content.Children.Add(new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = (App.License.TrialEnded ? "Your week of Pro has ended. " : "") +
                   $"Tidy Pro is {LicenseState.Price}, paid once. It isn't a subscription, and scanning and seeing what Tidy finds stays free.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)resources["CaptionSecondaryStyle"],
        });
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
            Title = $"{title} is part of Tidy Pro",
            Content = content,
            PrimaryButtonText = "Buy Pro",
            SecondaryButtonText = "Enter Key",
            CloseButtonText = "Not Now",
            DefaultButton = ContentDialogButton.Primary,
            PrimaryButtonStyle = (Style)resources["PrimaryButtonStyle"],
            SecondaryButtonStyle = (Style)resources["SecondaryButtonStyle"],
            CloseButtonStyle = (Style)resources["SecondaryButtonStyle"],
        };
        switch (await dialog.ShowAsync())
        {
            case ContentDialogResult.Primary:
                Shell.OpenUrl(LicenseState.BuyUrl);
                break;
            case ContentDialogResult.Secondary:
                App.Window.ShowLicenseKey();
                break;
        }
    }

    private static (string Title, string What) Describe(Feature feature) => feature switch
    {
        Feature.FastScan => ("Fast scan",
            "A fast scan reads a whole NTFS drive's file table at once, so Space Map is ready in seconds and sees every folder, including ones a normal scan can't open."),
        Feature.SimilarPhotos => ("Removing similar photos",
            "Moves the look-alike photos you picked to the Recycle Bin, and keeps the one Tidy marked to keep in each group."),
        Feature.Screenshots => ("Removing old screenshots",
            "Moves the screenshots you picked to the Recycle Bin."),
        Feature.MessagingApps => ("Removing messaging app copies",
            "Moves the copies that messaging apps saved of photos you already have to the Recycle Bin."),
        Feature.StartupSwitches => ("Turning startup apps off",
            "Stops apps from starting with Windows, and turns them back on whenever you like."),
        Feature.AppUpdates => ("Updating apps",
            "Updates the apps you pick through winget, all from one place."),
        Feature.Leftovers => ("Removing leftovers",
            "Moves the folders that uninstalled apps left behind to the Recycle Bin."),
        Feature.VirtualDisks => ("Compacting WSL and Docker disks",
            "Shrinks WSL and Docker virtual disks, so space freed inside them comes back to Windows."),
        Feature.OneDrive => ("Freeing up OneDrive space",
            "Keeps the files you pick online only, so they stay in OneDrive but stop taking space on this PC."),
        Feature.AutomaticCleaning => ("Automatic cleaning",
            "Cleans the caches marked Safe to Clean every week or month, on its own, even while Tidy is closed."),
        _ => throw new ArgumentOutOfRangeException(nameof(feature)),
    };
}
