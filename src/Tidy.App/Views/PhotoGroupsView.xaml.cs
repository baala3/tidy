using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tidy.App.Services;
using Tidy.App.ViewModels;
using Tidy.Core.Licensing;

namespace Tidy.App.Views;

/// <summary>Similar Photos or Messaging Apps: groups of look-alikes, each with the one to keep first.</summary>
public sealed partial class PhotoGroupsView : UserControl
{
    public PhotoGroupsViewModel Vm { get; }

    public PhotoGroupsView(PhotoGroupsViewModel vm)
    {
        Vm = vm;
        InitializeComponent();
        SimilarityBox.ItemsSource = PhotoGroupsViewModel.SimilarityOptions;
        SimilarityBox.SelectedIndex = Vm.SimilarityIndex;
        SortBox.ItemsSource = PhotoGroupsViewModel.SortOptions;
        SortBox.SelectedIndex = Vm.SortIndex;
        Loaded += (_, _) =>
        {
            // The setting is shared with the other photo view, which may have changed it.
            SimilarityBox.SelectedIndex = Vm.SimilarityIndex;
            Vm.EnsureScanned();
        };
    }

    // x:Bind function bindings. Instance methods: the generated code calls them on the control.
    public bool Not(bool value) => !value;

    public InfoBarSeverity ResultSeverity(bool hasFailures) =>
        hasFailures ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    private void OnSimilarityChanged(object sender, SelectionChangedEventArgs e) => Vm.SimilarityIndex = Math.Max(0, SimilarityBox.SelectedIndex);

    private void OnSortChanged(object sender, SelectionChangedEventArgs e) => Vm.SortIndex = Math.Max(0, SortBox.SelectedIndex);

    private void OnSelectExtras(object sender, RoutedEventArgs e)
    {
        Vm.ToggleExtras();
        SelectExtras.IsChecked = Vm.SelectExtrasState;
    }

    private async void OnRecycle(object sender, RoutedEventArgs e)
    {
        var removals = Vm.SelectedRemovals();
        if (removals.Count == 0) return;
        if (!await UpgradeDialog.AllowsAsync(XamlRoot, Vm.Mode == PhotoGroupsMode.Similar ? Feature.SimilarPhotos : Feature.MessagingApps)) return;
        if (await ConfirmDialog.ConfirmPhotosAsync(XamlRoot, removals, Vm.AllPhotos, Vm.Mode)) await Vm.RecycleAsync(removals);
    }

    private void OnOpenRecycleBin(object sender, RoutedEventArgs e) => Shell.OpenRecycleBin();
}
