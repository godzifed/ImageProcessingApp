using System;
using System.Threading;
using System.Threading.Tasks;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Filters;

/// <summary>
/// Колекція алгоритмів просторової фільтрації зображень:
/// лінійне та нелінійне згладжування, виділення меж (Собель, Прюітт, Лаплас),
/// підвищення різкості (Sharpen, Unsharp Masking) та кастомна згортка.
/// </summary>
public static class SpatialFilters
{
    /// <summary>
    /// Генерує нормоване двовимірне ядро Гауса за формулою
    /// $G(x, y) = \frac{1}{2\pi\sigma^2} \exp\left(-\frac{x^2 + y^2}{2\sigma^2}\right)$.
    /// </summary>
    public static float[,] GenerateGaussianKernel(int kernelSize, double sigma)
    {
        if (kernelSize < 3 || kernelSize % 2 == 0)
            throw new ArgumentOutOfRangeException(nameof(kernelSize), "Розмір ядра має бути непарним >= 3.");

        sigma = Math.Max(0.1, sigma);
        int radius = kernelSize / 2;
        float[,] kernel = new float[kernelSize, kernelSize];
        double twoSigmaSq = 2.0 * sigma * sigma;
        double normFactor = 1.0 / (Math.PI * twoSigmaSq);
        double sum = 0.0;

        for (int y = -radius; y <= radius; y++)
        {
            for (int x = -radius; x <= radius; x++)
            {
                double val = normFactor * Math.Exp(-(x * x + y * y) / twoSigmaSq);
                kernel[y + radius, x + radius] = (float)val;
                sum += val;
            }
        }

        // Нормалізація, щоб сума елементів дорівнювала 1 (збереження середньої яскравості)
        for (int y = 0; y < kernelSize; y++)
            for (int x = 0; x < kernelSize; x++)
                kernel[y, x] = (float)(kernel[y, x] / sum);

        return kernel;
    }

    /// <summary>
    /// Однорідне лінійне згладжування (Box Blur) із ядром заданого розміру.
    /// </summary>
    public static PixelBuffer BoxBlur(
        PixelBuffer source,
        int kernelSize = 3,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (kernelSize < 3 || kernelSize % 2 == 0)
            throw new ArgumentOutOfRangeException(nameof(kernelSize));

        float[,] kernel = new float[kernelSize, kernelSize];
        float weight = 1f / (kernelSize * kernelSize);
        for (int y = 0; y < kernelSize; y++)
            for (int x = 0; x < kernelSize; x++)
                kernel[y, x] = weight;

        return ConvolutionEngine.Convolve(source, kernel, borderMode, 1f, 0f, progress, cancellationToken);
    }

    /// <summary>
    /// Гаусове розмиття (Gaussian Blur) із формуванням ядра $G(x,y)$ за параметром $\sigma$.
    /// </summary>
    public static PixelBuffer GaussianBlur(
        PixelBuffer source,
        int kernelSize = 5,
        double sigma = 1.4,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        float[,] kernel = GenerateGaussianKernel(kernelSize, sigma);
        return ConvolutionEngine.Convolve(source, kernel, borderMode, 1f, 0f, progress, cancellationToken);
    }

    /// <summary>
    /// Нелінійний медіанний фільтр (Median Filter) для ефективного придушення імпульсного шуму ("сіль та перець")
    /// зі збереженням різкості меж. Використовує <c>stackalloc</c> без алокацій у купі на кожен піксель.
    /// </summary>
    public static PixelBuffer MedianFilter(
        PixelBuffer source,
        int kernelSize = 3,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (kernelSize < 3 || kernelSize % 2 == 0 || kernelSize > 11)
            throw new ArgumentOutOfRangeException(nameof(kernelSize), "Розмір ядра має бути непарним від 3 до 11.");

        var result = new PixelBuffer(source.Width, source.Height, source.Format);
        int width = source.Width;
        int height = source.Height;
        int stride = source.Stride;
        byte[] srcData = source.Data;
        byte[] dstData = result.Data;
        int radius = kernelSize / 2;
        int windowCount = kernelSize * kernelSize;
        int mid = windowCount / 2;
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            Span<byte> winB = stackalloc byte[windowCount];
            Span<byte> winG = stackalloc byte[windowCount];
            Span<byte> winR = stackalloc byte[windowCount];
            int dstRowStart = y * stride;

            for (int x = 0; x < width; x++)
            {
                int count = 0;
                for (int ky = -radius; ky <= radius; ky++)
                {
                    int sy = y + ky;
                    bool yOut = (uint)sy >= (uint)height;
                    int mappedY = yOut ? PixelBuffer.MapCoordinate(sy, height, borderMode) : sy;
                    int srcRowStart = mappedY * stride;

                    for (int kx = -radius; kx <= radius; kx++)
                    {
                        int sx = x + kx;
                        bool xOut = (uint)sx >= (uint)width;

                        if ((xOut || yOut) && borderMode == BorderMode.ZeroPadding)
                        {
                            winB[count] = 0;
                            winG[count] = 0;
                            winR[count] = 0;
                        }
                        else if (source.Format == PixelFormat.Bgra32)
                        {
                            int mappedX = xOut ? PixelBuffer.MapCoordinate(sx, width, borderMode) : sx;
                            int idx = srcRowStart + (mappedX << 2);
                            winB[count] = srcData[idx];
                            winG[count] = srcData[idx + 1];
                            winR[count] = srcData[idx + 2];
                        }
                        else
                        {
                            ColorRgba c = source.GetPixelWithBorder(sx, sy, borderMode);
                            winB[count] = c.B;
                            winG[count] = c.G;
                            winR[count] = c.R;
                        }

                        count++;
                    }
                }

                winB.Sort();
                winG.Sort();
                winR.Sort();

                if (source.Format == PixelFormat.Bgra32)
                {
                    int dstOffset = dstRowStart + (x << 2);
                    dstData[dstOffset] = winB[mid];
                    dstData[dstOffset + 1] = winG[mid];
                    dstData[dstOffset + 2] = winR[mid];
                    dstData[dstOffset + 3] = srcData[dstOffset + 3];
                }
                else
                {
                    result.SetPixel(x, y, new ColorRgba(winR[mid], winG[mid], winB[mid], source.GetPixel(x, y).A));
                }
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report((done * 100) / height);
        });

        return result;
    }

    /// <summary>
    /// Виділення меж градієнтним оператором Собеля (Sobel): обчислює обидві складові $G_x$, $G_y$
    /// та модуль градієнта $G = \sqrt{G_x^2 + G_y^2}$.
    /// </summary>
    public static PixelBuffer SobelEdgeDetection(
        PixelBuffer source,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        float[,] gx =
        {
            { -1f, 0f, 1f },
            { -2f, 0f, 2f },
            { -1f, 0f, 1f }
        };

        float[,] gy =
        {
            { -1f, -2f, -1f },
            {  0f,  0f,  0f },
            {  1f,  2f,  1f }
        };

        return GradientMagnitude(source, gx, gy, borderMode, progress, cancellationToken);
    }

    /// <summary>
    /// Виділення меж градієнтним оператором Прюітта (Prewitt): обчислює $G_x$, $G_y$
    /// та модуль градієнта $G = \sqrt{G_x^2 + G_y^2}$.
    /// </summary>
    public static PixelBuffer PrewittEdgeDetection(
        PixelBuffer source,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        float[,] gx =
        {
            { -1f, 0f, 1f },
            { -1f, 0f, 1f },
            { -1f, 0f, 1f }
        };

        float[,] gy =
        {
            { -1f, -1f, -1f },
            {  0f,  0f,  0f },
            {  1f,  1f,  1f }
        };

        return GradientMagnitude(source, gx, gy, borderMode, progress, cancellationToken);
    }

    /// <summary>
    /// Диференціальний оператор Лапласа (друга похідна) для ізотропного виділення контурів.
    /// </summary>
    /// <param name="use8Neighborhood">Якщо true — використовує 8-зв'язне ядро (з діагоналями), інакше 4-зв'язне.</param>
    public static PixelBuffer LaplacianFilter(
        PixelBuffer source,
        bool use8Neighborhood = true,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        float[,] kernel = use8Neighborhood
            ? new float[,]
            {
                { -1f, -1f, -1f },
                { -1f,  8f, -1f },
                { -1f, -1f, -1f }
            }
            : new float[,]
            {
                {  0f, -1f,  0f },
                { -1f,  4f, -1f },
                {  0f, -1f,  0f }
            };

        return ConvolutionEngine.Convolve(source, kernel, borderMode, 1f, 0f, progress, cancellationToken);
    }

    /// <summary>
    /// Підвищення різкості за методом нерізкого маскування (Unsharp Masking):
    /// $I_{sharp} = I + \alpha \cdot (I - G_\sigma * I)$.
    /// </summary>
    public static PixelBuffer UnsharpMask(
        PixelBuffer source,
        double sigma = 1.5,
        double amount = 1.5,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var blurProgress = progress is null ? null : new Progress<int>(p => progress.Report(p / 2));
        PixelBuffer blurred = GaussianBlur(source, 5, sigma, borderMode, blurProgress, cancellationToken);

        var result = new PixelBuffer(source.Width, source.Height, source.Format);
        int width = source.Width;
        int height = source.Height;
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            ReadOnlySpan<byte> srcRow = source.GetReadOnlyRowSpan(y);
            ReadOnlySpan<byte> blurRow = blurred.GetReadOnlyRowSpan(y);
            Span<byte> dstRow = result.GetRowSpan(y);

            if (source.Format == PixelFormat.Bgra32)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = x * 4;
                    for (int c = 0; c < 3; c++)
                    {
                        double detail = srcRow[idx + c] - blurRow[idx + c];
                        int sharpened = (int)Math.Round(srcRow[idx + c] + amount * detail);
                        dstRow[idx + c] = (byte)Math.Clamp(sharpened, 0, 255);
                    }
                    dstRow[idx + 3] = srcRow[idx + 3];
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    var s = source.GetPixel(x, y);
                    var b = blurred.GetPixel(x, y);
                    byte r = (byte)Math.Clamp((int)Math.Round(s.R + amount * (s.R - b.R)), 0, 255);
                    byte g = (byte)Math.Clamp((int)Math.Round(s.G + amount * (s.G - b.G)), 0, 255);
                    byte bl = (byte)Math.Clamp((int)Math.Round(s.B + amount * (s.B - b.B)), 0, 255);
                    result.SetPixel(x, y, new ColorRgba(r, g, bl, s.A));
                }
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report(50 + (done * 50) / height);
        });

        return result;
    }

    /// <summary>
    /// Класичний фільтр підвищення різкості (Sharpen) із матрицею згортки $3\times3$.
    /// </summary>
    public static PixelBuffer Sharpen(
        PixelBuffer source,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        float[,] kernel =
        {
            {  0f, -1f,  0f },
            { -1f,  5f, -1f },
            {  0f, -1f,  0f }
        };

        return ConvolutionEngine.Convolve(source, kernel, borderMode, 1f, 0f, progress, cancellationToken);
    }

    /// <summary>
    /// Застосовує користувацьку матрицю згортки (3x3 або 5x5) із заданим дільником та зміщенням.
    /// </summary>
    public static PixelBuffer CustomKernel(
        PixelBuffer source,
        float[,] kernel,
        float divisor = 1f,
        float offset = 0f,
        BorderMode borderMode = BorderMode.Reflect,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return ConvolutionEngine.Convolve(source, kernel, borderMode, divisor, offset, progress, cancellationToken);
    }

    private static PixelBuffer GradientMagnitude(
        PixelBuffer source,
        float[,] kernelX,
        float[,] kernelY,
        BorderMode borderMode,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        int width = source.Width;
        int height = source.Height;
        byte[] gray = new byte[width * height];

        // 1. Попереднє обчислення карти яскравості (Luminance)
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            ReadOnlySpan<byte> row = source.GetReadOnlyRowSpan(y);
            int rowBase = y * width;
            if (source.Format == PixelFormat.Bgra32)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = x << 2;
                    gray[rowBase + x] = (byte)((row[idx + 2] * 77 + row[idx + 1] * 150 + row[idx] * 29) >> 8);
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                    gray[rowBase + x] = source.GetPixel(x, y).ToGrayscale();
            }
        });

        // 2. Обчислення Gx, Gy та модуля градієнта G = sqrt(Gx^2 + Gy^2)
        var result = new PixelBuffer(width, height, source.Format);
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            Span<byte> dstRow = result.GetRowSpan(y);

            for (int x = 0; x < width; x++)
            {
                float gx = 0f;
                float gy = 0f;

                for (int ky = -1; ky <= 1; ky++)
                {
                    int sy = y + ky;
                    bool yOut = (uint)sy >= (uint)height;
                    if (yOut && borderMode == BorderMode.ZeroPadding)
                        continue;

                    int mappedY = yOut ? PixelBuffer.MapCoordinate(sy, height, borderMode) : sy;
                    int grayRow = mappedY * width;

                    for (int kx = -1; kx <= 1; kx++)
                    {
                        int sx = x + kx;
                        bool xOut = (uint)sx >= (uint)width;
                        if (xOut && borderMode == BorderMode.ZeroPadding)
                            continue;

                        int mappedX = xOut ? PixelBuffer.MapCoordinate(sx, width, borderMode) : sx;
                        byte val = gray[grayRow + mappedX];

                        gx += val * kernelX[ky + 1, kx + 1];
                        gy += val * kernelY[ky + 1, kx + 1];
                    }
                }

                byte mag = (byte)Math.Clamp((int)MathF.Round(MathF.Sqrt(gx * gx + gy * gy)), 0, 255);

                if (source.Format == PixelFormat.Bgra32)
                {
                    int idx = x << 2;
                    dstRow[idx] = mag;
                    dstRow[idx + 1] = mag;
                    dstRow[idx + 2] = mag;
                    dstRow[idx + 3] = 255;
                }
                else
                {
                    result.SetPixel(x, y, new ColorRgba(mag, mag, mag, 255));
                }
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report((done * 100) / height);
        });

        return result;
    }
}
