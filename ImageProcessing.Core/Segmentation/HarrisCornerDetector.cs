using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Segmentation;

/// <summary>
/// Знайдена ключова точка (кут) детектора Харріса.
/// </summary>
public readonly record struct CornerPoint(int X, int Y, double Response);

/// <summary>
/// Результат роботи детектора кутів Харріса.
/// </summary>
public sealed class HarrisResult
{
    public required PixelBuffer AnnotatedImage { get; init; }
    public required IReadOnlyList<CornerPoint> Corners { get; init; }
    public int CornerCount => Corners.Count;
}

/// <summary>
/// Ручна реалізація детектора кутів Харріса (Harris Corner Detector):
/// обчислення градієнтів $I_x, I_y$, побудова структурного тензора $M$ із гаусовим вікном,
/// розрахунок функції відгуку $R = \det(M) - k \cdot \operatorname{trace}(M)^2$,
/// порогова фільтрація, придушення немаксимумів (NMS) та візуалізація маркерів поверх зображення.
/// </summary>
public static class HarrisCornerDetector
{
    /// <summary>
    /// Виявляє ключові кутові точки на зображенні та наносить їх поверх копії вихідного кадру.
    /// </summary>
    /// <param name="source">Вхідне зображення.</param>
    /// <param name="k">Емпіричний параметр чутливості Харріса (типово 0.04–0.06).</param>
    /// <param name="thresholdPercent">Відносний поріг від максимального відгуку $R_{\max}$ у відсотках (0.1–20%).</param>
    /// <param name="nmsRadius">Радіус вікна придушення немаксимумів (Non-Maximum Suppression) у пікселях.</param>
    /// <param name="progress">Індикатор прогресу (0–100%).</param>
    /// <param name="cancellationToken">Токен скасування.</param>
    public static HarrisResult Detect(
        PixelBuffer source,
        double k = 0.04,
        double thresholdPercent = 1.0,
        int nmsRadius = 5,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        int width = source.Width;
        int height = source.Height;
        int size = width * height;
        nmsRadius = Math.Clamp(nmsRadius, 1, 25);

        // 1. Конвертація у нормовану яскравість [0, 1]
        double[] gray = new double[size];
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            ReadOnlySpan<byte> row = source.GetReadOnlyRowSpan(y);
            int rowBase = y * width;
            if (source.Format == PixelFormat.Bgra32)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = x << 2;
                    gray[rowBase + x] = (0.299 * row[idx + 2] + 0.587 * row[idx + 1] + 0.114 * row[idx]) / 255.0;
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                    gray[rowBase + x] = source.GetPixel(x, y).ToLuminanceDouble() / 255.0;
            }
        });
        progress?.Report(15);

        // 2. Обчислення градієнтів Собеля Ix, Iy та елементів структурного тензора
        double[] ixx = new double[size];
        double[] iyy = new double[size];
        double[] ixy = new double[size];

        Parallel.For(1, height - 1, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            int rPrev = (y - 1) * width;
            int rCurr = y * width;
            int rNext = (y + 1) * width;

            for (int x = 1; x < width - 1; x++)
            {
                double gx = -gray[rPrev + x - 1] + gray[rPrev + x + 1]
                           - 2.0 * gray[rCurr + x - 1] + 2.0 * gray[rCurr + x + 1]
                           - gray[rNext + x - 1] + gray[rNext + x + 1];

                double gy = -gray[rPrev + x - 1] - 2.0 * gray[rPrev + x] - gray[rPrev + x + 1]
                           + gray[rNext + x - 1] + 2.0 * gray[rNext + x] + gray[rNext + x + 1];

                int idx = rCurr + x;
                ixx[idx] = gx * gx;
                iyy[idx] = gy * gy;
                ixy[idx] = gx * gy;
            }
        });
        progress?.Report(35);

        // 3. Згладжування компонентів структурного тензора роздільним гаусовим фільтром (sigma = 1.4)
        double[] gauss1D = CreateGaussian1D(radius: 2, sigma: 1.4);
        double[] sxx = SeparableGaussian(ixx, width, height, gauss1D, cancellationToken);
        double[] syy = SeparableGaussian(iyy, width, height, gauss1D, cancellationToken);
        double[] sxy = SeparableGaussian(ixy, width, height, gauss1D, cancellationToken);
        progress?.Report(65);

        // 4. Обчислення функції відгуку Харріса R = det(M) - k * trace(M)^2
        double[] response = new double[size];
        double globalMax = 0.0;
        object maxLock = new();

        Parallel.For(0, height,
            new ParallelOptions { CancellationToken = cancellationToken },
            () => 0.0,
            (y, _, localMax) =>
            {
                int rowBase = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = rowBase + x;
                    double det = sxx[idx] * syy[idx] - sxy[idx] * sxy[idx];
                    double trace = sxx[idx] + syy[idx];
                    double r = det - k * trace * trace;
                    response[idx] = r;
                    if (r > localMax) localMax = r;
                }
                return localMax;
            },
            localMax =>
            {
                lock (maxLock)
                {
                    if (localMax > globalMax) globalMax = localMax;
                }
            });

        progress?.Report(80);

        // 5. Порогова фільтрація та придушення немаксимумів (NMS)
        double threshold = globalMax * Math.Clamp(thresholdPercent, 0.01, 50.0) / 100.0;
        var corners = new List<CornerPoint>();

        if (globalMax > 1e-12)
        {
            int margin = Math.Max(2, nmsRadius);
            for (int y = margin; y < height - margin; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int rowBase = y * width;

                for (int x = margin; x < width - margin; x++)
                {
                    double r = response[rowBase + x];
                    if (r <= threshold) continue;

                    bool isLocalMax = true;
                    for (int dy = -nmsRadius; dy <= nmsRadius && isLocalMax; dy++)
                    {
                        int nRow = (y + dy) * width;
                        for (int dx = -nmsRadius; dx <= nmsRadius; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            if (response[nRow + x + dx] >= r)
                            {
                                isLocalMax = false;
                                break;
                            }
                        }
                    }

                    if (isLocalMax)
                        corners.Add(new CornerPoint(x, y, r));
                }
            }
        }

        // Обмеження на візуалізацію для дуже зашумлених зображень (сортуємо за силою відгуку)
        corners.Sort((a, b) => b.Response.CompareTo(a.Response));
        progress?.Report(90);

        // 6. Нанесення маркерів кутів на копію вихідного зображення
        PixelBuffer annotated = source.Clone();
        var outerColor = new ColorRgba(255, 56, 92, 255);   // Неоново-червоний контур
        var centerColor = new ColorRgba(255, 235, 59, 255); // Яскраво-жовтий центр

        int drawLimit = Math.Min(corners.Count, 2500);
        for (int i = 0; i < drawLimit; i++)
        {
            DrawCornerMarker(annotated, corners[i].X, corners[i].Y, outerColor, centerColor);
        }

        progress?.Report(100);

        return new HarrisResult
        {
            AnnotatedImage = annotated,
            Corners = corners
        };
    }

    private static double[] CreateGaussian1D(int radius, double sigma)
    {
        int len = 2 * radius + 1;
        double[] kernel = new double[len];
        double twoSigmaSq = 2.0 * sigma * sigma;
        double sum = 0.0;

        for (int i = -radius; i <= radius; i++)
        {
            double v = Math.Exp(-(i * i) / twoSigmaSq);
            kernel[i + radius] = v;
            sum += v;
        }

        for (int i = 0; i < len; i++)
            kernel[i] /= sum;

        return kernel;
    }

    private static double[] SeparableGaussian(double[] input, int width, int height, double[] kernel1D, CancellationToken ct)
    {
        int radius = kernel1D.Length / 2;
        double[] temp = new double[width * height];
        double[] output = new double[width * height];

        // Горизонтальний прохід
        Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
        {
            int rowBase = y * width;
            for (int x = 0; x < width; x++)
            {
                double sum = 0.0;
                for (int i = -radius; i <= radius; i++)
                {
                    int sx = Math.Clamp(x + i, 0, width - 1);
                    sum += input[rowBase + sx] * kernel1D[i + radius];
                }
                temp[rowBase + x] = sum;
            }
        });

        // Вертикальний прохід
        Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
        {
            int rowBase = y * width;
            for (int x = 0; x < width; x++)
            {
                double sum = 0.0;
                for (int i = -radius; i <= radius; i++)
                {
                    int sy = Math.Clamp(y + i, 0, height - 1);
                    sum += temp[sy * width + x] * kernel1D[i + radius];
                }
                output[rowBase + x] = sum;
            }
        });

        return output;
    }

    private static void DrawCornerMarker(PixelBuffer buffer, int cx, int cy, ColorRgba ringColor, ColorRgba centerColor)
    {
        int w = buffer.Width;
        int h = buffer.Height;

        // Хрестик у центрі
        for (int d = -3; d <= 3; d++)
        {
            if ((uint)(cx + d) < (uint)w && (uint)cy < (uint)h)
                buffer.SetPixel(cx + d, cy, Math.Abs(d) <= 1 ? centerColor : ringColor);

            if ((uint)cx < (uint)w && (uint)(cy + d) < (uint)h)
                buffer.SetPixel(cx, cy + d, Math.Abs(d) <= 1 ? centerColor : ringColor);
        }

        // Акуратне коло радіусом 4 пікселі
        const int r = 4;
        for (int dy = -r; dy <= r; dy++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                int distSq = dx * dx + dy * dy;
                if (distSq >= 12 && distSq <= 20)
                {
                    int px = cx + dx;
                    int py = cy + dy;
                    if ((uint)px < (uint)w && (uint)py < (uint)h)
                        buffer.SetPixel(px, py, ringColor);
                }
            }
        }
    }
}
