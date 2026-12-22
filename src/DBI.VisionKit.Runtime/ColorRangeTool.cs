using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public sealed record ColorRangeSettings(int RedMin = 0,int RedMax = 65535,int GreenMin = 0,int GreenMax = 65535,
    int BlueMin = 0,int BlueMax = 65535,int SampleTolerance = 0)
{
    public ColorSample? Sample { get; init; }
    public bool MainColorOnly { get; init; }

    public void Validate()
    {
        Sample?.Validate();
        if (!Valid(RedMin,RedMax) || !Valid(GreenMin,GreenMax) || !Valid(BlueMin,BlueMax) || SampleTolerance is < 0 or > 65535)
            throw new InvalidDataException("Each color range must satisfy 0 <= minimum <= maximum <= 65535; sample tolerance must be 0 to 65535.");
    }
    private static bool Valid(int low,int high) => low >= 0 && high <= 65535 && low <= high;
}

public sealed class ColorRangeTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(
        new("dbi.image.colorrange","1",[new("frame",PortType.Frame)],
        [
            new("outputImage",PortType.Frame),
            new("matchedPixels",PortType.Number),
            new("coverage",PortType.Number,Unit:"%"),
            new("bboxX",PortType.Number,Unit:"px"),
            new("bboxY",PortType.Number,Unit:"px"),
            new("bboxWidth",PortType.Number,Unit:"px"),
            new("bboxHeight",PortType.Number,Unit:"px"),
            new("centerX",PortType.Number,Unit:"px"),
            new("centerY",PortType.Number,Unit:"px"),
            new("sampleMeanHex",PortType.Text,Required:false),
            new("sampleDominantHex",PortType.Text,Required:false),
            new("sampleRed",PortType.Number,Required:false),
            new("sampleGreen",PortType.Number,Required:false),
            new("sampleBlue",PortType.Number,Required:false),
            new("sampleCoverage",PortType.Number,Required:false,Unit:"%")
        ]),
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
        double matched = Cv2.CountNonZero(mask);
        double total = (double)mask.Rows * mask.Cols;
        double bboxX = 0, bboxY = 0, bboxWidth = 0, bboxHeight = 0, centerX = 0, centerY = 0;
        if (matched > 0)
        {
            var bounds = Cv2.BoundingRect(mask);
            bboxX = bounds.X;
            bboxY = bounds.Y;
            bboxWidth = bounds.Width;
            bboxHeight = bounds.Height;
            var moments = Cv2.Moments(mask,true);
            if (moments.M00 > 0)
            {
                centerX = moments.M10 / moments.M00;
                centerY = moments.M01 / moments.M00;
            }
        }
        var outputs = new Dictionary<string,object?>
        {
            ["matchedPixels"] = matched,
            ["coverage"] = total > 0 ? matched * 100 / total : 0,
            ["bboxX"] = bboxX,
            ["bboxY"] = bboxY,
            ["bboxWidth"] = bboxWidth,
            ["bboxHeight"] = bboxHeight,
            ["centerX"] = centerX,
            ["centerY"] = centerY
        };
        if (settings.Sample is {} sample && sample.ImageWidth == color.Width && sample.ImageHeight == color.Height)
        {
            var current = ColorSample.Measure(color, sample.Box, token);
            using var inside = new Mat(mask, sample.Box);
            outputs["sampleMeanHex"] = current.Mean.Hex(current.Maximum);
            outputs["sampleDominantHex"] = current.Dominant.Hex(current.Maximum);
            outputs["sampleRed"] = current.Mean.R;
            outputs["sampleGreen"] = current.Mean.G;
            outputs["sampleBlue"] = current.Mean.B;
            outputs["sampleCoverage"] = 100d * Cv2.CountNonZero(inside) / inside.Total();
        }
        token.ThrowIfCancellationRequested();
        outputs["outputImage"] = source.WithPixels(mask);
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(outputs);
    }
}
