using System;
using System.Threading;
using System.Threading.Tasks;
using ImageProcessing.Core.Buffers;

namespace ImageProcessing.Core.Filters;

/// <summary>
/// Фільтр перетворення зображення у відтінки сірого (Grayscale) на основі стандарту ITU-R BT.601
/// із використанням паралельної обробки рядків та <see cref="Span{T}"/>.
/// </summary>
public static class GrayscaleFilter
{
    /// <summary>
    /// Перетворює вхідне зображення у відтінки сірого, зберігаючи альфа-канал.
    /// </summary>
    public static PixelBuffer Apply(
        PixelBuffer source,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var result = new PixelBuffer(source.Width, source.Height, source.Format);
        int width = source.Width;
        int height = source.Height;
        int completedRows = 0;

        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            ReadOnlySpan<byte> srcRow = source.GetReadOnlyRowSpan(y);
            Span<byte> dstRow = result.GetRowSpan(y);

            if (source.Format == PixelFormat.Bgra32 || source.Format == PixelFormat.Rgba32)
            {
                bool isBgra = source.Format == PixelFormat.Bgra32;
                for (int x = 0; x < width; x++)
                {
                    int idx = x * 4;
                    byte r = isBgra ? srcRow[idx + 2] : srcRow[idx];
                    byte g = srcRow[idx + 1];
                    byte b = isBgra ? srcRow[idx] : srcRow[idx + 2];
                    byte gray = (byte)((r * 77 + g * 150 + b * 29) >> 8);

                    dstRow[idx] = gray;
                    dstRow[idx + 1] = gray;
                    dstRow[idx + 2] = gray;
                    dstRow[idx + 3] = srcRow[idx + 3];
                }
            }
            else
            {
                srcRow.CopyTo(dstRow);
            }

            int done = Interlocked.Increment(ref completedRows);
            if (progress is not null && (done % 16 == 0 || done == height))
                progress.Report((done * 100) / height);
        });

        return result;
    }
}
