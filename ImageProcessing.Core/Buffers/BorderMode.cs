namespace ImageProcessing.Core.Buffers;

/// <summary>
/// Режим обробки країв зображення під час просторової фільтрації та згортки.
/// </summary>
public enum BorderMode
{
    /// <summary>
    /// Повторення крайнього пікселя зображення (Clamp / Replicate).
    /// </summary>
    Clamp = 0,

    /// <summary>
    /// Доповнення нулями (чорні пікселі за межами кадру).
    /// </summary>
    ZeroPadding = 1,

    /// <summary>
    /// Дзеркальне відображення пікселів відносно межі зображення (Reflect).
    /// </summary>
    Reflect = 2
}
