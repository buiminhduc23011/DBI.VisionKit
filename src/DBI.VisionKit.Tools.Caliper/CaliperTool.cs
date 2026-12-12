using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;

namespace DBI.VisionKit.Tools.Caliper;

/// <summary>
/// Caliper tool for measuring distances between edges
/// </summary>
public class CaliperTool : VisionToolBase
{
    private Rect _searchRegion;
    /// <summary>Measure between distinct edge crossings of the ROI center scan line.</summary>
    public bool CenterLineOnly { get; init; }

    public override string Name => "Caliper";
    public override string Description => "Measure distance between edges along a search direction";

    /// <summary>
    /// Set the region of interest for edge detection
    /// </summary>
    public void SetSearchRegion(Rect region)
    {
        _searchRegion = region;
    }

    /// <summary>
    /// Set search region from two points (line from start to end)
    /// </summary>
    public void SetSearchRegion(Point start, Point end, int width = 20)
    {
        int x = Math.Min(start.X, end.X) - width / 2;
        int y = Math.Min(start.Y, end.Y) - width / 2;
        int w = Math.Abs(end.X - start.X) + width;
        int h = Math.Abs(end.Y - start.Y) + width;
        _searchRegion = new Rect(x, y, w, h);
    }

    protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters)
    {
        try
        {
            // Apply ROI cropping from VisionParameters if enabled
            using var roiImage = ApplyRoi(source, parameters);
            
            // Use full image if no region set (VisionParameters ROI is already applied above)
            var roi = !parameters.UseRoi && _searchRegion.Width > 0 && _searchRegion.Height > 0
                ? ClampRect(_searchRegion, roiImage.Size())
                : new Rect(0, 0, roiImage.Width, roiImage.Height);

            using var roiMat = roi.Width == roiImage.Width && roi.Height == roiImage.Height 
                ? roiImage.Clone() 
                : new Mat(roiImage, roi);

            // Convert to grayscale
            using var gray = ToGrayscale(roiMat);

            // Apply Canny edge detection
            using var edges = new Mat();
            Cv2.Canny(gray, edges,
                parameters.CannyLowThreshold,
                parameters.CannyHighThreshold);

            // Find edge points along search direction
            var edgePoints = CenterLineOnly
                ? ScanCenterLine(edges, parameters.SearchDirection)
                : FindEdgePoints(edges, parameters.SearchDirection);

            if (edgePoints.Count < 2)
            {
                return VisionResult.Fail("Less than 2 edges found for measurement");
            }

            // Convert points to source image coordinates
            var absolutePoints = edgePoints.Select(p => new Point(p.X + roi.X, p.Y + roi.Y)).ToList();

            // Calculate distance between first and last edge
            double distance = CalculateDistance(edgePoints.First(), edgePoints.Last());

            var result = VisionResult.Ok();
            result.MeasuredDistance = distance;
            result.EdgePoints = absolutePoints;
            result.ProcessedImage = edges.Clone();

            return result;
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"Caliper measurement failed: {ex.Message}");
        }
    }

    private static List<Point> ScanCenterLine(Mat edges, SearchDirection direction)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        bool reverse = direction is SearchDirection.RightToLeft or SearchDirection.BottomToTop;
        int length = horizontal ? edges.Width : edges.Height;
        var points = new List<Point>();
        bool onEdge = false;
        for (int index = 0; index < length; index++)
        {
            int along = reverse ? length - 1 - index : index;
            var point = horizontal ? new Point(along, edges.Height / 2) : new Point(edges.Width / 2, along);
            bool detected = edges.At<byte>(point.Y, point.X) != 0;
            if (detected && !onEdge) points.Add(point);
            onEdge = detected;
        }
        return points;
    }

    private List<Point> FindEdgePoints(Mat edges, SearchDirection direction)
    {
        var points = new List<Point>();

        switch (direction)
        {
            case SearchDirection.LeftToRight:
                for (int x = 0; x < edges.Width; x++)
                {
                    for (int y = 0; y < edges.Height; y++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;

            case SearchDirection.RightToLeft:
                for (int x = edges.Width - 1; x >= 0; x--)
                {
                    for (int y = 0; y < edges.Height; y++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;

            case SearchDirection.TopToBottom:
                for (int y = 0; y < edges.Height; y++)
                {
                    for (int x = 0; x < edges.Width; x++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;

            case SearchDirection.BottomToTop:
                for (int y = edges.Height - 1; y >= 0; y--)
                {
                    for (int x = 0; x < edges.Width; x++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;
        }

        // Remove duplicates and keep unique edge transitions
        return FilterToEdges(points, direction);
    }

    private List<Point> FilterToEdges(List<Point> points, SearchDirection direction)
    {
        if (points.Count < 2)
            return points;

        var edges = new List<Point> { points[0] };
        int threshold = 5; // Minimum distance between edges

        for (int i = 1; i < points.Count; i++)
        {
            double dist = CalculateDistance(edges.Last(), points[i]);
            if (dist > threshold)
            {
                edges.Add(points[i]);
            }
        }

        return edges;
    }

    private double CalculateDistance(Point p1, Point p2)
    {
        return Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
    }

    private Rect ClampRect(Rect rect, Size imageSize)
    {
        int x = Math.Max(0, rect.X);
        int y = Math.Max(0, rect.Y);
        int w = Math.Min(rect.Width, imageSize.Width - x);
        int h = Math.Min(rect.Height, imageSize.Height - y);
        return new Rect(x, y, w, h);
    }
}
