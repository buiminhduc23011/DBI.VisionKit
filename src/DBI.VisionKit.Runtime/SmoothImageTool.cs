using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public enum SmoothImageMode { Gaussian, Median, Box }

public sealed record SmoothImageSettings(int KernelSize = 3,double Sigma = 0,SmoothImageMode Mode = SmoothImageMode.Gaussian)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Mode) || KernelSize is < 1 or > 31 || KernelSize % 2 == 0 || !double.IsFinite(Sigma) || Sigma < 0)
            throw new InvalidDataException("Kernel size must be an odd number from 1 to 31 and sigma must be nonnegative.");
    }
}

public sealed class SmoothImageTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(
        new("dbi.image.smooth","1",[new("frame",PortType.Frame)],[new("outputImage",PortType.Frame)]),
        () => new SmoothImageTool());

    public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
    {
        var settings = node.Parameters?.Deserialize<SmoothImageSettings>() ?? new();
        settings.Validate();
        token.ThrowIfCancellationRequested();
        var source = (Frame)inputs["frame"]!;
        if (settings.Mode == SmoothImageMode.Median && source.Pixels.Depth() == MatType.CV_16U && settings.KernelSize > 5)
            throw new InvalidDataException("Median smoothing of 16-bit images supports kernel sizes 1, 3 or 5.");
        using var result = new Mat();
        if (settings.KernelSize == 1) source.Pixels.CopyTo(result);
        else if (settings.Mode == SmoothImageMode.Median) Cv2.MedianBlur(source.Pixels,result,settings.KernelSize);
        else if (settings.Mode == SmoothImageMode.Box) Cv2.Blur(source.Pixels,result,new Size(settings.KernelSize,settings.KernelSize));
        else Cv2.GaussianBlur(source.Pixels,result,new Size(settings.KernelSize,settings.KernelSize),settings.Sigma);
        token.ThrowIfCancellationRequested();
        var frame = source.WithPixels(result);
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["outputImage"] = frame });
    }
}
