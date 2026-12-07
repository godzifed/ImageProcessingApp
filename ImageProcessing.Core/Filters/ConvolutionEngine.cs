using System;
using System.Threading;
using System.Threading.Tasks;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Filters;

/// <summary>
/// Універсальний багатопотоковий механізм двовимірної матричної згортки (2D Convolution Engine)
/// із підтримкою режимів обробки країв (Clamp, Zero Padding, Reflect), дільника та зміщення.
/// </summary>
public static class ConvolutionEngine
{
    /// <summary>
    /// Застосовує довільне двовимірне ядро згортки до зображення.
    /// </summary>
    /// <param name="source">Вхідне зображення.</param>
    /// <param name="kernel">Квадратна матриця ядра згортки з непарним розміром (3x3, 5x5, 7x7 тощо).</param>
    /// <param name="borderMode">Режим обробки пікселів за межами зображення.</param>
    /// <param name="divisor">Дільник результату згортки (за замовчуванням 1.0).</param>
    /// <param name="offset">Адитивне зміщення яскравості після ділення (наприклад, 128 для рельєфу/Emboss).</param>
    /// <param name="progress">Індикатор прогресу виконання (0–100%).</param>
    /// <param name="cancellationToken">Токен скасування операції.</param>
    public static PixelBuffer Convolve(
        PixelBuffer source,
        float[,] kernel,
        BorderMode borderMode = BorderMode.Reflect,
        float divisor = 1f,
        float offset = 0f,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kernel);

        int kernelHeight = kernel.GetLength(0);
        int kernelWidth = kernel.GetLength(1);
        if (kernelHeight == 0 || kernelWidth == 0 || kernelHeight % 2 == 0 || kernelWidth % 2 == 0)
            throw new ArgumentException("Розмір ядра згортки має бути непарним додатним числом.", nameof(kernel));

        float invDivisor = MathF.Abs(divisor) < 1e-6f ? 1f : 1f / divisor;
        int radiusY = kernelHeight / 2;
        int radiusX = kernelWidth / 2;

        // Пласке подання ядра для кращої локальності кешу процесора
        float[] flatKernel = new float[kernelHeight * kernelWidth];
        for (int ky = 0; ky < kernelHeight; ky++)
            for (int kx = 0; kx < kernelWidth; kx++)
                flatKernel[ky * kernelWidth + kx] = kernel[ky, kx] * invDivisor;

        var result = new PixelBuffer(source.Width, source.Height, source.Format);
        int width = source.Width;
        int height = source.Height;
        int stride = source.Stride;
        byte[] srcData = source.Data;
        byte[] dstData = result.Data;
        bool isBgra = source.Format == PixelFormat.Bgra32;
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            int dstRowStart = y * stride;

            if (isBgra)
            {
                for (int x = 0; x < width; x++)
                {
                    float sumB = offset;
                    float sumG = offset;
                    float sumR = offset;
                    int kIdx = 0;

                    for (int ky = -radiusY; ky <= radiusY; ky++)
                    {
                        int sy = y + ky;
                        bool yOut = (uint)sy >= (uint)height;
                        if (yOut && borderMode == BorderMode.ZeroPadding)
                        {
                            kIdx += kernelWidth;
                            continue;
                        }

                        int mappedY = yOut ? PixelBuffer.MapCoordinate(sy, height, borderMode) : sy;
                        int srcRowStart = mappedY * stride;

                        for (int kx = -radiusX; kx <= radiusX; kx++, kIdx++)
                        {
                            float w = flatKernel[kIdx];
                            if (w == 0f) continue;

                            int sx = x + kx;
                            bool xOut = (uint)sx >= (uint)width;
                            if (xOut && borderMode == BorderMode.ZeroPadding)
                                continue;

                            int mappedX = xOut ? PixelBuffer.MapCoordinate(sx, width, borderMode) : sx;
                            int srcOffset = srcRowStart + (mappedX << 2);

                            sumB += srcData[srcOffset] * w;
                            sumG += srcData[srcOffset + 1] * w;
                            sumR += srcData[srcOffset + 2] * w;
                        }
                    }

                    int dstOffset = dstRowStart + (x << 2);
                    dstData[dstOffset] = (byte)Math.Clamp((int)MathF.Round(sumB), 0, 255);
                    dstData[dstOffset + 1] = (byte)Math.Clamp((int)MathF.Round(sumG), 0, 255);
                    dstData[dstOffset + 2] = (byte)Math.Clamp((int)MathF.Round(sumR), 0, 255);
                    dstData[dstOffset + 3] = srcData[dstOffset + 3];
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    float sumR = offset, sumG = offset, sumB = offset;
                    int kIdx = 0;

                    for (int ky = -radiusY; ky <= radiusY; ky++)
                    {
                        for (int kx = -radiusX; kx <= radiusX; kx++, kIdx++)
                        {
                            float w = flatKernel[kIdx];
                            if (w == 0f) continue;

                            ColorRgba c = source.GetPixelWithBorder(x + kx, y + ky, borderMode);
                            sumR += c.R * w;
                            sumG += c.G * w;
                            sumB += c.B * w;
                        }
                    }

                    byte a = source.GetPixel(x, y).A;
                    result.SetPixel(x, y, new ColorRgba(
                        (byte)Math.Clamp((int)MathF.Round(sumR), 0, 255),
                        (byte)Math.Clamp((int)MathF.Round(sumG), 0, 255),
                        (byte)Math.Clamp((int)MathF.Round(sumB), 0, 255),
                        a));
                }
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report((done * 100) / height);
        });

        return result;
    }
}
