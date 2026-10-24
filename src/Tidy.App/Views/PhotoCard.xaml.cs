using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tidy.App.Services;
using Tidy.App.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace Tidy.App.Views;

/// <summary>
/// A picture or video with its thumbnail, a box to pick it, and the Keep or messaging app
/// tag. Clicking the card picks it; double-clicking shows it in File Explorer.
/// </summary>
public sealed partial class PhotoCard : UserControl
{
    /// <summary>Thumbnails are asked for at this size, about twice the card, so they stay crisp on high-DPI screens.</summary>
    private const int ThumbnailSize = 320;

    public static readonly DependencyProperty PhotoProperty =
        DependencyProperty.Register(nameof(Photo), typeof(PhotoViewModel), typeof(PhotoCard), new PropertyMetadata(null, OnPhotoChanged));

    public PhotoCard()
    {
        InitializeComponent();
    }

    public PhotoViewModel? Photo
    {
        get => (PhotoViewModel?)GetValue(PhotoProperty);
        set => SetValue(PhotoProperty, value);
    }

    private static async void OnPhotoChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var card = (PhotoCard)sender;
        card.Thumbnail.Source = null;
        if (e.NewValue is not PhotoViewModel photo) return;
        var thumbnail = await ShellIcons.ThumbnailAsync(photo.Path, ThumbnailSize);
        // The card may show another photo by now: lists reuse cards as they scroll.
        if (ReferenceEquals(card.Photo, photo)) card.Thumbnail.Source = thumbnail;
    }

    private void OnCheckClick(object sender, RoutedEventArgs e)
    {
        if (Photo is { } photo && sender is CheckBox box) photo.IsSelected = box.IsChecked == true;
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        // The check box handles its own clicks.
        if (e.OriginalSource is DependencyObject source && IsInside<CheckBox>(source)) return;
        if (Photo is { CanSelect: true } photo) photo.IsSelected = !photo.IsSelected;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Photo is { } photo) Shell.ShowInExplorer(photo.Path);
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (Photo is { } photo) Shell.Open(photo.Path);
    }

    private void OnShowInExplorer(object sender, RoutedEventArgs e)
    {
        if (Photo is { } photo) Shell.ShowInExplorer(photo.Path);
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (Photo is not { } photo) return;
        var package = new DataPackage();
        package.SetText(photo.Path);
        Clipboard.SetContent(package);
    }

    private bool IsInside<T>(DependencyObject element) where T : DependencyObject
    {
        for (var current = element; current is not null && current != this; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T) return true;
        }
        return false;
    }
}
