using OpenCvSharp;

namespace DBI.VisionKit.Core;

/// <summary>
/// Result of a vision tool execution
/// </summary>
public class VisionResult
{
    /// <summary>
    /// Whether the execution was successful
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// Error message if execution failed
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Execution time in milliseconds
    /// </summary>
    public double ExecutionTimeMs { get; set; }

    /// <summary>
    /// Processed image for display (optional)
    /// </summary>
    public Mat? ProcessedImage { get; set; }

    #region Tool-Specific Results

    /// <summary>
    /// OCR: Extracted text
    /// </summary>
    public string? Text { get; set; }

    /// <summary>Recognized words in input image coordinates, including the region offset.</summary>
    public Rect[] WordBounds { get; set; } = [];

    /// <summary>
    /// Barcode: Decoded barcode value
    /// </summary>
    public string? BarcodeValue { get; set; }

    /// <summary>
    /// Barcode: Barcode format
    /// </summary>
    public string? BarcodeFormat { get; set; }

    /// <summary>
    /// Pattern Match: Match location
    /// </summary>
    public Rect? MatchLocation { get; set; }
    public Pose2D? MatchPose { get; set; }
    /// <summary>Full-frame corners for a rotated or scaled pattern match.</summary>
    public Point[] MatchCorners { get; set; } = [];

    /// <summary>
    /// Pattern Match: Match score (0.0 - 1.0)
    /// </summary>
    public double MatchScore { get; set; }

    /// <summary>
    /// Blob: List of detected blobs
    /// </summary>
    public List<BlobInfo>? Blobs { get; set; }
    public Dictionary<Point,(double Area,Point2d Center)>? BlobWeights { get; set; }
    public Dictionary<Point,double>? BlobWeightedAngles { get; set; }
    public double? BlobThreshold { get; set; }

    public List<Point[]>? ExcludedBlobContours { get; set; }

    /// <summary>
    /// Caliper: Measured distance in pixels
    /// </summary>
    public double MeasuredDistance { get; set; }

    /// <summary>
    /// Caliper: Edge points detected
    /// </summary>
    public List<Point>? EdgePoints { get; set; }
    public Point2d[]? SubpixelEdgePoints { get; set; }
    public CaliperProfile? CaliperProfile { get; set; }

    #endregion

    /// <summary>
    /// Create a success result
    /// </summary>
    public static VisionResult Ok(double executionTimeMs = 0)
    {
        return new VisionResult
        {
            Success = true,
            ExecutionTimeMs = executionTimeMs
        };
    }

    /// <summary>
    /// Create a failure result
    /// </summary>
    public static VisionResult Fail(string message)
    {
        return new VisionResult
        {
            Success = false,
            ErrorMessage = message
        };
    }
}
