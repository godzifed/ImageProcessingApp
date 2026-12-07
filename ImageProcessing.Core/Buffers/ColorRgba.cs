using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ImageProcessing.Core.Buffers;

/// <summary>
/// Незмінна структура, що представляє колір одного пікселя у форматі RGBA (8 біт на канал).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ColorRgba(byte R, byte G, byte B, byte A = 255)
{
    /// <summary>
    /// Обчислює яскравість (Luminance) пікселя за стандартом ITU-R BT.601
    /// із використанням цілочисельної арифметики та побітового зсуву для максимальної швидкодії.
    /// </summary>
    /// <returns>Значення яскравості в діапазоні [0, 255].</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ToGrayscale() =>
        (byte)((R * 77 + G * 150 + B * 29) >> 8);

    /// <summary>
    /// Обчислює яскравість (Luminance) пікселя у форматі з рухомою комою (ITU-R BT.601).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ToLuminanceDouble() =>
        0.299 * R + 0.587 * G + 0.114 * B;
}
