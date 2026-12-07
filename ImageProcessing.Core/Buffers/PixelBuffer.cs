using System;
using System.Runtime.CompilerServices;

namespace ImageProcessing.Core.Buffers;

/// <summary>
/// Високопродуктивний буфер растрового зображення для низькорівневої обробки пікселів
/// із прямим доступом до суцільного масиву пам'яті через <see cref="Span{T}"/>.
/// </summary>
public sealed class PixelBuffer
{
    private readonly byte[] _data;

    /// <summary>Ширина зображення в пікселях.</summary>
    public int Width { get; }

    /// <summary>Висота зображення в пікселях.</summary>
    public int Height { get; }

    /// <summary>Кількість байтів на один піксель.</summary>
    public int BytesPerPixel { get; }

    /// <summary>Кількість байтів в одному горизонтальному рядку зображення (Stride).</summary>
    public int Stride { get; }

    /// <summary>Формат збереження пікселів у буфері.</summary>
    public PixelFormat Format { get; }

    /// <summary>Пряме посилання на внутрішній масив байтів зображення.</summary>
    public byte[] Data => _data;

    /// <summary>
    /// Ініціалізує новий екземпляр <see cref="PixelBuffer"/> заданих розмірів та формату.
    /// </summary>
    public PixelBuffer(int width, int height, PixelFormat format = PixelFormat.Bgra32)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

        Width = width;
        Height = height;
        Format = format;

        BytesPerPixel = format switch
        {
            PixelFormat.Bgra32 => 4,
            PixelFormat.Rgba32 => 4,
            PixelFormat.Gray8 => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        Stride = Width * BytesPerPixel;
        _data = new byte[Stride * Height];
    }

    /// <summary>
    /// Повертає <see cref="Span{T}"/> на весь буфер пікселів без копіювання пам'яті.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<byte> AsSpan() => _data.AsSpan();

    /// <summary>
    /// Повертає <see cref="Span{T}"/> для конкретного горизонтального рядка зображення.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<byte> GetRowSpan(int y) => _data.AsSpan(y * Stride, Stride);

    /// <summary>
    /// Повертає <see cref="ReadOnlySpan{T}"/> для конкретного горизонтального рядка зображення.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> GetReadOnlyRowSpan(int y) => _data.AsSpan(y * Stride, Stride);

    /// <summary>
    /// Зчитує колір пікселя за координатами <paramref name="x"/> та <paramref name="y"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ColorRgba GetPixel(int x, int y)
    {
        int offset = (y * Stride) + (x * BytesPerPixel);

        return Format switch
        {
            PixelFormat.Bgra32 => new ColorRgba(
                R: _data[offset + 2],
                G: _data[offset + 1],
                B: _data[offset],
                A: _data[offset + 3]),

            PixelFormat.Rgba32 => new ColorRgba(
                R: _data[offset],
                G: _data[offset + 1],
                B: _data[offset + 2],
                A: _data[offset + 3]),

            PixelFormat.Gray8 => new ColorRgba(
                R: _data[offset],
                G: _data[offset],
                B: _data[offset],
                A: 255),

            _ => default
        };
    }

    /// <summary>
    /// Зчитує піксель із урахуванням заданої стратегії обробки країв <paramref name="borderMode"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ColorRgba GetPixelWithBorder(int x, int y, BorderMode borderMode)
    {
        if ((uint)x < (uint)Width && (uint)y < (uint)Height)
            return GetPixel(x, y);

        if (borderMode == BorderMode.ZeroPadding)
            return new ColorRgba(0, 0, 0, 255);

        int mappedX = MapCoordinate(x, Width, borderMode);
        int mappedY = MapCoordinate(y, Height, borderMode);
        return GetPixel(mappedX, mappedY);
    }

    /// <summary>
    /// Відображає координату за межами зображення у допустимий діапазон [0, limit - 1]
    /// відповідно до обраного режиму країв.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int MapCoordinate(int coord, int limit, BorderMode borderMode)
    {
        if ((uint)coord < (uint)limit)
            return coord;

        if (limit <= 1)
            return 0;

        if (borderMode == BorderMode.Reflect)
        {
            int c = coord;
            while (c < 0 || c >= limit)
            {
                if (c < 0) c = -c - 1;
                if (c >= limit) c = 2 * limit - c - 1;
            }
            return c;
        }

        // BorderMode.Clamp
        return coord < 0 ? 0 : limit - 1;
    }

    /// <summary>
    /// Встановлює колір пікселя за координатами <paramref name="x"/> та <paramref name="y"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetPixel(int x, int y, ColorRgba color)
    {
        int offset = (y * Stride) + (x * BytesPerPixel);

        if (Format == PixelFormat.Bgra32)
        {
            _data[offset] = color.B;
            _data[offset + 1] = color.G;
            _data[offset + 2] = color.R;
            _data[offset + 3] = color.A;
        }
        else if (Format == PixelFormat.Rgba32)
        {
            _data[offset] = color.R;
            _data[offset + 1] = color.G;
            _data[offset + 2] = color.B;
            _data[offset + 3] = color.A;
        }
        else if (Format == PixelFormat.Gray8)
        {
            _data[offset] = color.ToGrayscale();
        }
    }

    /// <summary>
    /// Створює глибоку копію поточного буфера зображення за допомогою блочного копіювання пам'яті.
    /// </summary>
    public PixelBuffer Clone()
    {
        var copy = new PixelBuffer(Width, Height, Format);
        Buffer.BlockCopy(_data, 0, copy._data, 0, _data.Length);
        return copy;
    }
}
