namespace ImageProcessing.Core.Analysis;

/// <summary>
/// Режим відображення гістограми зображення.
/// </summary>
public enum HistogramChannelMode
{
    /// <summary>Накладення каналів R, G, B.</summary>
    RgbOverlay = 0,
    /// <summary>Гістограма інтегральної яскравості (Luminance).</summary>
    Luminance = 1,
    /// <summary>Червоний канал (Red).</summary>
    Red = 2,
    /// <summary>Зелений канал (Green).</summary>
    Green = 3,
    /// <summary>Синій канал (Blue).</summary>
    Blue = 4
}

/// <summary>
/// Контейнер статистичних характеристик та розподілів гістограм цифрового зображення.
/// </summary>
public sealed class ImageStatistics
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public long TotalPixels => (long)Width * Height;

    /// <summary>Гістограма яскравості (256 рівнів).</summary>
    public required int[] LuminanceHistogram { get; init; }

    /// <summary>Гістограма червоного каналу (256 рівнів).</summary>
    public required int[] RedHistogram { get; init; }

    /// <summary>Гістограма зеленого каналу (256 рівнів).</summary>
    public required int[] GreenHistogram { get; init; }

    /// <summary>Гістограма синього каналу (256 рівнів).</summary>
    public required int[] BlueHistogram { get; init; }

    /// <summary>Математичне сподівання (середня яскравість) $\mu$.</summary>
    public required double Mean { get; init; }

    /// <summary>Дисперсія яскравості $\sigma^2$.</summary>
    public required double Variance { get; init; }

    /// <summary>Середньоквадратичне відхилення (СКВ) $\sigma$.</summary>
    public required double StandardDeviation { get; init; }

    /// <summary>Інформаційна ентропія Шеннона $H = -\sum p_i \log_2(p_i)$ (біт/піксель).</summary>
    public required double Entropy { get; init; }

    /// <summary>Мінімальне значення яскравості на зображенні.</summary>
    public required byte MinBrightness { get; init; }

    /// <summary>Максимальне значення яскравості на зображенні.</summary>
    public required byte MaxBrightness { get; init; }

    /// <summary>Медіанна яскравість зображення.</summary>
    public required byte MedianBrightness { get; init; }

    /// <summary>Середнє значення червоного каналу.</summary>
    public required double MeanR { get; init; }

    /// <summary>Середнє значення зеленого каналу.</summary>
    public required double MeanG { get; init; }

    /// <summary>Середнє значення синього каналу.</summary>
    public required double MeanB { get; init; }
}
