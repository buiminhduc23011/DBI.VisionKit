using OpenCvSharp;
using DBI.VisionKit.Core;

namespace DBI.VisionKit.Core.Services;

public static class PositionAdjustmentService
{
    /// <summary>
    /// Train the fixture using the specified ROI on the source image.
    /// Updates the VisionParameters with the new pattern and master origin.
    /// </summary>
    public static void Train(Mat source, Rect roi, VisionParameters parameters)
    {
        // 1. Validate ROI
        roi = roi.Intersect(new Rect(0, 0, source.Width, source.Height));
        if (roi.Width <= 0 || roi.Height <= 0)
            throw new ArgumentException("Invalid ROI for training fixture.");

        // 2. Extract Pattern
        // We clone to ensure we own the memory (VisionParameters persists)
        var pattern = new Mat(source, roi).Clone();
        
        // Convert to grayscale for robust matching? 
        // Let's keep color if source is color, but maybe standardize?
        // Standard template matching often works on Gray. Let's stick to source format for now 
        // but ensure we handle channel mismatch during matching.
        
        parameters.FixturePattern = pattern;
        parameters.FixtureMasterOrigin = new Point(roi.X, roi.Y);
        parameters.UseFixture = true;
    }

    /// <summary>
    /// Search for the fixture in the current image and calculate the offset.
    /// Updates parameters.RuntimeOffset and returns it.
    /// </summary>
    public static Point CalculateOffset(Mat source, VisionParameters parameters)
    {
        if (!parameters.UseFixture || parameters.FixturePattern == null)
            return new Point(0, 0);

        var pattern = parameters.FixturePattern;
        
        // 1. Prepare images (ensure matching channels)
        using var sourceGray = new Mat();
        using var patternGray = new Mat();

        // Convert source to gray
        if (source.Channels() == 3 || source.Channels() == 4)
            Cv2.CvtColor(source, sourceGray, ColorConversionCodes.BGR2GRAY);
        else
            source.CopyTo(sourceGray);

        // Convert pattern to gray
        if (pattern.Channels() == 3 || pattern.Channels() == 4)
            Cv2.CvtColor(pattern, patternGray, ColorConversionCodes.BGR2GRAY);
        else
            pattern.CopyTo(patternGray);

        // 2. Define Search Region (Optimization)
        // If SearchRegion is defined, crop the source.
        Rect searchRect = parameters.FixtureSearchRegion;
        if (searchRect == new Rect(0, 0, 0, 0))
            searchRect = new Rect(0, 0, sourceGray.Width, sourceGray.Height);
        
        // Ensure search rect is valid
        searchRect = searchRect.Intersect(new Rect(0, 0, sourceGray.Width, sourceGray.Height));
        
        // The pattern must fit inside the search rect
        if (patternGray.Width > searchRect.Width || patternGray.Height > searchRect.Height)
        {
            // Fallback: search whole image or return 0 if impossible
            searchRect = new Rect(0, 0, sourceGray.Width, sourceGray.Height);
        }

        using var searchArea = new Mat(sourceGray, searchRect);

        // 3. Match Template
        using var result = new Mat();
        Cv2.MatchTemplate(searchArea, patternGray, result, TemplateMatchModes.CCoeffNormed);

        // 4. Find Best Match
        Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);

        // Check score threshold (hardcoded for now, or add to params)
        if (maxVal < 0.5) 
        {
            // Score too low -> Pattern not found.
            // Return 0 offset or throw? For now return 0 to avoid crash, but maybe log warning.
            return new Point(0, 0);
        }

        // 5. Calculate Offset
        // Current position in Source Reference
        // maxLoc is relative to searchArea.
        // True TopLeft of pattern in Source = searchRect.X + maxLoc.X, searchRect.Y + maxLoc.Y
        
        int currentX = searchRect.X + maxLoc.X;
        int currentY = searchRect.Y + maxLoc.Y;

        int deltaX = currentX - parameters.FixtureMasterOrigin.X;
        int deltaY = currentY - parameters.FixtureMasterOrigin.Y;

        var offset = new Point(deltaX, deltaY);
        parameters.RuntimeOffset = offset;
        
        return offset;
    }
}
