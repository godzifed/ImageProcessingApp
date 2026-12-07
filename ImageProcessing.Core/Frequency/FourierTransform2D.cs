using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Frequency;

/// <summary>
/// Ручна реалізація двовимірного швидкого перетворення Фур'є (2D Radix-2 Cooley-Tukey FFT / IFFT),
/// центрування спектра (FFT Shift), логарифмічної візуалізації амплітудного спектра
/// та частотної фільтрації (Ideal, Gaussian, Butterworth Low-Pass / High-Pass).
/// </summary>
public static class FourierTransform2D
{
    /// <summary>
    /// Виконує повний цикл частотної фільтрації зображення:
    /// 2D FFT -> FFT Shift -> візуалізація спектра -> накладання маски $H(u,v)$ ->
    /// зворотний FFT Shift -> 2D IFFT.
    /// Повторно використовує один робочий буфер <see cref="Complex"/> для всіх каналів R, G, B,
    /// щоб мінімізувати алокації пам'яті.
    /// </summary>
    public static FftResult ApplyFrequencyFilter(
        PixelBuffer source,
        FrequencyFilterKind filterKind,
        FrequencyPassMode passMode,
        double cutoffRadius,
        int butterworthOrder = 2,
        bool processColor = true,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        int origW = source.Width;
        int origH = source.Height;
        int padW = NextPowerOfTwo(origW);
        int padH = NextPowerOfTwo(origH);
        int totalSize = padW * padH;

        cutoffRadius = Math.Max(1.0, cutoffRadius);
        butterworthOrder = Math.Clamp(butterworthOrder, 1, 10);

        // Попередньо обчислюємо маску передатної функції H(u,v) для центрованого спектра
        double[] mask = BuildFrequencyMask(padW, padH, filterKind, passMode, cutoffRadius, butterworthOrder);

        // Єдиний робочий масив Complex для економії пам'яті
        Complex[] spectrum = new Complex[totalSize];
        double[] avgOrigMag = new double[totalSize];
        double[] avgFiltMag = new double[totalSize];

        var result = new PixelBuffer(origW, origH, PixelFormat.Bgra32);
        int channelsToProcess = processColor ? 3 : 1;

        for (int ch = 0; ch < channelsToProcess; ch++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Заповнення буфера каналом із дзеркальним продовженням країв до степеня двійки
            // (усуває різкий крайовий перепад та паразитний центральний хрест на спектрі Фур'є)
            Parallel.For(0, padH, new ParallelOptions { CancellationToken = cancellationToken }, y =>
            {
                int mappedY = y < origH ? y : PixelBuffer.MapCoordinate(y, origH, BorderMode.Reflect);
                ReadOnlySpan<byte> row = source.GetReadOnlyRowSpan(mappedY);
                int dstRow = y * padW;

                if (processColor && source.Format == PixelFormat.Bgra32)
                {
                    for (int x = 0; x < padW; x++)
                    {
                        int mappedX = x < origW ? x : PixelBuffer.MapCoordinate(x, origW, BorderMode.Reflect);
                        spectrum[dstRow + x] = new Complex(row[(mappedX << 2) + ch], 0.0);
                    }
                }
                else
                {
                    for (int x = 0; x < padW; x++)
                    {
                        int mappedX = x < origW ? x : PixelBuffer.MapCoordinate(x, origW, BorderMode.Reflect);
                        spectrum[dstRow + x] = new Complex(source.GetPixel(mappedX, mappedY).ToLuminanceDouble(), 0.0);
                    }
                }
            });

            ReportStep(progress, ch, channelsToProcess, 15);

            // 2. Пряме 2D FFT
            Transform2D(spectrum, padW, padH, inverse: false, cancellationToken);
            ReportStep(progress, ch, channelsToProcess, 45);

            // 3. Центрування спектра (FFT Shift)
            FftShift(spectrum, padW, padH);

            // 4. Акумуляція амплітудного спектра до фільтрації та застосування маски H(u,v)
            Parallel.For(0, totalSize, new ParallelOptions { CancellationToken = cancellationToken }, i =>
            {
                double origMag = spectrum[i].Magnitude;
                avgOrigMag[i] += origMag;

                Complex filtered = spectrum[i] * mask[i];
                spectrum[i] = filtered;
                avgFiltMag[i] += filtered.Magnitude;
            });

            ReportStep(progress, ch, channelsToProcess, 60);

            // 5. Зворотне центрування (IFFT Shift) та зворотне 2D IFFT
            FftShift(spectrum, padW, padH);
            Transform2D(spectrum, padW, padH, inverse: true, cancellationToken);
            ReportStep(progress, ch, channelsToProcess, 90);

            // 6. Запис відновленого каналу в результуючий PixelBuffer
            // Для ВЧФ виконуємо адаптивну 99.5%-перцентильну нормалізацію абсолютного відгуку без кліпінгу
            bool isHighPass = passMode == FrequencyPassMode.HighPass;
            double hpScale = 1.0;
            if (isHighPass)
            {
                hpScale = ComputeHighPassScale(spectrum, origW, origH, padW);
            }

            Parallel.For(0, origH, new ParallelOptions { CancellationToken = cancellationToken }, y =>
            {
                Span<byte> dstRow = result.GetRowSpan(y);
                ReadOnlySpan<byte> srcRow = source.GetReadOnlyRowSpan(y);
                int srcBase = y * padW;

                for (int x = 0; x < origW; x++)
                {
                    double val = spectrum[srcBase + x].Real;
                    if (isHighPass)
                    {
                        val = Math.Abs(val) * hpScale;
                    }

                    byte clamped = (byte)Math.Clamp((int)Math.Round(val), 0, 255);
                    int idx = x << 2;

                    if (processColor)
                    {
                        dstRow[idx + ch] = clamped;
                        if (ch == 0)
                            dstRow[idx + 3] = source.Format == PixelFormat.Bgra32 ? srcRow[idx + 3] : (byte)255;
                    }
                    else
                    {
                        dstRow[idx] = clamped;
                        dstRow[idx + 1] = clamped;
                        dstRow[idx + 2] = clamped;
                        dstRow[idx + 3] = 255;
                    }
                }
            });

            ReportStep(progress, ch, channelsToProcess, 95);
        }

        // 7. Рендеринг амплітудних спектрів у логарифмічній шкалі log(1 + |F(u,v)|)
        double invCh = 1.0 / channelsToProcess;
        for (int i = 0; i < totalSize; i++)
        {
            avgOrigMag[i] *= invCh;
            avgFiltMag[i] *= invCh;
        }

        PixelBuffer origSpectrumImg = RenderLogSpectrum(avgOrigMag, padW, padH, maxDisplaySize: 512);
        PixelBuffer filtSpectrumImg = RenderLogSpectrum(avgFiltMag, padW, padH, maxDisplaySize: 512);
        progress?.Report(100);

        return new FftResult
        {
            FilteredImage = result,
            OriginalSpectrum = origSpectrumImg,
            FilteredSpectrum = filtSpectrumImg,
            PaddedWidth = padW,
            PaddedHeight = padH
        };
    }

    /// <summary>
    /// Обчислює передатну функцію $H(u,v)$ для центрованого двовимірного спектра.
    /// </summary>
    public static double[] BuildFrequencyMask(
        int width,
        int height,
        FrequencyFilterKind kind,
        FrequencyPassMode passMode,
        double cutoffRadius,
        int butterworthOrder)
    {
        double[] mask = new double[width * height];
        double cx = width / 2.0;
        double cy = height / 2.0;
        double twoD0Sq = 2.0 * cutoffRadius * cutoffRadius;
        int twoN = 2 * butterworthOrder;

        Parallel.For(0, height, v =>
        {
            double dv = v - cy;
            double dv2 = dv * dv;
            int rowStart = v * width;

            for (int u = 0; u < width; u++)
            {
                double du = u - cx;
                double d = Math.Sqrt(du * du + dv2);

                double hLow = kind switch
                {
                    FrequencyFilterKind.Ideal => d <= cutoffRadius ? 1.0 : 0.0,
                    FrequencyFilterKind.Gaussian => Math.Exp(-(d * d) / twoD0Sq),
                    FrequencyFilterKind.Butterworth => 1.0 / (1.0 + Math.Pow(d / cutoffRadius, twoN)),
                    _ => 1.0
                };

                mask[rowStart + u] = passMode == FrequencyPassMode.LowPass ? hLow : 1.0 - hLow;
            }
        });

        return mask;
    }

    /// <summary>
    /// Центрує двовимірний спектр Фур'є (FFT Shift) шляхом обміну діагональних квадрантів.
    /// </summary>
    public static void FftShift(Complex[] data, int width, int height)
    {
        int halfW = width / 2;
        int halfH = height / 2;

        Parallel.For(0, halfH, y =>
        {
            int rowTop = y * width;
            int rowBot = (y + halfH) * width;

            for (int x = 0; x < halfW; x++)
            {
                // Обмін квадранта I <-> III
                int i1 = rowTop + x;
                int i3 = rowBot + (x + halfW);
                (data[i1], data[i3]) = (data[i3], data[i1]);

                // Обмін квадранта II <-> IV
                int i2 = rowTop + (x + halfW);
                int i4 = rowBot + x;
                (data[i2], data[i4]) = (data[i4], data[i2]);
            }
        });
    }

    /// <summary>
    /// Виконує двовимірне FFT або IFFT роздільним методом:
    /// спочатку 1D FFT по всіх рядках, потім 1D FFT по всіх стовпцях.
    /// </summary>
    public static void Transform2D(Complex[] data, int width, int height, bool inverse, CancellationToken ct)
    {
        // 1. 1D перетворення по кожному рядку
        Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
        {
            Transform1D(data.AsSpan(y * width, width), inverse);
        });

        // 2. 1D перетворення по кожному стовпцю (із локальним буфером на потік)
        Parallel.For(0, width,
            new ParallelOptions { CancellationToken = ct },
            () => new Complex[height],
            (x, _, colBuffer) =>
            {
                for (int y = 0; y < height; y++)
                    colBuffer[y] = data[y * width + x];

                Transform1D(colBuffer.AsSpan(), inverse);

                for (int y = 0; y < height; y++)
                    data[y * width + x] = colBuffer[y];

                return colBuffer;
            },
            _ => { });
    }

    /// <summary>
    /// Ітеративний алгоритм швидкого перетворення Фур'є Кулі-Тьюкі (Radix-2 Cooley-Tukey 1D FFT)
    /// із бітово-реверсивною перестановкою без додаткових алокацій пам'яті.
    /// </summary>
    public static void Transform1D(Span<Complex> buffer, bool inverse)
    {
        int n = buffer.Length;
        if (n <= 1) return;

        // Бітово-реверсивна перестановка елементів
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }
            j ^= bit;

            if (i < j)
                (buffer[i], buffer[j]) = (buffer[j], buffer[i]);
        }

        // Ітеративні стадії "метелика" (Butterfly)
        double sign = inverse ? 1.0 : -1.0;
        for (int len = 2; len <= n; len <<= 1)
        {
            int halfLen = len >> 1;
            double angle = sign * 2.0 * Math.PI / len;
            Complex wLen = new(Math.Cos(angle), Math.Sin(angle));

            for (int i = 0; i < n; i += len)
            {
                Complex w = Complex.One;
                for (int k = 0; k < halfLen; k++)
                {
                    Complex u = buffer[i + k];
                    Complex v = buffer[i + k + halfLen] * w;

                    buffer[i + k] = u + v;
                    buffer[i + k + halfLen] = u - v;
                    w *= wLen;
                }
            }
        }

        if (inverse)
        {
            double invN = 1.0 / n;
            for (int i = 0; i < n; i++)
                buffer[i] *= invN;
        }
    }

    /// <summary>
    /// Візуалізує амплітудний спектр у логарифмічній шкалі $S(u,v) = c \cdot \log(1 + |F(u,v)|)$
    /// із автоматичним масштабуванням для комфортного відображення в інтерфейсі.
    /// </summary>
    private static PixelBuffer RenderLogSpectrum(double[] magnitudes, int width, int height, int maxDisplaySize)
    {
        double maxLog = 0.0;
        for (int i = 0; i < magnitudes.Length; i++)
        {
            double lv = Math.Log(1.0 + magnitudes[i]);
            if (lv > maxLog) maxLog = lv;
        }

        if (maxLog < 1e-9) maxLog = 1.0;

        int outW = Math.Min(width, maxDisplaySize);
        int outH = Math.Min(height, maxDisplaySize);
        var buffer = new PixelBuffer(outW, outH, PixelFormat.Bgra32);
        double scaleX = width / (double)outW;
        double scaleY = height / (double)outH;

        Parallel.For(0, outH, y =>
        {
            int srcY = Math.Clamp((int)(y * scaleY), 0, height - 1);
            int srcRow = srcY * width;
            Span<byte> dstRow = buffer.GetRowSpan(y);

            for (int x = 0; x < outW; x++)
            {
                int srcX = Math.Clamp((int)(x * scaleX), 0, width - 1);
                double norm = Math.Log(1.0 + magnitudes[srcRow + srcX]) / maxLog;

                // Наукова палітра "глибокий індиго -> бірюзовий -> яскраво-білий" для чіткого читання частот
                byte r = (byte)Math.Clamp((int)(Math.Pow(norm, 2.0) * 255), 0, 255);
                byte g = (byte)Math.Clamp((int)(Math.Pow(norm, 1.15) * 245), 0, 255);
                byte b = (byte)Math.Clamp((int)(Math.Pow(norm, 0.72) * 255), 0, 255);

                int idx = x << 2;
                dstRow[idx] = b;
                dstRow[idx + 1] = g;
                dstRow[idx + 2] = r;
                dstRow[idx + 3] = 255;
            }
        });

        return buffer;
    }

    /// <summary>
    /// Обчислює адаптивний масштаб для ВЧФ за 99.5-м перцентилем абсолютних значень відгуку,
    /// щоб уникати пересвічення на контрастних сценах та тьмяності на малоконтрастних.
    /// </summary>
    private static double ComputeHighPassScale(Complex[] spectrum, int origW, int origH, int padW)
    {
        int[] bins = new int[512];
        double maxAbs = 0.0;

        for (int y = 0; y < origH; y++)
        {
            int rowBase = y * padW;
            for (int x = 0; x < origW; x++)
            {
                double a = Math.Abs(spectrum[rowBase + x].Real);
                if (a > maxAbs) maxAbs = a;
            }
        }

        if (maxAbs < 1e-6) return 1.0;

        double invMax = 511.0 / maxAbs;
        for (int y = 0; y < origH; y++)
        {
            int rowBase = y * padW;
            for (int x = 0; x < origW; x++)
            {
                int b = Math.Clamp((int)(Math.Abs(spectrum[rowBase + x].Real) * invMax), 0, 511);
                bins[b]++;
            }
        }

        long target = (long)((long)origW * origH * 0.995);
        long acc = 0;
        int pBin = 511;
        for (int i = 0; i < 512; i++)
        {
            acc += bins[i];
            if (acc >= target)
            {
                pBin = Math.Max(1, i);
                break;
            }
        }

        double refVal = (pBin / 511.0) * maxAbs;
        return refVal > 1e-6 ? Math.Clamp(255.0 / refVal, 0.5, 12.0) : 1.0;
    }

    private static int NextPowerOfTwo(int value)
    {
        int p = 1;
        while (p < value) p <<= 1;
        return p;
    }

    private static void ReportStep(IProgress<int>? progress, int channelIndex, int totalChannels, int channelPercent)
    {
        if (progress is null) return;
        int overall = ((channelIndex * 100) + channelPercent) / totalChannels;
        progress.Report(Math.Clamp(overall, 0, 99));
    }
}
