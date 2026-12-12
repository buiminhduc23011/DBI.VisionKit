using System.Diagnostics;
using System.Text.Json;
using DBI.VisionKit.Core;

namespace DBI.VisionKit.Runtime;

public enum GraphRunStatus { Completed, Faulted, Cancelled }
public enum NodeRunStatus { Completed, Skipped, Faulted, Cancelled }
public sealed record NodeRunResult(NodeRunStatus Status, IReadOnlyDictionary<string, object?> Outputs, string? Diagnostic = null)
{
    public TimeSpan? Duration { get; init; }
    public CaliperProfile? DiagnosticProfile { get; init; }
}
public sealed class GraphRunResult : IDisposable
{
    private HashSet<Frame>? _outputFrames;
    internal GraphRunResult(GraphRunStatus status, IReadOnlyDictionary<string, NodeRunResult> nodes, Recipe recipe, Frame? frame,HashSet<Frame> outputFrames)
    {
        Status = status; Nodes = nodes; RecipeId = recipe.RecipeId; RecipeRevision = recipe.Revision;
        FrameId = frame?.FrameId; if (frame != null) outputFrames.Add(frame); _outputFrames = outputFrames; RunId = Guid.NewGuid().ToString();
        var outputs = new Dictionary<string,object?>(StringComparer.Ordinal);
        foreach (var output in recipe.Outputs)
            if (nodes[output.FromNode].Outputs.TryGetValue(output.FromPort,out var value))
                outputs.Add(output.Name,value);
        Outputs = outputs;
    }
    public GraphRunStatus Status { get; }
    public IReadOnlyDictionary<string, NodeRunResult> Nodes { get; }
    public IReadOnlyDictionary<string,object?> Outputs { get; }
    public string RunId { get; }
    public string RecipeId { get; }
    public int RecipeRevision { get; }
    public string? FrameId { get; }
    public void Dispose()
    {
        var outputs = Interlocked.Exchange(ref _outputFrames,null);
        if (outputs != null) foreach (var output in outputs) output.Dispose();
    }
}

public sealed class VisionRuntime(ToolRegistry registry)
{
    public static void RegisterControlTools(ToolRegistry registry)
    {
        var boolean = PortType.Boolean;
        registry.Register(new ToolDescriptor("dbi.if", "1", new[] { new PortDescriptor("condition", boolean) }, new[] { new PortDescriptor("true", boolean, false), new PortDescriptor("false", boolean, false) }), () => new IfTool());
        RegisterMerge(registry, "dbi.merge", boolean);
    }

    public static void RegisterMerge(ToolRegistry registry, string typeId, PortType type, string? unit = null)
    {
        registry.Register(new ToolDescriptor(typeId, "1", new[] { new PortDescriptor("true", type, false, unit), new PortDescriptor("false", type, false, unit) }, new[] { new PortDescriptor("out", type, true, unit) }), () => new MergeTool());
        registry.MergeTypes.Add(typeId);
    }
    public static void RegisterFrameSource(ToolRegistry registry) =>
        registry.Register(new ToolDescriptor("dbi.frame", "1", [], [new("frame", PortType.Frame), new("fixturePose",PortType.Pose2D)]), () => throw new InvalidOperationException("Frame is required"));

    public Task<GraphRunResult> RunAsync(Recipe recipe, CancellationToken cancellationToken = default) => RunCoreAsync(recipe, null, cancellationToken);

    public Task<GraphRunResult> RunAsync(Recipe recipe, Frame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return RunCoreAsync(recipe, frame.WithPixels(frame.Pixels), cancellationToken);
    }

    public Task<GraphRunResult> RunWithNumberInputsAsync(Recipe recipe,IReadOnlyDictionary<string,double> inputs,
        Frame? frame = null,CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return RunCoreAsync(recipe,frame == null ? null : frame.WithPixels(frame.Pixels),cancellationToken,inputs);
    }

    public Task<GraphRunResult> RunWithInputsAsync(Recipe recipe,IReadOnlyDictionary<string,double> numbers,
        IReadOnlyDictionary<string,string> text,Frame? frame = null,CancellationToken cancellationToken = default,IReadOnlyDictionary<string,Pose2D>? poses = null)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        ArgumentNullException.ThrowIfNull(text);
        return RunCoreAsync(recipe,frame == null ? null : frame.WithPixels(frame.Pixels),cancellationToken,numbers,text,poses);
    }

    private async Task<GraphRunResult> RunCoreAsync(Recipe recipe, Frame? ownedFrame, CancellationToken cancellationToken,
        IReadOnlyDictionary<string,double>? numberInputs = null,IReadOnlyDictionary<string,string>? textInputs = null,IReadOnlyDictionary<string,Pose2D>? poseInputs = null)
    {
        var outputFrames = new HashSet<Frame>(ReferenceEqualityComparer.Instance);
        try
        {
        var snapshot = JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(recipe))!;
        if (numberInputs != null)
            foreach (var (name,value) in numberInputs)
            {
                int index = snapshot.Nodes.FindIndex(n => n.Id == name && n.TypeId == "dbi.input.number");
                if (index < 0 || !double.IsFinite(value)) throw new InvalidDataException($"Invalid numeric input: {name}");
                snapshot.Nodes[index] = snapshot.Nodes[index] with { Parameters = JsonSerializer.SerializeToElement(new NumberInputSettings(value)) };
            }
        if (textInputs != null)
            foreach (var (name,value) in textInputs)
            {
                int index = snapshot.Nodes.FindIndex(n => n.Id == name && n.TypeId == "dbi.input.text");
                if (index < 0 || value == null) throw new InvalidDataException($"Invalid text input: {name}");
                snapshot.Nodes[index] = snapshot.Nodes[index] with { Parameters = JsonSerializer.SerializeToElement(new TextInputSettings(value)) };
            }
        if (poseInputs != null)
            foreach (var (name,value) in poseInputs)
            {
                int index = snapshot.Nodes.FindIndex(n => n.Id == name && n.TypeId == "dbi.input.pose");
                if (index < 0) throw new InvalidDataException($"Invalid pose input: {name}");
                var settings = new PoseInputSettings(value.X,value.Y,value.AngleDegrees,value.Scale);
                _ = settings.ToPose();
                snapshot.Nodes[index] = snapshot.Nodes[index] with { Parameters = JsonSerializer.SerializeToElement(settings) };
            }
        var diagnostics = new GraphValidator(registry).Validate(snapshot);
        if (diagnostics.Count != 0) throw new InvalidDataException(string.Join("; ", diagnostics.Select(d => $"{d.Code}: {d.StepId}/{d.PortId}")));
        var context = new GraphToolContext(snapshot.Assets);
        var results = new Dictionary<string, NodeRunResult>(StringComparer.Ordinal);
        var pending = snapshot.Nodes.ToList();
        var status = cancellationToken.IsCancellationRequested ? GraphRunStatus.Cancelled : GraphRunStatus.Completed;
        while (pending.Count > 0)
        {
            var node = pending.First(n => snapshot.Links.Where(l => l.ToNode == n.Id).All(l => results.ContainsKey(l.FromNode)));
            pending.Remove(node);
            if (status != GraphRunStatus.Completed || cancellationToken.IsCancellationRequested)
            {
                if (status == GraphRunStatus.Completed && cancellationToken.IsCancellationRequested) status = GraphRunStatus.Cancelled;
                results[node.Id] = new(NodeRunStatus.Skipped, new Dictionary<string, object?>(), "Run stopped");
                continue;
            }
            var inputs = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (ownedFrame == null && node.TypeId == "dbi.frame" && snapshot.Nodes.Any(n => n.TypeId is "dbi.input.number" or "dbi.input.text" or "dbi.input.pose")
                && !snapshot.Links.Any(l => l.FromNode == node.Id) && !snapshot.Outputs.Any(o => o.FromNode == node.Id))
            {
                results[node.Id] = new(NodeRunStatus.Skipped,new Dictionary<string,object?>(),"Image source unused");
                continue;
            }
            foreach (var link in snapshot.Links.Where(l => l.ToNode == node.Id))
                if (results[link.FromNode].Outputs.TryGetValue(link.FromPort, out var value)) inputs.Add(link.ToPort, value);
            registry.TryDescribe(node.TypeId, out var descriptor);
            if (descriptor!.Inputs.Any(p => p.Required && !inputs.ContainsKey(p.Id)) || (registry.MergeTypes.Contains(node.TypeId) && inputs.Count != 1))
            {
                results[node.Id] = new(NodeRunStatus.Skipped, new Dictionary<string, object?>(), "Input unavailable");
                continue;
            }
            var started = Stopwatch.GetTimestamp();
            IGraphTool? tool = null;
            try
            {
                tool = node.TypeId == "dbi.frame" && ownedFrame is not null ? new FrameSourceTool(ownedFrame) : registry.Create(node.TypeId);
                var outputs = tool is IAssetGraphTool assetTool
                    ? await assetTool.ExecuteAsync(node, inputs, context, cancellationToken)
                    : await tool.ExecuteAsync(node, inputs, cancellationToken);
                foreach (var output in outputs.Values.OfType<Frame>()) outputFrames.Add(output);
                cancellationToken.ThrowIfCancellationRequested();
                ValidateOutputs(descriptor, outputs);
                results[node.Id] = new(NodeRunStatus.Completed, new Dictionary<string, object?>(outputs));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                status = GraphRunStatus.Cancelled;
                results[node.Id] = new(NodeRunStatus.Cancelled, new Dictionary<string, object?>(), "Cancelled");
            }
            catch (Exception ex)
            {
                status = GraphRunStatus.Faulted;
                results[node.Id] = new(NodeRunStatus.Faulted, new Dictionary<string, object?>(), ex.Message)
                {
                    DiagnosticProfile = (ex as CaliperMeasurementException)?.Profile
                };
            }
            finally
            {
                try
                {
                    if (tool is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
                    else if (tool is IDisposable disposable) disposable.Dispose();
                }
                catch (Exception ex)
                {
                    var prior = results[node.Id].Diagnostic;
                    status = GraphRunStatus.Faulted;
                    results[node.Id] = new(NodeRunStatus.Faulted, new Dictionary<string, object?>(),
                        prior is null ? $"Dispose: {ex.Message}" : $"{prior}; Dispose: {ex.Message}")
                    { DiagnosticProfile = results[node.Id].DiagnosticProfile };
                }
            }
            results[node.Id] = results[node.Id] with { Duration = Stopwatch.GetElapsedTime(started) };
        }
        return new(status, results, snapshot, ownedFrame,outputFrames);
        }
        catch
        {
            foreach (var output in outputFrames) if (!ReferenceEquals(output,ownedFrame)) output.Dispose();
            ownedFrame?.Dispose();
            throw;
        }
    }

    private static void ValidateOutputs(ToolDescriptor descriptor, IReadOnlyDictionary<string, object?> outputs)
    {
        foreach (var port in descriptor.Outputs)
        {
            if (!outputs.TryGetValue(port.Id, out var value))
            {
                if (port.Required) throw new InvalidDataException($"Required output {port.Id} missing");
                continue;
            }
            var valid = port.Type switch
            {
                PortType.Frame => value is Frame,
                PortType.Point when port.Unit == "mm" => value is OpenCvSharp.Point2d point && double.IsFinite(point.X) && double.IsFinite(point.Y),
                PortType.Point when port.Unit == "part-px" => value is FixturePoint fixture &&
                    double.IsFinite(fixture.Position.X) && double.IsFinite(fixture.Position.Y) &&
                    double.IsFinite(fixture.FixtureToFrame.X) && double.IsFinite(fixture.FixtureToFrame.Y) &&
                    double.IsFinite(fixture.FixtureToFrame.AngleDegrees) && double.IsFinite(fixture.FixtureToFrame.Scale) && fixture.FixtureToFrame.Scale > 0,
                PortType.Point => value is OpenCvSharp.Point || value is OpenCvSharp.Point2d pixel && double.IsFinite(pixel.X) && double.IsFinite(pixel.Y),
                PortType.Calibration => value is PlanarCalibration,
                PortType.BlobMeasurements => value is BlobMeasurement[],
                PortType.BlobImage => value is BlobImage,
                PortType.Contours => value is OpenCvSharp.Point[][],
                PortType.Histogram => value is HistogramBin[],
                PortType.CaliperProfile => value is CaliperProfile profile && profile.Intensities is { Length: > 0 } &&
                    profile.Intensities.All(sample => double.IsFinite(sample) && sample is >= 0 and <= 255) &&
                    (profile.EdgeResponse == null || profile.EdgeResponse.Length == profile.Intensities.Length && profile.EdgeResponse.All(double.IsFinite)) &&
                    profile.FirstEdge >= 0 && profile.FirstEdge < profile.Intensities.Length &&
                    (profile.SecondEdge == -1 && !profile.SecondPosition.HasValue || profile.SecondEdge >= 0 && profile.SecondEdge < profile.Intensities.Length) &&
                    (profile.CandidateEdges == null || profile.CandidateEdges.All(edge => edge >= 0 && edge < profile.Intensities.Length)) &&
                    (profile.Patterns == null || profile.Patterns.All(pattern => pattern.FirstEdge >= 0 && pattern.FirstEdge < profile.Intensities.Length &&
                        pattern.SecondEdge >= -1 && pattern.SecondEdge < profile.Intensities.Length && double.IsFinite(pattern.Position) &&
                        double.IsFinite(pattern.Width) && pattern.Width >= 0 && double.IsFinite(pattern.Score) && pattern.Score is >= 0 and <= 1 &&
                        pattern.ContributingScores != null && pattern.ContributingScores.All(score => double.IsFinite(score) && score is >= 0 and <= 1))) &&
                    (profile.Peaks == null || profile.Peaks.All(peak => peak.Index >= 0 && peak.Index < profile.Intensities.Length &&
                        double.IsFinite(peak.Position) && peak.Position >= 0 && peak.Position < profile.Intensities.Length &&
                        Enum.IsDefined(peak.Polarity) && double.IsFinite(peak.Contrast) && peak.Contrast >= 0)) &&
                    (!profile.FirstPosition.HasValue || double.IsFinite(profile.FirstPosition.Value) && profile.FirstPosition.Value >= 0 && profile.FirstPosition.Value < profile.Intensities.Length) &&
                    (!profile.SecondPosition.HasValue || double.IsFinite(profile.SecondPosition.Value) && profile.SecondPosition.Value >= 0 && profile.SecondPosition.Value < profile.Intensities.Length),
                PortType.Region => value is RegionSet,
                PortType.Pose2D => value is Pose2D pose && double.IsFinite(pose.X) && double.IsFinite(pose.Y) &&
                    double.IsFinite(pose.AngleDegrees) && double.IsFinite(pose.Scale) && pose.Scale > 0,
                PortType.Distance => value is Distance distance && double.IsFinite(distance.Value) &&
                    Enum.IsDefined(distance.Space) && !string.IsNullOrWhiteSpace(distance.Unit) && (port.Unit is null || distance.Unit == port.Unit),
                PortType.Text => value is string,
                PortType.Boolean => value is bool,
                PortType.Verdict => value is Verdict verdict && Enum.IsDefined(verdict),
                PortType.Number => value switch
                {
                    float number => float.IsFinite(number),
                    double number => double.IsFinite(number),
                    byte or short or int or long or decimal => true,
                    _ => false
                },
                _ => false
            };
            if (!valid) throw new InvalidDataException($"Invalid value for output {port.Id}");
        }
        if (outputs.Keys.Any(key => !descriptor.Outputs.Any(port => port.Id == key))) throw new InvalidDataException("Undeclared output");
    }
    private sealed class FrameSourceTool(Frame frame) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["frame"] = frame, ["fixturePose"] = frame.FixtureToFrame });
    }
    private sealed class IfTool : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
        {
            var value = (bool)inputs["condition"]!;
            return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { [value ? "true" : "false"] = value });
        }
    }
    private sealed class MergeTool : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["out"] = inputs.Values.Single() });
    }
}
