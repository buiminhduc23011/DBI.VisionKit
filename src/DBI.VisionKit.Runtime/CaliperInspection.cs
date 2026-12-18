using System.Text.Json;
using System.Text.Json.Serialization;
using DBI.VisionKit.Core;
using DBI.VisionKit.Tools.Caliper;
using DBI.VisionKit.Tools.Pattern;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public record LocatorSettings([property: JsonRequired] int ReferenceX, [property: JsonRequired] int ReferenceY,
    [property: JsonRequired] double Threshold)
{
    public int AngleLimit { get; init; }
    public int AngleStep { get; init; } = 5;
    public int MinScalePercent { get; init; } = 100;
    public int MaxScalePercent { get; init; } = 100;
    public int ScaleStepPercent { get; init; } = 5;
    public bool UseSearchRegion { get; init; }
    public int SearchX { get; init; }
    public int SearchY { get; init; }
    public int SearchWidth { get; init; }
    public int SearchHeight { get; init; }
}
public record ScanSettings(Region Roi, [property: JsonRequired] SearchDirection Direction,
    [property: JsonRequired] double Low, [property: JsonRequired] double High)
{
    public EdgePolarity FirstPolarity { get; init; }
    public EdgePolarity SecondPolarity { get; init; }
    public EdgePairSelection PairSelection { get; init; }
    public double ExpectedWidth { get; init; }
    public int MinimumContrast { get; init; }
    public bool UseProjection { get; init; }
    public bool UseSubpixel { get; init; }
    public int FilterHalfSize { get; init; }
    public CaliperScoringSettings? Scoring { get; init; }
}
public record Limits([property: JsonRequired] double Minimum, [property: JsonRequired] double Maximum);
internal sealed class CaliperMeasurementException(string message,CaliperProfile? profile) : Exception(message)
{
    internal CaliperProfile? Profile { get; } = profile;
}

/// <summary>Similarity-transform inspection. The pose origin is the first pixel of the taught template.</summary>
public sealed class CaliperInspection
{
    public const string TemplateAsset = "locate/template.png";
    private static RecipeLink[] Connections(bool useTaughtPixels) => [
        new("image","frame","locate","frame"), new("image","frame","measure","frame"),
        new("locate","pose","measure","pose"), new("measure",useTaughtPixels ? "partDistance" : "distance","judge","distance")
    ];
    private readonly ToolRegistry registry = new();

    public CaliperInspection()
    {
        VisionRuntime.RegisterFrameSource(registry);
        RegisterTools(registry);
    }

    public static void RegisterTools(ToolRegistry registry)
    {
        var frame = new PortDescriptor("frame", PortType.Frame);
        var pose = new PortDescriptor("pose", PortType.Pose2D);
        var distance = new PortDescriptor("distance", PortType.Distance, Unit: "px");
        registry.Register(new("dbi.locate","1",[frame],[pose,new("score",PortType.Number)]), () => new Locator());
        registry.Register(new("dbi.caliper.center","1",[frame,pose],
            [distance, new("partDistance",PortType.Distance,Unit:"part-px"), new("edge0",PortType.Point,Unit: "px"), new("edge1",PortType.Point,Unit: "px"), new("profile",PortType.CaliperProfile)]), () => new Measure());
        registry.Register(new("dbi.caliper.edge","1",[frame,pose],
            [new("edge",PortType.Point,Unit:"px"),new("profile",PortType.CaliperProfile)]), () => new Measure(true));
        registry.Register(new("dbi.tolerance.px","1",[distance],[new("verdict",PortType.Verdict)]), () => new Judge());
        registry.Register(new("dbi.tolerance.part","1",[distance with { Unit = "part-px" }],[new("verdict",PortType.Verdict)]), () => new Judge());
        registry.Register(new("dbi.tolerance.mm","1",[distance with { Unit = "mm" }],[new("verdict",PortType.Verdict)]), () => new Judge());
        registry.Register(new("dbi.tolerance.number","1",[new("value",PortType.Number)],[new("verdict",PortType.Verdict)]), () => new Judge());
        registry.Register(new("dbi.distance.pixel","1",
            [new("point0",PortType.Point,Unit:"px"),new("point1",PortType.Point,Unit:"px")],
            [distance,new("deltaX",PortType.Number,Unit:"px"),new("deltaY",PortType.Number,Unit:"px"),
                new("start",PortType.Point,Unit:"px"),new("end",PortType.Point,Unit:"px")]),() => new PointDistance());
        registry.Register(new("dbi.distance.fixture","1",
            [new("point0",PortType.Point,Unit:"part-px"),new("point1",PortType.Point,Unit:"part-px"),new("pose",PortType.Pose2D,Required:false)],
            [new("distance",PortType.Distance,Unit:"part-px"),new("deltaX",PortType.Number,Unit:"part-px"),
             new("deltaY",PortType.Number,Unit:"part-px"),new("start",PortType.Point,Required:false,Unit:"px"),
             new("end",PortType.Point,Required:false,Unit:"px")]),() => new FixturePointDistance());
    }

    public Recipe Create(byte[] template, LocatorSettings locator, ScanSettings scan, Limits limits) =>
        Create(template,locator,scan,limits,CoordinateSpace.Frame);

    public Recipe Create(byte[] template, LocatorSettings locator, ScanSettings scan, Limits limits,CoordinateSpace limitSpace)
    {
        if (limitSpace is not (CoordinateSpace.Frame or CoordinateSpace.Part)) throw new ArgumentOutOfRangeException(nameof(limitSpace));
        bool taught = limitSpace == CoordinateSpace.Part;
        var recipe = new Recipe {
            Assets = { [TemplateAsset] = template.ToArray() },
            Nodes = [new("image","dbi.frame"), Node("locate","dbi.locate",locator),
                Node("measure","dbi.caliper.center",scan), Node("judge",taught ? "dbi.tolerance.part" : "dbi.tolerance.px",limits)],
            Links = [.. Connections(taught)]
        };
        Validate(recipe);
        return recipe;
    }

    private static RecipeNode Node<T>(string id, string type, T settings) =>
        new(id,type) { Parameters = JsonSerializer.SerializeToElement(settings) };

    public static T Settings<T>(RecipeNode node) where T : class
    {
        try { return node.Parameters?.Deserialize<T>() ?? throw new JsonException("Missing parameters"); }
        catch (JsonException ex) { throw new InvalidDataException($"{node.Id} parameters: {ex.Message}", ex); }
    }

    internal static Point2d PointValue(object? value) => value switch
    {
        Point point => new(point.X,point.Y),
        Point2d point => point,
        _ => throw new InvalidDataException("Expected a pixel point.")
    };

    public void Validate(Recipe recipe)
    {
        if (recipe.Nodes.Any(n => n?.Id is null || n.TypeId is null) ||
            recipe.Links.Any(l => l?.FromNode is null || l.ToNode is null))
            throw new InvalidDataException("Recipe nodes/links require step IDs.");
        var errors = new GraphValidator(registry).Validate(recipe);
        if (errors.Count > 0) throw new InvalidDataException(string.Join(", ", errors.Select(e => $"{e.StepId}/{e.PortId}: {e.Message}")));
        bool taught = recipe.Nodes.Any(n => n.Id == "judge" && n.TypeId == "dbi.tolerance.part");
        string[] ids = ["image","locate","measure","judge"];
        string[] types = ["dbi.frame","dbi.locate","dbi.caliper.center",taught ? "dbi.tolerance.part" : "dbi.tolerance.px"];
        for (int i = 0; i < ids.Length; i++)
            if (!recipe.Nodes.Any(n => n.Id == ids[i] && n.TypeId == types[i]))
                throw new InvalidDataException($"{ids[i]}: expected {types[i]}");
        if (recipe.Nodes.Count != ids.Length || !Connections(taught).ToHashSet().SetEquals(recipe.Links))
            throw new InvalidDataException("Expected image → locate → measure → judge connections.");
        foreach (var node in recipe.Nodes) ValidateToolSettings(recipe, node);
    }

    public static void ValidateToolSettings(Recipe recipe, RecipeNode node)
    {
        if (node.TypeId == "dbi.locate")
        {
            var assetKey = node.Id + "/template.png";
            var locator = Settings<LocatorSettings>(node);
            RotatedPatternSearch.ValidateScaleRange(locator.MinScalePercent,locator.MaxScalePercent,locator.ScaleStepPercent);
            if (locator.AngleLimit is < 0 or > 180 || locator.AngleStep is < 1 or > 180)
                throw new InvalidDataException($"{node.Id}: angle limit must be 0..180 and step 1..180 degrees.");
            if (locator.ReferenceX < 0 || locator.ReferenceY < 0 || !double.IsFinite(locator.Threshold) || locator.Threshold is <= 0 or > 1)
                throw new InvalidDataException($"{node.Id}: invalid reference origin or threshold (0, 1].");
            if (locator.UseSearchRegion && (locator.SearchX < 0 || locator.SearchY < 0 || locator.SearchWidth <= 0 || locator.SearchHeight <= 0))
                throw new InvalidDataException($"{node.Id}: search region requires nonnegative coordinates and positive dimensions.");
            if (!recipe.Assets.TryGetValue(assetKey, out var data) || data.Length == 0)
                throw new InvalidDataException($"{node.Id}: missing {assetKey}");
            using var template = Cv2.ImDecode(data, ImreadModes.Color);
            if (template.Empty()) throw new InvalidDataException($"{node.Id}: unreadable {assetKey}");
            using var gray = new Mat();
            Cv2.CvtColor(template, gray, ColorConversionCodes.BGR2GRAY);
            Cv2.MeanStdDev(gray, out _, out Scalar deviation);
            if (deviation.Val0 == 0) throw new InvalidDataException($"{node.Id}: template needs grayscale contrast.");
        }
        if (node.TypeId is "dbi.caliper.center" or "dbi.caliper.edge")
        {
            var scan = Settings<ScanSettings>(node);
            if (!Enum.IsDefined(scan.FirstPolarity) || !Enum.IsDefined(scan.SecondPolarity) || !Enum.IsDefined(scan.PairSelection) ||
                !double.IsFinite(scan.ExpectedWidth) || scan.ExpectedWidth < 0 || scan.MinimumContrast is < 0 or > 255 || scan.FilterHalfSize is < 0 or > 64)
                throw new InvalidDataException($"{node.Id}: invalid edge polarity, expected width or contrast.");
            scan.Scoring?.Validate(node.TypeId == "dbi.caliper.edge",scan.ExpectedWidth);
            var roi = scan.Roi;
            if (roi is not { Space: CoordinateSpace.Part, Kind: RegionKind.Rectangle, AngleDegrees: 0, Role: RegionRole.Include } ||
                new[]{roi.X,roi.Y,roi.Width,roi.Height}.Any(x => x != Math.Truncate(x) || x < int.MinValue || x > int.MaxValue) ||
                !(roi.Width > 0 && roi.Height > 0))
                throw new InvalidDataException($"{node.Id}: expected integer part-relative rectangle with positive size.");
            if (!Enum.IsDefined(scan.Direction) || !double.IsFinite(scan.Low) || !double.IsFinite(scan.High) || scan.Low < 0 || scan.High <= scan.Low)
                throw new InvalidDataException($"{node.Id}: check scan direction and Canny thresholds (0 ≤ low < high).");
        }
        if (node.TypeId == "dbi.input.number") _ = Settings<NumberInputSettings>(node);
        if (node.TypeId is "dbi.input.pose" or "dbi.pose.offset") _ = Settings<PoseInputSettings>(node).ToPose();
        if (node.TypeId == "dbi.pose.point") Settings<PosePointSettings>(node).Validate();
        if (node.TypeId == "dbi.image.smooth") Settings<SmoothImageSettings>(node).Validate();
        if (node.TypeId == "dbi.image.morphology") Settings<MorphologyImageSettings>(node).Validate();
        if (node.TypeId == "dbi.image.channel") Settings<ColorChannelSettings>(node).Validate();
        if (node.TypeId == "dbi.image.colorrange") Settings<ColorRangeSettings>(node).Validate();
        if (node.TypeId == "dbi.blob.point") Settings<BlobPointSettings>(node).Validate();
        if (node.TypeId == "dbi.image.threshold" && Settings<ThresholdImageSettings>(node).Threshold is < 0 or > 65535)
            throw new InvalidDataException($"{node.Id}: threshold must be between 0 and 65535.");
        if (node.TypeId == "dbi.input.text" && Settings<TextInputSettings>(node).Value == null)
            throw new InvalidDataException($"{node.Id}: text cannot be null.");
        if (node.TypeId == "dbi.compare.text" && Settings<TextCompareSettings>(node).Expected == null)
            throw new InvalidDataException($"{node.Id}: expected text cannot be null.");
        if (node.TypeId is "dbi.tolerance.px" or "dbi.tolerance.mm" or "dbi.tolerance.part" or "dbi.tolerance.number")
        {
            var limits = Settings<Limits>(node);
            if (node.TypeId == "dbi.tolerance.number" && (!double.IsFinite(limits.Minimum) || !double.IsFinite(limits.Maximum) || limits.Minimum > limits.Maximum))
                throw new InvalidDataException($"{node.Id}: expected finite minimum <= maximum.");
            if (node.TypeId != "dbi.tolerance.number" && (!double.IsFinite(limits.Minimum) || !double.IsFinite(limits.Maximum) || limits.Minimum < 0 || limits.Minimum > limits.Maximum))
                throw new InvalidDataException($"{node.Id}: expected 0 ≤ minimum ≤ maximum.");
        }
    }

    public Task<GraphRunResult> RunAsync(Recipe recipe, Frame frame, CancellationToken token = default)
    {
        Validate(recipe);
        return new VisionRuntime(registry).RunAsync(recipe, frame, token);
    }

    public static Rect FrameRoi(Region roi, Pose2D pose)
    {
        var corners = new[] { pose.ToFrame(new(roi.X,roi.Y)),pose.ToFrame(new(roi.X+roi.Width-1,roi.Y)),
            pose.ToFrame(new(roi.X,roi.Y+roi.Height-1)),pose.ToFrame(new(roi.X+roi.Width-1,roi.Y+roi.Height-1)) };
        int left = checked((int)Math.Floor(corners.Min(p => p.X)+1e-9));
        int top = checked((int)Math.Floor(corners.Min(p => p.Y)+1e-9));
        int right = checked((int)Math.Ceiling(corners.Max(p => p.X)-1e-9));
        int bottom = checked((int)Math.Ceiling(corners.Max(p => p.Y)-1e-9));
        return new(left,top,checked(right-left+1),checked(bottom-top+1));
    }

    private sealed class Locator : IAssetGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs,
            CancellationToken token) => throw new InvalidOperationException("locate requires the recipe template");
        public async Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs,
            GraphToolContext context, CancellationToken token)
        {
            var settings = Settings<LocatorSettings>(node);
            var match = await MatchPatternAsync((Frame)inputs["frame"]!,context.GetAsset(node.Id + "/template.png"),settings,token);
            if (match.Score < settings.Threshold)
                throw new InvalidDataException($"No match found above threshold ({match.Score:F3} < {settings.Threshold:F3})");
            return new Dictionary<string,object?> { ["pose"] = match.Pose, ["score"] = match.Score };
        }
    }

    public static async Task<(Pose2D Pose,double Score)> MatchPatternAsync(Frame frame,byte[] templateBytes,
        LocatorSettings settings,CancellationToken token)
    {
        using var template = Cv2.ImDecode(templateBytes, ImreadModes.Grayscale);
        using var gray = new Mat();
        if (frame.Pixels8.Channels() == 1) frame.Pixels8.CopyTo(gray);
        else Cv2.CvtColor(frame.Pixels8,gray,ColorConversionCodes.BGR2GRAY);
        var bounds = settings.UseSearchRegion ? new Rect(settings.SearchX,settings.SearchY,settings.SearchWidth,settings.SearchHeight)
            : new Rect(0,0,gray.Width,gray.Height);
        if (bounds.X < 0 || bounds.Y < 0 || bounds.Width <= 0 || bounds.Height <= 0 ||
            (long)bounds.X + bounds.Width > gray.Width || (long)bounds.Y + bounds.Height > gray.Height)
            throw new InvalidRegionException("Locator search region must be inside the image.");
        using var search = new Mat(gray,bounds);
        var match = await Task.Run(() => RotatedPatternSearch.Find(search,template,settings.AngleLimit,settings.AngleStep,
            settings.MinScalePercent,settings.MaxScalePercent,settings.ScaleStepPercent,token),token);
        return (match.Pose with { X = match.Pose.X + bounds.X, Y = match.Pose.Y + bounds.Y },match.Score);
    }

    private sealed class Measure(bool single = false) : IGraphTool
    {
        public async Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs, CancellationToken token)
        {
            var settings = Settings<ScanSettings>(node);
            var frame = (Frame)inputs["frame"]!;
            var roi = settings.Roi;
            var pose = (Pose2D)inputs["pose"]!;
            var origin = pose.ToFrame(new(roi.X,roi.Y));
            var bounds = FrameRoi(roi,pose);
            if (bounds.X < 0 || bounds.Y < 0 || (long)bounds.X+bounds.Width > frame.Width || (long)bounds.Y+bounds.Height > frame.Height)
                throw new InvalidRegionException($"Measurement ROI extends outside the {frame.Width} x {frame.Height} px frame.");
            double radians = pose.AngleDegrees*Math.PI/180;
            double c = pose.Scale*Math.Cos(radians), s = pose.Scale*Math.Sin(radians);
            using var transform = Mat.FromArray(new double[,] { {c,-s,origin.X},{s,c,origin.Y} });
            using var scan = new Mat();
            Cv2.WarpAffine(frame.Pixels8,scan,transform,new Size((int)roi.Width,(int)roi.Height),
                InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap,BorderTypes.Replicate);
            var result = await new CaliperTool { CenterLineOnly = true, SingleEdgeOnly = single, UseProjection = settings.UseProjection, UseSubpixel = settings.UseSubpixel, FilterHalfSize = settings.FilterHalfSize, Scoring = settings.Scoring }.ExecuteAsync(scan, new() {
                CannyLowThreshold = settings.Low, CannyHighThreshold = settings.High, SearchDirection = settings.Direction,
                FirstPolarity = settings.FirstPolarity, SecondPolarity = settings.SecondPolarity,
                PairSelection = settings.PairSelection, ExpectedWidth = settings.ExpectedWidth, MinimumContrast = settings.MinimumContrast }, token);
            using var overlay = result.ProcessedImage;
            if (!result.Success) throw new CaliperMeasurementException(result.ErrorMessage ?? "Caliper measurement failed.",result.CaliperProfile);
            var edges = result.EdgePoints!;
            object ToFrame(Point edge)
            {
                var p = pose.ToFrame(new(roi.X+edge.X,roi.Y+edge.Y));
                double x = Math.Round(p.X), y = Math.Round(p.Y);
                return Math.Abs(p.X-x) < 1e-9 && Math.Abs(p.Y-y) < 1e-9
                    ? (object)new Point((int)x,(int)y) : p;
            }
            Point2d ToFramePrecise(Point2d edge) => pose.ToFrame(new(roi.X+edge.X,roi.Y+edge.Y));
            var subpixel = result.SubpixelEdgePoints;
            if (single)
                return new Dictionary<string,object?> {
                    ["edge"] = subpixel == null ? ToFrame(edges[0]) : ToFramePrecise(subpixel[0]),
                    ["profile"] = result.CaliperProfile ?? throw new InvalidDataException("Missing scan profile.")
                };
            return new Dictionary<string,object?> {
                ["distance"] = new Distance(result.MeasuredDistance*pose.Scale,"px",CoordinateSpace.Frame),
                ["partDistance"] = new Distance(result.MeasuredDistance,"part-px",CoordinateSpace.Part),
                ["edge0"] = subpixel == null ? (object)ToFrame(edges[0]) : ToFramePrecise(subpixel[0]),
                ["edge1"] = subpixel == null ? (object)ToFrame(edges[^1]) : ToFramePrecise(subpixel[^1]),
                ["profile"] = result.CaliperProfile ?? throw new InvalidDataException("Missing scan profile.")
            };
        }
    }

    private sealed class FixturePointDistance : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var firstPoint = (FixturePoint)inputs["point0"]!;
            var secondPoint = (FixturePoint)inputs["point1"]!;
            if (firstPoint.ImageId is null || secondPoint.ImageId is null)
                throw new InvalidDataException("Both fixture points need a known source image.");
            if (firstPoint.ImageId != secondPoint.ImageId)
                throw new InvalidDataException("The fixture points come from different source images.");
            if (!SameFixture(firstPoint.FixtureToFrame,secondPoint.FixtureToFrame))
                throw new InvalidDataException("The points use different fixture transforms.");
            var first = firstPoint.Position;
            var second = secondPoint.Position;
            double dx = second.X-first.X, dy = second.Y-first.Y;
            var outputs = new Dictionary<string,object?>
            {
                ["distance"] = new Distance(Math.Sqrt(dx*dx + dy*dy),"part-px",CoordinateSpace.Part),
                ["deltaX"] = dx, ["deltaY"] = dy
            };
            if (inputs.TryGetValue("pose",out var value) && value is Pose2D pose)
            {
                if (!SameFixture(firstPoint.FixtureToFrame,pose))
                    throw new InvalidDataException("The display pose does not match the points' fixture transform.");
                outputs["start"] = pose.ToFrame(first);
                outputs["end"] = pose.ToFrame(second);
            }
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(outputs);
        }

        private static bool SameFixture(Pose2D first,Pose2D second)
        {
            double a = first.AngleDegrees * Math.PI / 180, b = second.AngleDegrees * Math.PI / 180;
            return Math.Abs(first.X-second.X) <= 1e-7 && Math.Abs(first.Y-second.Y) <= 1e-7 &&
                Math.Abs(first.Scale-second.Scale) <= 1e-9 * Math.Max(first.Scale,second.Scale) &&
                Math.Abs(Math.Cos(a)-Math.Cos(b)) <= 1e-9 && Math.Abs(Math.Sin(a)-Math.Sin(b)) <= 1e-9;
        }
    }

    private sealed class PointDistance : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var start = PointValue(inputs["point0"]);
            var end = PointValue(inputs["point1"]);
            double dx = end.X - start.X, dy = end.Y - start.Y;
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?>
            {
                ["distance"] = new Distance(Math.Sqrt(dx*dx + dy*dy),"px",CoordinateSpace.Frame),
                ["deltaX"] = dx, ["deltaY"] = dy, ["start"] = start, ["end"] = end
            });
        }
    }

    private sealed class Judge : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs, CancellationToken token)
        {
            var limits = Settings<Limits>(node);
            var value = node.TypeId == "dbi.tolerance.number" ? Convert.ToDouble(inputs["value"]) : ((Distance)inputs["distance"]!).Value;
            var verdict = value >= limits.Minimum && value <= limits.Maximum ? Verdict.OK : Verdict.NG;
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["verdict"] = verdict });
        }
    }
}
