using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class PosePointTests
{
    [Theory]
    [InlineData(0,1)]
    [InlineData(90,2)]
    [InlineData(-45,0.75)]
    public async Task TransformsFixturePointsAndMeasuresTheirPixelDistance(double angle,double scale)
    {
        var pose = new Pose2D(80,20,angle) { Scale = scale };
        var recipe = new Recipe
        {
            Nodes = { new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(80,20,angle,scale)) },
                new RecipeNode("first","dbi.pose.point") { Parameters = JsonSerializer.SerializeToElement(new PosePointSettings(3,4)) },
                new RecipeNode("second","dbi.pose.point") { Parameters = JsonSerializer.SerializeToElement(new PosePointSettings(6,8)) },
                new("distance","dbi.distance.pixel") },
            Links = { new("pose","value","first","pose"),new("pose","value","second","pose"),
                new("first","point","distance","point0"),new("second","point","distance","point1") },
            Outputs = { new("point","first","point"),new("distance","distance","distance") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.InRange(Assert.IsType<Point2d>(result.Outputs["point"]).DistanceTo(pose.ToFrame(new(3,4))),0,1e-9);
        Assert.Equal(5*scale,Assert.IsType<Distance>(result.Outputs["distance"]).Value,8);
    }

    [Fact]
    public void RejectsNonFiniteOffsets() => Assert.Throws<InvalidDataException>(() => new PosePointSettings(double.NaN,0).Validate());
}
