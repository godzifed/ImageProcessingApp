using System;
using ImageProcessing.Core.Analysis;
using ImageProcessing.Core.Buffers;
using ImageProcessing.Core.Filters;
using ImageProcessing.Core.Frequency;
using ImageProcessing.Core.Segmentation;

int passed = 0;
int failed = 0;

void RunTest(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

void AssertTrue(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

// 1. Статистика: ентропія константного зображення = 0 біт, рівномірного 256-рівневого = 8.0 біт
RunTest("HistogramCalculator: Entropy & Moments Invariants", () =>
{
    var constant = new PixelBuffer(32, 32);
    for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
            constant.SetPixel(x, y, new ColorRgba(120, 120, 120));

    var sConst = HistogramCalculator.Analyze(constant);
    AssertTrue(Math.Abs(sConst.Mean - 120.0) < 1e-6, $"Expected Mean=120, got {sConst.Mean}");
    AssertTrue(Math.Abs(sConst.Variance) < 1e-6, $"Expected Variance=0, got {sConst.Variance}");
    AssertTrue(Math.Abs(sConst.Entropy) < 1e-6, $"Expected Entropy=0, got {sConst.Entropy}");

    var uniform = new PixelBuffer(256, 4);
    for (int y = 0; y < 4; y++)
        for (int x = 0; x < 256; x++)
            uniform.SetPixel(x, y, new ColorRgba((byte)x, (byte)x, (byte)x));

    var sUnif = HistogramCalculator.Analyze(uniform);
    AssertTrue(Math.Abs(sUnif.Entropy - 8.0) < 1e-6, $"Expected Entropy=8.0 bits, got {sUnif.Entropy}");
    AssertTrue(sUnif.MinBrightness == 0 && sUnif.MaxBrightness == 255, "Expected Min=0, Max=255");
});

// 2. Ядро Гауса: нормалізація суми до 1 та симетричність
RunTest("SpatialFilters: Gaussian Kernel Normalization & Symmetry", () =>
{
    float[,] kernel = SpatialFilters.GenerateGaussianKernel(7, 1.5);
    double sum = 0;
    for (int y = 0; y < 7; y++)
        for (int x = 0; x < 7; x++)
        {
            sum += kernel[y, x];
            AssertTrue(Math.Abs(kernel[y, x] - kernel[6 - y, 6 - x]) < 1e-6, "Kernel is not symmetric");
        }
    AssertTrue(Math.Abs(sum - 1.0) < 1e-5, $"Kernel sum={sum}, expected 1.0");
});

// 3. Медіанний фільтр: повне усунення імпульсного шуму "сіль та перець"
RunTest("SpatialFilters: Median Filter Removes Impulse Noise", () =>
{
    var buf = new PixelBuffer(15, 15);
    for (int y = 0; y < 15; y++)
        for (int x = 0; x < 15; x++)
            buf.SetPixel(x, y, new ColorRgba(100, 100, 100));

    buf.SetPixel(7, 7, new ColorRgba(255, 255, 255)); // Імпульсний викид
    var filtered = SpatialFilters.MedianFilter(buf, 3, BorderMode.Reflect);
    AssertTrue(filtered.GetPixel(7, 7).R == 100, $"Expected impulse pixel restored to 100, got {filtered.GetPixel(7, 7).R}");
});

// 4. Собель і Прюітт: чіткий відгук на вертикальній межі та 0 на однорідному фоні
RunTest("SpatialFilters: Sobel & Prewitt Edge Response", () =>
{
    var step = new PixelBuffer(32, 32);
    for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
            step.SetPixel(x, y, x < 16 ? new ColorRgba(20, 20, 20) : new ColorRgba(220, 220, 220));

    var sobel = SpatialFilters.SobelEdgeDetection(step, BorderMode.Clamp);
    var prewitt = SpatialFilters.PrewittEdgeDetection(step, BorderMode.Clamp);

    AssertTrue(sobel.GetPixel(4, 16).R == 0, "Uniform region must have 0 gradient");
    AssertTrue(sobel.GetPixel(16, 16).R > 200, $"Expected strong Sobel edge, got {sobel.GetPixel(16, 16).R}");
    AssertTrue(prewitt.GetPixel(16, 16).R > 200, $"Expected strong Prewitt edge, got {prewitt.GetPixel(16, 16).R}");
});

// 5. 2D FFT: точне зворотне перетворення (Identity round-trip = 0 похибки) + ВЧФ нормалізація
RunTest("FourierTransform2D: Exact Round-Trip & High-Pass Normalization", () =>
{
    var demo = SampleImageGenerator.CreateDemoScene(192, 128);
    var identity = FourierTransform2D.ApplyFrequencyFilter(demo, FrequencyFilterKind.Ideal, FrequencyPassMode.LowPass, 2000, 1, processColor: true);

    int maxErr = 0;
    for (int i = 0; i < demo.Data.Length; i++)
        maxErr = Math.Max(maxErr, Math.Abs(demo.Data[i] - identity.FilteredImage.Data[i]));

    AssertTrue(maxErr <= 1, $"Expected round-trip maxErr <= 1, got {maxErr}");

    var hp = FourierTransform2D.ApplyFrequencyFilter(demo, FrequencyFilterKind.Butterworth, FrequencyPassMode.HighPass, 25, 2, processColor: true);
    var hpStats = HistogramCalculator.Analyze(hp.FilteredImage);
    AssertTrue(hpStats.MaxBrightness >= 180, $"Expected normalized HP contrast >= 180, got {hpStats.MaxBrightness}");
});

// 6. Метод Оцу: точне розділення бімодального зображення + маркер T* на гістограмі
RunTest("Thresholding: Otsu Bimodal Separation & Histogram Marker", () =>
{
    var bimodal = new PixelBuffer(64, 64);
    for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
        {
            bool fg = x >= 16 && x < 48 && y >= 16 && y < 48;
            byte v = fg ? (byte)210 : (byte)40;
            bimodal.SetPixel(x, y, new ColorRgba(v, v, v));
        }

    var otsu = Thresholding.OtsuThreshold(bimodal);
    AssertTrue(otsu.OptimalThreshold >= 40 && otsu.OptimalThreshold < 210, $"Unexpected T*={otsu.OptimalThreshold}");
    AssertTrue(otsu.BinaryImage.GetPixel(5, 5).R == 0, "Background must be 0");
    AssertTrue(otsu.BinaryImage.GetPixel(32, 32).R == 255, "Foreground must be 255");

    var stats = HistogramCalculator.Analyze(bimodal);
    var histImg = HistogramRenderer.Render(stats, HistogramChannelMode.Luminance, 256, 118, thresholdMarker: otsu.OptimalThreshold);
    var markerPixel = histImg.GetPixel(otsu.OptimalThreshold, 0);
    AssertTrue(markerPixel.R > 200 && markerPixel.G > 200, "Expected Otsu T* visual marker at top of histogram");
});

// 7. Детектор кутів Харріса: виявлення кутів квадрата на однорідному фоні
RunTest("HarrisCornerDetector: Detects 4 Corners of Synthetic Square", () =>
{
    var square = new PixelBuffer(100, 100);
    for (int y = 0; y < 100; y++)
        for (int x = 0; x < 100; x++)
        {
            bool inside = x >= 30 && x <= 70 && y >= 30 && y <= 70;
            byte v = inside ? (byte)230 : (byte)25;
            square.SetPixel(x, y, new ColorRgba(v, v, v));
        }

    var harris = HarrisCornerDetector.Detect(square, k: 0.04, thresholdPercent: 10.0, nmsRadius: 6);
    AssertTrue(harris.CornerCount == 4, $"Expected exactly 4 corners, got {harris.CornerCount}");
});

// 8. Еквалізація гістограми: розширення контрасту низькоконтрастного зображення
RunTest("ContrastEnhancer: Histogram Equalization Increases StdDev", () =>
{
    var lowContrast = new PixelBuffer(64, 64);
    for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
        {
            byte v = (byte)(100 + (x * 40) / 63); // Вузький діапазон [100..140]
            lowContrast.SetPixel(x, y, new ColorRgba(v, v, v));
        }

    var before = HistogramCalculator.Analyze(lowContrast);
    var eq = ContrastEnhancer.HistogramEqualization(lowContrast);
    var after = HistogramCalculator.Analyze(eq);

    AssertTrue(after.StandardDeviation > before.StandardDeviation * 3.0,
        $"Expected StdDev expansion: before={before.StandardDeviation:F2}, after={after.StandardDeviation:F2}");
});

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
