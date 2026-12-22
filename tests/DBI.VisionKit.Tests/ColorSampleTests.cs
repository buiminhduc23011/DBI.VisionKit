using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class ColorSampleTests
{
    [Fact]
    public void MainShadeExcludesAnUnrelatedBackgroundAndKeepsWholePatchMean()
    {
        using var source = new Mat(20,30,MatType.CV_8UC4,new Scalar(255,255,255,255));
        Cv2.Rectangle(source,new Rect(3,5,8,10),new Scalar(20,40,200,110),-1);
        var sample = ColorSample.Measure(source,new(3,5,10,10));
        Assert.Equal(new Rgb(200,40,20),sample.Dominant);
        Assert.Equal("#C82814",sample.Dominant.Hex(sample.Maximum));
        Assert.Equal(new Rgb(211,83,67),sample.Mean);
        Assert.Equal(255,sample.Range(0,false).GreenMax);
        Assert.Equal(40,sample.Range(0,true).GreenMax);
        Assert.Equal(45,sample.Range(5,true).GreenMax);
        Assert.Equal(0,sample.Range(100,true).BlueMin);
        Assert.Equal(255,sample.Range(100,true).RedMax);
        Assert.Equal(sample,JsonSerializer.Deserialize<ColorSample>(JsonSerializer.Serialize(sample)));
    }

    [Fact]
    public void OnePixelUsesNative16BitChannelsAndAnEightBitHexPreview()
    {
        using var image = new Mat(3,3,MatType.CV_16UC3,new Scalar(0,32768,65535));
        var sample = ColorSample.Measure(image,new(2,1,1,1));
        Assert.Equal(65535,sample.Maximum);
        Assert.Equal(new Rgb(65535,32768,0),sample.Dominant);
        Assert.Equal("#FF8000",sample.Dominant.Hex(sample.Maximum));
        Assert.Equal(sample.Mean,sample.Dominant);
        Assert.Equal(32758,sample.Range(10,true).GreenMin);
        Assert.Equal(65535,sample.Range(10,true).RedMax);
        Assert.Throws<InvalidDataException>(() => ColorSample.Measure(image,new(3,1,1,1)));
        Assert.Throws<InvalidDataException>(() => (sample with { X = int.MaxValue }).Range(0,true));
        Assert.Throws<OperationCanceledException>(() => ColorSample.Measure(image,new(0,0,1,1),new(true)));
    }

    private static async Task<IReadOnlyDictionary<string,object?>> Run(Mat input, ColorRangeSettings settings)
    {
        using var image = Frame.CopyOf(input,"test");
        var step = new RecipeNode("sample","dbi.image.colorrange") { Parameters = JsonSerializer.SerializeToElement(settings) };
        var result = await new ColorRangeTool().ExecuteAsync(step,new Dictionary<string,object?> { ["frame"] = image },default);
        using var mask = Assert.IsType<Frame>(result["outputImage"]);
        Assert.Equal(result["matchedPixels"],(double)Cv2.CountNonZero(mask.Pixels));
        return result;
    }

    [Fact]
    public async Task RechecksTheSameBoxWhileSearchingTheWholeFrame()
    {
        using var input = new Mat(10,20,MatType.CV_8UC3,Scalar.White);
        Cv2.Rectangle(input,new Rect(3,2,4,5),Scalar.Red,-1);
        var settings = ColorSample.Measure(input,new(3,2,5,5)).Range(0,true);
        var result = await Run(input,settings);
        Assert.Equal(80d,result["sampleCoverage"]);
        Assert.Equal(10d,result["coverage"]);
        Assert.Equal("#FF0000",result["sampleDominantHex"]);
        Assert.Equal("#FF3333",result["sampleMeanHex"]);
        Assert.Equal(255,result["sampleRed"]);
        Assert.Equal(51,result["sampleGreen"]);
        Assert.Equal(51,result["sampleBlue"]);
        input.SetTo(Scalar.Blue);
        Cv2.Rectangle(input,new Rect(11,3,3,4),Scalar.Red,-1);
        result = await Run(input,settings);
        Assert.Equal("#0000FF",result["sampleDominantHex"]);
        Assert.Equal(0d,result["sampleCoverage"]);
        Assert.Equal(6d,result["coverage"]);
        Assert.Equal(11d,result["bboxX"]);

        using var small = new Mat(2,5,MatType.CV_8UC3,Scalar.Red);
        var resized = await Run(small,settings);
        Assert.False(resized.ContainsKey("sampleCoverage"));
        Assert.Equal(100d,resized["coverage"]);
        var manual = await Run(small,new());
        Assert.False(manual.ContainsKey("sampleMeanHex"));
    }
}
