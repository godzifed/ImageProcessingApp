using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ImageProcessing.Core.Analysis;
using ImageProcessing.Core.Buffers;
using ImageProcessing.Core.Filters;
using ImageProcessing.Core.Frequency;
using ImageProcessing.Core.Segmentation;
using ImageProcessing.UI.Services;

namespace ImageProcessing.UI.ViewModels;

/// <summary>
/// Головна ViewModel застосунку DSP Vision Studio в архітектурі MVVM.
/// Керує інструментами лівої панелі, панеллю параметрів, документом,
/// масштабуванням, гістограмами, 2D FFT спектрами, каналами та історією операцій.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private readonly ImageConverterService _converterService = new();
    private static readonly double[] ZoomStops = [0.10, 0.15, 0.25, 0.33, 0.50, 0.67, 0.75, 1.0, 1.25, 1.50, 2.0, 3.0, 4.0];

    private PixelBuffer? _originalBuffer;
    private PixelBuffer? _workingBaseBuffer;
    private PixelBuffer? _currentBuffer;
    private PixelBuffer? _displayedBuffer;
    private PixelBuffer? _lastOriginalSpectrumBuffer;
    private PixelBuffer? _lastFilteredSpectrumBuffer;
    private ImageStatistics? _currentStatistics;
    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _toastCts;
    private int _activeHistoryIndex = -1;
    private int? _lastOtsuThreshold;
    private double _viewportWidth = 860;
    private double _viewportHeight = 620;
    private int _histogramWidth = 286;
    private int _histogramHeight = 118;

    public MainViewModel()
    {
        RebuildCustomKernelGrid(is5x5: false);
        LoadCustomKernelPreset("Sharpen");

        Channels.Add(new ChannelItemViewModel { Name = "RGB (Композит)", ShortcutHint = "RGB", Mode = HistogramChannelMode.RgbOverlay, IsSelected = true });
        Channels.Add(new ChannelItemViewModel { Name = "Червоний (Red)", ShortcutHint = "R", Mode = HistogramChannelMode.Red });
        Channels.Add(new ChannelItemViewModel { Name = "Зелений (Green)", ShortcutHint = "G", Mode = HistogramChannelMode.Green });
        Channels.Add(new ChannelItemViewModel { Name = "Синій (Blue)", ShortcutHint = "B", Mode = HistogramChannelMode.Blue });
        Channels.Add(new ChannelItemViewModel { Name = "Яскравість (Y)", ShortcutHint = "Y", Mode = HistogramChannelMode.Luminance });
    }

    // ==================== ЗОБРАЖЕННЯ, ДОКУМЕНТ ТА МАСШТАБ ====================

    [ObservableProperty] private WriteableBitmap? _originalImage;
    [ObservableProperty] private WriteableBitmap? _displayedImage;
    [ObservableProperty] private WriteableBitmap? _histogramImage;
    [ObservableProperty] private WriteableBitmap? _originalSpectrumImage;
    [ObservableProperty] private WriteableBitmap? _filteredSpectrumImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptyState))]
    [NotifyPropertyChangedFor(nameof(ZoomReadoutText))]
    [NotifyPropertyChangedFor(nameof(DocumentInfoText))]
    [NotifyPropertyChangedFor(nameof(ShowSplitBadge))]
    [NotifyPropertyChangedFor(nameof(IsHistoryEmpty))]
    private bool _hasImage;

    public bool IsEmptyState => !HasImage;
    public bool IsHistoryEmpty => LayerHistory.Count == 0;

    [ObservableProperty] private bool _isProcessing;
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private bool _isToastError;
    [ObservableProperty] private string _toastMessage = string.Empty;
    [ObservableProperty] private string _activeOperationTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProcessingTime))]
    private string _processingTimeText = string.Empty;

    public bool HasProcessingTime => !string.IsNullOrEmpty(ProcessingTimeText);

    [ObservableProperty] private string _algorithmDetailText = "Оберіть інструмент на лівій панелі";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentInfoText))]
    [NotifyPropertyChangedFor(nameof(DocumentTabHeader))]
    private string _currentFileName = "Новий документ";

    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;

    // Інспектор пікселя під курсором
    [ObservableProperty] private bool _hasHoveredPixel;
    [ObservableProperty] private string _pixelInspectorText = string.Empty;

    public string DocumentInfoText => HasImage
        ? $"{CurrentFileName} · {ImageWidth} × {ImageHeight} px · BGRA/8"
        : "Немає відкритого зображення";

    // Масштабування (реальний розрахунок Fit-to-Screen vs 100% 1:1)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveZoom))]
    [NotifyPropertyChangedFor(nameof(ZoomReadoutText))]
    [NotifyPropertyChangedFor(nameof(DocumentTabHeader))]
    [NotifyPropertyChangedFor(nameof(ScaledImageWidth))]
    [NotifyPropertyChangedFor(nameof(ScaledImageHeight))]
    private double _zoomLevel = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveZoom))]
    [NotifyPropertyChangedFor(nameof(IsManualZoomView))]
    [NotifyPropertyChangedFor(nameof(ZoomReadoutText))]
    [NotifyPropertyChangedFor(nameof(DocumentTabHeader))]
    private bool _isFitToScreen = true;

    public bool IsManualZoomView => HasImage && IsSingleView && !IsFitToScreen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveZoom))]
    [NotifyPropertyChangedFor(nameof(ZoomReadoutText))]
    [NotifyPropertyChangedFor(nameof(DocumentTabHeader))]
    [NotifyPropertyChangedFor(nameof(DocumentInfoText))]
    [NotifyPropertyChangedFor(nameof(ScaledImageWidth))]
    private int _imageWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveZoom))]
    [NotifyPropertyChangedFor(nameof(ZoomReadoutText))]
    [NotifyPropertyChangedFor(nameof(DocumentTabHeader))]
    [NotifyPropertyChangedFor(nameof(DocumentInfoText))]
    [NotifyPropertyChangedFor(nameof(ScaledImageHeight))]
    private int _imageHeight;

    public double ScaledImageWidth => Math.Max(1, ImageWidth * ZoomLevel);
    public double ScaledImageHeight => Math.Max(1, ImageHeight * ZoomLevel);

    /// <summary>
    /// Фактичний коефіцієнт масштабування: у режимі «Вписати» обчислюється як min(viewportW/imgW, viewportH/imgH),
    /// у ручному режимі — точний масштаб 1:1 (ZoomLevel = 1.0 відповідає 100%).
    /// </summary>
    public double EffectiveZoom
    {
        get
        {
            if (!HasImage || ImageWidth <= 0 || ImageHeight <= 0)
                return 1.0;

            if (!IsFitToScreen)
                return ZoomLevel;

            double padW = IsSideBySideView ? 64 : 36;
            double padH = IsSideBySideView ? 58 : 36;
            double availW = Math.Max(1.0, _viewportWidth - padW);
            double availH = Math.Max(1.0, _viewportHeight - padH);

            if (IsSideBySideView)
                availW = Math.Max(1.0, (availW - 10) / 2.0);

            return Math.Min(availW / ImageWidth, availH / ImageHeight);
        }
    }

    /// <summary>Реальний відсоток масштабу (напр. 42% у режимі «Вписати» або 100% у 1:1; "—" без документа).</summary>
    public string ZoomReadoutText => HasImage
        ? $"{Math.Max(1, (int)Math.Round(EffectiveZoom * 100))}%"
        : "—";

    public string DocumentTabHeader => HasImage
        ? $"{CurrentFileName} @ {ZoomReadoutText} (BGRA/8)"
        : string.Empty;

    public void UpdateViewportSize(double width, double height)
    {
        if (width <= 1 || height <= 1) return;
        if (Math.Abs(_viewportWidth - width) < 0.5 && Math.Abs(_viewportHeight - height) < 0.5) return;

        _viewportWidth = width;
        _viewportHeight = height;

        if (HasImage && (IsFitToScreen || !IsSingleView))
        {
            OnPropertyChanged(nameof(EffectiveZoom));
            OnPropertyChanged(nameof(ZoomReadoutText));
            OnPropertyChanged(nameof(DocumentTabHeader));
        }
    }

    public void UpdateHistogramSize(double width, double height, double renderScaling = 1.0)
    {
        double scale = Math.Clamp(renderScaling, 1.0, 3.0);
        int targetW = (int)Math.Round(width * scale);
        int targetH = (int)Math.Round(height * scale);
        if (targetW < 48 || targetH < 24) return;

        targetW = Math.Clamp(targetW, 48, 1200);
        targetH = Math.Clamp(targetH, 24, 900);

        if (Math.Abs(_histogramWidth - targetW) < 2 && Math.Abs(_histogramHeight - targetH) < 2)
            return;

        _histogramWidth = targetW;
        _histogramHeight = targetH;
        RefreshHistogramImage();
    }

    public void UpdatePixelInspector(int x, int y, bool useOriginal)
    {
        PixelBuffer? source = useOriginal ? _originalBuffer : (_displayedBuffer ?? _currentBuffer);
        if (source is null || (uint)x >= (uint)source.Width || (uint)y >= (uint)source.Height)
        {
            ClearPixelInspector();
            return;
        }

        ColorRgba c = source.GetPixel(x, y);
        byte lum = c.ToGrayscale();
        PixelInspectorText = $"X: {x}, Y: {y} · RGB({c.R}, {c.G}, {c.B}) · Y: {lum}";
        HasHoveredPixel = true;
    }

    public void ClearPixelInspector()
    {
        if (HasHoveredPixel)
            HasHoveredPixel = false;
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastCts?.Cancel();
        IsToastVisible = false;
        IsToastError = false;
    }

    private void NotifyUser(string message, bool isError = false, int autoHideMs = 3200)
    {
        ToastMessage = message;
        IsToastError = isError;
        IsToastVisible = true;

        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = null;

        if (!isError && autoHideMs > 0)
        {
            var cts = new CancellationTokenSource();
            _toastCts = cts;
            _ = AutoHideToastAsync(cts, autoHideMs);
        }
    }

    private async Task AutoHideToastAsync(CancellationTokenSource cts, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs, cts.Token);
            if (!cts.IsCancellationRequested)
                IsToastVisible = false;
        }
        catch (OperationCanceledException)
        {
            // Нове повідомлення замінило попереднє
        }
    }

    [RelayCommand]
    private void ZoomIn()
    {
        if (!HasImage) return;
        double current = EffectiveZoom;
        IsFitToScreen = false;

        foreach (double stop in ZoomStops)
        {
            if (stop > current + 0.02)
            {
                ZoomLevel = stop;
                return;
            }
        }
        ZoomLevel = ZoomStops[^1];
    }

    [RelayCommand]
    private void ZoomOut()
    {
        if (!HasImage) return;
        double current = EffectiveZoom;
        IsFitToScreen = false;

        for (int i = ZoomStops.Length - 1; i >= 0; i--)
        {
            if (ZoomStops[i] < current - 0.02)
            {
                ZoomLevel = ZoomStops[i];
                return;
            }
        }
        ZoomLevel = ZoomStops[0];
    }

    [RelayCommand]
    private void ZoomActualSize()
    {
        if (!HasImage) return;
        IsFitToScreen = false;
        ZoomLevel = 1.0;
    }

    [RelayCommand]
    private void FitToScreen()
    {
        IsFitToScreen = true;
        ZoomLevel = 1.0;
    }

    // ==================== АКТИВНИЙ ІНСТРУМЕНТ (ЛІВА ПАНЕЛЬ) ====================

    /// <summary>
    /// 1=Контраст, 2=Згладжування, 3=Межі та різкість,
    /// 4=Кастомна згортка, 5=2D FFT, 6=Сегментація, 7=Кути Харріса.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToolContrast))]
    [NotifyPropertyChangedFor(nameof(IsToolBlur))]
    [NotifyPropertyChangedFor(nameof(IsToolEdges))]
    [NotifyPropertyChangedFor(nameof(IsToolCustomKernel))]
    [NotifyPropertyChangedFor(nameof(IsToolFft))]
    [NotifyPropertyChangedFor(nameof(IsToolSegmentation))]
    [NotifyPropertyChangedFor(nameof(IsToolHarris))]
    [NotifyPropertyChangedFor(nameof(ActiveToolName))]
    private int _selectedToolIndex = 2;

    public bool IsToolContrast => SelectedToolIndex == 1;
    public bool IsToolBlur => SelectedToolIndex == 2;
    public bool IsToolEdges => SelectedToolIndex == 3;
    public bool IsToolCustomKernel => SelectedToolIndex == 4;
    public bool IsToolFft => SelectedToolIndex == 5;
    public bool IsToolSegmentation => SelectedToolIndex == 6;
    public bool IsToolHarris => SelectedToolIndex == 7;

    public string ActiveToolName => SelectedToolIndex switch
    {
        1 => "Контраст і яскравість",
        2 => "Згладжування",
        3 => "Межі та різкість",
        4 => "Кастомна згортка",
        5 => "Частотна фільтрація (2D FFT)",
        6 => "Сегментація",
        7 => "Детектор кутів Харріса",
        _ => "Інструмент"
    };

    [RelayCommand]
    private void SelectTool(string indexStr)
    {
        if (!int.TryParse(indexStr, out int idx)) return;
        SelectedToolIndex = Math.Clamp(idx, 1, 7);
        MidRightTabIndex = 0;

        if (idx == 5)
        {
            if (HasSpectrum)
                TopRightTabIndex = 1;
        }
        else if (TopRightTabIndex == 1)
        {
            TopRightTabIndex = 0;
        }
    }

    // Вкладки правої панелі інспектора
    [ObservableProperty] private int _topRightTabIndex;    // 0 = Гістограма, 1 = 2D Спектр
    [ObservableProperty] private int _midRightTabIndex;    // 0 = Параметри, 1 = Властивості
    [ObservableProperty] private int _bottomRightTabIndex; // 0 = Історія, 1 = Канали

    // ==================== РЕЖИМ ПЕРЕГЛЯДУ ====================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSingleView))]
    [NotifyPropertyChangedFor(nameof(IsSingleFitView))]
    [NotifyPropertyChangedFor(nameof(IsManualZoomView))]
    [NotifyPropertyChangedFor(nameof(IsSideBySideView))]
    [NotifyPropertyChangedFor(nameof(IsSideBySideFitView))]
    [NotifyPropertyChangedFor(nameof(IsSideBySideManualView))]
    [NotifyPropertyChangedFor(nameof(IsSplitView))]
    [NotifyPropertyChangedFor(nameof(IsSplitFitView))]
    [NotifyPropertyChangedFor(nameof(IsSplitManualView))]
    [NotifyPropertyChangedFor(nameof(ShowSplitBadge))]
    [NotifyPropertyChangedFor(nameof(EffectiveZoom))]
    [NotifyPropertyChangedFor(nameof(ZoomReadoutText))]
    [NotifyPropertyChangedFor(nameof(DocumentTabHeader))]
    private int _viewModeIndex = 2;

    public bool IsSingleView => ViewModeIndex == 0;
    public bool IsSingleFitView => HasImage && ViewModeIndex == 0 && IsFitToScreen;
    public bool IsSideBySideView => ViewModeIndex == 1;
    public bool IsSideBySideFitView => HasImage && ViewModeIndex == 1 && IsFitToScreen;
    public bool IsSideBySideManualView => HasImage && ViewModeIndex == 1 && !IsFitToScreen;
    public bool IsSplitView => ViewModeIndex == 2;
    public bool IsSplitFitView => HasImage && ViewModeIndex == 2 && IsFitToScreen;
    public bool IsSplitManualView => HasImage && ViewModeIndex == 2 && !IsFitToScreen;
    public bool ShowSplitBadge => HasImage && IsSplitView;

    partial void OnIsFitToScreenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSingleFitView));
        OnPropertyChanged(nameof(IsSideBySideFitView));
        OnPropertyChanged(nameof(IsSideBySideManualView));
        OnPropertyChanged(nameof(IsSplitFitView));
        OnPropertyChanged(nameof(IsSplitManualView));
    }

    partial void OnHasImageChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSingleFitView));
        OnPropertyChanged(nameof(IsManualZoomView));
        OnPropertyChanged(nameof(IsSideBySideFitView));
        OnPropertyChanged(nameof(IsSideBySideManualView));
        OnPropertyChanged(nameof(IsSplitFitView));
        OnPropertyChanged(nameof(IsSplitManualView));
        OnPropertyChanged(nameof(DocumentTabHeader));
    }

    [ObservableProperty] private double _splitRatio = 0.5;

    [RelayCommand]
    private void SetViewMode(string indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
            ViewModeIndex = Math.Clamp(idx, 0, 2);
    }

    // ==================== ІСТОРІЯ ТА КАНАЛИ ====================

    public ObservableCollection<LayerHistoryItemViewModel> LayerHistory { get; } = new();
    public ObservableCollection<ChannelItemViewModel> Channels { get; } = new();

    [RelayCommand]
    private void SelectHistoryLayer(LayerHistoryItemViewModel? item)
    {
        if (item is null || IsProcessing) return;
        int idx = LayerHistory.IndexOf(item);
        if (idx < 0) return;

        ActivateHistoryIndex(idx, showToast: false);
    }

    private void ActivateHistoryIndex(int index, bool showToast)
    {
        if (index < 0 || index >= LayerHistory.Count) return;

        _activeHistoryIndex = index;
        var item = LayerHistory[index];

        for (int i = 0; i < LayerHistory.Count; i++)
            LayerHistory[i].IsActive = i == index;

        _currentBuffer = item.Buffer.Clone();
        _displayedBuffer = _currentBuffer;
        DisplayedImage = _converterService.ToWriteableBitmap(_displayedBuffer);
        UpdateStatistics(_currentBuffer);
        RefreshChannelThumbnails(_currentBuffer);
        ResetChannelSelectionToRgb();
        CanUndo = _activeHistoryIndex < LayerHistory.Count - 1;
        CanRedo = _activeHistoryIndex > 0;

        if (showToast)
            NotifyUser($"Історія: {item.Title}", autoHideMs: 2200);
    }

    [RelayCommand]
    private void SelectChannel(ChannelItemViewModel? channel)
    {
        if (channel is null || _currentBuffer is null || IsProcessing) return;

        foreach (var ch in Channels)
            ch.IsSelected = ReferenceEquals(ch, channel);

        SelectedHistogramModeIndex = (int)channel.Mode;

        PixelBuffer preview = _converterService.ExtractChannelPreview(_currentBuffer, channel.Mode);
        _displayedBuffer = preview;
        DisplayedImage = _converterService.ToWriteableBitmap(preview);
        NotifyUser($"Перегляд каналу: {channel.Name}", autoHideMs: 2200);
    }

    // ==================== СТАТИСТИКА ТА КОНТРАСТ ====================

    [ObservableProperty] private int _selectedHistogramModeIndex;
    partial void OnSelectedHistogramModeIndexChanged(int value) => RefreshHistogramImage();

    [ObservableProperty] private string _meanText = "—";
    [ObservableProperty] private string _varianceText = "—";
    [ObservableProperty] private string _stdDevText = "—";
    [ObservableProperty] private string _entropyText = "—";
    [ObservableProperty] private string _minMaxText = "—";
    [ObservableProperty] private string _medianText = "—";
    [ObservableProperty] private string _rgbMeansText = "—";

    [ObservableProperty] private double _contrastLowClip = 1.0;
    [ObservableProperty] private double _contrastHighClip = 1.0;

    // ==================== МОДУЛЬ 3: ПРОСТОРОВІ ФІЛЬТРИ ====================

    [ObservableProperty] private int _selectedBorderModeIndex;
    private BorderMode CurrentBorderMode => SelectedBorderModeIndex switch
    {
        1 => BorderMode.Clamp,
        2 => BorderMode.ZeroPadding,
        _ => BorderMode.Reflect
    };

    [ObservableProperty] private int _boxBlurSizeIndex;
    [ObservableProperty] private int _gaussianSizeIndex = 1;
    [ObservableProperty] private double _gaussianSigma = 1.4;
    [ObservableProperty] private int _medianSizeIndex;
    [ObservableProperty] private bool _laplacianUse8Neighbors = true;
    [ObservableProperty] private double _unsharpSigma = 1.5;
    [ObservableProperty] private double _unsharpAmount = 1.5;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomKernelColumns))]
    private bool _isCustomKernel5x5;

    public int CustomKernelColumns => IsCustomKernel5x5 ? 5 : 3;

    partial void OnIsCustomKernel5x5Changed(bool value)
    {
        RebuildCustomKernelGrid(value);
        LoadCustomKernelPreset(value ? "Gaussian5x5" : "Sharpen");
    }

    public ObservableCollection<KernelCellViewModel> CustomKernelCells { get; } = new();
    [ObservableProperty] private string _customKernelDivisor = "1";
    [ObservableProperty] private string _customKernelOffset = "0";

    // ==================== МОДУЛЬ 4: 2D FFT ====================

    [ObservableProperty] private int _selectedFftKindIndex = 1;
    [ObservableProperty] private int _selectedFftPassIndex;
    [ObservableProperty] private double _fftCutoffRadius = 45.0;
    [ObservableProperty] private int _fftButterworthOrder = 2;
    [ObservableProperty] private bool _fftProcessColor = true;
    [ObservableProperty] private string _fftInfoText = "Виконайте 2D FFT для побудови спектра";
    [ObservableProperty] private bool _hasSpectrum;

    // ==================== МОДУЛЬ 5: СЕГМЕНТАЦІЯ ТА ОЗНАКИ ====================

    [ObservableProperty] private string _otsuResultText = "Поріг Оцу не обчислено";
    [ObservableProperty] private int _adaptiveBlockSize = 15;
    [ObservableProperty] private double _adaptiveOffsetC = 5.0;

    [ObservableProperty] private double _harrisK = 0.04;
    [ObservableProperty] private double _harrisThresholdPercent = 1.0;
    [ObservableProperty] private int _harrisNmsRadius = 5;
    [ObservableProperty] private string _harrisResultText = "Детектор Харріса не запускався";

    // ==================== ФАЙЛОВІ ОПЕРАЦІЇ ====================

    public async Task LoadImageAsync(string filePath)
    {
        try
        {
            IsProcessing = true;
            ProgressValue = 25;
            ActiveOperationTitle = "Завантаження документа...";

            PixelBuffer loaded = await Task.Run(() => _converterService.LoadFromFile(filePath));
            SetLoadedImage(loaded, Path.GetFileName(filePath));
            NotifyUser($"Відкрито: {Path.GetFileName(filePath)} ({loaded.Width} × {loaded.Height} px)");
        }
        catch (Exception ex)
        {
            NotifyUser($"Помилка завантаження: {ex.Message}", isError: true);
        }
        finally
        {
            IsProcessing = false;
            ProgressValue = 0;
            ActiveOperationTitle = string.Empty;
        }
    }

    public async Task SaveImageAsync(string filePath)
    {
        PixelBuffer? snapshot = _displayedBuffer ?? _currentBuffer;
        if (snapshot is null) return;

        try
        {
            IsProcessing = true;
            ProgressValue = 50;
            ActiveOperationTitle = "Експорт файлу...";

            await Task.Run(() => _converterService.SaveToFile(snapshot, filePath));
            NotifyUser($"Експортовано: {Path.GetFileName(filePath)}");
        }
        catch (Exception ex)
        {
            NotifyUser($"Помилка експорту: {ex.Message}", isError: true);
        }
        finally
        {
            IsProcessing = false;
            ProgressValue = 0;
            ActiveOperationTitle = string.Empty;
        }
    }

    [RelayCommand]
    private async Task LoadDemoSceneAsync()
    {
        IsProcessing = true;
        ProgressValue = 30;
        ActiveOperationTitle = "Генерація тестової сцени...";

        try
        {
            PixelBuffer demo = await Task.Run(() => SampleImageGenerator.CreateDemoScene(768, 512));
            SetLoadedImage(demo, "Demo_Scene.png");
            NotifyUser("Створено тестову сцену (768 × 512 px)");
        }
        catch (Exception ex)
        {
            NotifyUser($"Помилка генерації сцени: {ex.Message}", isError: true);
        }
        finally
        {
            IsProcessing = false;
            ProgressValue = 0;
            ActiveOperationTitle = string.Empty;
        }
    }

    private void SetLoadedImage(PixelBuffer buffer, string displayName)
    {
        _originalBuffer = buffer;
        _workingBaseBuffer = buffer.Clone();
        _currentBuffer = buffer.Clone();
        _displayedBuffer = _currentBuffer;
        _activeHistoryIndex = 0;
        CanUndo = false;
        CanRedo = false;

        CurrentFileName = displayName;
        ImageWidth = buffer.Width;
        ImageHeight = buffer.Height;
        IsFitToScreen = true;
        ZoomLevel = 1.0;

        OriginalImage = _converterService.ToWriteableBitmap(_originalBuffer);
        DisplayedImage = _converterService.ToWriteableBitmap(_displayedBuffer);
        HasImage = true;
        OnPropertyChanged(nameof(DocumentTabHeader));

        LayerHistory.Clear();
        LayerHistory.Add(new LayerHistoryItemViewModel
        {
            Title = "Оригінал",
            Subtitle = $"{buffer.Width}×{buffer.Height} • BGRA/8",
            Buffer = buffer.Clone(),
            Thumbnail = _converterService.ToThumbnailBitmap(buffer),
            IsLocked = true,
            IsActive = true,
            IsBase = true
        });
        OnPropertyChanged(nameof(IsHistoryEmpty));

        OriginalSpectrumImage = null;
        FilteredSpectrumImage = null;
        _lastOriginalSpectrumBuffer = null;
        _lastFilteredSpectrumBuffer = null;
        HasSpectrum = false;
        FftInfoText = "Виконайте 2D FFT для побудови спектра";
        OtsuResultText = "Поріг Оцу не обчислено";
        _lastOtsuThreshold = null;
        HarrisResultText = "Детектор Харріса не запускався";
        AlgorithmDetailText = "Документ відкрито • Оберіть інструмент зліва";
        ProcessingTimeText = string.Empty;
        ClearPixelInspector();

        UpdateStatistics(_currentBuffer);
        RefreshChannelThumbnails(_currentBuffer);
        ResetChannelSelectionToRgb();
    }

    [RelayCommand]
    private void CloseDocument()
    {
        if (IsProcessing) return;
        _originalBuffer = null;
        _workingBaseBuffer = null;
        _currentBuffer = null;
        _displayedBuffer = null;
        _activeHistoryIndex = -1;
        LayerHistory.Clear();
        OnPropertyChanged(nameof(IsHistoryEmpty));
        OriginalImage = null;
        DisplayedImage = null;
        HistogramImage = null;
        OriginalSpectrumImage = null;
        FilteredSpectrumImage = null;
        HasImage = false;
        HasSpectrum = false;
        CanUndo = false;
        CanRedo = false;
        CurrentFileName = "Новий документ";
        MeanText = StdDevText = VarianceText = EntropyText = MinMaxText = MedianText = RgbMeansText = "—";
        ProcessingTimeText = string.Empty;
        ClearPixelInspector();
        DismissToast();
        OnPropertyChanged(nameof(DocumentTabHeader));
    }

    [RelayCommand]
    private void ResetToOriginal()
    {
        if (_originalBuffer is null || IsProcessing) return;

        _workingBaseBuffer = _originalBuffer.Clone();
        _currentBuffer = _originalBuffer.Clone();
        _displayedBuffer = _currentBuffer;
        _activeHistoryIndex = 0;
        CanUndo = false;
        CanRedo = false;

        LayerHistory.Clear();
        LayerHistory.Add(new LayerHistoryItemViewModel
        {
            Title = "Оригінал",
            Subtitle = $"{_originalBuffer.Width}×{_originalBuffer.Height} • BGRA/8",
            Buffer = _originalBuffer.Clone(),
            Thumbnail = _converterService.ToThumbnailBitmap(_originalBuffer),
            IsLocked = true,
            IsActive = true,
            IsBase = true
        });
        OnPropertyChanged(nameof(IsHistoryEmpty));

        DisplayedImage = _converterService.ToWriteableBitmap(_displayedBuffer);
        ProcessingTimeText = string.Empty;
        _lastOtsuThreshold = null;
        UpdateStatistics(_currentBuffer);
        RefreshChannelThumbnails(_currentBuffer);
        ResetChannelSelectionToRgb();
        AlgorithmDetailText = "Скинуто до початкового зображення";
        NotifyUser("Зображення скинуто до оригіналу");
    }

    [RelayCommand]
    private void CommitCurrentAsBase()
    {
        if (_currentBuffer is null || IsProcessing) return;
        _workingBaseBuffer = _currentBuffer.Clone();

        for (int i = 0; i < LayerHistory.Count; i++)
            LayerHistory[i].IsBase = i == _activeHistoryIndex;

        string baseName = (_activeHistoryIndex >= 0 && _activeHistoryIndex < LayerHistory.Count)
            ? LayerHistory[_activeHistoryIndex].Title
            : "Поточний стан";
        NotifyUser($"Зафіксовано як базу: «{baseName}»");
    }

    [RelayCommand]
    private void Undo()
    {
        if (IsProcessing || _activeHistoryIndex < 0 || _activeHistoryIndex >= LayerHistory.Count - 1)
            return;

        ActivateHistoryIndex(_activeHistoryIndex + 1, showToast: true);
    }

    [RelayCommand]
    private void Redo()
    {
        if (IsProcessing || _activeHistoryIndex <= 0)
            return;

        ActivateHistoryIndex(_activeHistoryIndex - 1, showToast: true);
    }

    [RelayCommand]
    private void CancelProcessing()
    {
        _activeCts?.Cancel();
    }

    // ==================== АСИНХРОННЕ ВИКОНАННЯ АЛГОРИТМІВ ====================

    private async Task ExecuteFilterAsync(
        string operationName,
        Func<PixelBuffer, IProgress<int>, CancellationToken, (PixelBuffer Result, string Detail)> work)
    {
        if (_workingBaseBuffer is null || IsProcessing) return;

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;

        IsProcessing = true;
        ProgressValue = 0;
        ActiveOperationTitle = operationName;

        var progress = new Progress<int>(p => ProgressValue = p);
        PixelBuffer input = _workingBaseBuffer;

        try
        {
            var sw = Stopwatch.StartNew();
            var (result, detail) = await Task.Run(() => work(input, progress, ct), ct);
            sw.Stop();

            // Якщо користувач відкотився назад по історії — обрізаємо старі "майбутні" кроки вище активного
            while (_activeHistoryIndex > 0 && LayerHistory.Count > 1)
            {
                LayerHistory.RemoveAt(0);
                _activeHistoryIndex--;
            }

            _currentBuffer = result;
            _displayedBuffer = result;
            DisplayedImage = _converterService.ToWriteableBitmap(result);

            ImageStatistics stats = await Task.Run(() => HistogramCalculator.Analyze(result), ct);
            ApplyStatistics(stats);
            RefreshChannelThumbnails(result);
            ResetChannelSelectionToRgb();

            foreach (var layer in LayerHistory)
                layer.IsActive = false;

            LayerHistory.Insert(0, new LayerHistoryItemViewModel
            {
                Title = operationName,
                Subtitle = $"{sw.ElapsedMilliseconds} мс • {result.Width}×{result.Height}",
                Buffer = result.Clone(),
                Thumbnail = _converterService.ToThumbnailBitmap(result),
                IsActive = true,
                IsBase = false
            });
            _activeHistoryIndex = 0;
            CanUndo = LayerHistory.Count > 1;
            CanRedo = false;
            OnPropertyChanged(nameof(IsHistoryEmpty));

            ProcessingTimeText = $"{sw.ElapsedMilliseconds} мс";
            AlgorithmDetailText = detail;
        }
        catch (OperationCanceledException)
        {
            NotifyUser($"Операцію «{operationName}» скасовано");
        }
        catch (Exception ex)
        {
            NotifyUser($"Помилка ({operationName}): {ex.Message}", isError: true);
        }
        finally
        {
            IsProcessing = false;
            ProgressValue = 0;
            ActiveOperationTitle = string.Empty;
        }
    }

    // ==================== КОМАНДИ МОДУЛІВ 2–5 ====================

    [RelayCommand]
    private Task ApplyGrayscaleAsync() =>
        ExecuteFilterAsync("Відтінки сірого (BT.601)", (src, prog, ct) =>
            (GrayscaleFilter.Apply(src, prog, ct), "Luminance: Y = 0.299R + 0.587G + 0.114B"));

    [RelayCommand]
    private Task ApplyLinearContrastAsync() =>
        ExecuteFilterAsync("Лінійний контраст", (src, prog, ct) =>
            (ContrastEnhancer.LinearContrastStretch(src, ContrastLowClip, ContrastHighClip, prog, ct),
             $"Перцентильне розтягування ({ContrastLowClip:F1}% / {ContrastHighClip:F1}%)"));

    [RelayCommand]
    private Task ApplyHistogramEqualizationAsync() =>
        ExecuteFilterAsync("Еквалізація гістограми", (src, prog, ct) =>
            (ContrastEnhancer.HistogramEqualization(src, prog, ct),
             "Вирівнювання CDF яскравості Y у просторі YCbCr"));

    [RelayCommand]
    private Task ApplyBoxBlurAsync()
    {
        int size = IndexToOddSize(BoxBlurSizeIndex, 3);
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync($"Усереднення {size}×{size}", (src, prog, ct) =>
            (SpatialFilters.BoxBlur(src, size, border, prog, ct), $"Лінійне ядро {size}×{size}, краї: {border}"));
    }

    [RelayCommand]
    private Task ApplyGaussianBlurAsync()
    {
        int size = IndexToOddSize(GaussianSizeIndex, 3);
        double sigma = GaussianSigma;
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync($"Гаусс ({size}×{size}, σ={sigma:F1})", (src, prog, ct) =>
            (SpatialFilters.GaussianBlur(src, size, sigma, border, prog, ct), $"G(x,y) {size}×{size}, σ={sigma:F2}, краї: {border}"));
    }

    [RelayCommand]
    private Task ApplyMedianFilterAsync()
    {
        int size = IndexToOddSize(MedianSizeIndex, 3);
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync($"Медіанний {size}×{size}", (src, prog, ct) =>
            (SpatialFilters.MedianFilter(src, size, border, prog, ct), $"Нелінійне вікно {size}×{size} (stackalloc), краї: {border}"));
    }

    [RelayCommand]
    private Task ApplySobelAsync()
    {
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync("Оператор Собеля", (src, prog, ct) =>
            (SpatialFilters.SobelEdgeDetection(src, border, prog, ct), $"Модуль градієнта √(Gx² + Gy²), краї: {border}"));
    }

    [RelayCommand]
    private Task ApplyPrewittAsync()
    {
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync("Оператор Прюітта", (src, prog, ct) =>
            (SpatialFilters.PrewittEdgeDetection(src, border, prog, ct), $"Градієнт Прюітта √(Gx² + Gy²), краї: {border}"));
    }

    [RelayCommand]
    private Task ApplyLaplacianAsync()
    {
        bool use8 = LaplacianUse8Neighbors;
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync($"Лаплас ({(use8 ? "8-зв." : "4-зв.")})", (src, prog, ct) =>
            (SpatialFilters.LaplacianFilter(src, use8, border, prog, ct), $"Друга похідна ({(use8 ? "8-зв'язне" : "4-зв'язне")} ядро), краї: {border}"));
    }

    [RelayCommand]
    private Task ApplySharpenAsync()
    {
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync("Різкість 3×3", (src, prog, ct) =>
            (SpatialFilters.Sharpen(src, border, prog, ct), $"Згортка різкості 3×3, краї: {border}"));
    }

    [RelayCommand]
    private Task ApplyUnsharpMaskAsync()
    {
        double sigma = UnsharpSigma;
        double amount = UnsharpAmount;
        BorderMode border = CurrentBorderMode;
        return ExecuteFilterAsync($"Нерізке маскування (α={amount:F1})", (src, prog, ct) =>
            (SpatialFilters.UnsharpMask(src, sigma, amount, border, prog, ct), $"I + {amount:F2}·(I − G(σ={sigma:F1})*I), краї: {border}"));
    }

    [RelayCommand]
    private void LoadCustomKernelPreset(string preset)
    {
        int n = CustomKernelColumns;
        float[] values = new float[n * n];
        float divisor = 1f;
        float offset = 0f;

        if (n == 3)
        {
            switch (preset)
            {
                case "Sharpen": values = [0, -1, 0, -1, 5, -1, 0, -1, 0]; break;
                case "Emboss": values = [-2, -1, 0, -1, 1, 1, 0, 1, 2]; offset = 128f; break;
                case "Outline": values = [-1, -1, -1, -1, 8, -1, -1, -1, -1]; break;
                case "Blur": values = [1, 2, 1, 2, 4, 2, 1, 2, 1]; divisor = 16f; break;
                default: values[4] = 1f; break;
            }
        }
        else
        {
            switch (preset)
            {
                case "Gaussian5x5":
                case "Blur":
                    values = [1, 4, 6, 4, 1, 4, 16, 24, 16, 4, 6, 24, 36, 24, 6, 4, 16, 24, 16, 4, 1, 4, 6, 4, 1];
                    divisor = 256f;
                    break;
                case "Sharpen":
                    values = [0, 0, -1, 0, 0, 0, -1, -2, -1, 0, -1, -2, 17, -2, -1, 0, -1, -2, -1, 0, 0, 0, -1, 0, 0];
                    divisor = 5f;
                    break;
                case "Emboss":
                    values = [-2, -1, 0, 0, 0, -1, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0, 1, 2];
                    offset = 128f;
                    break;
                case "Outline":
                    values = [-1, -1, -1, -1, -1, -1, 0, 0, 0, -1, -1, 0, 16, 0, -1, -1, 0, 0, 0, -1, -1, -1, -1, -1, -1];
                    break;
                default:
                    values[12] = 1f;
                    break;
            }
        }

        for (int i = 0; i < CustomKernelCells.Count && i < values.Length; i++)
            CustomKernelCells[i].ValueText = values[i].ToString("0.###", CultureInfo.InvariantCulture);

        CustomKernelDivisor = divisor.ToString("0.###", CultureInfo.InvariantCulture);
        CustomKernelOffset = offset.ToString("0.###", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private Task ApplyCustomKernelAsync()
    {
        int n = CustomKernelColumns;
        float[,] kernel = new float[n, n];
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                string raw = CustomKernelCells[r * n + c].ValueText.Replace(',', '.');
                kernel[r, c] = float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
            }
        }

        float divisor = float.TryParse(CustomKernelDivisor.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && MathF.Abs(d) > 1e-6f ? d : 1f;
        float offset = float.TryParse(CustomKernelOffset.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float o) ? o : 0f;
        BorderMode border = CurrentBorderMode;

        return ExecuteFilterAsync($"Кастомне ядро {n}×{n}", (src, prog, ct) =>
            (SpatialFilters.CustomKernel(src, kernel, divisor, offset, border, prog, ct),
             $"Матриця {n}×{n}, дільник={divisor:0.##}, зміщення={offset:0.##}, краї: {border}"));
    }

    [RelayCommand]
    private async Task ApplyFftFilterAsync()
    {
        if (_workingBaseBuffer is null || IsProcessing) return;

        FrequencyFilterKind kind = (FrequencyFilterKind)Math.Clamp(SelectedFftKindIndex, 0, 2);
        FrequencyPassMode pass = (FrequencyPassMode)Math.Clamp(SelectedFftPassIndex, 0, 1);
        double d0 = FftCutoffRadius;
        int order = FftButterworthOrder;
        bool color = FftProcessColor;

        FftResult? fftRes = null;
        string label = $"2D FFT {kind} {(pass == FrequencyPassMode.LowPass ? "LP" : "HP")} (D₀={d0:F0})";

        await ExecuteFilterAsync(label, (src, prog, ct) =>
        {
            fftRes = FourierTransform2D.ApplyFrequencyFilter(src, kind, pass, d0, order, color, prog, ct);
            string detail = $"2D FFT ({fftRes.PaddedWidth}×{fftRes.PaddedHeight}), {kind} {pass}, D₀={d0:F0}" +
                            (kind == FrequencyFilterKind.Butterworth ? $", n={order}" : string.Empty);
            return (fftRes.FilteredImage, detail);
        });

        if (fftRes is not null)
        {
            _lastOriginalSpectrumBuffer = fftRes.OriginalSpectrum;
            _lastFilteredSpectrumBuffer = fftRes.FilteredSpectrum;
            OriginalSpectrumImage = _converterService.ToWriteableBitmap(fftRes.OriginalSpectrum);
            FilteredSpectrumImage = _converterService.ToWriteableBitmap(fftRes.FilteredSpectrum);
            HasSpectrum = true;
            TopRightTabIndex = 1; // Перемикаємо верхню панель на вкладку "2D Спектр"
            FftInfoText = $"Спектр {fftRes.PaddedWidth}×{fftRes.PaddedHeight} • log(1 + |F(u,v)|) • D₀={d0:F0}";
        }
    }

    [RelayCommand]
    private void InspectOriginalSpectrum()
    {
        if (_lastOriginalSpectrumBuffer is null) return;
        _displayedBuffer = _lastOriginalSpectrumBuffer;
        DisplayedImage = _converterService.ToWriteableBitmap(_lastOriginalSpectrumBuffer);
        ViewModeIndex = 0;
        NotifyUser("Перегляд спектра оригіналу: log(1 + |F(u,v)|) — клікніть по історії, щоб повернутись", autoHideMs: 3600);
    }

    [RelayCommand]
    private void InspectFilteredSpectrum()
    {
        if (_lastFilteredSpectrumBuffer is null) return;
        _displayedBuffer = _lastFilteredSpectrumBuffer;
        DisplayedImage = _converterService.ToWriteableBitmap(_lastFilteredSpectrumBuffer);
        ViewModeIndex = 0;
        NotifyUser("Перегляд відфільтрованого спектра: |F(u,v)·H(u,v)| — клікніть по історії, щоб повернутись", autoHideMs: 3600);
    }

    [RelayCommand]
    private async Task ApplyOtsuAsync()
    {
        OtsuResult? otsu = null;
        await ExecuteFilterAsync("Бінаризація Оцу", (src, prog, ct) =>
        {
            otsu = Thresholding.OtsuThreshold(src, prog, ct);
            return (otsu.BinaryImage, $"Оптимальний поріг T* = {otsu.OptimalThreshold}/255 • Об'єкт: {otsu.ForegroundPercent:F1}%");
        });

        if (otsu is not null)
        {
            _lastOtsuThreshold = otsu.OptimalThreshold;
            OtsuResultText = $"T* = {otsu.OptimalThreshold} | σ²_B = {otsu.BetweenClassVariance:F1} | Об'єкт: {otsu.ForegroundPercent:F1}%";
            RefreshHistogramImage();
        }
    }

    [RelayCommand]
    private Task ApplyAdaptiveThresholdAsync()
    {
        int block = AdaptiveBlockSize % 2 == 0 ? AdaptiveBlockSize + 1 : AdaptiveBlockSize;
        double c = AdaptiveOffsetC;
        return ExecuteFilterAsync($"Адаптивна ({block}×{block})", (src, prog, ct) =>
            (Thresholding.AdaptiveThreshold(src, block, c, prog, ct),
             $"Інтегральне зображення O(W·H), вікно {block}×{block}, C={c:F1}"));
    }

    [RelayCommand]
    private async Task ApplyHarrisAsync()
    {
        double k = HarrisK;
        double thr = HarrisThresholdPercent;
        int nms = HarrisNmsRadius;
        HarrisResult? harris = null;

        await ExecuteFilterAsync("Кути Харріса", (src, prog, ct) =>
        {
            harris = HarrisCornerDetector.Detect(src, k, thr, nms, prog, ct);
            return (harris.AnnotatedImage, $"Знайдено кутів: {harris.CornerCount} (k={k:F3}, поріг={thr:F1}%, NMS={nms}px)");
        });

        if (harris is not null)
            HarrisResultText = $"Виявлено кутових точок: {harris.CornerCount}";
    }

    // ==================== ДОПОМІЖНІ МЕТОДИ ====================

    private void UpdateStatistics(PixelBuffer buffer)
    {
        ApplyStatistics(HistogramCalculator.Analyze(buffer));
    }

    private void ApplyStatistics(ImageStatistics stats)
    {
        _currentStatistics = stats;

        MeanText = $"{stats.Mean:F2}";
        VarianceText = $"{stats.Variance:F1}";
        StdDevText = $"{stats.StandardDeviation:F2}";
        EntropyText = $"{stats.Entropy:F3} біт";
        MinMaxText = $"{stats.MinBrightness} .. {stats.MaxBrightness}";
        MedianText = $"{stats.MedianBrightness}";
        RgbMeansText = $"R {stats.MeanR:F0}  •  G {stats.MeanG:F0}  •  B {stats.MeanB:F0}";

        RefreshHistogramImage();
    }

    private void RefreshHistogramImage()
    {
        if (_currentStatistics is null) return;
        var mode = (HistogramChannelMode)Math.Clamp(SelectedHistogramModeIndex, 0, 4);
        PixelBuffer histBuf = HistogramRenderer.Render(
            _currentStatistics,
            mode,
            width: _histogramWidth,
            height: _histogramHeight,
            thresholdMarker: _lastOtsuThreshold);
        HistogramImage = _converterService.ToWriteableBitmap(histBuf);
    }

    private void RefreshChannelThumbnails(PixelBuffer source)
    {
        foreach (var ch in Channels)
        {
            PixelBuffer chBuf = _converterService.ExtractChannelPreview(source, ch.Mode);
            ch.Thumbnail = _converterService.ToThumbnailBitmap(chBuf, maxSide: 34);
        }
    }

    private void ResetChannelSelectionToRgb()
    {
        for (int i = 0; i < Channels.Count; i++)
            Channels[i].IsSelected = i == 0;
    }

    private void RebuildCustomKernelGrid(bool is5x5)
    {
        CustomKernelCells.Clear();
        int count = is5x5 ? 25 : 9;
        for (int i = 0; i < count; i++)
            CustomKernelCells.Add(new KernelCellViewModel(0f));
    }

    private static int IndexToOddSize(int index, int start) => start + Math.Clamp(index, 0, 4) * 2;
}
