using System.Windows;
using System.Windows.Media;
using ClipboardMiniBridge.Services;

namespace ClipboardMiniBridge.Models;

internal sealed class ClipboardHistoryItemViewModel
{
    public ClipboardHistoryEntry Entry { get; }

    public Guid Id => Entry.Id;

    public string SourceLabel =>
        string.IsNullOrWhiteSpace(Entry.SourceDeviceName) ||
        Entry.SourceDeviceName is "Этот компьютер" or "This computer" or "Цей комп’ютер"
            ? LocalizationService.T("Этот компьютер")
            : Entry.SourceDeviceName;

    public string TimeLabel => Entry.CreatedAtUtc.ToLocalTime().ToString("HH:mm");

    public bool IsImage => Entry.ContentType == ClipboardContentType.Image;

    public string TextPreview =>
        string.IsNullOrEmpty(Entry.TextContent)
            ? string.Empty
            : Entry.TextContent;

    public ImageSource? PreviewImage { get; }

    public Visibility TextVisibility =>
        !IsImage ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ImageVisibility =>
        IsImage && PreviewImage is not null ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MissingImageVisibility =>
        IsImage && PreviewImage is null ? Visibility.Visible : Visibility.Collapsed;

    public string PinButtonText => LocalizationService.T(Entry.IsPinned ? "★ Закреплено" : "☆ Закрепить");

    public ClipboardHistoryItemViewModel(ClipboardHistoryEntry entry, ImageSource? previewImage)
    {
        Entry = entry;
        PreviewImage = previewImage;
    }
}
