using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tidy.App.Services;
using Tidy.App.ViewModels;
using Tidy.Core.Licensing;

namespace Tidy.App.Views;

/// <summary>Old screenshots, oldest first, each picked by hand.</summary>
public sealed partial class ScreenshotsView : UserControl
{
    public ScreenshotsViewModel Vm { get; }

    public ScreenshotsView(ScreenshotsViewModel vm)
    {
        Vm = vm;
        InitializeComponent();
        AgeBox.ItemsSource = ScreenshotsViewModel.AgeOptions;
        AgeBox.SelectedIndex = Vm.AgeIndex;
        Loaded += (_, _) => Vm.EnsureScanned();
    }

    // x:Bind function bindings. Instance methods: the generated code calls them on the control.
    public bool Not(bool value) => !value;

    public InfoBarSeverity ResultSeverity(bool hasFailures) =>
        hasFailures ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    private void OnAgeChanged(object sender, SelectionChangedEventArgs e) => Vm.AgeIndex = Math.Max(0, AgeBox.SelectedIndex);

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        Vm.ToggleAll();
        SelectAll.IsChecked = Vm.SelectAllState;
    }

    private async void OnRecycle(object sender, RoutedEventArgs e)
    {
        var removals = Vm.SelectedRemovals();
        if (removals.Count == 0) return;
        if (!await UpgradeDialog.AllowsAsync(XamlRoot, Feature.Screenshots)) return;
        if (await ConfirmDialog.ConfirmScreenshotsAsync(XamlRoot, removals, Vm.AllPhotos)) await Vm.RecycleAsync(removals);
    }

    private void OnOpenRecycleBin(object sender, RoutedEventArgs e) => Shell.OpenRecycleBin();
}
