using OpenCvSharp;

namespace DBI.VisionKit.Core;

/// <summary>
/// Represents a single Region of Interest (ROI)
/// </summary>
public class RoiRegion
{
    /// <summary>
    /// Unique identifier for the ROI
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Display name for the ROI
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// X coordinate (left)
    /// </summary>
    public int X { get; set; }

    /// <summary>
    /// Y coordinate (top)
    /// </summary>
    public int Y { get; set; }

    /// <summary>
    /// Width of the region
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Height of the region
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Color for display (hex or named color)
    /// </summary>
    public string Color { get; set; } = "#00FF00";

    /// <summary>
    /// Whether this ROI is currently selected
    /// </summary>
    public bool IsSelected { get; set; }

    /// <summary>
    /// Convert to OpenCV Rect
    /// </summary>
    public Rect ToRect() => new Rect(X, Y, Width, Height);

    /// <summary>
    /// Create from OpenCV Rect
    /// </summary>
    public static RoiRegion FromRect(Rect rect, int id = 0, string name = "")
    {
        return new RoiRegion
        {
            Id = id,
            Name = string.IsNullOrEmpty(name) ? $"ROI {id}" : name,
            X = rect.X,
            Y = rect.Y,
            Width = rect.Width,
            Height = rect.Height
        };
    }

    public override string ToString() => $"{Name}: ({X},{Y}) {Width}x{Height}";
}
