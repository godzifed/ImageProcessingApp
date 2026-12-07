using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ImageProcessing.Core.Analysis;
using ImageProcessing.Core.Buffers;
using SkiaSharp;
using PixelFormat = ImageProcessing.Core.Buffers.PixelFormat;

namespace ImageProcessing.UI.Services;

/// <summary>
/// Сервіс конвертації зображень між файловою системою (PNG, JPEG, BMP),
/// математичним буфером <see cref="PixelBuffer"/> та Avalonia <see cref="WriteableBitmap"/>.
/// </summary>
public sealed class ImageConverterService
{
    /// <summary>
    /// Завантажує зображення (PNG, JPEG, BMP) у буфер <see cref="PixelBuffer"/>.
    /// </summary>
    public PixelBuffer LoadFromFile(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
            throw new InvalidDataException("Не вдалося розпізнати формат файлу зображення.");

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var skBitmap = SKBitmap.Decode(codec, info);
        if (skBitmap is null)
            throw new InvalidOperationException("Помилка декодування пікселів зображення.");

        var buffer = new PixelBuffer(skBitmap.Width, skBitmap.Height, PixelFormat.Bgra32);
        Marshal.Copy(skBitmap.GetPixels(), buffer.Data, 0, buffer.Data.Length);
        return buffer;
    }

    /// <summary>
    /// Експортує <see cref="PixelBuffer"/> у файл формату PNG, JPEG або BMP.
    /// </summary>
    public void SaveToFile(PixelBuffer buffer, string filePath, int jpegQuality = 92)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        string ext = Path.GetExtension(filePath).ToLowerInvariant();

        if (ext == ".bmp")
        {
            SaveAsBmp24(buffer, filePath);
            return;
        }

        PixelBuffer bgra = EnsureBgra32(buffer);
        var info = new SKImageInfo(bgra.Width, bgra.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var skBitmap = new SKBitmap(info);
        Marshal.Copy(bgra.Data, 0, skBitmap.GetPixels(), bgra.Data.Length);

        using var image = SKImage.FromBitmap(skBitmap);
        SKEncodedImageFormat format = ext is ".jpg" or ".jpeg"
            ? SKEncodedImageFormat.Jpeg
            : SKEncodedImageFormat.Png;

        using var encoded = image.Encode(format, jpegQuality);
        if (encoded is null)
            throw new InvalidOperationException($"Не вдалося закодувати зображення у формат {ext}.");

        using var outStream = File.Create(filePath);
        encoded.SaveTo(outStream);
    }

    /// <summary>
    /// Конвертує <see cref="PixelBuffer"/> у <see cref="WriteableBitmap"/> для Avalonia UI.
    /// </summary>
    public WriteableBitmap ToWriteableBitmap(PixelBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        PixelBuffer bgra = EnsureBgra32(buffer);

        var writeableBitmap = new WriteableBitmap(
            new PixelSize(bgra.Width, bgra.Height),
            new Vector(96, 96),
            Avalonia.Platform.PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);

        using (var frameBuffer = writeableBitmap.Lock())
        {
            if (frameBuffer.RowBytes == bgra.Stride)
            {
                Marshal.Copy(bgra.Data, 0, frameBuffer.Address, bgra.Data.Length);
            }
            else
            {
                for (int y = 0; y < bgra.Height; y++)
                {
                    IntPtr dstRow = IntPtr.Add(frameBuffer.Address, y * frameBuffer.RowBytes);
                    Marshal.Copy(bgra.Data, y * bgra.Stride, dstRow, bgra.Stride);
                }
            }
        }

        return writeableBitmap;
    }

    /// <summary>
    /// Створює компактну мініатюру для панелей «Історія» та «Канали».
    /// </summary>
    public WriteableBitmap ToThumbnailBitmap(PixelBuffer source, int maxSide = 44)
    {
        ArgumentNullException.ThrowIfNull(source);
        double scale = Math.Min(maxSide / (double)source.Width, maxSide / (double)source.Height);
        int tw = Math.Max(1, (int)Math.Round(source.Width * scale));
        int th = Math.Max(1, (int)Math.Round(source.Height * scale));

        var thumb = new PixelBuffer(tw, th, PixelFormat.Bgra32);
        for (int y = 0; y < th; y++)
        {
            int sy = Math.Clamp((int)(y / scale), 0, source.Height - 1);
            for (int x = 0; x < tw; x++)
            {
                int sx = Math.Clamp((int)(x / scale), 0, source.Width - 1);
                thumb.SetPixel(x, y, source.GetPixel(sx, sy));
            }
        }

        return ToWriteableBitmap(thumb);
    }

    /// <summary>
    /// Формує буфер візуалізації окремого каналу (R, G, B або Luminance) для панелі «Канали».
    /// </summary>
    public PixelBuffer ExtractChannelPreview(PixelBuffer source, HistogramChannelMode channelMode)
    {
        if (channelMode == HistogramChannelMode.RgbOverlay)
            return source;

        var preview = new PixelBuffer(source.Width, source.Height, PixelFormat.Bgra32);
        int w = source.Width;
        int h = source.Height;

        for (int y = 0; y < h; y++)
        {
            ReadOnlySpan<byte> srcRow = source.GetReadOnlyRowSpan(y);
            Span<byte> dstRow = preview.GetRowSpan(y);

            for (int x = 0; x < w; x++)
            {
                int idx = x << 2;
                byte b = source.Format == PixelFormat.Bgra32 ? srcRow[idx] : source.GetPixel(x, y).B;
                byte g = source.Format == PixelFormat.Bgra32 ? srcRow[idx + 1] : source.GetPixel(x, y).G;
                byte r = source.Format == PixelFormat.Bgra32 ? srcRow[idx + 2] : source.GetPixel(x, y).R;

                byte val = channelMode switch
                {
                    HistogramChannelMode.Red => r,
                    HistogramChannelMode.Green => g,
                    HistogramChannelMode.Blue => b,
                    _ => (byte)((r * 77 + g * 150 + b * 29) >> 8)
                };

                dstRow[idx] = val;
                dstRow[idx + 1] = val;
                dstRow[idx + 2] = val;
                dstRow[idx + 3] = 255;
            }
        }

        return preview;
    }

    private static PixelBuffer EnsureBgra32(PixelBuffer source)
    {
        if (source.Format == PixelFormat.Bgra32)
            return source;

        var bgra = new PixelBuffer(source.Width, source.Height, PixelFormat.Bgra32);
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                bgra.SetPixel(x, y, source.GetPixel(x, y));

        return bgra;
    }

    private static void SaveAsBmp24(PixelBuffer buffer, string filePath)
    {
        int width = buffer.Width;
        int height = buffer.Height;
        int rowSize = ((width * 3 + 3) / 4) * 4;
        int pixelArraySize = rowSize * height;
        int fileSize = 54 + pixelArraySize;

        using var fs = File.Create(filePath);
        using var bw = new BinaryWriter(fs);

        bw.Write((byte)'B');
        bw.Write((byte)'M');
        bw.Write(fileSize);
        bw.Write((short)0);
        bw.Write((short)0);
        bw.Write(54);

        bw.Write(40);
        bw.Write(width);
        bw.Write(height);
        bw.Write((short)1);
        bw.Write((short)24);
        bw.Write(0);
        bw.Write(pixelArraySize);
        bw.Write(2835);
        bw.Write(2835);
        bw.Write(0);
        bw.Write(0);

        byte[] rowBytes = new byte[rowSize];
        for (int y = height - 1; y >= 0; y--)
        {
            Array.Clear(rowBytes, 0, rowSize);
            for (int x = 0; x < width; x++)
            {
                ColorRgba c = buffer.GetPixel(x, y);
                int idx = x * 3;
                rowBytes[idx] = c.B;
                rowBytes[idx + 1] = c.G;
                rowBytes[idx + 2] = c.R;
            }
            bw.Write(rowBytes);
        }
    }
}
