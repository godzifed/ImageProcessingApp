using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Frequency;

/// <summary>
/// Тип передатної функції фільтра в частотній області.
/// </summary>
public enum FrequencyFilterKind
{
    /// <summary>Ідеальний фільтр із різким зрізом на радіусі $D_0$.</summary>
    Ideal = 0,
    /// <summary>Гаусів частотний фільтр без ефекту "дзвону" (ringing).</summary>
    Gaussian = 1,
    /// <summary>Фільтр Баттерворта порядку $n$ із плавним переходом.</summary>
    Butterworth = 2
}

/// <summary>
/// Режим пропускання частот.
/// </summary>
public enum FrequencyPassMode
{
    /// <summary>Фільтр нижніх частот (НЧФ / Low-Pass) — згладжування.</summary>
    LowPass = 0,
    /// <summary>Фільтр верхніх частот (ВЧФ / High-Pass) — виділення контурів та деталей.</summary>
    HighPass = 1
}

/// <summary>
/// Результат частотної фільтрації 2D FFT, включно з відфільтрованим зображенням
/// та візуалізаціями центрованих амплітудних спектрів у логарифмічній шкалі.
/// </summary>
public sealed class FftResult
{
    public required PixelBuffer FilteredImage { get; init; }
    public required PixelBuffer OriginalSpectrum { get; init; }
    public required PixelBuffer FilteredSpectrum { get; init; }
    public required int PaddedWidth { get; init; }
    public required int PaddedHeight { get; init; }
}
