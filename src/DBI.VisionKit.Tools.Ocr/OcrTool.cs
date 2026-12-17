using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;
using Tesseract;

namespace DBI.VisionKit.Tools.Ocr;

/// <summary>
/// OCR tool using Tesseract with OpenCvSharp pre-processing
/// </summary>
public class OcrTool : VisionToolBase, IDisposable
{
    private TesseractEngine? _engine;
    private string _currentLanguage = string.Empty;
    private string _currentTessdataPath = string.Empty;
    private readonly object _lock = new();

    public override string Name => "OCR";
    public override string Description => "Extract text from images using Tesseract OCR";

    protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters)
    {
        try
        {
            // Apply ROI cropping if enabled
            using var roiImage = ApplyRoi(source, parameters, out var bounds);

            using var gray = ToGrayscale(roiImage);
            Reading reading;
            lock (_lock)
            {
                EnsureEngineInitialized(parameters);
                if (_engine == null)
                    return VisionResult.Fail("Failed to initialize Tesseract engine. Check tessdata path.");

                using var blurred = ApplyBlur(gray, parameters.BlurKernelSize);
                using var binary = ApplyThreshold(blurred, parameters);
                reading = Read(binary, PageSegMode.Auto);
                if (reading.Text.Length == 0 || reading.Confidence < 0.5f)
                {
                    var retry = ReadCaption(gray);
                    if (retry != null && retry.Confidence > reading.Confidence)
                        reading = retry;
                }
            }

            if (reading.Text.Length == 0) return VisionResult.Fail("No text found");
            var result = VisionResult.Ok();
            result.Text = reading.Text;
            result.MatchScore = reading.Confidence;
            using var overlay = new Mat();
            if (source.Channels() == 1)
                Cv2.CvtColor(source, overlay, ColorConversionCodes.GRAY2BGR);
            else
                source.CopyTo(overlay);

            foreach (var box in reading.Boxes)
            {
                var topLeft = new Point(bounds.X + box.X - 3, bounds.Y + box.Y - 3);
                var bottomRight = new Point(bounds.X + box.Right + 2, bounds.Y + box.Bottom + 2);
                Cv2.Rectangle(overlay, topLeft, bottomRight, new Scalar(85, 195, 0, 255), 3, LineTypes.AntiAlias);
            }
            result.ProcessedImage = overlay.Clone();
            return result;
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"OCR failed: {ex.Message}");
        }
    }

    private void EnsureEngineInitialized(VisionParameters parameters)
    {
        if (_engine != null &&
            _currentLanguage == parameters.Language &&
            _currentTessdataPath == parameters.TessdataPath)
        {
            return;
        }

        _engine?.Dispose();

        try
        {
            var dataPath = parameters.TessdataPath;
            if (dataPath == "./tessdata" && !Directory.Exists(dataPath))
                dataPath = Path.Combine(AppContext.BaseDirectory, "tessdata");

            _engine = new TesseractEngine(
                dataPath,
                parameters.Language,
                EngineMode.Default);

            _currentLanguage = parameters.Language;
            _currentTessdataPath = parameters.TessdataPath;
        }
        catch
        {
            _engine = null;
        }
    }

    private record Reading(string Text, float Confidence, List<OpenCvSharp.Rect> Boxes);

    private Reading Read(Mat pixels, PageSegMode mode, int scale = 1, int border = 0)
    {
        using var pix = MatToPix(pixels);
        using var page = _engine!.Process(pix, mode);
        var text = page.GetText().Trim();
        if (text.Length == 0) return new("", 0, []);
        var reading = new Reading(text, page.GetMeanConfidence(), []);
        using var words = page.GetIterator();
        words.Begin();
        const PageIteratorLevel level = PageIteratorLevel.Word;
        do
        {
            if (!words.TryGetBoundingBox(level, out var box) ||
                string.IsNullOrWhiteSpace(words.GetText(level))) continue;
            reading.Boxes.Add(OpenCvSharp.Rect.FromLTRB(
                (box.X1 - border) / scale, (box.Y1 - border) / scale,
                (box.X2 - border + scale - 1) / scale, (box.Y2 - border + scale - 1) / scale));
        } while (words.Next(level));
        return reading;
    }

    private Reading? ReadCaption(Mat gray)
    {
        // Thin strokes can disappear after blur and a fixed threshold.
        Cv2.MinMaxLoc(gray, out double low, out double high);
        if (high - low < 12) return null;
        int scale = Math.Clamp(480 / Math.Max(gray.Width, gray.Height), 1, 3);
        using var resized = new Mat();
        Cv2.Resize(gray, resized, default, scale, scale, InterpolationFlags.Cubic);
        using var mask = new Mat();
        Cv2.Threshold(resized, mask, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        double brightFraction = (double)Cv2.CountNonZero(mask) / mask.Total();
        if (brightFraction is > 0.25 and < 0.75)
        {
            // Otsu may split a brightness gradient instead of separating sparse lettering.
            double mean = Cv2.Mean(gray).Val0;
            bool lightText = high - mean > mean - low;
            Cv2.Threshold(resized, mask, (mean + (lightText ? high : low)) / 2, 255,
                lightText ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
        }
        else if (brightFraction < 0.5) Cv2.BitwiseNot(mask, mask);
        using var padded = new Mat();
        const int border = 12;
        Cv2.CopyMakeBorder(mask, padded, border, border, border, border, BorderTypes.Constant, Scalar.White);
        var retry = Read(padded, PageSegMode.SingleBlock, scale, border);
        return retry.Confidence >= 0.5f && retry.Text.Any(char.IsLetterOrDigit) ? retry : null;
    }

    private Pix MatToPix(Mat mat)
    {
        // Encode Mat to PNG bytes
        Cv2.ImEncode(".png", mat, out byte[] bytes);
        return Pix.LoadFromMemory(bytes);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _engine?.Dispose();
            _engine = null;
        }
    }
}
