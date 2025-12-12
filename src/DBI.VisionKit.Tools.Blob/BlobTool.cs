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

        var result = VisionResult.Ok();
        result.Success = true;
        result.Blobs = blobs;
        result.ProcessedImage = binary.Clone();

        return result;
    }
}
