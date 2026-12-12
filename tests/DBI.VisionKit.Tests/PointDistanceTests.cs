using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class PointDistanceTests
{
    [Theory]
    [InlineData(10,20,13,24,5,3,4)]
    [InlineData(13,24,10,20,5,-3,-4)]
    [InlineData(10,20,10,20,0,0,0)]
    public async Task MeasuresTwoPixelPointsAndSignedOffsets(int x0,int y0,int x1,int y1,double distance,double dx,double dy)
    {
        var registry = ToolBlockCatalog.CreateRegistry();
        registry.Register(new("test.points","1",[],[new("start",PortType.Point,Unit:"px"),new("end",PortType.Point,Unit:"px")]),
            () => new Points(new(x0,y0),new(x1,y1)));
        var recipe = new Recipe
        {
            Nodes = { new("points","test.points"),new("measure","dbi.distance.pixel") },
            Links = { new("points","start","measure","point0"),new("points","end","measure","point1") },
            Outputs = { new("distance","measure","distance"),new("dx","measure","deltaX"),new("dy","measure","deltaY") }
        };
        using var result = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Equal(new Distance(distance,"px",CoordinateSpace.Frame),result.Outputs["distance"]);
        Assert.Equal(dx,result.Outputs["dx"]);
        Assert.Equal(dy,result.Outputs["dy"]);
    }

    private sealed class Points(Point start,Point end) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["start"] = start,["end"] = end });
    }
}
