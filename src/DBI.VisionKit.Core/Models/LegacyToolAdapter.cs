using DBI.VisionKit.Core.Interfaces;
using OpenCvSharp;

namespace DBI.VisionKit.Core;

/// <summary>Result of adapting a legacy tool; owns the processed image returned by the tool.</summary>
public sealed class AdaptedVisionResult(VisionResult result) : IDisposable
{
    public VisionResult Result { get; } = result;
    public void Dispose() => Result.ProcessedImage?.Dispose();
}

public static class LegacyToolAdapter
{
    public static AdaptedVisionResult Run(IVisionTool tool, Frame frame, VisionParameters parameters, Rect region, bool requireComplete = false)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(parameters);
        using var crop = frame.Crop(region, requireComplete);
        var snapshot = parameters.Clone();
        snapshot.SetRoi(new Rect(0, 0, crop.Bounds.Width, crop.Bounds.Height));
        var result = tool.Execute(crop.Pixels, snapshot);
        try
        {
            var dx = crop.Bounds.X; var dy = crop.Bounds.Y;
            if (result.MatchLocation is Rect match) result.MatchLocation = new Rect(match.X + dx, match.Y + dy, match.Width, match.Height);
            if (result.EdgePoints is not null) result.EdgePoints = result.EdgePoints.Select(p => new Point(p.X + dx, p.Y + dy)).ToList();
            if (result.Blobs is not null) foreach (var blob in result.Blobs)
            {
                var box = blob.BoundingBox;
                blob.BoundingBox = new Rect(box.X + dx, box.Y + dy, box.Width, box.Height);
                blob.Centroid = new Point2f(blob.Centroid.X + dx,blob.Centroid.Y + dy);
                if (blob.Contour is not null) blob.Contour = blob.Contour.Select(p => new Point(p.X + dx,p.Y + dy)).ToArray();
            }
            return new(result);
        }
        catch { result.ProcessedImage?.Dispose(); throw; }
    }
}
