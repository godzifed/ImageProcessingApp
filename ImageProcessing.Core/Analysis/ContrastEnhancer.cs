using System;
using System.Threading;
using System.Threading.Tasks;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Analysis;

/// <summary>
/// Алгоритми точкової корекції контрасту: лінійне розтягування контрасту
/// та еквалізація гістограми (Histogram Equalization).
/// </summary>
public static class ContrastEnhancer
{
    /// <summary>
    /// Виконує лінійну корекцію контрасту (Linear Contrast Stretching) із відсіканням
    /// нижнього та верхнього перцентилів для стійкості до одиничних викидів.
    /// </summary>
    /// <param name="source">Вхідне зображення.</param>
    /// <param name="lowClipPercent">Відсоток найтемніших пікселів для відсікання (0–20%).</param>
    /// <param name="highClipPercent">Відсоток найсвітліших пікселів для відсікання (0–20%).</param>
    /// <param name="progress">Індикатор прогресу виконання (0–100%).</param>
    /// <param name="cancellationToken">Токен скасування операції.</param>
    public static PixelBuffer LinearContrastStretch(
        PixelBuffer source,
        double lowClipPercent = 1.0,
        double highClipPercent = 1.0,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var stats = HistogramCalculator.Analyze(source);
        long total = stats.TotalPixels;

        byte[] lutR = BuildStretchLut(stats.RedHistogram, total, lowClipPercent, highClipPercent);
        byte[] lutG = BuildStretchLut(stats.GreenHistogram, total, lowClipPercent, highClipPercent);
        byte[] lutB = BuildStretchLut(stats.BlueHistogram, total, lowClipPercent, highClipPercent);

        return ApplyChannelLut(source, lutR, lutG, lutB, progress, cancellationToken);
    }

    /// <summary>
    /// Виконує еквалізацію гістограми (Histogram Equalization) у колірному просторі YCbCr
    /// (вирівнювання каналу яскравості Y за кумулятивною функцією розподілу CDF із збереженням кольоровості Cb, Cr).
    /// </summary>
    public static PixelBuffer HistogramEqualization(
        PixelBuffer source,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var stats = HistogramCalculator.Analyze(source);
        int[] hist = stats.LuminanceHistogram;
        int totalPixels = source.Width * source.Height;

        // 1. Обчислення кумулятивної функції розподілу (CDF)
        int[] cdf = new int[256];
        int runningSum = 0;
        int cdfMin = 0;
        for (int i = 0; i < 256; i++)
        {
            runningSum += hist[i];
            cdf[i] = runningSum;
            if (cdfMin == 0 && runningSum > 0)
                cdfMin = runningSum;
        }

        // 2. Побудова таблиці перетворення (LUT) для яскравості Y
        byte[] lutY = new byte[256];
        double denom = Math.Max(1, totalPixels - cdfMin);
        for (int i = 0; i < 256; i++)
        {
            double normalized = (cdf[i] - cdfMin) / denom;
            lutY[i] = (byte)Math.Clamp(Math.Round(normalized * 255.0), 0, 255);
        }

        // 3. Застосування вирівняної яскравості Y зі збереженням Cb/Cr
        var result = new PixelBuffer(source.Width, source.Height, source.Format);
        int height = source.Height;
        int width = source.Width;
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            ReadOnlySpan<byte> srcRow = source.GetReadOnlyRowSpan(y);
            Span<byte> dstRow = result.GetRowSpan(y);

            if (source.Format == PixelFormat.Bgra32)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = x * 4;
                    byte b = srcRow[idx];
                    byte g = srcRow[idx + 1];
                    byte r = srcRow[idx + 2];
                    byte a = srcRow[idx + 3];

                    // RGB -> YCbCr (BT.601)
                    double yVal = 0.299 * r + 0.587 * g + 0.114 * b;
                    double cb = -0.168736 * r - 0.331264 * g + 0.5 * b;
                    double cr = 0.5 * r - 0.418688 * g - 0.081312 * b;

                    double newY = lutY[Math.Clamp((int)Math.Round(yVal), 0, 255)];

                    // YCbCr -> RGB
                    int newR = (int)Math.Round(newY + 1.402 * cr);
                    int newG = (int)Math.Round(newY - 0.344136 * cb - 0.714136 * cr);
                    int newB = (int)Math.Round(newY + 1.772 * cb);

                    dstRow[idx] = (byte)Math.Clamp(newB, 0, 255);
                    dstRow[idx + 1] = (byte)Math.Clamp(newG, 0, 255);
                    dstRow[idx + 2] = (byte)Math.Clamp(newR, 0, 255);
                    dstRow[idx + 3] = a;
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    var c = source.GetPixel(x, y);
                    byte newGray = lutY[c.ToGrayscale()];
                    result.SetPixel(x, y, new ColorRgba(newGray, newGray, newGray, c.A));
                }
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report((done * 100) / height);
        });

        return result;
    }

    private static byte[] BuildStretchLut(int[] histogram, long totalPixels, double lowClipPercent, double highClipPercent)
    {
        long lowThreshold = (long)(totalPixels * Math.Clamp(lowClipPercent, 0, 45) / 100.0);
        long highThreshold = (long)(totalPixels * Math.Clamp(highClipPercent, 0, 45) / 100.0);

        int minLevel = 0;
        long acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += histogram[i];
            if (acc > lowThreshold)
            {
                minLevel = i;
                break;
            }
        }

        int maxLevel = 255;
        acc = 0;
        for (int i = 255; i >= 0; i--)
        {
            acc += histogram[i];
            if (acc > highThreshold)
            {
                maxLevel = i;
                break;
            }
        }

        byte[] lut = new byte[256];
        if (maxLevel <= minLevel)
        {
            for (int i = 0; i < 256; i++) lut[i] = (byte)i;
            return lut;
        }

        double scale = 255.0 / (maxLevel - minLevel);
        for (int i = 0; i < 256; i++)
        {
            double mapped = (i - minLevel) * scale;
            lut[i] = (byte)Math.Clamp(Math.Round(mapped), 0, 255);
        }

        return lut;
    }

    private static PixelBuffer ApplyChannelLut(
        PixelBuffer source,
        byte[] lutR,
        byte[] lutG,
        byte[] lutB,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var result = new PixelBuffer(source.Width, source.Height, source.Format);
        int height = source.Height;
        int width = source.Width;
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            ReadOnlySpan<byte> srcRow = source.GetReadOnlyRowSpan(y);
            Span<byte> dstRow = result.GetRowSpan(y);

            if (source.Format == PixelFormat.Bgra32)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = x * 4;
                    dstRow[idx] = lutB[srcRow[idx]];
                    dstRow[idx + 1] = lutG[srcRow[idx + 1]];
                    dstRow[idx + 2] = lutR[srcRow[idx + 2]];
                    dstRow[idx + 3] = srcRow[idx + 3];
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    var c = source.GetPixel(x, y);
                    result.SetPixel(x, y, new ColorRgba(lutR[c.R], lutG[c.G], lutB[c.B], c.A));
                }
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report((done * 100) / height);
        });

        return result;
    }
}
