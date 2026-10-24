using CommunityToolkit.Mvvm.ComponentModel;
using Tidy.App.Services;
using Tidy.Core.Deletion;
using Tidy.Core.Models;
using Tidy.Core.Photos;
using Tidy.Core.Platform;

namespace Tidy.App.ViewModels;

/// <summary>One picture or video on a photo view, shown as a card with its thumbnail.</summary>
public sealed partial class PhotoViewModel(MediaFile media, PhotoGroupViewModel? group, Action changed) : ObservableObject
{
    public MediaFile Media { get; } = media;

    /// <summary>The look-alikes it was grouped with, or null on Screenshots.</summary>
    public PhotoGroupViewModel? Group { get; } = group;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>False for the last one left unselected in a group: one of every group always stays.</summary>
    public bool CanSelect => IsSelected || Group is null || Group.SelectedCount < Group.Count - 1;

    public bool IsKeep => Group is not null && PathUtil.AreSame(Media.Path, Group.KeepPath);
    public string Path => Media.Path;
    public string Name => Media.File.Name;
    public long SizeBytes => Media.File.SizeBytes;
    public string Glyph => Glyphs.ForFile(Media.File.Kind);
    public bool IsVideo => Media.File.Kind == LargeFileKind.Video;

    /// <summary>"4032 × 3024 · 3.1 MB", or the size alone for a video.</summary>
    public string Details => Media.Look is { } look
        ? $"{look.Width:N0} × {look.Height:N0} · {Format.Bytes(SizeBytes)}"
        : Format.Bytes(SizeBytes);

    public string Folder => $"{Media.File.SourceLabel} · {DisplayFolder()}";
    public string ModifiedText => Media.File.LastWriteTimeText();

    /// <summary>"WhatsApp", "Telegram" or "Signal" on a messaging app's copy.</summary>
    public string Badge => Media.MessagingApp ?? "";
    public bool HasBadge => Media.MessagingApp is not null;
    public string Tooltip => $"{Path}\n{ModifiedText}";
    public string CheckTooltip => CanSelect ? "" : "One photo of each group always stays";

    partial void OnIsSelectedChanged(bool value)
    {
        Group?.SelectionChanged();
        changed();
    }

    internal void RaiseCanSelect()
    {
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(CheckTooltip));
    }

    /// <summary>What removing it means: as it was when scanned, next to the one its group keeps.</summary>
    public PhotoRemoval RemovalNextTo(string? keepPath) =>
        new(Path, SizeBytes, Media.File.LastModifiedUtc, keepPath);

    private string DisplayFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = Media.File.Folder;
        return folder.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + folder[home.Length..] : folder;
    }
}

/// <summary>
/// Pictures that look alike, or a messaging app's copies of one file, with the one Tidy
/// suggests keeping first. Nothing is picked until the user picks it.
/// </summary>
public sealed class PhotoGroupViewModel : List<PhotoViewModel>
{
    public PhotoGroupViewModel(PhotoGroup group, IReadOnlySet<string> selected, Action changed)
    {
        Group = group;
        KeepPath = group.Keep.Path;
        AddRange(group.Files.Select(f => new PhotoViewModel(f, this, changed)));
        // A regroup keeps what was picked, as long as one is still left unpicked.
        foreach (var photo in this.Where(p => selected.Contains(p.Path)).Take(Count - 1)) photo.IsSelected = true;
    }

    public PhotoGroup Group { get; }
    public string KeepPath { get; }

    public IReadOnlyList<PhotoViewModel> Photos => this;
    public long ExtraBytes => Group.ExtraBytes;
    public string Title => this[0].Name;
    public int SelectedCount => this.Count(p => p.IsSelected);
    public long SelectedBytes => this.Where(p => p.IsSelected).Sum(p => p.SizeBytes);
    public bool AllExtrasSelected => SelectedCount == Count - 1;
    public DateTime NewestUtc => this.Max(p => p.Media.File.LastModifiedUtc);

    /// <summary>"3 photos that look alike · 4.2 MB besides the one kept", or "2 WhatsApp copies · 600 KB".</summary>
    public string Subtitle
    {
        get
        {
            var copies = this.Skip(1).ToList();
            if (this[0].Media.MessagingApp is null && copies.All(p => p.Media.MessagingApp is not null))
            {
                var apps = copies.Select(p => p.Media.MessagingApp).Distinct().ToList();
                var app = apps.Count == 1 ? apps[0] : "messaging app";
                return $"{Format.Count(copies.Count, $"{app} copy", $"{app} copies")} · {Format.Bytes(ExtraBytes)}";
            }
            return $"{Count} photos that look alike · {Format.Bytes(ExtraBytes)} besides the one kept";
        }
    }

    /// <summary>Picks every photo but the one to keep: the suggested one, unless the user picked that.</summary>
    public void SelectExtras()
    {
        var keep = KeepFor(this.Where(p => !p.IsKeep || !p.IsSelected));
        foreach (var photo in this) photo.IsSelected = photo != keep;
    }

    public void ClearSelection()
    {
        foreach (var photo in this) photo.IsSelected = false;
    }

    /// <summary>What to remove, each paired with the photo that stays.</summary>
    public IEnumerable<PhotoRemoval> Removals()
    {
        var keep = KeepFor(this.Where(p => !p.IsSelected));
        return keep is null ? [] : this.Where(p => p.IsSelected).Select(p => p.RemovalNextTo(keep.Path));
    }

    internal void SelectionChanged()
    {
        foreach (var photo in this) photo.RaiseCanSelect();
    }

    private PhotoViewModel? KeepFor(IEnumerable<PhotoViewModel> candidates)
    {
        var list = candidates.ToList();
        return list.FirstOrDefault(p => p.IsKeep) ?? list.FirstOrDefault();
    }
}
