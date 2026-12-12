using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.Tools.Caliper;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class CaliperProjectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedMeasurementRetainsDiagnosticProfileWithoutPublishingOutputs(bool unmatchedPolarity)
    {
        using var pixels = new Mat(40,60,MatType.CV_8UC1,Scalar.Black);
        if (unmatchedPolarity) Cv2.Rectangle(pixels,new Rect(15,0,20,40),Scalar.White,-1);
        using var frame = Frame.CopyOf(pixels,"failure");
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,60,40) with { Space = CoordinateSpace.Part },SearchDirection.LeftToRight,50,150)
            { UseProjection = true, FirstPolarity = unmatchedPolarity ? EdgePolarity.LightToDark : EdgePolarity.Any,
                SecondPolarity = unmatchedPolarity ? EdgePolarity.LightToDark : EdgePolarity.Any };
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"),new RecipeNode("pose","dbi.input.pose")
                { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("measure","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(scan) } },
            Links = { new("image","frame","measure","frame"),new("pose","value","measure","pose") },
            Outputs = { new("distance","measure","distance"),new("profile","measure","profile") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Faulted,result.Status);
        Assert.Empty(result.Outputs);
        var measurement = result.Nodes["measure"];
        Assert.Contains(unmatchedPolarity ? "No edge pair" : "Less than 2 edges",measurement.Diagnostic);
        var profile = Assert.IsType<CaliperProfile>(measurement.DiagnosticProfile);
        Assert.Equal(60,profile.Intensities.Length);
        Assert.Equal((-1,-1),(profile.FirstEdge,profile.SecondEdge));
        Assert.Equal(unmatchedPolarity ? 255 : 0,profile.Intensities[20]);
        Assert.Equal(unmatchedPolarity ? 2 : 0,profile.CandidateEdges!.Length);
    }

    [Theory]
    [InlineData(SearchDirection.LeftToRight,false)]
    [InlineData(SearchDirection.RightToLeft,false)]
    [InlineData(SearchDirection.TopToBottom,false)]
    [InlineData(SearchDirection.BottomToTop,false)]
    [InlineData(SearchDirection.LeftToRight,true)]
    [InlineData(SearchDirection.RightToLeft,true)]
    [InlineData(SearchDirection.TopToBottom,true)]
    [InlineData(SearchDirection.BottomToTop,true)]
    public async Task AveragingScanWidthFindsEdgesDespiteCenterLineOcclusion(SearchDirection direction,bool constrainPolarity)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        using var pixels = new Mat(60,60,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(pixels,horizontal ? new Rect(15,5,20,50) : new Rect(5,15,50,20),Scalar.White,-1);
        if (horizontal) Cv2.Line(pixels,new Point(0,30),new Point(59,30),Scalar.Black,5);
        else Cv2.Line(pixels,new Point(30,0),new Point(30,59),Scalar.Black,5);
        using var frame = Frame.CopyOf(pixels,"occluded");
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,60,60) with { Space = CoordinateSpace.Part },direction,50,150);
        if (constrainPolarity) scan = scan with { FirstPolarity = EdgePolarity.DarkToLight, SecondPolarity = EdgePolarity.LightToDark, MinimumContrast = 10 };
        Recipe Recipe(bool projection) => new()
        {
            Nodes = { new("image","dbi.frame"),new RecipeNode("pose","dbi.input.pose")
                { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("measure","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(scan with { UseProjection = projection }) } },
            Links = { new("image","frame","measure","frame"),new("pose","value","measure","pose") },
            Outputs = { new("distance","measure","distance"),new("edge0","measure","edge0"),new("edge1","measure","edge1"), new("profile","measure","profile") }
        };
        var runtime = new VisionRuntime(ToolBlockCatalog.CreateRegistry());
        using var center = await runtime.RunAsync(Recipe(false),frame);
        Assert.Equal(GraphRunStatus.Faulted,center.Status);
        using var projected = await runtime.RunAsync(Recipe(true),frame);
        Assert.Equal(GraphRunStatus.Completed,projected.Status);
        Assert.InRange(Assert.IsType<Distance>(projected.Outputs["distance"]).Value,19,21);
        var first = Assert.IsType<Point>(projected.Outputs["edge0"]);
        var last = Assert.IsType<Point>(projected.Outputs["edge1"]);
        Assert.Equal(30,horizontal ? first.Y : first.X);
        Assert.Equal(30,horizontal ? last.Y : last.X);
        Assert.Equal(direction is SearchDirection.LeftToRight or SearchDirection.TopToBottom,
            horizontal ? first.X < last.X : first.Y < last.Y);
        var profile = Assert.IsType<CaliperProfile>(projected.Outputs["profile"]);
        Assert.Equal(60,profile.Intensities.Length);
        Assert.Equal(0,profile.Intensities[0]);
        Assert.InRange(profile.Intensities[(profile.FirstEdge+profile.SecondEdge)/2],150,255);
        Assert.InRange(profile.FirstEdge,14,26);
        Assert.InRange(profile.SecondEdge,33,46);
        Assert.InRange(profile.SecondEdge-profile.FirstEdge,19,21);
        Assert.Equal(new[] { profile.FirstEdge,profile.SecondEdge },profile.CandidateEdges);
    }
}
