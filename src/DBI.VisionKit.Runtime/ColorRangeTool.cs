using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public sealed record ColorRangeSettings(int RedMin = 0,int RedMax = 65535,int GreenMin = 0,int GreenMax = 65535,
    int BlueMin = 0,int BlueMax = 65535,int SampleTolerance = 0)
{
    public void Validate()
    {
        if (!Valid(RedMin,RedMax) || !Valid(GreenMin,GreenMax) || !Valid(BlueMin,BlueMax) || SampleTolerance is < 0 or > 65535)
            throw new InvalidDataException("Each color range must satisfy 0 <= minimum <= maximum <= 65535; sample tolerance must be 0 to 65535.");
    }
    private static bool Valid(int low,int high) => low >= 0 && high <= 65535 && low <= high;
}

public sealed class ColorRangeTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(
        new("dbi.image.colorrange","1",[new("frame",PortType.Frame)],[new("outputImage",PortType.Frame)]),
        () => new ColorRangeTool());

    public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
    {
        var settings = node.Parameters?.Deserialize<ColorRangeSettings>() ?? new();
        settings.Validate();
        token.ThrowIfCancellationRequested();
        var source = (Frame)inputs["frame"]!;
        if (source.Pixels.Channels() == 1) throw new InvalidDataException("Color range requires a color image.");
        using var color = new Mat();
        if (source.Pixels.Channels() == 4) Cv2.CvtColor(source.Pixels,color,ColorConversionCodes.BGRA2BGR);
        else source.Pixels.CopyTo(color);
        using var mask = new Mat();
        bool impossible = color.Depth() == MatType.CV_8U && (settings.RedMin > 255 || settings.GreenMin > 255 || settings.BlueMin > 255);
        if (impossible)
        {
            mask.Create(color.Rows,color.Cols,MatType.CV_8UC1);
            mask.SetTo(Scalar.Black);
        }
        else
            Cv2.InRange(color,new Scalar(settings.BlueMin,settings.GreenMin,settings.RedMin),
                new Scalar(settings.BlueMax,settings.GreenMax,settings.RedMax),mask);
        token.ThrowIfCancellationRequested();
        var frame = source.WithPixels(mask);
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["outputImage"] = frame });
    }
}
