using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class ColorRangeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectsColorAtNativeDepth(bool sixteenBit)
    {
        using var pixels = new Mat(4,4,sixteenBit ? MatType.CV_16UC3 : MatType.CV_8UC3,
            new Scalar(sixteenBit ? 1000 : 10,sixteenBit ? 2000 : 20,sixteenBit ? 3000 : 30));
        var settings = sixteenBit ? new ColorRangeSettings(RedMin:3000,RedMax:3000,GreenMin:2000,GreenMax:2000,BlueMin:1000,BlueMax:1000)
            : new ColorRangeSettings(RedMin:30,GreenMin:20,BlueMin:10);
        using var frame = Frame.CopyOf(pixels,"test",new Pose2D(4,5,20));
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(Recipe(settings),frame);
        Assert.Equal(GraphRunStatus.Completed,run.Status);
        var output = Assert.IsType<Frame>(run.Outputs["mask"]);
        Assert.Equal(MatType.CV_8UC1,output.Pixels.Type());
        Assert.Equal(255,output.Pixels.At<byte>(0,0));
        Assert.Equal(frame.FixtureToFrame,output.FixtureToFrame);
    }

    [Fact]
    public async Task EightBitValueCannotMatchOutOfRangeMinimum()
    {
        using var pixels = new Mat(2,2,MatType.CV_8UC4,new Scalar(0,0,255,0));
        using var frame = Frame.CopyOf(pixels,"test");
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(Recipe(new ColorRangeSettings(RedMin:256)),frame);
        Assert.Equal(GraphRunStatus.Completed,run.Status);
        Assert.Equal(0,Assert.IsType<Frame>(run.Outputs["mask"]).Pixels.At<byte>(0,0));
        using var matching = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(
            Recipe(new ColorRangeSettings(RedMin:200,GreenMax:20,BlueMax:20)),frame);
        Assert.Equal(GraphRunStatus.Completed,matching.Status);
        Assert.Equal(255,Assert.IsType<Frame>(matching.Outputs["mask"]).Pixels.At<byte>(0,0));
    }

    private static Recipe Recipe(ColorRangeSettings settings) => new()
    {
        Nodes = { new("image","dbi.frame"), new RecipeNode("range","dbi.image.colorrange")
            { Parameters = JsonSerializer.SerializeToElement(settings) } },
        Links = { new("image","frame","range","frame") },
        Outputs = { new("mask","range","outputImage") }
    };
}
