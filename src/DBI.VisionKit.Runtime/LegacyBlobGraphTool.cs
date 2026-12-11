using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Interfaces;

namespace DBI.VisionKit.Runtime;

/// <summary>Adapts the legacy blob implementation to graph ports. Frame input is borrowed.</summary>
public sealed class LegacyBlobGraphTool(Func<IVisionTool> factory) : IGraphTool
{
    public static void Register(ToolRegistry registry, Func<IVisionTool> factory) =>
        registry.Register(new ToolDescriptor("dbi.blob", "1", new[] { new PortDescriptor("frame", PortType.Frame) }, new[] { new PortDescriptor("count", PortType.Number) }), () => new LegacyBlobGraphTool(factory));

    public async Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
    {
        var frame = (Frame)inputs["frame"]!;
        var parameters = node.Parameters is { } json ? json.Deserialize<VisionParameters>() ?? throw new InvalidDataException("Invalid Blob parameters") : new VisionParameters();
        var tool = factory();
        var result = await tool.ExecuteAsync(frame.Pixels, parameters, cancellationToken);
        try
        {
            if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? "Blob tool failed");
            return new Dictionary<string, object?> { ["count"] = result.Blobs?.Count ?? throw new InvalidDataException("Blob result missing contours") };
        }
        finally { result.ProcessedImage?.Dispose(); }
    }
}
