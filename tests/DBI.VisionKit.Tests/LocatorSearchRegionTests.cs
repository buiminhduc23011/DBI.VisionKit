using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class LocatorSearchRegionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public async Task LocatorSearchesOnlyRegionAndReturnsImageCoordinates(int angleLimit)
    {
        using var template = new Mat(12,12,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(template,new Rect(1,2,4,7),Scalar.White,-1);
        Cv2.Circle(template,new Point(9,8),2,Scalar.All(130),-1);
        using var image = new Mat(60,100,MatType.CV_8UC1,Scalar.Black);
        using (var first = new Mat(image,new Rect(5,7,12,12))) template.CopyTo(first);
        using (var second = new Mat(image,new Rect(63,31,12,12))) template.CopyTo(second);
        using var frame = Frame.CopyOf(image,"two patterns");
        var settings = new LocatorSettings(0,0,0.99) { AngleLimit = angleLimit, AngleStep = 15,
            UseSearchRegion = true, SearchX = 55, SearchY = 25, SearchWidth = 30, SearchHeight = 25 };
        var recipe = Recipe(settings,template.ImEncode(".png"));
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Equal(new Pose2D(63,31,0),Assert.IsType<Pose2D>(result.Outputs["pose"]));
    }

    [Fact]
    public async Task SearchRegionOutsideImageFailsClearly()
    {
        using var template = new Mat(8,8,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(template,new Rect(1,1,3,4),Scalar.White,-1);
        using var pixels = new Mat(30,30,MatType.CV_8UC1,Scalar.Black);
        using var frame = Frame.CopyOf(pixels,"small");
        var settings = new LocatorSettings(0,0,0.8) { UseSearchRegion = true, SearchX = 20, SearchY = 20, SearchWidth = 20, SearchHeight = 20 };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(Recipe(settings,template.ImEncode(".png")),frame);
        Assert.Equal(GraphRunStatus.Faulted,result.Status);
        Assert.Contains("inside the image",result.Nodes["locate"].Diagnostic);
    }

    private static Recipe Recipe(LocatorSettings settings,byte[] template) => new()
    {
        Assets = { ["locate/template.png"] = template },
        Nodes = { new("image","dbi.frame"), new RecipeNode("locate","dbi.locate") { Parameters = JsonSerializer.SerializeToElement(settings) } },
        Links = { new("image","frame","locate","frame") },
        Outputs = { new("pose","locate","pose") }
    };
}
