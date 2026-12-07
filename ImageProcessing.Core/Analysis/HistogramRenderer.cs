using System;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Analysis;

/// <summary>
/// Візуалізатор гістограм у растровий <see cref="PixelBuffer"/> із підтримкою
/// режимів Luminance, R, G, B та напівпрозорого накладення RGB.
/// </summary>
public static class HistogramRenderer
{
    /// <summary>
    /// Рендерить гістограму на основі <see cref="ImageStatistics"/> в обраному канальному режимі
    /// з опціональною вертикальною лінією порогу (наприклад, оптимального порогу Оцу $T^*$).
    /// </summary>
    public static PixelBuffer Render(
        ImageStatistics stats,
        HistogramChannelMode mode = HistogramChannelMode.RgbOverlay,
        int width = 256,
        int height = 130,
        int? thresholdMarker = null)
    {
        ArgumentNullException.ThrowIfNull(stats);

        PixelBuffer buffer = mode switch
        {
            HistogramChannelMode.Luminance => RenderSingleChannel(stats.LuminanceHistogram, new ColorRgba(210, 225, 245), width, height),
            HistogramChannelMode.Red => RenderSingleChannel(stats.RedHistogram, new ColorRgba(240, 82, 82), width, height),
            HistogramChannelMode.Green => RenderSingleChannel(stats.GreenHistogram, new ColorRgba(74, 222, 128), width, height),
            HistogramChannelMode.Blue => RenderSingleChannel(stats.BlueHistogram, new ColorRgba(96, 165, 250), width, height),
            HistogramChannelMode.RgbOverlay => RenderRgbOverlay(stats, width, height),
            _ => RenderRgbOverlay(stats, width, height)
        };

        if (thresholdMarker is int t && t >= 0 && t <= 255)
        {
            DrawThresholdMarker(buffer, t);
        }

        return buffer;
    }

    private static void DrawThresholdMarker(PixelBuffer buffer, int threshold)
    {
        int x = Math.Clamp((int)Math.Round(threshold * (buffer.Width - 1) / 255.0), 0, buffer.Width - 1);
        var lineColor = new ColorRgba(245, 245, 245, 255);
        var accentColor = new ColorRgba(255, 210, 90, 255);

        // Вертикальна пунктирна лінія на всю висоту гістограми
        for (int y = 0; y < buffer.Height; y++)
        {
            if ((y % 4) != 3)
                buffer.SetPixel(x, y, accentColor);
        }

        // Невеликий трикутний покажчик зверху для миттєвого візуального зчитування T*
        for (int row = 0; row < 5 && row < buffer.Height; row++)
        {
            int half = 4 - row;
            for (int dx = -half; dx <= half; dx++)
            {
                int px = x + dx;
                if ((uint)px < (uint)buffer.Width)
                    buffer.SetPixel(px, row, lineColor);
            }
        }
    }

    private static PixelBuffer CreateBackgroundWithGrid(int width, int height)
    {
        var buffer = new PixelBuffer(width, height, PixelFormat.Bgra32);
        var bg = new ColorRgba(26, 26, 26);
        var grid = new ColorRgba(44, 44, 44);

        for (int y = 0; y < height; y++)
        {
            bool isHGrid = y == height / 4 || y == height / 2 || y == (height * 3) / 4;
            for (int x = 0; x < width; x++)
            {
                bool isVGrid = x == width / 4 || x == width / 2 || x == (width * 3) / 4;
                buffer.SetPixel(x, y, (isHGrid || isVGrid) ? grid : bg);
            }
        }

        return buffer;
    }

    private static PixelBuffer RenderSingleChannel(int[] histogram, ColorRgba barColor, int width, int height)
    {
        var buffer = CreateBackgroundWithGrid(width, height);
        int maxVal = FindRobustMax(histogram);

        int plotHeight = height - 6;

        for (int x = 0; x < width; x++)
        {
            int bin = Math.Clamp((x * 256) / width, 0, 255);
            int barHeight = Math.Min(plotHeight, (int)((histogram[bin] / (double)maxVal) * plotHeight));
            int topY = height - 1 - barHeight;

            for (int y = height - 1; y >= topY; y--)
            {
                // Трохи світліший верхній контур стовпчика для візуальної чіткості
                var color = y == topY
                    ? new ColorRgba(
                        (byte)Math.Min(255, barColor.R + 40),
                        (byte)Math.Min(255, barColor.G + 40),
                        (byte)Math.Min(255, barColor.B + 40))
                    : barColor;

                buffer.SetPixel(x, y, color);
            }
        }

        return buffer;
    }

    private static PixelBuffer RenderRgbOverlay(ImageStatistics stats, int width, int height)
    {
        var buffer = CreateBackgroundWithGrid(width, height);

        int maxR = FindRobustMax(stats.RedHistogram);
        int maxG = FindRobustMax(stats.GreenHistogram);
        int maxB = FindRobustMax(stats.BlueHistogram);
        int maxVal = Math.Max(1, Math.Max(maxR, Math.Max(maxG, maxB)));

        int plotHeight = height - 6;

        for (int x = 0; x < width; x++)
        {
            int bin = Math.Clamp((x * 256) / width, 0, 255);
            int hR = Math.Min(plotHeight, (int)((stats.RedHistogram[bin] / (double)maxVal) * plotHeight));
            int hG = Math.Min(plotHeight, (int)((stats.GreenHistogram[bin] / (double)maxVal) * plotHeight));
            int hB = Math.Min(plotHeight, (int)((stats.BlueHistogram[bin] / (double)maxVal) * plotHeight));

            int maxH = Math.Max(hR, Math.Max(hG, hB));

            for (int dy = 0; dy <= maxH; dy++)
            {
                int y = height - 1 - dy;
                if (y < 0) break;

                ColorRgba bg = buffer.GetPixel(x, y);
                int r = bg.R;
                int g = bg.G;
                int b = bg.B;

                if (dy <= hR) r = dy == hR ? 255 : Math.Min(255, r + 185);
                if (dy <= hG) g = dy == hG ? 255 : Math.Min(255, g + 175);
                if (dy <= hB) b = dy == hB ? 255 : Math.Min(255, b + 205);

                buffer.SetPixel(x, y, new ColorRgba((byte)r, (byte)g, (byte)b, 255));
            }
        }

        return buffer;
    }

    /// <summary>
    /// Знаходить пік гістограми з ігноруванням екстремальних одиничних викидів на 0/255,
    /// щоб графік залишався інформативним навіть для бінаризованих або обрізаних фото.
    /// </summary>
    private static int FindRobustMax(int[] histogram)
    {
        int maxInner = 0;
        for (int i = 1; i < 255; i++)
        {
            if (histogram[i] > maxInner) maxInner = histogram[i];
        }

        int maxEnds = Math.Max(histogram[0], histogram[255]);
        if (maxInner == 0)
            return Math.Max(1, maxEnds);

        // Якщо крайні біни значно більші за середину, обмежуємо їх масштаб, щоб середина була видима
        return maxEnds > maxInner * 3 ? maxInner * 2 : Math.Max(maxInner, maxEnds);
    }
}
