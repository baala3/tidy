using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tidy.App.Services;
using Tidy.App.ViewModels;

namespace Tidy.App.Views;

/// <summary>Every installed app, to uninstall: the first view on the Apps page.</summary>
public sealed partial class InstalledAppsView : UserControl
{
    public AppsViewModel Vm { get; } = App.Apps;

    public InstalledAppsView()
    {
        InitializeComponent();
        SortBox.ItemsSource = AppsViewModel.SortOptions;
        SortBox.SelectedIndex = Vm.SortIndex;
    }

    // x:Bind function bindings. Instance methods: the generated code calls them on the view.
    public bool Not(bool value) => !value;

    public Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public bool? IsFilter(AppFilter filter, int which) => (int)filter == which;

    public InfoBarSeverity ResultSeverity(bool hasFailures) => hasFailures ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    private void OnFilterAll(object sender, RoutedEventArgs e) => SetFilter(AppFilter.All);
    private void OnFilterPreinstalled(object sender, RoutedEventArgs e) => SetFilter(AppFilter.Preinstalled);
    private void OnFilterUnused(object sender, RoutedEventArgs e) => SetFilter(AppFilter.Unused);

    private void SetFilter(AppFilter filter)
    {
        Vm.Filter = filter;
        Bindings.Update();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e) => Vm.SortIndex = Math.Max(0, SortBox.SelectedIndex);

    // The chips, a usable search box and the sort box don't fit on one line in a narrow window,
    // so search and sort move to a line of their own below the chips.
    private const double MinSearchWidth = 200;

    private void OnFilterRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        FilterChips.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var oneLine = FilterChips.DesiredSize.Width + MinSearchWidth + SortBox.MinWidth + 16;
        var wrap = e.NewSize.Width < oneLine;
        Grid.SetRow(SearchBox, wrap ? 1 : 0);
        Grid.SetColumn(SearchBox, wrap ? 0 : 1);
        Grid.SetColumnSpan(SearchBox, wrap ? 2 : 1);
        SearchBox.HorizontalAlignment = wrap ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        SearchBox.Width = wrap ? 280 : double.NaN;
        Grid.SetRow(SortBox, wrap ? 1 : 0);
    }

    private void OnSelectSafe(object sender, RoutedEventArgs e)
    {
        Vm.ToggleSafeExtras();
        SelectSafe.IsChecked = Vm.SelectSafeExtrasState;
    }

    private void OnRowCheckClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: AppViewModel app } box) app.IsSelected = box.IsChecked == true;
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AppViewModel app) app.IsSelected = !app.IsSelected;
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is AppViewModel app) app.LoadIcon();
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await Vm.ScanAsync();

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        var apps = Vm.SelectedApps();
        if (apps.Count == 0) return;
        if (await ConfirmDialog.ConfirmAppsAsync(XamlRoot, apps)) await Vm.RemoveAsync(apps);
    }

    private void OnReviewLeftovers(object sender, RoutedEventArgs e)
    {
        App.Leftovers.Filter = LeftoverFilter.JustRemoved;
        App.Window.NavigateTo("leftovers");
    }

    private void OnOpenPrivacy(object sender, RoutedEventArgs e) => Shell.OpenUrl("ms-settings:privacy-general");
}
