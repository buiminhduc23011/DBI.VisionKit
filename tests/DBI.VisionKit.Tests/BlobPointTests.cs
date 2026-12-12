using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class BlobPointTests
{
    [Theory]
    [InlineData(0,1)]
    [InlineData(90,2)]
    [InlineData(-45,0.75)]
    public async Task FixtureDistanceStaysConstantThroughRotationAndScale(double angle,double scale)
    {
        var pose = new Pose2D(100,80,angle) { Scale = scale };
        var first = pose.ToFrame(new(3,4));
        var second = pose.ToFrame(new(6,8));
        var imageId = Guid.NewGuid();
        BlobMeasurement[] blobs = [new BlobMeasurement(0,10,20,first.X,first.Y,4) { SourceImageId = imageId },
            new BlobMeasurement(1,11,20,second.X,second.Y,4) { SourceImageId = imageId }];
        var registry = ToolBlockCatalog.CreateRegistry();
        registry.Register(new("test.blobs","1",[],[new("blobs",PortType.BlobMeasurements)]),() => new Source(blobs));
        var recipe = new Recipe
        {
            Nodes = { new("source","test.blobs"),new RecipeNode("pose","dbi.input.pose")
                { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(pose.X,pose.Y,angle,scale)) },
                Select("first",new()),Select("second",new(Index:1)),new("distance","dbi.distance.fixture"),
                new RecipeNode("limits","dbi.tolerance.part") { Parameters = JsonSerializer.SerializeToElement(new Limits(4.99,5.01)) } },
            Links = { new("source","blobs","first","blobs"),new("source","blobs","second","blobs"),
                new("pose","value","first","pose"),new("pose","value","second","pose"),
                new("first","fixtureCenter","distance","point0"),new("second","fixtureCenter","distance","point1"),
                new("pose","value","distance","pose"),new("distance","distance","limits","distance") },
            Outputs = { new("distance","distance","distance"),new("start","distance","start"),new("end","distance","end"),new("verdict","limits","verdict") }
        };
        using var result = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        var distance = Assert.IsType<Distance>(result.Outputs["distance"]);
        Assert.Equal("part-px",distance.Unit);
        Assert.Equal(CoordinateSpace.Part,distance.Space);
        Assert.Equal(5,distance.Value,8);
        Assert.InRange(Assert.IsType<Point2d>(result.Outputs["start"]).DistanceTo(first),0,1e-8);
        Assert.InRange(Assert.IsType<Point2d>(result.Outputs["end"]).DistanceTo(second),0,1e-8);
        Assert.Equal(Verdict.OK,result.Outputs["verdict"]);
        recipe.Links.RemoveAll(link => link.ToNode == "distance" && link.ToPort == "pose");
        using var withoutOverlay = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed,withoutOverlay.Status);
        Assert.Equal(5,Assert.IsType<Distance>(withoutOverlay.Outputs["distance"]).Value,8);
        Assert.False(withoutOverlay.Outputs.ContainsKey("start"));
        recipe.Nodes.Add(new RecipeNode("otherPose","dbi.input.pose")
            { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(pose.X+1,pose.Y,angle,scale)) });
        recipe.Links.RemoveAll(link => link.ToNode == "second" && link.ToPort == "pose");
        recipe.Links.Add(new("otherPose","value","second","pose"));
        using (var mismatch = await new VisionRuntime(registry).RunAsync(recipe))
        {
            Assert.Equal(GraphRunStatus.Faulted,mismatch.Status);
            Assert.Contains("different fixture transforms",mismatch.Nodes["distance"].Diagnostic);
            Assert.False(mismatch.Outputs.ContainsKey("distance"));
        }
        int otherIndex = recipe.Nodes.FindIndex(node => node.Id == "otherPose");
        recipe.Nodes[otherIndex] = recipe.Nodes[otherIndex] with
            { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(pose.X,pose.Y,angle+360,scale)) };
        using (var equivalent = await new VisionRuntime(registry).RunAsync(recipe))
            Assert.Equal(GraphRunStatus.Completed,equivalent.Status);
        recipe.Nodes.Add(new RecipeNode("displayPose","dbi.input.pose")
            { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(pose.X,pose.Y,angle,scale*1.1)) });
        recipe.Links.Add(new("displayPose","value","distance","pose"));
        using var wrongDisplay = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Faulted,wrongDisplay.Status);
        Assert.Contains("display pose does not match",wrongDisplay.Nodes["distance"].Diagnostic);
        Assert.False(wrongDisplay.Outputs.ContainsKey("distance"));
    }

    [Fact]
    public async Task FixtureSelectionFollowsRotatedAndScaledPart()
    {
        var pose = new Pose2D(100,20,90) { Scale = 2 };
        var first = pose.ToFrame(new(5,10));
        var second = pose.ToFrame(new(15,0));
        BlobMeasurement[] blobs = [new(0,10,20,first.X,first.Y,4),new(1,11,20,second.X,second.Y,4)];
        var registry = ToolBlockCatalog.CreateRegistry();
        registry.Register(new("test.blobs","1",[],[new("blobs",PortType.BlobMeasurements)]),() => new Source(blobs));
        var recipe = new Recipe
        {
            Nodes = { new("source","test.blobs"),new RecipeNode("pose","dbi.input.pose")
                { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(100,20,90,2)) },
                Select("frame",new(BlobSelectionMode.Topmost)),Select("fixture",new(BlobSelectionMode.Topmost,Space:BlobSelectionSpace.Fixture)) },
            Links = { new("source","blobs","frame","blobs"),new("source","blobs","fixture","blobs"),new("pose","value","fixture","pose") },
            Outputs = { new("frameId","frame","id"),new("fixtureId","fixture","id"),new("fixtureX","fixture","fixtureX"),new("fixtureY","fixture","fixtureY") }
        };
        using (var result = await new VisionRuntime(registry).RunAsync(recipe))
        {
            Assert.Equal(GraphRunStatus.Completed,result.Status);
            Assert.Equal(10,result.Outputs["frameId"]);
            Assert.Equal(11,result.Outputs["fixtureId"]);
            Assert.Equal(15,Assert.IsType<double>(result.Outputs["fixtureX"]),8);
            Assert.Equal(0,Assert.IsType<double>(result.Outputs["fixtureY"]),8);
        }
        recipe.Links.RemoveAll(link => link.ToNode == "fixture" && link.ToPort == "pose");
        using var missing = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Faulted,missing.Status);
        Assert.Contains("Connect a pose",missing.Nodes["fixture"].Diagnostic);
        Assert.False(missing.Outputs.ContainsKey("fixtureId"));
    }

    [Theory]
    [InlineData(BlobSelectionMode.Largest,13)]
    [InlineData(BlobSelectionMode.Smallest,12)]
    [InlineData(BlobSelectionMode.Leftmost,10)]
    [InlineData(BlobSelectionMode.Rightmost,13)]
    [InlineData(BlobSelectionMode.Topmost,13)]
    [InlineData(BlobSelectionMode.Bottommost,12)]
    public async Task SelectsBlobByGeometryIndependentOfInputOrder(BlobSelectionMode mode,int expectedId)
    {
        BlobMeasurement[] blobs = [new(0,10,20,10,20,4),new(1,11,40,30,15,4),
            new(2,12,10,20,40,4),new(3,13,40,30,10,4)];
        foreach (var items in new[] { blobs,blobs.Reverse().ToArray() })
        {
            var registry = ToolBlockCatalog.CreateRegistry();
            registry.Register(new("test.blobs","1",[],[new("blobs",PortType.BlobMeasurements)]),() => new Source(items));
            var recipe = new Recipe { Nodes = { new("source","test.blobs"),Select("pick",new(mode)) },
                Links = { new("source","blobs","pick","blobs") },Outputs = { new("id","pick","id") } };
            using var result = await new VisionRuntime(registry).RunAsync(recipe);
            Assert.Equal(GraphRunStatus.Completed,result.Status);
            Assert.Equal(expectedId,result.Outputs["id"]);
        }
    }

    [Fact]
    public async Task SelectsSubpixelCentersAndMeasuresBetweenThem()
    {
        BlobMeasurement[] blobs = [new(0,11,20,10.25,20.5,10),new(1,12,40,13.25,24.5,15)];
        var registry = ToolBlockCatalog.CreateRegistry();
        registry.Register(new("test.blobs","1",[],[new("blobs",PortType.BlobMeasurements)]),() => new Source(blobs));
        var recipe = new Recipe
        {
            Nodes = { new("source","test.blobs"),Select("first",new()),Select("largest",new(BlobSelectionMode.Largest)),new("distance","dbi.distance.pixel"),
                new RecipeNode("calibration","dbi.calibration.planar") { Parameters = JsonSerializer.SerializeToElement(new CalibrationSettings(CalibrationModel.Similarity,
                    [new(0,0,0,0),new(20,0,10,0),new(0,20,0,10)])) },new("calibrated","dbi.distance.calibrated") },
            Links = { new("source","blobs","first","blobs"),new("source","blobs","largest","blobs"),
                new("first","center","distance","point0"),new("largest","center","distance","point1"),
                new("calibration","calibration","calibrated","calibration"),new("first","center","calibrated","edge0"),new("largest","center","calibrated","edge1") },
            Outputs = { new("center","first","center"),new("distance","distance","distance"),new("dx","distance","deltaX"),new("id","largest","id"),new("millimeters","calibrated","distance") }
        };
        using var result = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Equal(new Point2d(10.25,20.5),result.Outputs["center"]);
        Assert.Equal(new Distance(5,"px",CoordinateSpace.Frame),result.Outputs["distance"]);
        Assert.Equal(3d,result.Outputs["dx"]);
        Assert.Equal(12,result.Outputs["id"]);
        Assert.Equal(2.5,Assert.IsType<Distance>(result.Outputs["millimeters"]).Value,8);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task MissingBlobFaultsWithoutProducingPoint(int count)
    {
        var blobs = Enumerable.Range(0,count).Select(i => new BlobMeasurement(i,i,1,i,i,4)).ToArray();
        var registry = ToolBlockCatalog.CreateRegistry();
        registry.Register(new("test.blobs","1",[],[new("blobs",PortType.BlobMeasurements)]),() => new Source(blobs));
        var recipe = new Recipe { Nodes = { new("source","test.blobs"),Select("pick",new(Index:2)) },
            Links = { new("source","blobs","pick","blobs") },Outputs = { new("center","pick","center") } };
        using var result = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Faulted,result.Status);
        Assert.Empty(result.Outputs);
        Assert.Contains(count == 0 ? "No blobs" : "index 2",result.Nodes["pick"].Diagnostic);
    }

    [Fact]
    public async Task FixtureDistanceRejectsUnknownImageProvenance()
    {
        BlobMeasurement[] blobs = [new(0,0,1,2,2,4),new(1,1,1,4,4,4)];
        var registry = ToolBlockCatalog.CreateRegistry();
        registry.Register(new("test.blobs","1",[],[new("blobs",PortType.BlobMeasurements)]),() => new Source(blobs));
        var recipe = new Recipe
        {
            Nodes = { new("source","test.blobs"),new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                Select("first",new()),Select("second",new(Index:1)),new("distance","dbi.distance.fixture") },
            Links = { new("source","blobs","first","blobs"),new("source","blobs","second","blobs"),
                new("pose","value","first","pose"),new("pose","value","second","pose"),
                new("first","fixtureCenter","distance","point0"),new("second","fixtureCenter","distance","point1") },
            Outputs = { new("distance","distance","distance") }
        };
        using var result = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Faulted,result.Status);
        Assert.Contains("known source image",result.Nodes["distance"].Diagnostic);
        Assert.Empty(result.Outputs);
    }

    private static RecipeNode Select(string id,BlobPointSettings settings) =>
        new(id,"dbi.blob.point") { Parameters = JsonSerializer.SerializeToElement(settings) };

    private sealed class Source(BlobMeasurement[] blobs) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["blobs"] = blobs });
    }
}
