using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class CaliperFilteredProfileTests
{
    [Theory]
    [InlineData(SearchDirection.LeftToRight)]
    [InlineData(SearchDirection.RightToLeft)]
    [InlineData(SearchDirection.TopToBottom)]
    [InlineData(SearchDirection.BottomToTop)]
    public async Task GaussianDerivativeFindsBroadEdgesAndPreservesSignedProfile(SearchDirection direction)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        using var sharp = new Mat(30,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(sharp,new Rect(25,0,50,30),Scalar.White,-1);
        using var blurred = new Mat();
        Cv2.GaussianBlur(sharp,blurred,new Size(0,0),5);
        using var pixels = new Mat();
        if (horizontal) blurred.CopyTo(pixels); else Cv2.Transpose(blurred,pixels);
        using var frame = Frame.CopyOf(pixels,"broad");
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,pixels.Width,pixels.Height) with { Space = CoordinateSpace.Part },direction,20,60)
            { UseProjection = true, UseSubpixel = true, FirstPolarity = EdgePolarity.DarkToLight, SecondPolarity = EdgePolarity.LightToDark,
                MinimumContrast = 60, FilterHalfSize = 16 };
        Recipe Build(ScanSettings settings) => new()
        {
            Nodes = { new("image","dbi.frame"),new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("measure","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(settings) } },
            Links = { new("image","frame","measure","frame"),new("pose","value","measure","pose") },
            Outputs = { new("distance","measure","distance"),new("profile","measure","profile") }
        };
        var runtime = new VisionRuntime(ToolBlockCatalog.CreateRegistry());
        using var result = await runtime.RunAsync(Build(scan),frame);
        Assert.True(result.Status == GraphRunStatus.Completed,string.Join("; ",result.Nodes.Values.Select(n => n.Diagnostic)));
        Assert.InRange(Assert.IsType<Distance>(result.Outputs["distance"]).Value,49,51);
        var profile = Assert.IsType<CaliperProfile>(result.Outputs["profile"]);
        Assert.Equal(100,profile.EdgeResponse!.Length);
        Assert.InRange(profile.EdgeResponse[profile.FirstEdge],60,255);
        Assert.InRange(profile.EdgeResponse[profile.SecondEdge],-255,-60);
        var first = Assert.Single(profile.Peaks!,peak => peak.Index == profile.FirstEdge);
        var second = Assert.Single(profile.Peaks!,peak => peak.Index == profile.SecondEdge);
        Assert.Equal(EdgePolarity.DarkToLight,first.Polarity);
        Assert.Equal(EdgePolarity.LightToDark,second.Polarity);
        Assert.Equal(profile.EdgeResponse[first.Index],first.Contrast,8);
        Assert.Equal(-profile.EdgeResponse[second.Index],second.Contrast,8);
        Assert.InRange(first.Position,first.Index-0.5,first.Index+0.5);
        using var canny = await runtime.RunAsync(Build(scan with { FilterHalfSize = 0 }),frame);
        Assert.Equal(GraphRunStatus.Faulted,canny.Status);
    }
}
