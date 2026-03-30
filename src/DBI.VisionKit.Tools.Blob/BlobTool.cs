using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;

namespace DBI.VisionKit.Tools.Blob;

/// <summary>
/// Blob detection tool using OpenCvSharp contour analysis
/// </summary>
public class BlobTool : VisionToolBase
{
    public override string Name => "Blob Detection";
    public override string Description => "Detect and analyze blobs (contours) in the image based on area filtering";

    protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters)
    {
        // Apply ROI cropping if enabled
        using var roiImage = ApplyRoi(source, parameters);
        
        // Pre-process: blur -> grayscale -> threshold
        using var binary = PreProcess(roiImage, parameters);

        // Find contours
        Cv2.FindContours(binary, out Point[][] contours, out HierarchyIndex[] hierarchy,
            RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var blobs = new List<BlobInfo>();
        int id = 0;

        foreach (var contour in contours)
        {
            // Calculate area
            double area = Cv2.ContourArea(contour);

            // Filter by area
            if (area < parameters.MinArea || area > parameters.MaxArea)
                continue;

            // Calculate properties
            var boundingBox = Cv2.BoundingRect(contour);
            double perimeter = Cv2.ArcLength(contour, true);
            var moments = Cv2.Moments(contour);

            // Calculate centroid
            Point2f centroid = moments.M00 != 0
                ? new Point2f((float)(moments.M10 / moments.M00), (float)(moments.M01 / moments.M00))
                : new Point2f(boundingBox.X + boundingBox.Width / 2f, boundingBox.Y + boundingBox.Height / 2f);

            // Calculate circularity: 4 * pi * area / perimeter^2
            double circularity = perimeter > 0
                ? (4 * Math.PI * area) / (perimeter * perimeter)
                : 0;

            // Calculate aspect ratio
            double aspectRatio = boundingBox.Height > 0
                ? (double)boundingBox.Width / boundingBox.Height
                : 0;

            blobs.Add(new BlobInfo
            {
                Id = id++,
                BoundingBox = boundingBox,
                Area = area,
                Perimeter = perimeter,
                Centroid = centroid,
                Circularity = Math.Min(1.0, circularity), // Clamp to 1.0
                AspectRatio = aspectRatio,
                Contour = contour
            });
        }

        // Sort by area (largest first)
        blobs.Sort((a, b) => b.Area.CompareTo(a.Area));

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
        
        // Draw blobs with overlays at correct absolute position
        foreach (var blob in blobs)
        {
            // Offset contour to absolute position (if blobs were detected in ROI coordinate space)
            // Note: If UseRoi is true, 'blobs' were detected on 'roiImage', so coordinates are relative to ROI.
            // We need to add roiOffset.
            
            var absoluteContour = blob.Contour.Select(p => new Point(p.X + roiOffsetX, p.Y + roiOffsetY)).ToArray();
            
            // Draw contour in green
            Cv2.DrawContours(visualization, new[] { absoluteContour }, -1, Scalar.Green, 2);
            
            // Draw bounding box in blue (offset)
            var absBox = new Rect(blob.BoundingBox.X + roiOffsetX, blob.BoundingBox.Y + roiOffsetY, 
                                  blob.BoundingBox.Width, blob.BoundingBox.Height);
            Cv2.Rectangle(visualization, absBox, Scalar.Blue, 1);
            
            // Draw centroid point in red (offset)
            Cv2.Circle(visualization, (int)blob.Centroid.X + roiOffsetX, (int)blob.Centroid.Y + roiOffsetY, 4, Scalar.Red, -1);
        }

        var result = VisionResult.Ok();
        result.Success = true;
        result.Blobs = blobs;
        result.ProcessedImage = visualization;

        return result;
    }
}
