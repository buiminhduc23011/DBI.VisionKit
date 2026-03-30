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

            // Create visualization with BLACK background
            Mat visualization;
            int roiOffsetX = 0;
            int roiOffsetY = 0;

            if (parameters.UseRoi)
            {
                // Create black image of original size
                visualization = new Mat(source.Size(), MatType.CV_8UC3, Scalar.Black);
                
                // Get ROI info
                var roiRect = parameters.GetRoiRect();
                roiOffsetX = roiRect.X;
                roiOffsetY = roiRect.Y;
                
                // Copy ROI content from source to visualization at correct position
                using var roiSource = new Mat(source, roiRect);
                if (roiSource.Channels() == 1)
                {
                    using var roiColor = new Mat();
                    Cv2.CvtColor(roiSource, roiColor, ColorConversionCodes.GRAY2BGR);
                    roiColor.CopyTo(new Mat(visualization, roiRect));
                }
                else
                {
                    roiSource.CopyTo(new Mat(visualization, roiRect));
                }
                
                // Draw ROI border
                Cv2.Rectangle(visualization, roiRect, new Scalar(0, 255, 255), 2);
            }
            else
            {
                // No ROI -> Show full image
                visualization = source.Clone();
                if (visualization.Channels() == 1)
                {
                    Cv2.CvtColor(visualization, visualization, ColorConversionCodes.GRAY2BGR);
                }
            }
            
            // Draw detected text on image at correct position (if found)
            if (!string.IsNullOrEmpty(text))
            {
                string displayText = text.Length > 50 ? text.Substring(0, 50) + "..." : text;
                Cv2.PutText(visualization, displayText.Replace("\n", " "), 
                    new Point(roiOffsetX + 5, roiOffsetY + 25), 
                    HersheyFonts.HersheySimplex, 0.5, Scalar.Green, 1);
                
                // Draw confidence
                Cv2.PutText(visualization, $"Confidence: {confidence:P0}", 
                    new Point(roiOffsetX + 5, roiOffsetY + parameters.RoiHeight - 10), 
                    HersheyFonts.HersheySimplex, 0.4, Scalar.Yellow, 1);
            }

            var result = VisionResult.Ok();
            result.Text = text;
            result.MatchScore = confidence;
            result.Success = !string.IsNullOrEmpty(text);

            // Verification Logic
            if (parameters.VerifyText && !string.IsNullOrEmpty(parameters.MasterText))
            {
                bool match = string.Equals(text, parameters.MasterText, StringComparison.OrdinalIgnoreCase);
                bool scoreOk = confidence >= parameters.MinScore;

                if (match && scoreOk)
                {
                    result.Judgement = Judgement.OK;
                    // Draw Green OK
                    Cv2.PutText(visualization, "OK", new Point(10, 60), 
                        HersheyFonts.HersheyComplex, 2, Scalar.Green, 3);
                }
                else
                {
                    result.Judgement = Judgement.NG;
                    // Draw Red NG
                    Cv2.PutText(visualization, "NG", new Point(10, 60), 
                        HersheyFonts.HersheyComplex, 2, Scalar.Red, 3);
                    
                    if (!match)
                        Cv2.PutText(visualization, $"Exp: {parameters.MasterText}", new Point(10, 90), 
                            HersheyFonts.HersheySimplex, 0.5, Scalar.Red, 1);
                }
            }
            else
            {
                result.Judgement = Judgement.None;
            }

            result.ProcessedImage = visualization;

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
                _engine = new TesseractEngine(
                    parameters.TessdataPath,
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
