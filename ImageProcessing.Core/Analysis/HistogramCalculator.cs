using System;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Analysis;

/// <summary>
/// Обчислювач гістограм (Luminance, R, G, B) та основних статистичних характеристик зображення.
/// </summary>
public static class HistogramCalculator
{
    /// <summary>
    /// Обчислює лише гістограму яскравості (Luminance) зображення.
    /// </summary>
    public static int[] CalculateLuminance(PixelBuffer source)
    {
        return Analyze(source).LuminanceHistogram;
    }

    /// <summary>
    /// Виконує повний однопрохідний статистичний аналіз зображення:
    /// гістограми R, G, B та Luminance, математичне сподівання, дисперсію, СКВ,
    /// ентропію Шеннона, мінімум, максимум та медіану.
    /// </summary>
    public static ImageStatistics Analyze(PixelBuffer source)
    {
        ArgumentNullException.ThrowIfNull(source);

        int[] histL = new int[256];
        int[] histR = new int[256];
        int[] histG = new int[256];
        int[] histB = new int[256];

        ReadOnlySpan<byte> data = source.AsSpan();
        int bpp = source.BytesPerPixel;
        int totalPixels = source.Width * source.Height;

        long sumR = 0, sumG = 0, sumB = 0;

        if (source.Format == PixelFormat.Bgra32)
        {
            for (int i = 0; i < data.Length; i += 4)
            {
                byte b = data[i];
                byte g = data[i + 1];
                byte r = data[i + 2];
                byte lum = (byte)((r * 77 + g * 150 + b * 29) >> 8);

                histR[r]++;
                histG[g]++;
                histB[b]++;
                histL[lum]++;

                sumR += r;
                sumG += g;
                sumB += b;
            }
        }
        else if (source.Format == PixelFormat.Rgba32)
        {
            for (int i = 0; i < data.Length; i += 4)
            {
                byte r = data[i];
                byte g = data[i + 1];
                byte b = data[i + 2];
                byte lum = (byte)((r * 77 + g * 150 + b * 29) >> 8);

                histR[r]++;
                histG[g]++;
                histB[b]++;
                histL[lum]++;

                sumR += r;
                sumG += g;
                sumB += b;
            }
        }
        else
        {
            for (int i = 0; i < data.Length; i += bpp)
            {
                byte lum = data[i];
                histL[lum]++;
                histR[lum]++;
                histG[lum]++;
                histB[lum]++;
                sumR += lum;
                sumG += lum;
                sumB += lum;
            }
        }

        // Обчислення середньої яскравості, мінімуму, максимуму та медіани за гістограмою
        double total = totalPixels;
        double mean = 0.0;
        byte minVal = 255;
        byte maxVal = 0;
        byte median = 0;
        long cumulative = 0;
        long halfPixels = totalPixels / 2;
        bool medianFound = false;

        for (int i = 0; i < 256; i++)
        {
            int count = histL[i];
            if (count > 0)
            {
                if (i < minVal) minVal = (byte)i;
                if (i > maxVal) maxVal = (byte)i;
                mean += i * count;

                cumulative += count;
                if (!medianFound && cumulative >= halfPixels)
                {
                    median = (byte)i;
                    medianFound = true;
                }
            }
        }

        mean /= total;

        // Обчислення дисперсії, СКВ та ентропії Шеннона
        double variance = 0.0;
        double entropy = 0.0;

        for (int i = 0; i < 256; i++)
        {
            int count = histL[i];
            if (count == 0) continue;

            double p = count / total;
            double diff = i - mean;
            variance += diff * diff * p;
            entropy -= p * Math.Log2(p);
        }

        return new ImageStatistics
        {
            Width = source.Width,
            Height = source.Height,
            LuminanceHistogram = histL,
            RedHistogram = histR,
            GreenHistogram = histG,
            BlueHistogram = histB,
            Mean = mean,
            Variance = variance,
            StandardDeviation = Math.Sqrt(variance),
            Entropy = entropy,
            MinBrightness = minVal,
            MaxBrightness = maxVal,
            MedianBrightness = median,
            MeanR = sumR / total,
            MeanG = sumG / total,
            MeanB = sumB / total
        };
    }
}
