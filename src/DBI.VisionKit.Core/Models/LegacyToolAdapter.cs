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
            if (result.MatchPose is {} pose) result.MatchPose = pose with { X = pose.X + dx, Y = pose.Y + dy };
            if (result.MatchLocation is Rect match) result.MatchLocation = new Rect(match.X + dx, match.Y + dy, match.Width, match.Height);
            if (result.EdgePoints is not null) result.EdgePoints = result.EdgePoints.Select(p => new Point(p.X + dx, p.Y + dy)).ToList();
            if (result.SubpixelEdgePoints is not null) result.SubpixelEdgePoints = result.SubpixelEdgePoints.Select(p => new Point2d(p.X + dx, p.Y + dy)).ToArray();
            if (result.Blobs is not null) foreach (var blob in result.Blobs)
            {
                var box = blob.BoundingBox;
                blob.BoundingBox = new Rect(box.X + dx, box.Y + dy, box.Width, box.Height);
                blob.Centroid = new Point2f(blob.Centroid.X + dx,blob.Centroid.Y + dy);
                if (blob.Contour is not null) blob.Contour = blob.Contour.Select(p => new Point(p.X + dx,p.Y + dy)).ToArray();
            }
            if (result.BlobWeightedAngles != null)
                result.BlobWeightedAngles = result.BlobWeightedAngles.ToDictionary(p => new Point(p.Key.X + dx,p.Key.Y + dy),p => p.Value);
            if (result.BlobWeights != null)
                result.BlobWeights = result.BlobWeights.ToDictionary(p => new Point(p.Key.X + dx,p.Key.Y + dy),
                    p => (p.Value.Area,new Point2d(p.Value.Center.X + dx,p.Value.Center.Y + dy)));
            if (result.ExcludedBlobContours != null)
                result.ExcludedBlobContours = result.ExcludedBlobContours.Select(contour =>
                    contour.Select(p => new Point(p.X + dx,p.Y + dy)).ToArray()).ToList();
            return new(result);
        }
        catch { result.ProcessedImage?.Dispose(); throw; }
    }
}
