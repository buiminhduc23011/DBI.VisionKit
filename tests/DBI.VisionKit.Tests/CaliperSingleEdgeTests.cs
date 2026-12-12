using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class CaliperSingleEdgeTests
{
    [Theory]
    [InlineData(SearchDirection.LeftToRight,false)]
    [InlineData(SearchDirection.RightToLeft,true)]
    [InlineData(SearchDirection.TopToBottom,false)]
    [InlineData(SearchDirection.BottomToTop,true)]
    public async Task FindsSingleEdgeInScanDirectionAndRejectsWrongPolarity(SearchDirection direction,bool reverse)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        using var pixels = new Mat(60,60,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(pixels,horizontal ? new Rect(30,0,30,60) : new Rect(0,30,60,30),Scalar.White,-1);
        using var frame = Frame.CopyOf(pixels,"single");
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,60,60) with { Space = CoordinateSpace.Part },direction,20,60)
            { FirstPolarity = reverse ? EdgePolarity.LightToDark : EdgePolarity.DarkToLight, UseProjection = true, UseSubpixel = true, MinimumContrast = 10 };
        Recipe Build(ScanSettings settings) => new()
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("edge","dbi.caliper.edge") { Parameters = JsonSerializer.SerializeToElement(settings) } },
            Links = { new("image","frame","edge","frame"),new("pose","value","edge","pose") },
            Outputs = { new("point","edge","edge"),new("profile","edge","profile") }
        };
        var runtime = new VisionRuntime(ToolBlockCatalog.CreateRegistry());
        using var result = await runtime.RunAsync(Build(scan),frame);
        Assert.True(result.Status == GraphRunStatus.Completed,string.Join("; ",result.Nodes.Values.Select(n => n.Diagnostic)));
        var point = Assert.IsType<Point2d>(result.Outputs["point"]);
        Assert.InRange(horizontal ? point.X : point.Y,29,30);
        var profile = Assert.IsType<CaliperProfile>(result.Outputs["profile"]);
        Assert.Single(profile.CandidateEdges!);
        var peak = Assert.Single(profile.Peaks!);
        Assert.Equal(scan.FirstPolarity,peak.Polarity);
        Assert.Equal(255,peak.Contrast);
        Assert.Equal(profile.FirstPosition,peak.Position);
        Assert.True(profile.FirstEdge >= 0);
        Assert.Equal(-1,profile.SecondEdge);
        using var wrong = await runtime.RunAsync(Build(scan with { FirstPolarity = reverse ? EdgePolarity.DarkToLight : EdgePolarity.LightToDark }),frame);
        Assert.Equal(GraphRunStatus.Faulted,wrong.Status);
        Assert.Contains("No edge matches",wrong.Nodes["edge"].Diagnostic);
        Assert.Single(Assert.IsType<CaliperProfile>(wrong.Nodes["edge"].DiagnosticProfile).Peaks!);
        Assert.Empty(wrong.Outputs);
    }
}
