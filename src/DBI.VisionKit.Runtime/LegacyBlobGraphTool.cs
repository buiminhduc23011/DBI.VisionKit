using System.Text.Json;
using OpenCvSharp;
using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Interfaces;

namespace DBI.VisionKit.Runtime;

public sealed record BlobImage(Rect Bounds,byte[] Pixels);

public enum BlobConnectivityLabel { Blob, Hole }

public sealed record BlobMeasurement(int Index, int Id, int Area, double CenterX, double CenterY, double Perimeter)
{
    public BlobConnectivityLabel ConnectivityLabel { get; init; }
    public double PrincipalAngle { get; init; }
    public double MeasuredArea { get; init; } = Area;
    public bool Included { get; init; } = true;
    public Point[] Contour { get; init; } = [];
    public Guid? SourceImageId { get; init; }
}

/// <summary>Adapts the legacy blob implementation to graph ports. Frame input is borrowed.</summary>
public sealed class LegacyBlobGraphTool(Func<IVisionTool> factory) : IGraphTool
{
    public static void Register(ToolRegistry registry, Func<IVisionTool> factory) =>
        registry.Register(new ToolDescriptor("dbi.blob", "1", new[] { new PortDescriptor("frame", PortType.Frame) }, new[] { new PortDescriptor("count", PortType.Number), new PortDescriptor("taughtArea",PortType.Number,Required:false), new PortDescriptor("verdict",PortType.Verdict,Required:false), new PortDescriptor("threshold",PortType.Number,Required:false), new PortDescriptor("contours", PortType.Contours), new PortDescriptor("measurements", PortType.BlobMeasurements, Required:false), new PortDescriptor("excluded", PortType.BlobMeasurements, Required:false), new PortDescriptor("holes", PortType.BlobMeasurements, Required:false), new PortDescriptor("blobImage",PortType.BlobImage,Required:false), new PortDescriptor("blobImageUnfiltered",PortType.BlobImage,Required:false) }), () => new LegacyBlobGraphTool(factory));

    public async Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
    {
        var frame = (Frame)inputs["frame"]!;
        var parameters = node.Parameters is { } json ? json.Deserialize<VisionParameters>() ?? throw new InvalidDataException("Invalid Blob parameters") : new VisionParameters();
        if (node.Parameters is { } options && options.TryGetProperty("ObjectSample", out var sampleJson))
        {
            if (options.TryGetProperty("AreaRule", out _) || options.TryGetProperty("Teaching", out _))
                throw new InvalidDataException("Use a separate Count objects step for a sample and for Auto Tune.");
            var sample = sampleJson.Deserialize<ObjectSample>() ?? throw new InvalidDataException("Missing object sample.");
            return sample.Count(frame, parameters, cancellationToken);
        }
        var tool = factory();
        var result = await tool.ExecuteAsync(parameters.BlobUnitWeightLevel > 0 || parameters.UseSoftBlobThreshold || parameters.UseDynamicBlobThreshold || parameters.UseRelativeBlobThreshold ? frame.Pixels : frame.Pixels8, parameters, cancellationToken);
        try
        {
            if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? "Blob tool failed");
            var blobs = result.Blobs ?? throw new InvalidDataException("Blob result missing contours");
            var roi = parameters.UseRoi ? parameters.GetRoiRect() : default;
            var offset = new Point(Math.Max(0,roi.X),Math.Max(0,roi.Y));
            var contours = blobs.Select(blob => blob.Contour?.Select(point => point + offset).ToArray()
                ?? Array.Empty<Point>()).ToArray();
            var outputs = new Dictionary<string, object?> { ["count"] = blobs.Count, ["contours"] = contours };
            if (result.BlobThreshold is double threshold) outputs["threshold"] = threshold;
            if (result.ProcessedImage is {} binary && binary.Type() == MatType.CV_8UC1)
            {
                using var labels = new Mat();
                using var stats = new Mat();
                using var centers = new Mat();
                int components = Cv2.ConnectedComponentsWithStats(binary,labels,stats,centers,PixelConnectivity.Connectivity8);
                var accepted = new byte[components];
                BlobMeasurement Measure(int index,int id,Point localPoint,Point[] contour,double perimeter,bool included)
                {
                    int label = labels.At<int>(localPoint.Y,localPoint.X);
                    int pixels = stats.At<int>(label,(int)ConnectedComponentsTypes.Area);
                    (double Area,Point2d Center) measurement = (pixels,new(centers.At<double>(label,0),centers.At<double>(label,1)));
                    if (result.BlobWeights?.TryGetValue(localPoint,out var weight) == true) measurement = weight;
                    double angle;
                    if (result.BlobWeightedAngles?.TryGetValue(localPoint,out angle) != true)
                    {
                        var box = ComponentBounds(stats,label);
                        using var view = new Mat(labels,box);
                        using var mask = view.InRange(Scalar.All(label),Scalar.All(label));
                        angle = BlobInfo.PrincipalAngleDegrees(Cv2.Moments(mask,true));
                    }
                    return new(index,id,pixels,measurement.Center.X + offset.X,measurement.Center.Y + offset.Y,perimeter)
                        { PrincipalAngle = angle, MeasuredArea = measurement.Area, Included = included, Contour = contour, SourceImageId = frame.ImageId };
                }
                var measurements = new List<BlobMeasurement>();
                for (int i = 0; i < blobs.Count; i++)
                {
                    var blob = blobs[i];
                    if (blob.Contour is not { Length: > 0 } contour) continue;
                    accepted[labels.At<int>(contour[0].Y,contour[0].X)] = 255;
                    measurements.Add(Measure(i,blob.Id,contour[0],contours[i],blob.Perimeter,true));
                }
                outputs["measurements"] = measurements.ToArray();
                var bounds = new Rect(offset.X,offset.Y,binary.Width,binary.Height);
                var filtered = new byte[checked(binary.Width * binary.Height)];
                var unfiltered = new byte[filtered.Length];
                var labelRow = new int[binary.Width];
                for (int y = 0; y < binary.Height; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    System.Runtime.InteropServices.Marshal.Copy(labels.Ptr(y),labelRow,0,labelRow.Length);
                    int start = y * binary.Width;
                    for (int x = 0; x < labelRow.Length; x++)
                    {
                        filtered[start + x] = accepted[labelRow[x]];
                        unfiltered[start + x] = labelRow[x] == 0 ? (byte)0 : (byte)255;
                    }
                }
                outputs["blobImage"] = new BlobImage(bounds,filtered);
                outputs["blobImageUnfiltered"] = new BlobImage(bounds,unfiltered);
                int firstId = blobs.Count == 0 ? 0 : blobs.Max(b => b.Id) + 1;
                if (result.ExcludedBlobContours is {} excluded)
                {
                    outputs["excluded"] = excluded.Select((contour,i) => Measure(blobs.Count + i,firstId + i,contour[0],
                        contour.Select(point => point + offset).ToArray(),Cv2.ArcLength(contour,true),false)).ToArray();
                }
                int excludedCount = result.ExcludedBlobContours?.Count ?? 0;
                outputs["holes"] = MeasureHoles(binary,offset,firstId + excludedCount,blobs.Count + excludedCount,frame.ImageId,cancellationToken);
            }
            if (node.Parameters is {} data && data.TryGetProperty("AreaRule",out var ruleJson))
            {
                var rule = ruleJson.Deserialize<BlobAreaRule>() ?? throw new InvalidDataException("Invalid area rule.");
                var sample = BlobAreaRule.Measure(frame,parameters,outputs);
                outputs["taughtArea"] = sample.Area;
                outputs["verdict"] = frame.Width == rule.Width && frame.Height == rule.Height &&
                    rule.SettingsHash == BlobAreaRule.Fingerprint(parameters)
                    ? rule.Decide(sample) : Verdict.Undetermined;
            }
            return outputs;
        }
        finally { result.ProcessedImage?.Dispose(); }
    }

    private static Rect ComponentBounds(Mat stats,int label) => new(
        stats.At<int>(label,(int)ConnectedComponentsTypes.Left),stats.At<int>(label,(int)ConnectedComponentsTypes.Top),
        stats.At<int>(label,(int)ConnectedComponentsTypes.Width),stats.At<int>(label,(int)ConnectedComponentsTypes.Height));

    internal static BlobMeasurement[] MeasureHoles(Mat binary,Point offset,int firstId,int firstIndex,Guid imageId,CancellationToken token)
    {
        using var background = new Mat();
        Cv2.InRange(binary,Scalar.All(0),Scalar.All(0),background);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        // Four-connected background is the complement of eight-connected foreground.
        int components = Cv2.ConnectedComponentsWithStats(background,labels,stats,centers,PixelConnectivity.Connectivity4);
        var holes = new List<BlobMeasurement>();
        for (int label = 1; label < components; label++)
        {
            token.ThrowIfCancellationRequested();
            var bounds = ComponentBounds(stats,label);
            if (bounds.Left == 0 || bounds.Top == 0 || bounds.Right == binary.Width || bounds.Bottom == binary.Height) continue;
            using var component = new Mat(labels,bounds);
            using var mask = new Mat();
            Cv2.InRange(component,Scalar.All(label),Scalar.All(label),mask);
            Cv2.FindContours(mask,out Point[][] contours,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple,
                new Point(bounds.X + offset.X,bounds.Y + offset.Y));
            var outline = contours.Single();
            holes.Add(new(firstIndex + holes.Count,firstId + holes.Count,stats.At<int>(label,(int)ConnectedComponentsTypes.Area),
                centers.At<double>(label,0) + offset.X,centers.At<double>(label,1) + offset.Y,Cv2.ArcLength(outline,true))
                { PrincipalAngle = BlobInfo.PrincipalAngleDegrees(Cv2.Moments(mask,true)), ConnectivityLabel = BlobConnectivityLabel.Hole, Included = false, Contour = outline, SourceImageId = imageId });
        }
        return holes.ToArray();
    }
}
