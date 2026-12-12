using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class MorphologyImageTests
{
    [Theory]
    [InlineData(ImageMorphology.Open)]
    [InlineData(ImageMorphology.Close)]
    public async Task MorphologyRemovesNoiseOrFillsGap(ImageMorphology operation)
    {
        using var pixels = new Mat(11,11,MatType.CV_16UC1,Scalar.Black);
        Cv2.Rectangle(pixels,new Rect(3,3,5,5),new Scalar(4000),-1);
        if (operation == ImageMorphology.Open) pixels.Set(1,1,(ushort)4000);
        else pixels.Set(5,5,(ushort)0);
        var pose = new Pose2D(4,5,15);
        using var frame = Frame.CopyOf(pixels,"test",pose);
        var recipe = new Recipe
        {
            Nodes = { new("source","dbi.frame"), new RecipeNode("morph","dbi.image.morphology")
                { Parameters = JsonSerializer.SerializeToElement(new MorphologyImageSettings(operation)) } },
            Links = { new("source","frame","morph","frame") },
            Outputs = { new("output","morph","outputImage") }
        };
        using var run = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,run.Status);
        var output = Assert.IsType<Frame>(run.Outputs["output"]);
        Assert.Equal(pose,output.FixtureToFrame);
        Assert.Equal(MatType.CV_16UC1,output.Pixels.Type());
        Assert.Equal(0,output.Pixels.At<ushort>(1,1));
        Assert.Equal(4000,output.Pixels.At<ushort>(5,5));
    }

    [Fact]
    public void InvalidMorphologyParametersAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => new MorphologyImageSettings(KernelSize: 4).Validate());
        Assert.Throws<InvalidDataException>(() => new MorphologyImageSettings(Iterations: 0).Validate());
        Assert.Throws<InvalidDataException>(() => new MorphologyImageSettings(Operation: (ImageMorphology)99).Validate());
    }
}
