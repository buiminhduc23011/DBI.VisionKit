using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public sealed record ThresholdImageSettings(int Threshold = 127,bool Invert = false,bool Auto = false);

public sealed class ThresholdImageTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(
        new("dbi.image.threshold","1",[new("frame",PortType.Frame)],[new("outputImage",PortType.Frame),new("appliedThreshold",PortType.Number)]),
        () => new ThresholdImageTool());

    public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
    {
        var settings = node.Parameters?.Deserialize<ThresholdImageSettings>() ?? new();
        token.ThrowIfCancellationRequested();
        var source = (Frame)inputs["frame"]!;
        int maximum = source.Pixels.Depth() == MatType.CV_16U ? 65535 : 255;
        if (!settings.Auto && (settings.Threshold < 0 || settings.Threshold > maximum))
            throw new InvalidDataException($"Threshold must be between 0 and {maximum} for this image.");
        using var gray = new Mat();
        if (source.Pixels.Channels() == 1) source.Pixels.CopyTo(gray);
        else Cv2.CvtColor(source.Pixels,gray,ColorConversionCodes.BGR2GRAY);
        using var result = new Mat();
        var mode = settings.Invert ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary;
        if (settings.Auto) mode |= ThresholdTypes.Otsu;
        double applied = Cv2.Threshold(gray,result,settings.Threshold,255,mode);
        using var binary = new Mat();
        if (result.Depth() == MatType.CV_16U) result.ConvertTo(binary,MatType.CV_8U);
        else result.CopyTo(binary);
        token.ThrowIfCancellationRequested();
        var frame = source.WithPixels(binary);
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["outputImage"] = frame, ["appliedThreshold"] = applied });
    }
}
