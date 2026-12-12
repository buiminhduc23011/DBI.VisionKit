using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public enum ImageMorphology { Erode, Dilate, Open, Close }
public enum ImageKernelShape { Rectangle, Ellipse, Cross }

public sealed record MorphologyImageSettings(ImageMorphology Operation = ImageMorphology.Open,
    ImageKernelShape Shape = ImageKernelShape.Rectangle,int KernelSize = 3,int Iterations = 1)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Operation) || !Enum.IsDefined(Shape) || KernelSize is < 1 or > 31 ||
            KernelSize % 2 == 0 || Iterations is < 1 or > 10)
            throw new InvalidDataException("Choose an operation and shape, an odd kernel size from 1 to 31, and 1 to 10 iterations.");
    }
}

public sealed class MorphologyImageTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(
        new("dbi.image.morphology","1",[new("frame",PortType.Frame)],[new("outputImage",PortType.Frame)]),
        () => new MorphologyImageTool());

    public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
    {
        var settings = node.Parameters?.Deserialize<MorphologyImageSettings>() ?? new();
        settings.Validate();
        token.ThrowIfCancellationRequested();
        var source = (Frame)inputs["frame"]!;
        var shape = settings.Shape switch { ImageKernelShape.Ellipse => MorphShapes.Ellipse, ImageKernelShape.Cross => MorphShapes.Cross, _ => MorphShapes.Rect };
        var operation = settings.Operation switch { ImageMorphology.Erode => MorphTypes.Erode, ImageMorphology.Dilate => MorphTypes.Dilate,
            ImageMorphology.Close => MorphTypes.Close, _ => MorphTypes.Open };
        using var kernel = Cv2.GetStructuringElement(shape,new Size(settings.KernelSize,settings.KernelSize));
        using var result = new Mat();
        Cv2.MorphologyEx(source.Pixels,result,operation,kernel,iterations: settings.Iterations);
        token.ThrowIfCancellationRequested();
        var frame = source.WithPixels(result);
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["outputImage"] = frame });
    }
}
