using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tidy.App.Services;
using Tidy.App.ViewModels;
using Tidy.Core.AppUpdates;
using Tidy.Core.Licensing;

namespace Tidy.App.Views;

/// <summary>Updates for installed apps through winget: the second view on the Apps page.</summary>
public sealed partial class AppUpdatesView : UserControl
{
    public AppUpdatesViewModel Vm { get; } = App.AppUpdates;

    public AppUpdatesView()
    {
        InitializeComponent();
    }

    // x:Bind function bindings. Instance methods: the generated code calls them on the view.
    public bool Not(bool value) => !value;

    public Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public InfoBarSeverity ResultSeverity(bool hasFailures) => hasFailures ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    private async void OnLoaded(object sender, RoutedEventArgs e) => await Vm.CheckIfNeverCheckedAsync();

    private async void OnCheck(object sender, RoutedEventArgs e) => await Vm.CheckAsync();

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        Vm.ToggleAll();
        SelectAll.IsChecked = Vm.SelectAllState;
    }

    private void OnRowCheckClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: AppUpdateViewModel row } box) row.IsSelected = box.IsChecked == true;
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AppUpdateViewModel { CanSelect: true } row) row.IsSelected = !row.IsSelected;
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        var rows = Vm.SelectedUpdates();
        if (rows.Count == 0) return;
        if (!await UpgradeDialog.AllowsAsync(XamlRoot, Feature.AppUpdates)) return;
        if (await ConfirmDialog.ConfirmUpdatesAsync(XamlRoot, rows)) await Vm.UpdateAsync(rows);
    }

    private void OnGetAppInstaller(object sender, RoutedEventArgs e) => Shell.OpenUrl(WingetUpdates.AppInstallerStoreUrl);
}
