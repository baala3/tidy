using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tidy.App.ViewModels;

namespace Tidy.App.Views;

/// <summary>The summary line with Scan and Move to Recycle Bin, as each photo view shows it.</summary>
public sealed partial class PhotoListHeader : UserControl
{
    public PhotoListHeader()
    {
        InitializeComponent();
    }

    /// <summary>Set once by the view that hosts it, after this control's bindings first ran.</summary>
    public PhotoListViewModel? Vm
    {
        get;
        set
        {
            field = value;
            Bindings.Update();
        }
    }

    /// <summary>Raised when Move to Recycle Bin is clicked; the view confirms and removes.</summary>
    public event RoutedEventHandler? Recycle;

    // x:Bind function bindings. Instance methods: the generated code calls them on the control.
    public bool Not(bool value) => !value;

    public Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    private async void OnScan(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.ScanAsync();
    }

    private void OnRecycle(object sender, RoutedEventArgs e) => Recycle?.Invoke(this, e);
}
