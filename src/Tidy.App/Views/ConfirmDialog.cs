using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tidy.App.Services;
using Tidy.App.ViewModels;

namespace Tidy.App.Views;

/// <summary>
/// The review step before anything moves. It lists every row with its size, calls out
/// Check First rows, and defaults to Cancel, so a stray Enter never cleans.
/// </summary>
public static class ConfirmDialog
{
    public static Task<bool> ConfirmCleanAsync(XamlRoot root, IReadOnlyList<ItemViewModel> items)
    {
        var rows = items.OrderByDescending(i => i.SizeBytes)
            .Select(i => (Title: i.Item.ProjectName is { } project ? $"{i.Title} · {project}" : i.Title, i.SizeBytes, i.IsCheckFirst));
        var checkFirst = items.Count(i => i.IsCheckFirst);
        var note = checkFirst == 0
            ? "Everything here is Safe to Clean: its app rebuilds it by itself."
            : $"{Format.Count(checkFirst, "item is", "items are")} marked Check First. They come back, but it can cost time, a download or a sign-in. Read their notes if you are unsure.";
        if (items.Any(i => i.Item.IsDeviceBackup))
        {
            note += " A device backup doesn't rebuild itself: it comes back only from the Recycle Bin, or by backing up that device again.";
        }
        return ShowAsync(root,
            $"Move {Format.Count(items.Count, "item", "items")} to the Recycle Bin?",
            rows, items.Sum(i => i.SizeBytes), note);
    }

    public static Task<bool> ConfirmLargeFilesAsync(XamlRoot root, IReadOnlyList<LargeFileViewModel> files) =>
        ShowAsync(root,
            $"Move {Format.Count(files.Count, "file", "files")} to the Recycle Bin?",
            files.OrderByDescending(f => f.SizeBytes).Select(f => (f.Name, f.SizeBytes, false)),
            files.Sum(f => f.SizeBytes),
            "These are your own files. Tidy only moves them to the Recycle Bin, so you can restore any of them until you empty it.");

    public static Task<bool> ConfirmDuplicatesAsync(XamlRoot root, IReadOnlyList<Core.Deletion.DuplicateRemoval> removals, IEnumerable<DuplicateGroupViewModel> groups)
    {
        var copies = groups.SelectMany(g => g.Copies).ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
        var rows = removals.Select(r => copies[r.Path]).OrderByDescending(c => c.SizeBytes).ToList();
        return ShowAsync(root,
            $"Move {Format.Count(rows.Count, "copy", "copies")} to the Recycle Bin?",
            rows.Select(c => ($"{c.Name} · {c.Copy.File.SourceLabel}", c.SizeBytes, false)),
            rows.Sum(c => c.SizeBytes),
            "One copy of each file stays where it is. Right before moving a copy, Tidy compares it byte for byte with the one that stays, and leaves it alone if anything changed.");
    }

    public static Task<bool> ConfirmPhotosAsync(XamlRoot root, IReadOnlyList<Core.Deletion.PhotoRemoval> removals, IEnumerable<PhotoViewModel> photos, PhotoGroupsMode mode)
    {
        var rows = Rows(removals, photos);
        return ShowAsync(root,
            $"Move {Format.Count(rows.Count, "file", "files")} to the Recycle Bin?",
            rows.Select(p => ($"{p.Name} · {p.Media.File.SourceLabel}", p.SizeBytes, false)),
            rows.Sum(p => p.SizeBytes),
            mode switch
            {
                PhotoGroupsMode.Similar => "These look like the photo kept in their group, but they are not exact copies, so check the thumbnails. One photo of each group stays where it is. Tidy leaves alone any file that changed since the scan.",
                PhotoGroupsMode.Messaging => "These are copies a messaging app saved. The file they match, kept outside the app's folders, stays where it is. Tidy leaves alone any file that changed since the scan.",
                _ => throw new ArgumentOutOfRangeException(nameof(mode)),
            });
    }

    public static Task<bool> ConfirmScreenshotsAsync(XamlRoot root, IReadOnlyList<Core.Deletion.PhotoRemoval> removals, IEnumerable<PhotoViewModel> photos)
    {
        var rows = Rows(removals, photos);
        return ShowAsync(root,
            $"Move {Format.Count(rows.Count, "screenshot", "screenshots")} to the Recycle Bin?",
            rows.Select(p => ($"{p.Name} · {p.Media.File.SourceLabel}", p.SizeBytes, false)),
            rows.Sum(p => p.SizeBytes),
            "These are your own screenshots, with no other copy. Tidy only moves them to the Recycle Bin, so you can restore any of them until you empty it.");
    }

    private static List<PhotoViewModel> Rows(IReadOnlyList<Core.Deletion.PhotoRemoval> removals, IEnumerable<PhotoViewModel> photos)
    {
        var byPath = photos.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        return removals.Select(r => byPath[r.Path]).OrderByDescending(p => p.SizeBytes).ToList();
    }

    public static Task<bool> ConfirmInstallersAsync(XamlRoot root, IReadOnlyList<InstallerViewModel> installers) =>
        ShowAsync(root,
            $"Move {Format.Count(installers.Count, "installer", "installers")} to the Recycle Bin?",
            installers.OrderByDescending(i => i.SizeBytes).Select(i => (i.Name, i.SizeBytes, i.IsNewer)),
            installers.Sum(i => i.SizeBytes),
            installers.Any(i => i.IsNewer)
                ? "The apps stay installed. Installers marked Check First are newer than what you have, so you may still want to run them."
                : "The apps stay installed. Only these installer files move, and you can restore any of them from the Recycle Bin.");

    public static Task<bool> ConfirmLeftoversAsync(XamlRoot root, IReadOnlyList<LeftoverViewModel> leftovers) =>
        ShowAsync(root,
            $"Move {Format.Count(leftovers.Count, "folder", "folders")} to the Recycle Bin?",
            leftovers.OrderByDescending(l => l.SizeBytes).Select(l => ($"{l.Name} · {l.Folder.AppName}", l.SizeBytes, true)),
            leftovers.Sum(l => l.SizeBytes),
            "The apps these came from are gone, but a folder can still hold something you want, like settings or files you made in the app. Right before moving each one, Tidy checks again that no installed or running app uses it.");

    public static Task<bool> ConfirmFreeUpAsync(XamlRoot root, IReadOnlyList<LargeFileViewModel> files) =>
        ShowAsync(root,
            $"Keep {Format.Count(files.Count, "file", "files")} in OneDrive only?",
            files.OrderByDescending(f => f.SizeBytes).Select(f => (f.Name, f.SizeBytes, false)),
            files.Sum(f => f.SizeBytes),
            "Nothing is deleted. Each file stays in OneDrive and in File Explorer, and downloads again when you open it, so you need to be online then. Tidy checks right before each one that OneDrive has it fully synced.",
            primary: "Free Up Space",
            summary: $"Frees about {Format.Bytes(files.Sum(f => f.SizeBytes))} on this PC.");

    public static Task<bool> ConfirmCompactAsync(XamlRoot root, IReadOnlyList<VirtualDiskViewModel> disks, IReadOnlyList<string> runningDistros, bool dockerRunning)
    {
        var stops = new List<string>();
        if (runningDistros.Count > 0) stops.Add($"running Linux distros stop ({string.Join(", ", runningDistros)})");
        if (dockerRunning) stops.Add("Docker Desktop quits");
        var what = stops.Count == 0
            ? "WSL shuts down while Tidy compacts."
            : $"WSL shuts down while Tidy compacts: {string.Join(", and ", stops)}. Save your work in them first.";
        var total = disks.Sum(d => d.Disk.KnownReclaimableBytes);
        var trimmed = disks.Any(d => d.SizeAfterTrim) ? " Docker's disk is trimmed first, so what it gives back shows afterwards." : "";
        return ShowAsync(root,
            $"Compact {Format.Count(disks.Count, "disk", "disks")}?",
            disks.OrderByDescending(d => d.Disk.KnownReclaimableBytes).Select(d => (d.Name, d.Disk.KnownReclaimableBytes, false)),
            total,
            $"{what} Nothing inside the disks changes. A large disk can take a few minutes.{trimmed}",
            primary: "Compact",
            summary: total > 0 ? $"Gives back at least {Format.Bytes(total)}." : "Gives back what the disks no longer use.");
    }

    public static Task<bool> ConfirmWindowsCleanupAsync(XamlRoot root, IReadOnlyList<WindowsCleanupItemViewModel> items)
    {
        var total = items.Sum(i => i.SizeBytes ?? 0);
        var checkFirst = items.Where(i => i.IsCheckFirst).Select(i => i.Name).ToList();
        var note = "Windows' own Disk Cleanup removes these, and they can't go to the Recycle Bin. Windows asks for permission first.";
        if (checkFirst.Count > 0) note += $" Read the notes on {string.Join(" and ", checkFirst)}: afterwards some things can't be undone.";
        return ShowAsync(root,
            $"Clean {Format.Count(items.Count, "item", "items")} for good?",
            items.OrderByDescending(i => i.SizeBytes).Select(i => (i.Name, i.SizeBytes ?? 0, i.IsCheckFirst)),
            total,
            note,
            primary: "Clean",
            summary: $"Frees about {Format.Bytes(total)}.");
    }

    public static Task<bool> ConfirmAppsAsync(XamlRoot root, IReadOnlyList<AppViewModel> apps)
    {
        var store = apps.Count(a => a.App.Kind == Core.Apps.AppKind.Store);
        var desktop = apps.Count - store;
        var notes = new List<string> { "Uninstalled apps can't go to the Recycle Bin." };
        if (store > 0) notes.Add("Store apps are removed for your account. You can reinstall them from the Microsoft Store.");
        if (desktop > 0) notes.Add("Each desktop app opens its own uninstaller, one at a time. Windows may ask for permission.");
        return ShowAsync(root,
            $"Uninstall {Format.Count(apps.Count, "app", "apps")}?",
            apps.OrderByDescending(a => a.SizeBytes).Select(a => (a.Name, a.SizeBytes, a.IsCheckFirst)),
            apps.Sum(a => a.SizeBytes),
            string.Join(" ", notes),
            primary: "Uninstall",
            summary: $"Frees about {Format.Bytes(apps.Sum(a => a.SizeBytes))}.");
    }

    public static Task<bool> ConfirmUpdatesAsync(XamlRoot root, IReadOnlyList<AppUpdateViewModel> updates)
    {
        var notes = new List<string> { "Each app's own installer runs, one at a time, as if you had downloaded the new version yourself." };
        var admin = updates.Count(u => u.NeedsAdministrator);
        if (admin > 0) notes.Add($"{Format.Count(admin, "update installs", "updates install")} for everyone on this PC, so Windows asks for permission.");
        if (updates.Any(u => u.IsRunning)) notes.Add("Apps that are open may close while they update, so save your work first.");
        notes.Add("Updating accepts the apps' license terms, as installing them did.");
        return ShowListAsync(root,
            $"Update {Format.Count(updates.Count, "app", "apps")}?",
            updates.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(u => (u.Name, $"{u.Update.InstalledVersion} → {u.Update.AvailableVersion}", u.NeedsAdministrator ? "Needs Admin" : null)),
            "winget downloads each update from its source.",
            string.Join(" ", notes),
            primary: "Update",
            destructive: false);
    }

    private static Task<bool> ShowAsync(XamlRoot root, string title, IEnumerable<(string Title, long Size, bool CheckFirst)> rows, long total, string note,
        string primary = "Move to Recycle Bin", string? summary = null) =>
        ShowListAsync(root, title,
            // An unknown size reads as nothing rather than "0 bytes".
            rows.Select(r => (r.Title, r.Size > 0 ? Format.Bytes(r.Size) : "", r.CheckFirst ? "Check First" : null)),
            summary ?? $"Frees about {Format.Bytes(total)}. You can restore anything from the Recycle Bin.",
            note, primary, destructive: true);

    private static async Task<bool> ShowListAsync(XamlRoot root, string title, IEnumerable<(string Title, string Detail, string? Tag)> rows, string summary, string note,
        string primary, bool destructive)
    {
        var resources = Application.Current.Resources;
        var list = new StackPanel { Spacing = 2 };
        foreach (var (rowTitle, detail, tagText) in rows)
        {
            var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            name.Children.Add(new TextBlock { Text = rowTitle, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 330 });
            if (tagText is not null)
            {
                var tag = new Border
                {
                    Padding = new Thickness(6, 1, 6, 1),
                    CornerRadius = new CornerRadius(4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = tagText, FontSize = 11, FontWeight = FontWeights.SemiBold },
                };
                tag.SetValue(Border.BackgroundProperty, Theme(root, "StatusCheckFillBrush"));
                ((TextBlock)tag.Child).Foreground = Theme(root, "StatusCheckTextBrush");
                name.Children.Add(tag);
            }
            grid.Children.Add(name);
            var detailText = new TextBlock { Text = detail, Foreground = Theme(root, "TextSecondaryBrush") };
            Grid.SetColumn(detailText, 1);
            grid.Children.Add(detailText);
            list.Children.Add(grid);
        }

        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(new TextBlock
        {
            Text = summary,
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(new Border
        {
            BorderBrush = Theme(root, "BorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
            Child = new ScrollViewer { Content = list, MaxHeight = 260 },
        });
        content.Children.Add(new TextBlock
        {
            Text = note,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Theme(root, "TextSecondaryBrush"),
            Style = (Style)resources["CaptionTextBlockStyle"],
        });

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
            Title = title,
            Content = content,
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            // A stray Enter never removes anything; it may start an update.
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
            PrimaryButtonStyle = (Style)resources[destructive ? "DestructiveButtonStyle" : "PrimaryButtonStyle"],
            CloseButtonStyle = (Style)resources["SecondaryButtonStyle"],
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static async Task<bool> ConfirmRemoveLicenseAsync(XamlRoot root)
    {
        var resources = Application.Current.Resources;
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
            Title = "Remove the license key?",
            Content = new TextBlock
            {
                Text = "Tidy goes back to Free on this PC. To unlock Pro again, paste the key from your purchase email.",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440,
            },
            PrimaryButtonText = "Remove Key",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)resources["DestructiveButtonStyle"],
            CloseButtonStyle = (Style)resources["SecondaryButtonStyle"],
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>A theme brush for whichever theme the window is showing, not the app's default.</summary>
    private static Brush Theme(XamlRoot root, string key)
    {
        var theme = (root.Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        var dictionaries = Application.Current.Resources.ThemeDictionaries;
        return (Brush)((ResourceDictionary)dictionaries[theme])[key];
    }
}
