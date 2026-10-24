using Microsoft.UI.Xaml.Controls;

namespace Tidy.App.Views;

/// <summary>
/// Exact copies, look-alike photos, old screenshots and messaging app copies, one view at a
/// time. The photo views share one scan, which runs the first time any of them opens.
/// </summary>
public sealed partial class DuplicatesPage : Page
{
    /// <summary>The view picked last, so coming back to the page shows it again.</summary>
    private static int _mode;

    private readonly Dictionary<string, UserControl> _views = [];

    public DuplicatesPage()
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
                "similar" => new PhotoGroupsView(App.SimilarPhotos),
                "screenshots" => new ScreenshotsView(App.Screenshots),
                "messaging" => new PhotoGroupsView(App.MessagingCopies),
                _ => new ExactCopiesView(),
            };
            _views[tag] = view;
        }
        ModeHost.Content = view;
    }
}
