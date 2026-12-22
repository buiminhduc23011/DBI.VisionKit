using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;

namespace DBI.VisionKit.Tools.Pattern;

/// <summary>
/// Pattern/Template matching tool using OpenCvSharp
/// </summary>
public class PatternMatchTool : VisionToolBase, IDisposable
{
    private Mat? _template;

    public void Dispose() => _template?.Dispose();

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
        using var fileTemplate = string.IsNullOrWhiteSpace(parameters.TemplatePath)
            ? null : Cv2.ImRead(parameters.TemplatePath);
        var template = fileTemplate ?? _template;
        if (template == null || template.Empty())
        {
            return VisionResult.Fail("Select a readable template image or call SetTemplate() first.");
        }

        try
        {
            // Apply ROI cropping if enabled
            using var roiImage = ApplyRoi(source, parameters, out var bounds);
            
            // Convert both to grayscale for matching
            using var sourceGray = ToGrayscale(roiImage);
            using var templateGray = ToGrayscale(template);

            if (parameters.MatchMethod is TemplateMatchModes.CCoeffNormed)
            {
                Cv2.MeanStdDev(templateGray, out _, out Scalar deviation);
                if (deviation.Val0 == 0) return VisionResult.Fail("Template has no grayscale contrast");
            }

            if (parameters.AngleLimit != 0 || parameters.MinScalePercent != 100 || parameters.MaxScalePercent != 100)
            {
                if (parameters.MatchMethod != TemplateMatchModes.CCoeffNormed)
                    return VisionResult.Fail("Rotation and scale search require normalized correlation coefficient matching.");
                var match = RotatedPatternSearch.Find(sourceGray,templateGray,parameters.AngleLimit,parameters.AngleStep,
                    parameters.MinScalePercent,parameters.MaxScalePercent,parameters.ScaleStepPercent,CancellationToken.None);
                if (match.Score < parameters.MatchThreshold)
                    return VisionResult.Fail($"No match above threshold ({match.Score:F3} < {parameters.MatchThreshold:F3})");
                Point Corner(int x,int y)
                {
                    var point = match.Pose.ToFrame(new(x,y));
                    return new((int)Math.Round(point.X),(int)Math.Round(point.Y));
                }
                Point[] corners = [Corner(0,0), Corner(template.Width-1,0),
                    Corner(template.Width-1,template.Height-1),Corner(0,template.Height-1)];
                var rotated = VisionResult.Ok();
                rotated.MatchLocation = Cv2.BoundingRect(corners);
                rotated.MatchPose = match.Pose;
                rotated.MatchScore = match.Score;
                using var drawn = source.Clone();
                rotated.MatchCorners = corners.Select(p => new Point(p.X+bounds.X,p.Y+bounds.Y)).ToArray();
                Cv2.Polylines(drawn,[rotated.MatchCorners],true,Scalar.Green,2);
                rotated.ProcessedImage = drawn.Clone();
                return rotated;
            }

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
            result.MatchLocation = new Rect(matchLoc.X, matchLoc.Y, template.Width, template.Height);
            result.MatchScore = score;
            result.MatchPose = new(matchLoc.X,matchLoc.Y,0);

            // Create visualization
            using var visualization = source.Clone();
            var frameMatch = new Rect(bounds.X + matchLoc.X, bounds.Y + matchLoc.Y, template.Width, template.Height);
            Cv2.Rectangle(visualization, frameMatch, Scalar.Green, 2);
            result.ProcessedImage = visualization.Clone();

            return result;
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"Pattern matching failed: {ex.Message}");
        }
    }
}
