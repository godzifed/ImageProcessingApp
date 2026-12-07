using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace ImageProcessing.UI.Controls;

/// <summary>
/// Інтерактивний елемент керування Split-View (шторка порівняння) для наочного зіставлення
/// оригінального та обробленого зображень перетягуванням вертикального розділювача,
/// із підтримкою інспектора пікселя під курсором.
/// </summary>
public sealed class SplitImageView : Control
{
    public static readonly StyledProperty<IImage?> OriginalSourceProperty =
        AvaloniaProperty.Register<SplitImageView, IImage?>(nameof(OriginalSource));

    public static readonly StyledProperty<IImage?> ProcessedSourceProperty =
        AvaloniaProperty.Register<SplitImageView, IImage?>(nameof(ProcessedSource));

    public static readonly StyledProperty<double> SplitRatioProperty =
        AvaloniaProperty.Register<SplitImageView, double>(
            nameof(SplitRatio),
            defaultValue: 0.5,
            defaultBindingMode: BindingMode.TwoWay,
            coerce: (_, v) => Math.Clamp(v, 0.0, 1.0));

    private bool _isDragging;
    private Rect _lastImageRect;

    /// <summary>
    /// Подія наведення курсора на піксель зображення: (x, y, isOriginalSide).
    /// </summary>
    public event Action<int, int, bool>? PixelHovered;

    /// <summary>
    /// Подія виходу курсора за межі зображення.
    /// </summary>
    public event Action? PixelExited;

    static SplitImageView()
    {
        AffectsRender<SplitImageView>(OriginalSourceProperty, ProcessedSourceProperty, SplitRatioProperty);
    }

    public SplitImageView()
    {
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    public IImage? OriginalSource
    {
        get => GetValue(OriginalSourceProperty);
        set => SetValue(OriginalSourceProperty, value);
    }

    public IImage? ProcessedSource
    {
        get => GetValue(ProcessedSourceProperty);
        set => SetValue(ProcessedSourceProperty, value);
    }

    public double SplitRatio
    {
        get => GetValue(SplitRatioProperty);
        set => SetValue(SplitRatioProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IImage? orig = OriginalSource;
        IImage? proc = ProcessedSource ?? orig;
        if (orig is null || proc is null || Bounds.Width <= 1 || Bounds.Height <= 1)
            return;

        Size imgSize = orig.Size;
        if (imgSize.Width <= 0 || imgSize.Height <= 0)
            return;

        double scale = Math.Min(Bounds.Width / imgSize.Width, Bounds.Height / imgSize.Height);
        double drawW = imgSize.Width * scale;
        double drawH = imgSize.Height * scale;
        double offsetX = (Bounds.Width - drawW) / 2.0;
        double offsetY = (Bounds.Height - drawH) / 2.0;
        var destRect = new Rect(offsetX, offsetY, drawW, drawH);
        _lastImageRect = destRect;

        var srcRect = new Rect(0, 0, imgSize.Width, imgSize.Height);
        double splitX = destRect.X + destRect.Width * SplitRatio;

        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 2), destRect.Inflate(1));

        // Права частина (Оброблене)
        context.DrawImage(proc, srcRect, destRect);

        // Ліва частина (Оригінал)
        var leftClip = new Rect(destRect.X, destRect.Y, Math.Max(0, splitX - destRect.X), destRect.Height);
        using (context.PushClip(leftClip))
        {
            context.DrawImage(orig, srcRect, destRect);
        }

        // Вертикальна лінія-розділювач
        var shadowPen = new Pen(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 3.0);
        var linePen = new Pen(new SolidColorBrush(Color.FromRgb(230, 230, 230)), 1.5);
        context.DrawLine(shadowPen, new Point(splitX, destRect.Top), new Point(splitX, destRect.Bottom));
        context.DrawLine(linePen, new Point(splitX, destRect.Top), new Point(splitX, destRect.Bottom));

        // Кругла ручка перетягування
        double midY = destRect.Y + destRect.Height / 2.0;
        var handleBg = new SolidColorBrush(Color.FromArgb(240, 38, 38, 38));
        var handlePen = new Pen(new SolidColorBrush(Color.FromRgb(212, 212, 212)), 1.75);
        context.DrawEllipse(handleBg, handlePen, new Point(splitX, midY), 15, 15);

        var arrows = new FormattedText(
            "◀ ▶",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.Bold),
            9.5,
            Brushes.White);
        context.DrawText(arrows, new Point(splitX - arrows.Width / 2.0, midY - arrows.Height / 2.0));

        DrawBadge(context, "ОРИГІНАЛ", destRect.X + 8, destRect.Y + 8, alignRight: false);
        DrawBadge(context, "ОБРОБЛЕНЕ", destRect.Right - 8, destRect.Y + 8, alignRight: true);
    }

    private static void DrawBadge(DrawingContext context, string text, double anchorX, double y, bool alignRight)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.SemiBold),
            10,
            new SolidColorBrush(Color.FromRgb(230, 230, 230)));

        double padX = 7;
        double padY = 3;
        double boxW = ft.Width + padX * 2;
        double boxH = ft.Height + padY * 2;
        double x = alignRight ? anchorX - boxW : anchorX;

        var bg = new SolidColorBrush(Color.FromArgb(195, 34, 34, 34));
        var border = new Pen(new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)), 1);
        context.DrawRectangle(bg, border, new Rect(x, y, boxW, boxH), 3, 3);
        context.DrawText(ft, new Point(x + padX, y + padY));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            e.Pointer.Capture(this);
            UpdateRatioFromPoint(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point pos = e.GetPosition(this);

        if (_isDragging)
        {
            UpdateRatioFromPoint(pos);
            e.Handled = true;
        }

        ReportPixelHover(pos);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        PixelExited?.Invoke();
    }

    private void UpdateRatioFromPoint(Point p)
    {
        if (_lastImageRect.Width <= 1) return;
        SplitRatio = Math.Clamp((p.X - _lastImageRect.X) / _lastImageRect.Width, 0.0, 1.0);
    }

    private void ReportPixelHover(Point p)
    {
        IImage? orig = OriginalSource;
        if (orig is null || _lastImageRect.Width <= 1 || _lastImageRect.Height <= 1)
        {
            PixelExited?.Invoke();
            return;
        }

        if (!_lastImageRect.Contains(p))
        {
            PixelExited?.Invoke();
            return;
        }

        int imgW = (int)orig.Size.Width;
        int imgH = (int)orig.Size.Height;
        int px = Math.Clamp((int)Math.Floor((p.X - _lastImageRect.X) / _lastImageRect.Width * imgW), 0, imgW - 1);
        int py = Math.Clamp((int)Math.Floor((p.Y - _lastImageRect.Y) / _lastImageRect.Height * imgH), 0, imgH - 1);
        double splitX = _lastImageRect.X + _lastImageRect.Width * SplitRatio;
        bool isOriginalSide = p.X < splitX;

        PixelHovered?.Invoke(px, py, isOriginalSide);
    }
}
