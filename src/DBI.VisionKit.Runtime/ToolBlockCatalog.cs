using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Interfaces;
using DBI.VisionKit.Tools.Barcode;
using DBI.VisionKit.Tools.Blob;
using DBI.VisionKit.Tools.Ocr;

namespace DBI.VisionKit.Runtime;

public sealed record NumberInputSettings([property: System.Text.Json.Serialization.JsonRequired] double Value);
public sealed record TextInputSettings([property: System.Text.Json.Serialization.JsonRequired] string Value);
public sealed record TextCompareSettings([property: System.Text.Json.Serialization.JsonRequired] string Expected, bool IgnoreCase = false);
public sealed record PosePointSettings(double X = 0,double Y = 0)
{
    public void Validate()
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y)) throw new InvalidDataException("Point offsets must be finite.");
    }
}
public sealed record PoseInputSettings(double X = 0,double Y = 0,double AngleDegrees = 0,double Scale = 1)
{
    public Pose2D ToPose()
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(AngleDegrees) || !double.IsFinite(Scale) || Scale <= 0)
            throw new InvalidDataException("Pose requires finite coordinates and angle, and a positive finite scale.");
        return new Pose2D(X,Y,AngleDegrees) { Scale = Scale };
    }
    public Pose2D ApplyTo(Pose2D origin)
    {
        var offset = ToPose();
        _ = new PoseInputSettings(origin.X,origin.Y,origin.AngleDegrees,origin.Scale).ToPose();
        var point = origin.ToFrame(new(offset.X,offset.Y));
        return new PoseInputSettings(point.X,point.Y,origin.AngleDegrees + offset.AngleDegrees,origin.Scale * offset.Scale).ToPose();
    }
}
public sealed class ReaderSettings : VisionParameters
{
    public bool RegionInFixture { get; set; }
}

public static class ToolBlockCatalog
{
    public static ToolRegistry CreateRegistry()
    {
        var registry = new ToolRegistry();
        VisionRuntime.RegisterFrameSource(registry);
        registry.Register(new("dbi.input.number","1",[],[new("value",PortType.Number)]),() => new NumberInput());
        registry.Register(new("dbi.input.text","1",[],[new("value",PortType.Text)]),() => new TextInput());
        registry.Register(new("dbi.input.pose","1",[],[new("value",PortType.Pose2D)]),() => new PoseInput());
        registry.Register(new("dbi.pose.offset","1",[new("pose",PortType.Pose2D)],[new("pose",PortType.Pose2D)]),() => new PoseOffset());
        registry.Register(new("dbi.pose.point","1",[new("pose",PortType.Pose2D)],
            [new("point",PortType.Point,Unit:"px"),new("x",PortType.Number,Unit:"px"),new("y",PortType.Number,Unit:"px")]),() => new PosePoint());
        registry.Register(new("dbi.compare.text","1",[new("value",PortType.Text)],[new("verdict",PortType.Verdict)]),() => new TextCompare());
        registry.Register(new("dbi.fixture","1",[new("frame",PortType.Frame),new("pose",PortType.Pose2D)],
            [new("outputImage",PortType.Frame)]),() => new Fixture());
        CaliperInspection.RegisterTools(registry);
        AppearanceTool.Register(registry);
        PlanarCalibration.Register(registry);
        HistogramTool.Register(registry);
        ThresholdImageTool.Register(registry);
        SmoothImageTool.Register(registry);
        MorphologyImageTool.Register(registry);
        ColorChannelTool.Register(registry);
        ColorRangeTool.Register(registry);
        LegacyBlobGraphTool.Register(registry, () => new BlobTool());
        BlobPointTool.Register(registry);
        RegisterReader(registry, "dbi.ocr", () => new OcrTool(), false);
        RegisterReader(registry, "dbi.barcode", () => new BarcodeTool(), true);
        return registry;
    }

    private sealed class NumberInput : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,
            IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            var settings = CaliperInspection.Settings<NumberInputSettings>(node);
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["value"] = settings.Value });
        }
    }

    private sealed class TextInput : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs, CancellationToken token)
        {
            var value = CaliperInspection.Settings<TextInputSettings>(node).Value ?? throw new InvalidDataException("Text input cannot be null.");
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["value"] = value });
        }
    }

    private sealed class PoseInput : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["value"] = CaliperInspection.Settings<PoseInputSettings>(node).ToPose() });
    }

    private sealed class PoseOffset : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var origin = (Pose2D)inputs["pose"]!;
            var combined = CaliperInspection.Settings<PoseInputSettings>(node).ApplyTo(origin);
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["pose"] = combined });
        }
    }

    private sealed class PosePoint : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var settings = CaliperInspection.Settings<PosePointSettings>(node);
            settings.Validate();
            var point = ((Pose2D)inputs["pose"]!).ToFrame(new(settings.X,settings.Y));
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) throw new InvalidDataException("Transformed point exceeds the numeric range.");
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?>
                { ["point"] = point, ["x"] = point.X, ["y"] = point.Y });
        }
    }

    private sealed class TextCompare : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs, CancellationToken token)
        {
            var settings = CaliperInspection.Settings<TextCompareSettings>(node);
            var expected = settings.Expected ?? throw new InvalidDataException("Expected text cannot be null.");
            var comparison = settings.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var verdict = string.Equals((string)inputs["value"]!, expected, comparison) ? Verdict.OK : Verdict.NG;
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["verdict"] = verdict });
        }
    }

    private sealed class Fixture : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,
            IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            var image = ((Frame)inputs["frame"]!).WithFixture((Pose2D)inputs["pose"]!);
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["outputImage"] = image });
        }
    }

    private static void RegisterReader(ToolRegistry registry, string id, Func<IVisionTool> factory, bool barcode)
    {
        PortDescriptor[] outputs = barcode
            ? [new("text", PortType.Text), new("format", PortType.Text),
                new("location", PortType.Point, false), new("locationPx",PortType.Point,false,"px"),
                new("boxes", PortType.Contours, false)]
            : [new("text", PortType.Text), new("confidence", PortType.Number), new("boxes", PortType.Contours, false)];
        registry.Register(new(id, "1", [new("frame", PortType.Frame)], outputs),
            () => new Reader(factory(), barcode));
    }

    private sealed class Reader(IVisionTool tool, bool barcode) : IGraphTool, IDisposable
    {
        public async Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,
            IReadOnlyDictionary<string,object?> inputs, CancellationToken token)
        {
            var parameters = node.Parameters?.Deserialize<ReaderSettings>() ?? new ReaderSettings();
            var frame = (Frame)inputs["frame"]!;
            OpenCvSharp.Mat? crop = null;
            var roi = parameters.GetRoiRect();
            if (parameters.UseRoi && parameters.RegionInFixture)
            {
                if (roi.Width <= 0 || roi.Height <= 0 || roi.Width > 32766 || roi.Height > 32766 ||
                    (long)roi.Width * roi.Height > 16777216)
                    throw new InvalidRegionException("Reader region must be positive and no larger than 16 megapixels or 32766 pixels per side.");
                var pose = frame.FixtureToFrame;
                var corners = new[] { pose.ToFrame(new(roi.X,roi.Y)), pose.ToFrame(new(roi.X + (double)roi.Width,roi.Y)),
                    pose.ToFrame(new(roi.X,roi.Y + (double)roi.Height)), pose.ToFrame(new(roi.X + (double)roi.Width,roi.Y + (double)roi.Height)) };
                if (corners.Any(p => p.X < 0 || p.Y < 0 || p.X > frame.Width || p.Y > frame.Height))
                    throw new InvalidRegionException("Reader region extends outside the image.");
                double angle = pose.AngleDegrees * Math.PI / 180;
                double c = pose.Scale * Math.Cos(angle), s = pose.Scale * Math.Sin(angle);
                using var transform = OpenCvSharp.Mat.FromArray(new double[,] { { c,-s,corners[0].X }, { s,c,corners[0].Y } });
                crop = new OpenCvSharp.Mat();
                try
                {
                    OpenCvSharp.Cv2.WarpAffine(frame.Pixels8,crop,transform,new OpenCvSharp.Size(roi.Width,roi.Height),
                        OpenCvSharp.InterpolationFlags.Linear | OpenCvSharp.InterpolationFlags.WarpInverseMap,OpenCvSharp.BorderTypes.Replicate);
                }
                catch { crop.Dispose(); throw; }
                parameters.UseRoi = false;
            }
            using var image = crop;
            var result = await tool.ExecuteAsync(image ?? frame.Pixels8, parameters, token);
            using var overlay = result.ProcessedImage;
            if (!result.Success) throw new InvalidDataException(result.ErrorMessage ?? "Read failed.");
            var outputs = new Dictionary<string,object?>
            {
                ["text"] = (barcode ? result.BarcodeValue : result.Text) ?? throw new InvalidDataException("Missing read result.")
            };
            // A regular crop already returns coordinates in the input image. For a
            // fixture crop map all four corners back, preserving rotation and scale.
            OpenCvSharp.Point ToFrame(int x, int y)
            {
                if (image == null) return new(x,y);
                var point = frame.FixtureToFrame.ToFrame(new(roi.X + x,roi.Y + y));
                return new((int)Math.Round(point.X),(int)Math.Round(point.Y));
            }
            OpenCvSharp.Point[] Corners(OpenCvSharp.Rect box) =>
                [ToFrame(box.Left,box.Top), ToFrame(box.Right,box.Top),
                 ToFrame(box.Right,box.Bottom), ToFrame(box.Left,box.Bottom)];
            if (barcode)
            {
                outputs["format"] = result.BarcodeFormat ?? throw new InvalidDataException("Missing barcode format.");
                if (result.MatchLocation is {} bounds)
                {
                    var x = bounds.X + bounds.Width / 2;
                    var y = bounds.Y + bounds.Height / 2;
                    var location = ToFrame(x,y);
                    outputs["location"] = location;
                    outputs["locationPx"] = location;
                    // Some 1-D readers only supply the two ends of the scan line.
                    outputs["boxes"] = new[] { Corners(bounds) };
                }
            }
            else
            {
                outputs["confidence"] = result.MatchScore;
                outputs["boxes"] = result.WordBounds.Select(Corners).ToArray();
            }
            return outputs;
        }

        public void Dispose() => (tool as IDisposable)?.Dispose();
    }
}
