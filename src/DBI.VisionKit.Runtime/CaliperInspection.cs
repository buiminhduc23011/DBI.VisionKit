using System.Text.Json;
using System.Text.Json.Serialization;
using DBI.VisionKit.Core;
using DBI.VisionKit.Tools.Caliper;
using DBI.VisionKit.Tools.Pattern;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public record LocatorSettings([property: JsonRequired] int ReferenceX, [property: JsonRequired] int ReferenceY,
    [property: JsonRequired] double Threshold);
public record ScanSettings(Region Roi, [property: JsonRequired] SearchDirection Direction,
    [property: JsonRequired] double Low, [property: JsonRequired] double High);
public record Limits([property: JsonRequired] double Minimum, [property: JsonRequired] double Maximum);

/// <summary>Translation-only inspection. Pose is the top-left template pixel in the input frame.</summary>
public sealed class CaliperInspection
{
    public const string TemplateAsset = "locate/template.png";
    private static readonly RecipeLink[] Connections = {
        new("image","frame","locate","frame"), new("image","frame","measure","frame"),
        new("locate","pose","measure","pose"), new("measure","distance","judge","distance")
    };
    private readonly ToolRegistry registry = new();

    public CaliperInspection()
    {
        VisionRuntime.RegisterFrameSource(registry);
        var frame = new PortDescriptor("frame", PortType.Frame);
        var pose = new PortDescriptor("pose", PortType.Pose2D);
        var distance = new PortDescriptor("distance", PortType.Distance, Unit: "px");
        registry.Register(new("dbi.locate","1",[frame],[pose]), () => new Locator());
        registry.Register(new("dbi.caliper.center","1",[frame,pose],[distance]), () => new Measure());
        registry.Register(new("dbi.tolerance.px","1",[distance],[new("verdict",PortType.Verdict)]), () => new Judge());
    }

    public Recipe Create(byte[] template, LocatorSettings locator, ScanSettings scan, Limits limits)
    {
        var recipe = new Recipe {
            Assets = { [TemplateAsset] = template.ToArray() },
            Nodes = [new("image","dbi.frame"), Node("locate","dbi.locate",locator),
                Node("measure","dbi.caliper.center",scan), Node("judge","dbi.tolerance.px",limits)],
            Links = [.. Connections]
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

    public void Validate(Recipe recipe)
    {
        if (recipe.Nodes.Any(n => n?.Id is null || n.TypeId is null) ||
            recipe.Links.Any(l => l?.FromNode is null || l.ToNode is null))
            throw new InvalidDataException("Recipe nodes/links require step IDs.");
        var errors = new GraphValidator(registry).Validate(recipe);
        if (errors.Count > 0) throw new InvalidDataException(string.Join(", ", errors.Select(e => $"{e.StepId}/{e.PortId}: {e.Message}")));
        string[] ids = ["image","locate","measure","judge"];
        string[] types = ["dbi.frame","dbi.locate","dbi.caliper.center","dbi.tolerance.px"];
        for (int i = 0; i < ids.Length; i++)
            if (!recipe.Nodes.Any(n => n.Id == ids[i] && n.TypeId == types[i]))
                throw new InvalidDataException($"{ids[i]}: expected {types[i]}");
        if (recipe.Nodes.Count != ids.Length || !Connections.ToHashSet().SetEquals(recipe.Links))
            throw new InvalidDataException("Expected image → locate → measure → judge connections.");
        var locator = Settings<LocatorSettings>(recipe.Nodes.Single(n => n.Id == "locate"));
        if (locator.ReferenceX < 0 || locator.ReferenceY < 0 || !double.IsFinite(locator.Threshold) || locator.Threshold is <= 0 or > 1)
            throw new InvalidDataException("locate: invalid reference origin or threshold (0, 1].");
        if (!recipe.Assets.TryGetValue(TemplateAsset, out var data) || data.Length == 0)
            throw new InvalidDataException($"locate: missing {TemplateAsset}");
        using var template = Cv2.ImDecode(data, ImreadModes.Color);
        if (template.Empty()) throw new InvalidDataException($"locate: unreadable {TemplateAsset}");
        using var gray = new Mat();
        Cv2.CvtColor(template, gray, ColorConversionCodes.BGR2GRAY);
        Cv2.MeanStdDev(gray, out _, out Scalar deviation);
        if (deviation.Val0 == 0) throw new InvalidDataException("locate: template needs grayscale contrast.");
        var scan = Settings<ScanSettings>(recipe.Nodes.Single(n => n.Id == "measure"));
        var roi = scan.Roi;
        if (roi is not { Space: CoordinateSpace.Part, Kind: RegionKind.Rectangle, AngleDegrees: 0, Role: RegionRole.Include } ||
            new[]{roi.X,roi.Y,roi.Width,roi.Height}.Any(x => x != Math.Truncate(x) || x < int.MinValue || x > int.MaxValue) ||
            !(roi.Width > 0 && roi.Height > 0))
            throw new InvalidDataException("measure: expected integer part-relative rectangle with positive size.");
        if (!Enum.IsDefined(scan.Direction) || !double.IsFinite(scan.Low) || !double.IsFinite(scan.High) || scan.Low < 0 || scan.High <= scan.Low)
            throw new InvalidDataException("measure: check scan direction and Canny thresholds (0 ≤ low < high).");
        var limits = Settings<Limits>(recipe.Nodes.Single(n => n.Id == "judge"));
        if (!double.IsFinite(limits.Minimum) || !double.IsFinite(limits.Maximum) || limits.Minimum < 0 || limits.Minimum > limits.Maximum)
            throw new InvalidDataException("judge: expected 0 ≤ minimum ≤ maximum in px.");
    }

    public Task<GraphRunResult> RunAsync(Recipe recipe, Frame frame, CancellationToken token = default)
    {
        Validate(recipe);
        return new VisionRuntime(registry).RunAsync(recipe, frame, token);
    }

    public static Rect FrameRoi(Region roi, Pose2D pose)
    {
        var origin = pose.ToFrame(new(roi.X, roi.Y));
        return new(checked((int)origin.X),checked((int)origin.Y),(int)roi.Width,(int)roi.Height);
    }

    private sealed class Locator : IAssetGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs,
            CancellationToken token) => throw new InvalidOperationException("locate requires the recipe template");
        public async Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs,
            GraphToolContext context, CancellationToken token)
        {
            using var template = Cv2.ImDecode(context.GetAsset(TemplateAsset), ImreadModes.Color);
            using var tool = new PatternMatchTool();
            tool.SetTemplate(template);
            var result = await tool.ExecuteAsync(((Frame)inputs["frame"]!).Pixels,
                new() { MatchThreshold = Settings<LocatorSettings>(node).Threshold }, token);
            using var overlay = result.ProcessedImage;
            if (!result.Success || result.MatchLocation is not {} box) throw new InvalidDataException(result.ErrorMessage);
            return new Dictionary<string,object?> { ["pose"] = new Pose2D(box.X,box.Y,0) };
        }
    }

    private sealed class Measure : IGraphTool
    {
        public async Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs, CancellationToken token)
        {
            var settings = Settings<ScanSettings>(node);
            var frame = (Frame)inputs["frame"]!;
            var box = FrameRoi(settings.Roi,(Pose2D)inputs["pose"]!);
            if (box.X < 0 || box.Y < 0 || (long)box.X + box.Width > frame.Width || (long)box.Y + box.Height > frame.Height)
                throw new InvalidRegionException($"Measurement ROI {box} extends outside the {frame.Width} × {frame.Height} px frame.");
            using var crop = frame.Crop(box, requireComplete: true);
            var result = await new CaliperTool { CenterLineOnly = true }.ExecuteAsync(crop.Pixels, new() {
                CannyLowThreshold = settings.Low, CannyHighThreshold = settings.High, SearchDirection = settings.Direction }, token);
            using var overlay = result.ProcessedImage;
            if (!result.Success) throw new InvalidDataException(result.ErrorMessage);
            return new Dictionary<string,object?> { ["distance"] = new Distance(result.MeasuredDistance,"px",CoordinateSpace.Frame) };
        }
    }

    private sealed class Judge : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string,object?> inputs, CancellationToken token)
        {
            var limits = Settings<Limits>(node);
            var value = ((Distance)inputs["distance"]!).Value;
            var verdict = value >= limits.Minimum && value <= limits.Maximum ? Verdict.OK : Verdict.NG;
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["verdict"] = verdict });
        }
    }
}
