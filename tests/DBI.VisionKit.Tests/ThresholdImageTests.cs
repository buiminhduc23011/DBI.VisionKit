using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class ThresholdImageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticThresholdFindsTwoIntensityClasses(bool sixteenBit)
    {
        using var image = new Mat(10,10,sixteenBit ? MatType.CV_16UC1 : MatType.CV_8UC1,new Scalar(sixteenBit ? 1000 : 40));
        Cv2.Rectangle(image,new Rect(5,0,5,10),new Scalar(sixteenBit ? 1001 : 180),-1);
        using var frame = Frame.CopyOf(image,"test");
        var recipe = new Recipe
        {
            Nodes = { new("source","dbi.frame"), new RecipeNode("threshold","dbi.image.threshold")
                { Parameters = JsonSerializer.SerializeToElement(new ThresholdImageSettings(1000,Auto: true)) } },
            Links = { new("source","frame","threshold","frame") },
            Outputs = { new("image","threshold","outputImage"), new("threshold","threshold","appliedThreshold") }
        };
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,run.Status);
        Assert.Equal(sixteenBit ? 1000d : 40d,run.Outputs["threshold"]);
        var result = Assert.IsType<Frame>(run.Outputs["image"]);
        Assert.Equal(0,result.Pixels.At<byte>(0,0));
        Assert.Equal(255,result.Pixels.At<byte>(0,9));
    }

    [Theory]
    [InlineData(false,0,255)]
    [InlineData(true,255,0)]
    public async Task SixteenBitThresholdPreservesLowBits(bool invert,byte low,byte high)
    {
        using var image = new Mat(4,4,MatType.CV_16UC1,new Scalar(1000));
        image.Set(1,1,(ushort)1001);
        using var frame = Frame.CopyOf(image,"16-bit");
        var recipe = new Recipe
        {
            Nodes = { new("source","dbi.frame"), new RecipeNode("threshold","dbi.image.threshold")
                { Parameters = JsonSerializer.SerializeToElement(new ThresholdImageSettings(1000,invert)) } },
            Links = { new("source","frame","threshold","frame") },
            Outputs = { new("image","threshold","outputImage") }
        };
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,run.Status);
        var result = Assert.IsType<Frame>(run.Outputs["image"]);
        Assert.Equal(MatType.CV_8UC1,result.Pixels.Type());
        Assert.Equal(low,result.Pixels.At<byte>(0,0));
        Assert.Equal(high,result.Pixels.At<byte>(1,1));
    }

    [Fact]
    public async Task ThresholdImageFeedsBlobAndIsOwnedByRun()
    {
        using var image = new Mat(20,20,MatType.CV_8UC1,new Scalar(30));
        Cv2.Rectangle(image,new Rect(5,5,10,10),new Scalar(180),-1);
        var pose = new Pose2D(3,4,15);
        using var frame = Frame.CopyOf(image,"test",pose);
        var recipe = new Recipe
        {
            Nodes = { new("source","dbi.frame"), new RecipeNode("threshold","dbi.image.threshold")
                { Parameters = JsonSerializer.SerializeToElement(new ThresholdImageSettings(100)) },
                new RecipeNode("blob","dbi.blob") { Parameters = JsonSerializer.SerializeToElement(new VisionParameters
                    { ThresholdValue = 127, BlurKernelSize = 1, MinArea = 1 }) } },
            Links = { new("source","frame","threshold","frame"), new("threshold","outputImage","blob","frame") },
            Outputs = { new("image","threshold","outputImage"), new("count","blob","count") }
        };
        var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Equal(1,result.Outputs["count"]);
        var processed = Assert.IsType<Frame>(result.Outputs["image"]);
        Assert.Equal(pose,processed.FixtureToFrame);
        Assert.Equal(0,processed.Pixels.At<byte>(0,0));
        Assert.Equal(255,processed.Pixels.At<byte>(6,6));
        result.Dispose();
        Assert.True(processed.Pixels.IsDisposed);
        Assert.False(frame.Pixels.IsDisposed);
    }
}
