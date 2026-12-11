using System.Text.Json;
using DBI.VisionKit.Core;

namespace DBI.VisionKit.Runtime;

public enum GraphRunStatus { Completed, Faulted, Cancelled }
public enum NodeRunStatus { Completed, Skipped, Faulted, Cancelled }
public sealed record NodeRunResult(NodeRunStatus Status, IReadOnlyDictionary<string, object?> Outputs, string? Diagnostic = null);
public sealed class GraphRunResult : IDisposable
{
    private Frame? _ownedFrame;
    internal GraphRunResult(GraphRunStatus status, IReadOnlyDictionary<string, NodeRunResult> nodes, Recipe recipe, Frame? frame)
    {
        Status = status; Nodes = nodes; RecipeId = recipe.RecipeId; RecipeRevision = recipe.Revision;
        FrameId = frame?.FrameId; _ownedFrame = frame; RunId = Guid.NewGuid().ToString();
    }
    public GraphRunStatus Status { get; }
    public IReadOnlyDictionary<string, NodeRunResult> Nodes { get; }
    public string RunId { get; }
    public string RecipeId { get; }
    public int RecipeRevision { get; }
    public string? FrameId { get; }
    public void Dispose() => Interlocked.Exchange(ref _ownedFrame, null)?.Dispose();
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
        registry.Register(new ToolDescriptor("dbi.frame", "1", Array.Empty<PortDescriptor>(), new[] { new PortDescriptor("frame", PortType.Frame) }), () => throw new InvalidOperationException("Frame is required"));

    public Task<GraphRunResult> RunAsync(Recipe recipe, CancellationToken cancellationToken = default) => RunCoreAsync(recipe, null, cancellationToken);

    public Task<GraphRunResult> RunAsync(Recipe recipe, Frame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return RunCoreAsync(recipe, Frame.CopyOf(frame.Pixels, frame.FrameId), cancellationToken);
    }

    private async Task<GraphRunResult> RunCoreAsync(Recipe recipe, Frame? ownedFrame, CancellationToken cancellationToken)
    {
        try
        {
        var snapshot = JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(recipe))!;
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
            foreach (var link in snapshot.Links.Where(l => l.ToNode == node.Id))
                if (results[link.FromNode].Outputs.TryGetValue(link.FromPort, out var value)) inputs.Add(link.ToPort, value);
            registry.TryDescribe(node.TypeId, out var descriptor);
            if (descriptor!.Inputs.Any(p => p.Required && !inputs.ContainsKey(p.Id)) || (registry.MergeTypes.Contains(node.TypeId) && inputs.Count != 1))
            {
                results[node.Id] = new(NodeRunStatus.Skipped, new Dictionary<string, object?>(), "Input unavailable");
                continue;
            }
            IGraphTool? tool = null;
            try
            {
                tool = node.TypeId == "dbi.frame" && ownedFrame is not null ? new FrameSourceTool(ownedFrame) : registry.Create(node.TypeId);
                var outputs = tool is IAssetGraphTool assetTool
                    ? await assetTool.ExecuteAsync(node, inputs, context, cancellationToken)
                    : await tool.ExecuteAsync(node, inputs, cancellationToken);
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
                results[node.Id] = new(NodeRunStatus.Faulted, new Dictionary<string, object?>(), ex.Message);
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
                        prior is null ? $"Dispose: {ex.Message}" : $"{prior}; Dispose: {ex.Message}");
                }
            }
        }
        return new(status, results, snapshot, ownedFrame);
        }
        catch { ownedFrame?.Dispose(); throw; }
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
                PortType.Region => value is RegionSet,
                PortType.Pose2D => value is Pose2D,
                PortType.Distance => value is Distance distance && (port.Unit is null || distance.Unit == port.Unit),
                PortType.Text => value is string,
                PortType.Boolean => value is bool,
                PortType.Verdict => value is Verdict,
                PortType.Number => value is byte or short or int or long or float or double or decimal,
                _ => false
            };
            if (!valid) throw new InvalidDataException($"Invalid value for output {port.Id}");
        }
        if (outputs.Keys.Any(key => !descriptor.Outputs.Any(port => port.Id == key))) throw new InvalidDataException("Undeclared output");
    }
    private sealed class FrameSourceTool(Frame frame) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["frame"] = frame });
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
