using DBI.VisionKit.Core;

namespace DBI.VisionKit.Runtime;

public sealed record RecipeNode(string Id, string TypeId)
{
    public System.Text.Json.JsonElement? Parameters { get; init; }
}
public sealed record RecipeLink(string FromNode, string FromPort, string ToNode, string ToPort);
public sealed record RecipeOutput(string Name,string FromNode,string FromPort);
public sealed class Recipe
{
    public int SchemaVersion { get; set; } = 1;
    public string RecipeId { get; set; } = Guid.NewGuid().ToString();
    public int Revision { get; set; } = 1;
    public List<RecipeNode> Nodes { get; set; } = new();
    public List<RecipeLink> Links { get; set; } = new();
    public List<RecipeOutput> Outputs { get; set; } = new();
    public Dictionary<string, byte[]> Assets { get; set; } = new(StringComparer.Ordinal);
}
/// <summary>Frame outputs transfer their lifetime to the graph run and remain valid until its result is disposed.</summary>
public interface IGraphTool { Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken); }
public interface IAssetGraphTool : IGraphTool
{
    Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, GraphToolContext context, CancellationToken cancellationToken);
}
public sealed class GraphToolContext
{
    private readonly IReadOnlyDictionary<string, byte[]> _assets;
    internal GraphToolContext(IReadOnlyDictionary<string, byte[]> assets) => _assets = assets;
    public byte[] GetAsset(string id) => _assets.TryGetValue(id, out var value) ? (byte[])value.Clone() : throw new InvalidDataException($"Asset missing: {id}");
}
public sealed class ToolRegistry
{
    internal HashSet<string> MergeTypes { get; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string,(ToolDescriptor Descriptor, Func<IGraphTool> Factory)> _types = new(StringComparer.Ordinal);
    public void Register(ToolDescriptor descriptor, Func<IGraphTool> factory) => _types.Add(descriptor.TypeId,(descriptor,factory));
    public IEnumerable<ToolDescriptor> Tools => _types.Values.Select(entry => entry.Descriptor);
    internal IGraphTool Create(string id) => _types[id].Factory();
    public bool TryDescribe(string id, out ToolDescriptor? descriptor)
    {
        if (_types.TryGetValue(id,out var registration)) { descriptor=registration.Descriptor; return true; }
        descriptor=null; return false;
    }
}
public sealed class GraphValidator(ToolRegistry registry)
{
    public IReadOnlyList<InspectionDiagnostic> Validate(Recipe recipe)
    {
        var errors = new List<InspectionDiagnostic>();
        if (recipe.SchemaVersion != 1) errors.Add(new("UnsupportedSchema", "Unsupported recipe schema version"));
        var nodes = new Dictionary<string,RecipeNode>(StringComparer.Ordinal);
        foreach (var node in recipe.Nodes)
        {
            if (!nodes.TryAdd(node.Id,node)) errors.Add(new("DuplicateNode","Duplicate node ID",node.Id));
            if (!registry.TryDescribe(node.TypeId,out _)) errors.Add(new("ToolTypeUnavailable","Tool type unavailable",node.Id));
        }
        var incoming = new HashSet<(string,string)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (recipe.Outputs == null) errors.Add(new("InvalidOutputs","Missing output collection"));
        else foreach (var output in recipe.Outputs)
        {
            if (output == null || string.IsNullOrWhiteSpace(output.Name) || !names.Add(output.Name))
                errors.Add(new("InvalidOutputName","Block outputs require unique, nonempty names"));
            else if (output.FromNode == null || !nodes.TryGetValue(output.FromNode,out var node) ||
                !registry.TryDescribe(node.TypeId,out var type) || !type!.Outputs.Any(port => port.Id == output.FromPort))
                errors.Add(new("InvalidOutputSource","Block output source is unavailable",output.FromNode,output.FromPort));
        }
        var edges = nodes.Keys.ToDictionary(x=>x,_=>new List<string>(),StringComparer.Ordinal);
        var indegree = nodes.Keys.ToDictionary(x=>x,_=>0,StringComparer.Ordinal);
        foreach (var link in recipe.Links)
        {
            if (!nodes.TryGetValue(link.FromNode,out var from) || !nodes.TryGetValue(link.ToNode,out var to)) { errors.Add(new("InvalidReference","Link node missing",link.ToNode,link.ToPort)); continue; }
            edges[link.FromNode].Add(link.ToNode); indegree[link.ToNode]++;
            if (!incoming.Add((link.ToNode,link.ToPort))) errors.Add(new("DuplicateInput","Input already connected",link.ToNode,link.ToPort));
            if (!registry.TryDescribe(from.TypeId,out var fromType) || !registry.TryDescribe(to.TypeId,out var toType)) continue;
            var output=fromType!.Outputs.FirstOrDefault(p=>p.Id==link.FromPort);
            var input=toType!.Inputs.FirstOrDefault(p=>p.Id==link.ToPort);
            if (output is null || input is null) { errors.Add(new("InvalidReference","Port missing",link.ToNode,link.ToPort)); continue; }
            if (output.Type!=input.Type) errors.Add(new("IncompatiblePort","Port types differ",link.ToNode,link.ToPort));
            else if (output.Unit!=input.Unit) errors.Add(new("UnitMismatch","Port units differ",link.ToNode,link.ToPort));
        }
        foreach (var node in nodes.Values)
            if (registry.TryDescribe(node.TypeId,out var descriptor))
                foreach (var port in descriptor!.Inputs.Where(p=>p.Required))
                    if (!incoming.Contains((node.Id,port.Id))) errors.Add(new("MissingRequiredInput","Required input missing",node.Id,port.Id));
        var queue=new Queue<string>(indegree.Where(x=>x.Value==0).Select(x=>x.Key));
        var seen=0;
        while(queue.TryDequeue(out var current)) { seen++; foreach(var target in edges[current]) if (--indegree[target]==0) queue.Enqueue(target); }
        if (seen<nodes.Count) foreach(var node in indegree.Where(x=>x.Value>0)) errors.Add(new("Cycle","Node is in or depends on a cycle",node.Key));
        return errors;
    }
}
