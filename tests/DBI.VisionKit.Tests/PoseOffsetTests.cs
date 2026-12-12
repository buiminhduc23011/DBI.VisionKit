using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using Xunit;

namespace DBI.VisionKit.Tests;

public class PoseOffsetTests
{
    [Fact]
    public async Task OffsetIsAppliedInScaledRotatedPartCoordinates()
    {
        var recipe = new Recipe
        {
            Nodes = { new RecipeNode("origin","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(10,20,90,2)) },
                new RecipeNode("offset","dbi.pose.offset") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(3,4,30,0.5)) } },
            Links = { new("origin","value","offset","pose") },
            Outputs = { new("result","offset","pose") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        var pose = Assert.IsType<Pose2D>(result.Outputs["result"]);
        Assert.Equal(2,pose.X,8);
        Assert.Equal(26,pose.Y,8);
        Assert.Equal(120,pose.AngleDegrees,8);
        Assert.Equal(1,pose.Scale,8);
    }

    [Fact]
    public void RejectsNonpositiveScale() => Assert.Throws<InvalidDataException>(() => new PoseInputSettings(Scale: 0).ToPose());
}
