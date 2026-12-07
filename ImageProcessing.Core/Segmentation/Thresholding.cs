using System;
using System.Threading;
using System.Threading.Tasks;
using ImageProcessing.Core.Analysis;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Segmentation;

/// <summary>
/// Результат глобальної бінаризації за методом Оцу.
/// </summary>
public sealed class OtsuResult
{
    public required PixelBuffer BinaryImage { get; init; }
    public required int OptimalThreshold { get; init; }
    public required double BetweenClassVariance { get; init; }
    public required double ForegroundPercent { get; init; }
}

/// <summary>
/// Алгоритми глобальної (метод Оцу) та адаптивної локальної бінаризації зображень.
/// </summary>
public static class Thresholding
{
    /// <summary>
    /// Глобальна автоматична бінаризація методом Оцу (Otsu's Thresholding):
    /// знаходить поріг $T^*$, що максимізує міжкласову дисперсію
    /// $\sigma_B^2(t) = \omega_0(t)\omega_1(t)(\mu_0(t) - \mu_1(t))^2$.
    /// </summary>
    public static OtsuResult OtsuThreshold(
        PixelBuffer source,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        int[] hist = HistogramCalculator.CalculateLuminance(source);
        long total = (long)source.Width * source.Height;

        double totalMeanSum = 0.0;
        for (int i = 0; i < 256; i++)
            totalMeanSum += i * (double)hist[i];

        double sumB = 0.0;
        long weightB = 0;
        double maxVariance = -1.0;
        int bestThreshold = 127;

        for (int t = 0; t < 256; t++)
        {
            weightB += hist[t];
            if (weightB == 0) continue;

            long weightF = total - weightB;
            if (weightF == 0) break;

            sumB += t * (double)hist[t];

            double meanB = sumB / weightB;
            double meanF = (totalMeanSum - sumB) / weightF;
            double diff = meanB - meanF;

            // Міжкласова дисперсія sigma_B^2(t)
            double betweenVariance = (weightB / (double)total) * (weightF / (double)total) * diff * diff;
            if (betweenVariance > maxVariance)
            {
                maxVariance = betweenVariance;
                bestThreshold = t;
            }
        }

        progress?.Report(25);

        var result = new PixelBuffer(source.Width, source.Height, PixelFormat.Bgra32);
        int width = source.Width;
        int height = source.Height;
        long foregroundCount = 0;
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            ReadOnlySpan<byte> srcRow = source.GetReadOnlyRowSpan(y);
            Span<byte> dstRow = result.GetRowSpan(y);
            long localFg = 0;

            for (int x = 0; x < width; x++)
            {
                byte lum;
                if (source.Format == PixelFormat.Bgra32)
                {
                    int idx = x << 2;
                    lum = (byte)((srcRow[idx + 2] * 77 + srcRow[idx + 1] * 150 + srcRow[idx] * 29) >> 8);
                }
                else
                {
                    lum = source.GetPixel(x, y).ToGrayscale();
                }

                byte val = lum > bestThreshold ? (byte)255 : (byte)0;
                if (val == 255) localFg++;

                int dstIdx = x << 2;
                dstRow[dstIdx] = val;
                dstRow[dstIdx + 1] = val;
                dstRow[dstIdx + 2] = val;
                dstRow[dstIdx + 3] = 255;
            }

            Interlocked.Add(ref foregroundCount, localFg);
            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report(25 + (done * 75) / height);
        });

        return new OtsuResult
        {
            BinaryImage = result,
            OptimalThreshold = bestThreshold,
            BetweenClassVariance = maxVariance,
            ForegroundPercent = (foregroundCount * 100.0) / Math.Max(1, total)
        };
    }

    /// <summary>
    /// Адаптивна локальна бінаризація на основі інтегрального зображення (Summed-Area Table),
    /// що забезпечує часову складність $O(W \cdot H)$ незалежно від розміру вікна <paramref name="blockSize"/>.
    /// </summary>
    /// <param name="source">Вхідне зображення.</param>
    /// <param name="blockSize">Розмір локального вікна (непарне число >= 3, напр. 15 або 31).</param>
    /// <param name="cOffset">Константа зміщення $C$, що віднімається від локального середнього.</param>
    public static PixelBuffer AdaptiveThreshold(
        PixelBuffer source,
        int blockSize = 15,
        double cOffset = 5.0,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (blockSize < 3) blockSize = 3;
        if (blockSize % 2 == 0) blockSize++;

        int width = source.Width;
        int height = source.Height;
        int radius = blockSize / 2;

        byte[] gray = new byte[width * height];
        // Інтегральне зображення розміром (width + 1) x (height + 1)
        int intStride = width + 1;
        long[] integral = new long[intStride * (height + 1)];

        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> row = source.GetReadOnlyRowSpan(y);
            long rowSum = 0;
            int gRow = y * width;
            int currIntRow = (y + 1) * intStride;
            int prevIntRow = y * intStride;

            for (int x = 0; x < width; x++)
            {
                byte lum = source.Format == PixelFormat.Bgra32
                    ? (byte)((row[(x << 2) + 2] * 77 + row[(x << 2) + 1] * 150 + row[x << 2] * 29) >> 8)
                    : source.GetPixel(x, y).ToGrayscale();

                gray[gRow + x] = lum;
                rowSum += lum;
                integral[currIntRow + x + 1] = integral[prevIntRow + x + 1] + rowSum;
            }
        }

        progress?.Report(40);

        var result = new PixelBuffer(width, height, PixelFormat.Bgra32);
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            Span<byte> dstRow = result.GetRowSpan(y);
            int y1 = Math.Max(0, y - radius);
            int y2 = Math.Min(height - 1, y + radius);
            int gRow = y * width;

            for (int x = 0; x < width; x++)
            {
                int x1 = Math.Max(0, x - radius);
                int x2 = Math.Min(width - 1, x + radius);

                long sum = integral[(y2 + 1) * intStride + (x2 + 1)]
                         - integral[y1 * intStride + (x2 + 1)]
                         - integral[(y2 + 1) * intStride + x1]
                         + integral[y1 * intStride + x1];

                int area = (x2 - x1 + 1) * (y2 - y1 + 1);
                double localMean = sum / (double)area;
                byte val = gray[gRow + x] > (localMean - cOffset) ? (byte)255 : (byte)0;

                int idx = x << 2;
                dstRow[idx] = val;
                dstRow[idx + 1] = val;
                dstRow[idx + 2] = val;
                dstRow[idx + 3] = 255;
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report(40 + (done * 60) / height);
        });

        return result;
    }
}
