using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public enum ImageChannel { Intensity, Red, Green, Blue }
public sealed record ColorChannelSettings(ImageChannel Channel = ImageChannel.Intensity)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Channel)) throw new InvalidDataException("Choose a valid image channel.");
    }
}

public sealed class ColorChannelTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(
        new("dbi.image.channel","1",[new("frame",PortType.Frame)],[new("outputImage",PortType.Frame)]),
        () => new ColorChannelTool());

    public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
    {
        var settings = node.Parameters?.Deserialize<ColorChannelSettings>() ?? new();
        settings.Validate();
        token.ThrowIfCancellationRequested();
        var source = (Frame)inputs["frame"]!;
        using var result = new Mat();
        if (source.Pixels.Channels() == 1)
        {
            if (settings.Channel != ImageChannel.Intensity) throw new InvalidDataException("Color channels require a color image.");
            source.Pixels.CopyTo(result);
        }
        else if (settings.Channel == ImageChannel.Intensity) Cv2.CvtColor(source.Pixels,result,ColorConversionCodes.BGR2GRAY);
        else
        {
            int index = settings.Channel switch { ImageChannel.Blue => 0, ImageChannel.Green => 1, _ => 2 };
            Cv2.ExtractChannel(source.Pixels,result,index);
        }
        token.ThrowIfCancellationRequested();
        var frame = source.WithPixels(result);
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["outputImage"] = frame });
    }
}
