using Microsoft.UI.Xaml.Controls;

namespace Tidy.App.Views;

/// <summary>Installed apps to uninstall, and updates for them through winget, one view at a time.</summary>
public sealed partial class AppsPage : Page
{
    /// <summary>The view picked last, so coming back to the page shows it again.</summary>
    private static int _mode;

    private readonly Dictionary<string, UserControl> _views = [];

    public AppsPage()
    {
        InitializeComponent();
        Modes.SelectedItem = Modes.Items[_mode];
    }

    private void OnModeChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not { Tag: string tag }) return;
        _mode = sender.Items.IndexOf(sender.SelectedItem);
        if (!_views.TryGetValue(tag, out var view))
        {
            view = tag switch
            {
                "updates" => new AppUpdatesView(),
                _ => new InstalledAppsView(),
            };
            _views[tag] = view;
        }
        ModeHost.Content = view;
    }
}
