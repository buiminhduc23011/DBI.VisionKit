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
            // Initialize or reinitialize engine if settings changed
            EnsureEngineInitialized(parameters);

            if (_engine == null)
            {
                return VisionResult.Fail("Failed to initialize Tesseract engine. Check tessdata path.");
            }

            // Apply ROI cropping if enabled
            using var roiImage = ApplyRoi(source, parameters);

            // Pre-process for better OCR
            using var processed = PreProcessForOcr(roiImage, parameters);

            // Convert Mat to Pix
            using var pix = MatToPix(processed);

            // Run OCR
            using var page = _engine.Process(pix);
            string text = page.GetText().Trim();
            float confidence = page.GetMeanConfidence();

            var result = VisionResult.Ok();
            result.Text = text;
            result.MatchScore = confidence; // Reuse MatchScore for OCR confidence
            result.ProcessedImage = processed.Clone();
            result.Success = !string.IsNullOrEmpty(text);

            if (!result.Success) result.ErrorMessage = "No text found";
            return result;
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"OCR failed: {ex.Message}");
        }
    }

    private void EnsureEngineInitialized(VisionParameters parameters)
    {
        lock (_lock)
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
    }

    private Mat PreProcessForOcr(Mat source, VisionParameters parameters)
    {
        // Convert to grayscale
        var gray = ToGrayscale(source);

        // Apply blur to reduce noise
        using var blurred = ApplyBlur(gray, parameters.BlurKernelSize);
        gray.Dispose();

        // Apply threshold
        var binary = ApplyThreshold(blurred, parameters);

        // Optionally invert if text is white on black
        // This is handled by ThresholdType = BinaryInv

        return binary;
    }

    private Pix MatToPix(Mat mat)
    {
        // Encode Mat to PNG bytes
        Cv2.ImEncode(".png", mat, out byte[] bytes);
        return Pix.LoadFromMemory(bytes);
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _engine = null;
    }
}
