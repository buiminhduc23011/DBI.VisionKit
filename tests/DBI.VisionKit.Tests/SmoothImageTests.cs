using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class SmoothImageTests
{
    [Theory]
    [InlineData(SmoothImageMode.Median,0)]
    [InlineData(SmoothImageMode.Box,444)]
    public async Task FilterModesHandleImpulseNoise(SmoothImageMode mode,ushort expected)
    {
        using var pixels = new Mat(7,7,MatType.CV_16UC1,Scalar.Black);
        pixels.Set(3,3,(ushort)4000);
        using var frame = Frame.CopyOf(pixels,"test");
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("smooth","dbi.image.smooth")
                { Parameters = JsonSerializer.SerializeToElement(new SmoothImageSettings(3,Mode: mode)) } },
            Links = { new("image","frame","smooth","frame") },
            Outputs = { new("image","smooth","outputImage") }
        };
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,run.Status);
        Assert.Equal(expected,Assert.IsType<Frame>(run.Outputs["image"]).Pixels.At<ushort>(3,3));
    }

    [Fact]
    public async Task MedianRejectsLargeKernelForSixteenBit()
    {
        using var pixels = new Mat(10,10,MatType.CV_16UC1,Scalar.Black);
        using var frame = Frame.CopyOf(pixels,"test");
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("smooth","dbi.image.smooth")
                { Parameters = JsonSerializer.SerializeToElement(new SmoothImageSettings(7,Mode: SmoothImageMode.Median)) } },
            Links = { new("image","frame","smooth","frame") }
        };
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Faulted,run.Status);
        Assert.Contains("16-bit",run.Nodes["smooth"].Diagnostic);
    }

    [Fact]
    public async Task SmoothImagePreservesDepthAndFixture()
    {
        using var pixels = new Mat(7,7,MatType.CV_16UC1,Scalar.Black);
        pixels.Set(3,3,(ushort)4000);
        var pose = new Pose2D(3,4,20);
        using var frame = Frame.CopyOf(pixels,"test",pose);
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("smooth","dbi.image.smooth")
                { Parameters = JsonSerializer.SerializeToElement(new SmoothImageSettings(3)) } },
            Links = { new("image","frame","smooth","frame") },
            Outputs = { new("image","smooth","outputImage") }
        };
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,run.Status);
        var output = Assert.IsType<Frame>(run.Outputs["image"]);
        Assert.Equal(MatType.CV_16UC1,output.Pixels.Type());
        Assert.Equal(pose,output.FixtureToFrame);
        Assert.Equal(1000,output.Pixels.At<ushort>(3,3));
        Assert.Equal(500,output.Pixels.At<ushort>(3,4));
        Assert.Equal(0,output.Pixels.At<ushort>(0,0));
    }

    [Theory]
    [InlineData(0,0)]
    [InlineData(4,0)]
    [InlineData(33,0)]
    [InlineData(3,-1)]
    public void InvalidSettingsAreRejected(int kernel,double sigma) =>
        Assert.Throws<InvalidDataException>(() => new SmoothImageSettings(kernel,sigma).Validate());
}
