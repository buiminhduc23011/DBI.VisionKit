using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class ColorChannelTests
{
    [Theory]
    [InlineData(ImageChannel.Blue,1000)]
    [InlineData(ImageChannel.Green,2000)]
    [InlineData(ImageChannel.Red,3000)]
    public async Task ExtractsNativeSixteenBitColor(ImageChannel channel,ushort expected)
    {
        using var image = new Mat(4,4,MatType.CV_16UC3,new Scalar(1000,2000,3000));
        var pose = new Pose2D(4,5,30);
        using var frame = Frame.CopyOf(image,"test",pose);
        var recipe = Recipe(channel);
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        var output = Assert.IsType<Frame>(result.Outputs["output"]);
        Assert.Equal(MatType.CV_16UC1,output.Pixels.Type());
        Assert.Equal(expected,output.Pixels.At<ushort>(0,0));
        Assert.Equal(pose,output.FixtureToFrame);
    }

    [Fact]
    public async Task MissingColorChannelReportsFault()
    {
        using var image = new Mat(4,4,MatType.CV_8UC1,Scalar.White);
        using var frame = Frame.CopyOf(image,"test");
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(Recipe(ImageChannel.Red),frame);
        Assert.Equal(GraphRunStatus.Faulted,result.Status);
        Assert.Contains("color image",result.Nodes["channel"].Diagnostic);
    }

    private static Recipe Recipe(ImageChannel channel) => new()
    {
        Nodes = { new("image","dbi.frame"), new RecipeNode("channel","dbi.image.channel")
            { Parameters = JsonSerializer.SerializeToElement(new ColorChannelSettings(channel)) } },
        Links = { new("image","frame","channel","frame") },
        Outputs = { new("output","channel","outputImage") }
    };
}
