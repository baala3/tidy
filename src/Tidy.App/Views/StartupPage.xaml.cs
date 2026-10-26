using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tidy.App.ViewModels;

namespace Tidy.App.Views;

public sealed partial class StartupPage : Page
{
    public StartupViewModel Vm { get; } = App.Startup;

    public StartupPage()
    {
        InitializeComponent();
        SortBox.ItemsSource = StartupViewModel.SortOptions;
        SortBox.SelectedIndex = Vm.SortIndex;
    }

    // x:Bind function bindings. Instance methods: the generated code calls them on the page.
    public bool Not(bool value) => !value;

    public Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public bool? IsFilter(StartupFilter filter, int which) => (int)filter == which;

    private void OnFilterAll(object sender, RoutedEventArgs e) => SetFilter(StartupFilter.All);
    private void OnFilterOn(object sender, RoutedEventArgs e) => SetFilter(StartupFilter.On);
    private void OnFilterOff(object sender, RoutedEventArgs e) => SetFilter(StartupFilter.Off);

    private void SetFilter(StartupFilter filter)
    {
        Vm.Filter = filter;
        Bindings.Update();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e) => Vm.SortIndex = Math.Max(0, SortBox.SelectedIndex);

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is StartupItemViewModel row) row.LoadIcon();
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await Vm.ScanAsync();

    private async void OnCheckSignIn(object sender, RoutedEventArgs e) => await Vm.CheckSignInAsync();
}
