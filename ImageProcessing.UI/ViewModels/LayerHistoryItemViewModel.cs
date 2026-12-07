using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageProcessing.Core.Analysis;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.UI.ViewModels;

/// <summary>
/// Елемент панелі «Шари / Історія» у стилі Photoshop із мініатюрою результату та метаданими.
/// </summary>
public partial class LayerHistoryItemViewModel : ObservableObject
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required PixelBuffer Buffer { get; init; }
    public required WriteableBitmap Thumbnail { get; init; }
    public bool IsLocked { get; init; }

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isBase;
}

/// <summary>
/// Елемент панелі «Канали» (RGB, Red, Green, Blue, Luminance) із мініатюрою каналу.
/// </summary>
public partial class ChannelItemViewModel : ObservableObject
{
    public required string Name { get; init; }
    public required string ShortcutHint { get; init; }
    public required HistogramChannelMode Mode { get; init; }

    [ObservableProperty]
    private WriteableBitmap? _thumbnail;

    [ObservableProperty]
    private bool _isSelected;
}
