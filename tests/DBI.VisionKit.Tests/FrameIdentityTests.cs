using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class FrameIdentityTests
{
    [Fact]
    public void SameNameDoesNotIdentifySameImageAndDerivedFramesKeepIdentity()
    {
        using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
        using var first = Frame.CopyOf(pixels,"camera");
        using var second = Frame.CopyOf(pixels,"camera");
        using var derived = first.WithPixels(pixels);
        using var fixture = first.WithFixture(new Pose2D(4,5,20));
        using var smaller = new Mat(10,10,MatType.CV_8UC1,Scalar.Black);
        Assert.NotEqual(first.ImageId,second.ImageId);
        Assert.Equal(first.ImageId,derived.ImageId);
        Assert.Equal(first.ImageId,fixture.ImageId);
        Assert.Throws<ArgumentException>(() => first.WithPixels(smaller));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FixtureDistanceRequiresSameImageAcrossProcessingBranches(bool sameImage)
    {
        var registry = ToolBlockCatalog.CreateRegistry();
        registry.Register(new("test.frames","1",[],[new("a",PortType.Frame),new("b",PortType.Frame)]),() => new Frames(sameImage));
        var blobSettings = JsonSerializer.SerializeToElement(new VisionParameters { ThresholdValue = 127, MinArea = 1, MaxArea = 1000, BlurKernelSize = 1 });
        var recipe = new Recipe
        {
            Nodes = { new("source","test.frames"),new RecipeNode("smooth","dbi.image.smooth") { Parameters = JsonSerializer.SerializeToElement(new SmoothImageSettings(1)) },
                new RecipeNode("blobA","dbi.blob") { Parameters = blobSettings },new RecipeNode("blobB","dbi.blob") { Parameters = blobSettings },
                new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("first","dbi.blob.point") { Parameters = JsonSerializer.SerializeToElement(new BlobPointSettings()) },
                new RecipeNode("second","dbi.blob.point") { Parameters = JsonSerializer.SerializeToElement(new BlobPointSettings()) },new("distance","dbi.distance.fixture") },
            Links = { new("source","a","blobA","frame"),new("source","b","smooth","frame"),new("smooth","outputImage","blobB","frame"),
                new("blobA","measurements","first","blobs"),new("blobB","measurements","second","blobs"),
                new("pose","value","first","pose"),new("pose","value","second","pose"),
                new("first","fixtureCenter","distance","point0"),new("second","fixtureCenter","distance","point1") },
            Outputs = { new("distance","distance","distance") }
        };
        using var result = await new VisionRuntime(registry).RunAsync(recipe);
        if (sameImage)
        {
            Assert.Equal(GraphRunStatus.Completed,result.Status);
            Assert.Equal(0,Assert.IsType<Distance>(result.Outputs["distance"]).Value,8);
        }
        else
        {
            Assert.Equal(GraphRunStatus.Faulted,result.Status);
            Assert.Contains("different source images",result.Nodes["distance"].Diagnostic);
            Assert.Empty(result.Outputs);
        }
    }

    private sealed class Frames(bool sameImage) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
            Cv2.Rectangle(pixels,new Rect(4,4,8,8),Scalar.White,-1);
            var first = Frame.CopyOf(pixels,"same-name");
            var second = sameImage ? first.WithPixels(pixels) : Frame.CopyOf(pixels,"same-name");
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["a"] = first,["b"] = second });
        }
    }
}
