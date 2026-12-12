using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public enum BlobSelectionMode { Index, Largest, Smallest, Leftmost, Rightmost, Topmost, Bottommost }
public enum BlobSelectionSpace { Frame, Fixture }

public sealed record BlobPointSettings(BlobSelectionMode Mode = BlobSelectionMode.Index,int Index = 0,BlobSelectionSpace Space = BlobSelectionSpace.Frame)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(Space) || Index < 0) throw new InvalidDataException("Choose a valid blob selection mode, coordinate space and nonnegative index.");
    }
}

public sealed class BlobPointTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(new("dbi.blob.point","1",
        [new("blobs",PortType.BlobMeasurements),new("pose",PortType.Pose2D,Required:false)],
        [new("center",PortType.Point,Unit:"px"),new("centerX",PortType.Number,Unit:"px"),
         new("centerY",PortType.Number,Unit:"px"),new("fixtureX",PortType.Number,Required:false,Unit:"part-px"),
         new("fixtureY",PortType.Number,Required:false,Unit:"part-px"),new("fixtureCenter",PortType.Point,Required:false,Unit:"part-px"),
         new("area",PortType.Number),new("id",PortType.Number)]),() => new BlobPointTool());

    public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var settings = CaliperInspection.Settings<BlobPointSettings>(node);
        settings.Validate();
        var blobs = (BlobMeasurement[])inputs["blobs"]!;
        if (blobs.Length == 0) throw new InvalidDataException("No blobs are available for selection.");
        Pose2D? pose = inputs.TryGetValue("pose",out var poseValue) && poseValue is Pose2D value ? value : null;
        if (settings.Space == BlobSelectionSpace.Fixture && pose == null)
            throw new InvalidDataException("Connect a pose to select blobs in fixture coordinates.");
        static bool Valid(BlobMeasurement item) => double.IsFinite(item.CenterX) && double.IsFinite(item.CenterY) &&
            double.IsFinite(item.MeasuredArea) && item.MeasuredArea >= 0;
        if (settings.Mode != BlobSelectionMode.Index && blobs.Any(item => !Valid(item)))
            throw new InvalidDataException("Blob selection requires valid measurements for every blob.");
        var candidates = blobs.Select(item => (Blob:item,Point: settings.Space == BlobSelectionSpace.Fixture
            ? pose!.Value.ToPart(new(item.CenterX,item.CenterY)) : new Point2d(item.CenterX,item.CenterY))).ToArray();
        if (settings.Mode != BlobSelectionMode.Index && candidates.Any(item => !double.IsFinite(item.Point.X) || !double.IsFinite(item.Point.Y)))
            throw new InvalidDataException("Blob coordinates exceed the numeric range.");
        var candidate = settings.Mode switch
        {
            BlobSelectionMode.Index => settings.Index < candidates.Length ? candidates[settings.Index]
                : throw new InvalidDataException($"Blob index {settings.Index} is unavailable; {blobs.Length} blobs were found."),
            BlobSelectionMode.Largest => candidates.OrderByDescending(item => item.Blob.MeasuredArea).ThenBy(item => item.Point.X).ThenBy(item => item.Point.Y).ThenBy(item => item.Blob.Index).First(),
            BlobSelectionMode.Smallest => candidates.OrderBy(item => item.Blob.MeasuredArea).ThenBy(item => item.Point.X).ThenBy(item => item.Point.Y).ThenBy(item => item.Blob.Index).First(),
            BlobSelectionMode.Leftmost => candidates.OrderBy(item => item.Point.X).ThenBy(item => item.Point.Y).ThenBy(item => item.Blob.Index).First(),
            BlobSelectionMode.Rightmost => candidates.OrderByDescending(item => item.Point.X).ThenBy(item => item.Point.Y).ThenBy(item => item.Blob.Index).First(),
            BlobSelectionMode.Topmost => candidates.OrderBy(item => item.Point.Y).ThenBy(item => item.Point.X).ThenBy(item => item.Blob.Index).First(),
            BlobSelectionMode.Bottommost => candidates.OrderByDescending(item => item.Point.Y).ThenBy(item => item.Point.X).ThenBy(item => item.Blob.Index).First(),
            _ => throw new InvalidDataException("Unknown blob selection mode.")
        };
        var blob = candidate.Blob;
        if (!Valid(blob))
            throw new InvalidDataException("The selected blob has invalid measurements.");
        var outputs = new Dictionary<string,object?>
        {
            ["center"] = new Point2d(blob.CenterX,blob.CenterY), ["centerX"] = blob.CenterX, ["centerY"] = blob.CenterY,
            ["area"] = blob.MeasuredArea, ["id"] = blob.Id
        };
        if (pose is {} fixture)
        {
            var local = fixture.ToPart(new(blob.CenterX,blob.CenterY));
            if (!double.IsFinite(local.X) || !double.IsFinite(local.Y)) throw new InvalidDataException("Blob fixture coordinates exceed the numeric range.");
            outputs["fixtureX"] = local.X;
            outputs["fixtureY"] = local.Y;
            outputs["fixtureCenter"] = new FixturePoint(local,fixture,blob.SourceImageId);
        }
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(outputs);
    }
}
