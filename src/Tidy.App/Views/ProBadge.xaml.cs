using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tidy.App.Views;

/// <summary>A small PRO tag on what needs Pro. It shows until a key is entered, so the trial shows what it unlocks.</summary>
public sealed partial class ProBadge : UserControl
{
    public ProBadge()
    {
        InitializeComponent();
        Update();
        // The license outlives every badge, so each one unsubscribes when it leaves the screen.
        // WinUI can raise a stale Unloaded after Loaded when an element moves, hence the checks.
        Loaded += (_, _) =>
        {
            App.License.PropertyChanged -= OnLicenseChanged;
            App.License.PropertyChanged += OnLicenseChanged;
            Update();
        };
        Unloaded += (_, _) =>
        {
            if (!IsLoaded) App.License.PropertyChanged -= OnLicenseChanged;
        };
    }

    private void OnLicenseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(App.License.IsLicensed)) Update();
    }

    private void Update() => Visibility = App.License.IsLicensed ? Visibility.Collapsed : Visibility.Visible;
}
