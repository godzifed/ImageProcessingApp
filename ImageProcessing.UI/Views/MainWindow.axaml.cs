using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ImageProcessing.UI.ViewModels;

namespace ImageProcessing.UI.Views;

public partial class MainWindow : Window
{
    private static readonly Geometry MaximizeGeometry = Geometry.Parse("M4,4H20V20H4V4M6,6V18H18V6H6Z");
    private static readonly Geometry RestoreGeometry = Geometry.Parse("M4,8H8V4H20V16H16V20H4V8M16,8V14H18V6H10V8H16M6,10V18H14V10H6Z");
    private static readonly string[] SupportedExtensions = [".png", ".jpg", ".jpeg", ".bmp"];

    private WindowState _preFullScreenState = WindowState.Normal;
    private ScrollViewer? _panningScrollViewer;
    private Point _panStartPoint;
    private Vector _panStartOffset;
    private bool _isSyncingSideScroll;
    private bool _isSpacePressed;

    public MainWindow()
    {
        InitializeComponent();
        PropertyChanged += OnWindowPropertyChanged;
        KeyUp += OnWindowKeyUp;

        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);

        if (SplitViewControl is not null)
        {
            SplitViewControl.PixelHovered += OnSplitPixelHovered;
            SplitViewControl.PixelExited += OnSplitPixelExited;
        }

        if (SplitViewManualControl is not null)
        {
            SplitViewManualControl.PixelHovered += OnSplitPixelHovered;
            SplitViewManualControl.PixelExited += OnSplitPixelExited;
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
        {
            UpdateWindowStateVisuals();
        }
    }

    private void UpdateWindowStateVisuals()
    {
        bool isMaxOrFull = WindowState is WindowState.Maximized or WindowState.FullScreen;
        if (MaximizeRestoreIcon is not null)
            MaximizeRestoreIcon.Data = isMaxOrFull ? RestoreGeometry : MaximizeGeometry;

        Padding = WindowState == WindowState.Maximized ? OffScreenMargin : new Thickness(0);
    }

    private void OnCanvasViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.UpdateViewportSize(e.NewSize.Width, e.NewSize.Height);
        }
    }

    private void OnHistogramAreaSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            vm.UpdateHistogramSize(e.NewSize.Width, e.NewSize.Height, scaling);
        }
    }

    // ==================== DRAG & DROP ФАЙЛІВ ====================

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.TryGetFiles()?.Any() == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnWindowDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;

        foreach (IStorageItem item in files)
        {
            string? path = item.TryGetLocalPath();
            if (path is null) continue;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (SupportedExtensions.Contains(ext))
            {
                await vm.LoadImageAsync(path);
                break;
            }
        }
    }

    // ==================== DRAG-TO-PAN ТА СИНХРОННИЙ СКРОЛ ====================

    private void OnPanPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ScrollViewer sv)
            return;

        var props = e.GetCurrentPoint(sv).Properties;
        bool isMiddle = props.IsMiddleButtonPressed;
        bool isSpaceLeft = props.IsLeftButtonPressed && _isSpacePressed && !ReferenceEquals(sv, SplitManualScroll);

        if (isMiddle || isSpaceLeft)
        {
            _panningScrollViewer = sv;
            _panStartPoint = e.GetPosition(sv);
            _panStartOffset = sv.Offset;
            sv.Cursor = new Cursor(StandardCursorType.Hand);
            e.Pointer.Capture(sv);
            e.Handled = true;
        }
    }

    private void OnPanPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_panningScrollViewer is null || !ReferenceEquals(sender, _panningScrollViewer))
            return;

        Point current = e.GetPosition(_panningScrollViewer);
        Vector delta = current - _panStartPoint;
        double newX = Math.Clamp(_panStartOffset.X - delta.X, 0, Math.Max(0, _panningScrollViewer.Extent.Width - _panningScrollViewer.Viewport.Width));
        double newY = Math.Clamp(_panStartOffset.Y - delta.Y, 0, Math.Max(0, _panningScrollViewer.Extent.Height - _panningScrollViewer.Viewport.Height));

        _panningScrollViewer.Offset = new Vector(newX, newY);
        e.Handled = true;
    }

    private void OnPanPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_panningScrollViewer is null || !ReferenceEquals(sender, _panningScrollViewer))
            return;

        _panningScrollViewer.Cursor = Cursor.Default;
        e.Pointer.Capture(null);
        _panningScrollViewer = null;
        e.Handled = true;
    }

    private void OnSideScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isSyncingSideScroll || SideOrigScroll is null || SideProcScroll is null)
            return;

        _isSyncingSideScroll = true;
        try
        {
            if (ReferenceEquals(sender, SideOrigScroll))
                SideProcScroll.Offset = SideOrigScroll.Offset;
            else if (ReferenceEquals(sender, SideProcScroll))
                SideOrigScroll.Offset = SideProcScroll.Offset;
        }
        finally
        {
            _isSyncingSideScroll = false;
        }
    }

    // ==================== ІНСПЕКТОР ПІКСЕЛЯ ====================

    private void OnSplitPixelHovered(int x, int y, bool isOriginalSide)
    {
        if (DataContext is MainViewModel vm)
            vm.UpdatePixelInspector(x, y, isOriginalSide);
    }

    private void OnSplitPixelExited()
    {
        if (DataContext is MainViewModel vm)
            vm.ClearPixelInspector();
    }

    private void OnOriginalImagePointerMoved(object? sender, PointerEventArgs e)
    {
        UpdateImagePixelInspector(sender as Image, e, useOriginal: true);
    }

    private void OnProcessedImagePointerMoved(object? sender, PointerEventArgs e)
    {
        UpdateImagePixelInspector(sender as Image, e, useOriginal: false);
    }

    private void OnImagePointerExited(object? sender, PointerEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.ClearPixelInspector();
    }

    private void UpdateImagePixelInspector(Image? imageControl, PointerEventArgs e, bool useOriginal)
    {
        if (DataContext is not MainViewModel vm || imageControl?.Source is null)
            return;

        Size imgSize = imageControl.Source.Size;
        Rect bounds = imageControl.Bounds;
        if (imgSize.Width <= 0 || imgSize.Height <= 0 || bounds.Width <= 1 || bounds.Height <= 1)
        {
            vm.ClearPixelInspector();
            return;
        }

        Point pos = e.GetPosition(imageControl);
        double scale = Math.Min(bounds.Width / imgSize.Width, bounds.Height / imgSize.Height);
        double drawW = imgSize.Width * scale;
        double drawH = imgSize.Height * scale;
        double offX = (bounds.Width - drawW) / 2.0;
        double offY = (bounds.Height - drawH) / 2.0;

        int px = (int)Math.Floor((pos.X - offX) / scale);
        int py = (int)Math.Floor((pos.Y - offY) / scale);

        if ((uint)px < (uint)imgSize.Width && (uint)py < (uint)imgSize.Height)
            vm.UpdatePixelInspector(px, py, useOriginal);
        else
            vm.ClearPixelInspector();
    }

    // ==================== КЕРУВАННЯ ВІКНОМ ТА ГАРЯЧІ КЛАВІШІ ====================

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e) => ToggleMaximizeRestore();
    private void OnMinimizeClicked(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestoreClicked(object? sender, RoutedEventArgs e) => ToggleMaximizeRestore();
    private void OnFullScreenClicked(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleMaximizeRestore()
    {
        WindowState = WindowState is WindowState.Maximized or WindowState.FullScreen
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _preFullScreenState;
        }
        else
        {
            _preFullScreenState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
            _isSpacePressed = false;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && FocusManager?.GetFocusedElement() is not TextBox)
            _isSpacePressed = true;

        if (e.Key == Key.F11)
        {
            ToggleFullScreen();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && WindowState == WindowState.FullScreen)
        {
            WindowState = _preFullScreenState;
            e.Handled = true;
            return;
        }

        if (DataContext is not MainViewModel vm) return;

        // Не перехоплюємо Ctrl+Z тощо, коли фокус знаходиться всередині текстового поля
        bool isTypingInTextBox = FocusManager?.GetFocusedElement() is TextBox;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            switch (e.Key)
            {
                case Key.O:
                    OnOpenFileClicked(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.S when vm.HasImage:
                    OnSaveFileClicked(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.Z when !isTypingInTextBox && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && vm.CanRedo:
                    vm.RedoCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Z when !isTypingInTextBox && vm.CanUndo:
                    vm.UndoCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Y when !isTypingInTextBox && vm.CanRedo:
                    vm.RedoCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.OemPlus or Key.Add when vm.HasImage:
                    vm.ZoomInCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.OemMinus or Key.Subtract when vm.HasImage:
                    vm.ZoomOutCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.D0 or Key.NumPad0 when vm.HasImage:
                    vm.FitToScreenCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.D1 or Key.NumPad1 when vm.HasImage:
                    vm.ZoomActualSizeCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
        }
    }

    // ==================== ФАЙЛОВІ ДІАЛОГИ ТА МАСШТАБУВАННЯ КОЛЕСОМ ====================

    private async void OnOpenFileClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Оберіть цифрове зображення",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Зображення (PNG, JPEG, BMP)")
                {
                    Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp" }
                }
            }
        });

        if (files.Count > 0)
            await vm.LoadImageAsync(files[0].Path.LocalPath);
    }

    private async void OnSaveFileClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Експортувати оброблене зображення",
            DefaultExtension = "png",
            SuggestedFileName = "processed_image",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("PNG зображення") { Patterns = new[] { "*.png" } },
                new FilePickerFileType("JPEG зображення") { Patterns = new[] { "*.jpg", "*.jpeg" } },
                new FilePickerFileType("BMP зображення (24-bit)") { Patterns = new[] { "*.bmp" } }
            }
        });

        if (file is not null)
            await vm.SaveImageAsync(file.Path.LocalPath);
    }

    private void OnCanvasPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasImage) return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Delta.Y > 0)
                vm.ZoomInCommand.Execute(null);
            else if (e.Delta.Y < 0)
                vm.ZoomOutCommand.Execute(null);

            e.Handled = true;
        }
    }

    private void OnExitClicked(object? sender, RoutedEventArgs e) => Close();
}
