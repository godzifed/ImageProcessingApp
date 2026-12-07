using System;

namespace ImageProcessing.Core.Buffers;

/// <summary>
/// Генератор синтетичного тестового зображення для демонстрації всіх модулів:
/// градієнти (гістограма та контраст), шахівниця і геометричні фігури (кути Харріса та Собель),
/// високочастотні смуги (2D FFT), контрастні об'єкти (бінаризація Оцу) та зона з імпульсним шумом (медіанний фільтр).
/// </summary>
public static class SampleImageGenerator
{
    public static PixelBuffer CreateDemoScene(int width = 768, int height = 512)
    {
        var buffer = new PixelBuffer(width, height, PixelFormat.Bgra32);
        var rng = new Random(42);

        for (int y = 0; y < height; y++)
        {
            double ny = y / (double)height;
            for (int x = 0; x < width; x++)
            {
                double nx = x / (double)width;

                // 1. Базовий м'який кольоровий фон (з помірним контрастом)
                byte r = (byte)(45 + 110 * nx + 35 * Math.Sin(ny * Math.PI));
                byte g = (byte)(55 + 85 * (1.0 - ny) + 30 * nx);
                byte b = (byte)(75 + 120 * ny);

                // 2. Шахівниця у верхньому лівому куті (ідеально для детектора кутів Харріса)
                if (x >= 40 && x < 240 && y >= 40 && y < 220)
                {
                    bool dark = (((x - 40) / 25) + ((y - 40) / 25)) % 2 == 0;
                    r = g = b = dark ? (byte)32 : (byte)228;
                }

                // 3. Високочастотні синусоїдальні хвилі внизу ліворуч (виразні піки на 2D FFT спектрі!)
                if (x >= 40 && x < 260 && y >= 260 && y < 460)
                {
                    double wave = 0.5 + 0.5 * Math.Sin(x * 0.45 + y * 0.25);
                    byte v = (byte)(40 + 185 * wave);
                    r = (byte)(v * 0.85);
                    g = (byte)(v * 0.95);
                    b = v;
                }

                // 4. Коло та вписаний квадрат у центрі (чіткі контури для Собеля/Лапласа/Оцу)
                double cx = width * 0.55;
                double cy = height * 0.46;
                double dist = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (dist < 105)
                {
                    double shade = 1.0 - (dist / 130.0) * 0.45;
                    r = (byte)(240 * shade);
                    g = (byte)(145 * shade);
                    b = (byte)(60 * shade);
                }

                if (Math.Abs(x - cx) < 42 && Math.Abs(y - cy) < 42)
                {
                    r = 30;
                    g = 55;
                    b = 95;
                }

                // 5. Трикутник праворуч вгорі (гострі кути для Харріса)
                if (x >= 560 && x <= 720 && y >= 50 && y <= 210)
                {
                    int localY = y - 50;
                    int halfW = (int)(localY * 0.5);
                    if (Math.Abs(x - 640) <= halfW)
                    {
                        r = 70;
                        g = 220;
                        b = 160;
                    }
                }

                // 6. Область із імпульсним шумом "сіль та перець" праворуч внизу (для демонстрації медіанного фільтра)
                if (x >= 520 && x < 720 && y >= 270 && y < 460)
                {
                    r = 95;
                    g = 115;
                    b = 145;
                    double p = rng.NextDouble();
                    if (p < 0.04) r = g = b = 250;
                    else if (p < 0.08) r = g = b = 10;
                }

                buffer.SetPixel(x, y, new ColorRgba(r, g, b, 255));
            }
        }

        return buffer;
    }
}
