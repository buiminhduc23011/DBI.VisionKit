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

                if (!Enum.IsDefined(parameters.TextLayout))
                    return VisionResult.Fail("Choose an OCR text layout.");
                reading = Recognize(gray, parameters);
                if (reading.Text.Length == 0 || reading.Confidence < 0.5f)
                {
                    var retry = ReadCaption(gray, parameters.TextLayout);
                    if (retry != null && retry.Confidence > reading.Confidence)
                        reading = retry;
                }
            }

            if (reading.Text.Length == 0) return VisionResult.Fail("No text found. Include the full letters and accents, with space around them.");
            var result = VisionResult.Ok();
            result.Text = reading.Text;
            result.MatchScore = reading.Confidence;
            result.WordBounds = reading.Boxes.Select(box =>
                new OpenCvSharp.Rect(bounds.X + box.X, bounds.Y + box.Y, box.Width, box.Height).Intersect(bounds))
                .Where(box => box.Width > 0 && box.Height > 0).ToArray();
            using var overlay = new Mat();
            if (source.Channels() == 1)
                Cv2.CvtColor(source, overlay, ColorConversionCodes.GRAY2BGR);
            else
                source.CopyTo(overlay);

            foreach (var box in result.WordBounds)
            {
                var topLeft = new Point(box.X - 3, box.Y - 3);
                var bottomRight = new Point(box.Right + 2, box.Bottom + 2);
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

        string language = parameters.Language?.Trim() ?? "";
        if (language.Length == 0) throw new InvalidDataException("Choose an OCR language.");
        var dataPath = parameters.TessdataPath;
        var bundled = Path.Combine(AppContext.BaseDirectory, "tessdata");
        if (dataPath == "./tessdata" && Directory.Exists(bundled)) dataPath = bundled;
        foreach (string code in language.Split('+'))
            if (!File.Exists(Path.Combine(dataPath, code + ".traineddata")))
                throw new InvalidDataException($"Missing {code}.traineddata. Select an installed language or check the language data folder.");
        var engine = new TesseractEngine(dataPath, language, EngineMode.Default);
        _engine?.Dispose();
        _engine = engine;
        _currentLanguage = parameters.Language!;
        _currentTessdataPath = parameters.TessdataPath;
    }

    private record Reading(string Text, float Confidence, List<OpenCvSharp.Rect> Boxes);

    private static PageSegMode Layout(OcrLayout layout, PageSegMode automatic) => layout switch
    {
        OcrLayout.Line => PageSegMode.SingleLine,
        OcrLayout.Block => PageSegMode.SingleBlock,
        OcrLayout.Word => PageSegMode.SingleWord,
        OcrLayout.Sparse => PageSegMode.SparseText,
        _ => automatic
    };

    private Reading Recognize(Mat gray, VisionParameters parameters)
    {
        if (!parameters.EnhanceText)
        {
            using var blurred = ApplyBlur(gray, parameters.BlurKernelSize);
            using var binary = ApplyThreshold(blurred, parameters);
            return Read(binary, Layout(parameters.TextLayout, PageSegMode.Auto));
        }

        // Tiny accents frequently disappear during a 5x5 blur. Preserve antialiasing,
        // enlarge small print and supply a white margin even for a tight crop.
        Cv2.MinMaxLoc(gray, out double low, out double high);
        if (high - low < 10) return new("", 0, []);
        using var rough = gray.Threshold(0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        bool invert = Cv2.CountNonZero(rough) < rough.Total() / 2;
        if (!invert) Cv2.BitwiseNot(rough, rough);
        int lineCount = CountTextBands(rough);
        var mode = Layout(parameters.TextLayout, lineCount == 1 ? PageSegMode.SingleLine :
            gray.Height < 220 || lineCount is 2 or 3 ? PageSegMode.SingleBlock : PageSegMode.Auto);
        int factor = gray.Height <= 32 ? 3 : gray.Height <= 180 || gray.Width < 800 ? 2 : 1;
        while (factor > 1 && ((long)gray.Width * gray.Height * factor * factor > 8_000_000 ||
               (long)Math.Max(gray.Width,gray.Height) * factor > 30000)) factor--;
        using var text = gray.Resize(new Size(), factor, factor, InterpolationFlags.Cubic);
        if (invert) Cv2.BitwiseNot(text, text);
        const int border = 16;
        using var padded = new Mat();
        Cv2.CopyMakeBorder(text, padded, border, border, border, border, BorderTypes.Constant, Scalar.White);
        var first = Read(padded, mode, factor, border);
        if (first.Confidence >= .85f && first.Text.Any(char.IsLetterOrDigit)) return first;

        using var mask = padded.Threshold(0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        var retry = Read(mask, mode, factor, border);
        return retry.Confidence > first.Confidence || first.Text.Length == 0 ? retry : first;
    }

    private static int CountTextBands(Mat ink)
    {
        // Ignore rows with just a few specks. A dot on an i or a tone mark
        // separated by a couple of blank rows belongs to the same line.
        using var counts = new Mat();
        Cv2.Reduce(ink, counts, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);
        counts.GetArray(out int[] rows);
        int last = -10, count = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i] < 255 * Math.Max(2, ink.Width / 200)) continue;
            if (i - last > 3) count++;
            last = i;
        }
        return count;
    }

    private Reading Read(Mat pixels, PageSegMode mode, int scale = 1, int border = 0)
    {
        using var pix = MatToPix(pixels);
        using var page = _engine!.Process(pix, mode);
        var text = page.GetText().Trim().Normalize();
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

    private Reading? ReadCaption(Mat gray, OcrLayout layout)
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
        var retry = Read(padded, Layout(layout, PageSegMode.SingleBlock), scale, border);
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
