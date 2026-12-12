using OpenCvSharp;

namespace DBI.VisionKit.Core;

/// <summary>
/// Information about a detected blob/contour
/// </summary>
public class BlobInfo
{
    public static double PrincipalAngleDegrees(Moments moments) =>
        0.5 * Math.Atan2(2 * moments.Mu11,moments.Mu20 - moments.Mu02) * 180 / Math.PI;

    /// <summary>
    /// Unique ID of the blob
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Bounding rectangle
    /// </summary>
    public Rect BoundingBox { get; set; }

    /// <summary>
    /// Contour area in pixels
    /// </summary>
    public double Area { get; set; }

    /// <summary>
    /// Contour perimeter
    /// </summary>
    public double Perimeter { get; set; }

    /// <summary>
    /// Center of mass
    /// </summary>
    public Point2f Centroid { get; set; }

    /// <summary>
    /// Circularity (0.0 - 1.0, 1.0 = perfect circle)
    /// </summary>
    public double Circularity { get; set; }

    /// <summary>
    /// Aspect ratio (width / height)
    /// </summary>
    public double AspectRatio { get; set; }

    /// <summary>
    /// Original contour points
    /// </summary>
    public Point[]? Contour { get; set; }
}
