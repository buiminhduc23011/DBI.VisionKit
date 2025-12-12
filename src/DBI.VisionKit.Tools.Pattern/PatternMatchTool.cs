using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;

namespace DBI.VisionKit.Tools.Pattern;

/// <summary>
/// Pattern/Template matching tool using OpenCvSharp
/// </summary>
public class PatternMatchTool : VisionToolBase
{
    private Mat? _template;

    public override string Name => "Pattern Match";
    public override string Description => "Find template patterns in images using template matching";

    /// <summary>
    /// Set the template image to search for
    /// </summary>
    public void SetTemplate(Mat template)
    {
        _template?.Dispose();
        _template = template.Clone();
    }

    /// <summary>
    /// Set template from file path
    /// </summary>
    public void SetTemplate(string templatePath)
    {
        _template?.Dispose();
        _template = Cv2.ImRead(templatePath);
    }

    protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters)
    {
        if (_template == null || _template.Empty())
        {
            return VisionResult.Fail("Template not set. Call SetTemplate() first.");
        }

        try
        {
            // Apply ROI cropping if enabled
            using var roiImage = ApplyRoi(source, parameters);
            
            // Convert both to grayscale for matching
            using var sourceGray = ToGrayscale(roiImage);
            using var templateGray = ToGrayscale(_template);

            // Validate template size
            if (templateGray.Width > sourceGray.Width || templateGray.Height > sourceGray.Height)
            {
                return VisionResult.Fail("Template is larger than source image");
            }

            // Perform template matching
            using var matchResult = new Mat();
            Cv2.MatchTemplate(sourceGray, templateGray, matchResult, parameters.MatchMethod);

            // Find the best match location
            Cv2.MinMaxLoc(matchResult, out double minVal, out double maxVal,
                out Point minLoc, out Point maxLoc);

            // For some methods, minimum is best match
            double score;
            Point matchLoc;
            if (parameters.MatchMethod == TemplateMatchModes.SqDiff ||
                parameters.MatchMethod == TemplateMatchModes.SqDiffNormed)
            {
                score = 1.0 - minVal; // Invert for consistency
                matchLoc = minLoc;
            }
            else
            {
                score = maxVal;
                matchLoc = maxLoc;
            }

            // Check if match meets threshold
            if (score < parameters.MatchThreshold)
            {
                var failResult = VisionResult.Ok();
                failResult.Success = false;
                failResult.MatchScore = score;
                failResult.ErrorMessage = $"No match found above threshold ({score:F3} < {parameters.MatchThreshold:F3})";
                return failResult;
            }

            // Create result with match location
            var result = VisionResult.Ok();
            result.MatchLocation = new Rect(matchLoc.X, matchLoc.Y, _template.Width, _template.Height);
            result.MatchScore = score;

            // Create visualization
            using var visualization = source.Clone();
            Cv2.Rectangle(visualization, result.MatchLocation.Value, Scalar.Green, 2);
            result.ProcessedImage = visualization.Clone();

            return result;
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"Pattern matching failed: {ex.Message}");
        }
    }
}
