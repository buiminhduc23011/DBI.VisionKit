using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.Tools.Caliper;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class CaliperSubpixelTests
{
    [Fact]
    public async Task SubpixelEdgesFollowRotatedScaledPose()
    {
        using var reference = new Mat(30,70,MatType.CV_8UC1);
        for (int y = 0; y < reference.Height; y++)
        for (int x = 0; x < reference.Width; x++)
        {
            double coverage = Math.Clamp(x + 0.5 - 20.25,0,1) - Math.Clamp(x + 0.5 - 45.75,0,1);
            reference.Set(y,x,(byte)Math.Round(255*coverage));
        }
        using var transform = Mat.FromArray(new double[,] { {0,-1.5,90},{1.5,0,10} });
        using var image = new Mat();
        Cv2.WarpAffine(reference,image,transform,new Size(130,130),InterpolationFlags.Linear);
        using var frame = Frame.CopyOf(image,"transformed");
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,70,30) with { Space = CoordinateSpace.Part },SearchDirection.LeftToRight,20,60)
            { UseProjection = true, UseSubpixel = true };
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"),new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(90,10,90,1.5)) },
                new RecipeNode("caliper","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(scan) } },
            Links = { new("image","frame","caliper","frame"),new("pose","value","caliper","pose") },
            Outputs = { new("part","caliper","partDistance"),new("pixels","caliper","distance"),new("first","caliper","edge0") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.InRange(Assert.IsType<Distance>(result.Outputs["part"]).Value,25.1,25.9);
        Assert.InRange(Assert.IsType<Distance>(result.Outputs["pixels"]).Value,37.65,38.85);
        var point = Assert.IsType<Point2d>(result.Outputs["first"]);
        Assert.InRange(point.X,67.4,67.6);
        Assert.InRange(point.Y,40.0,40.8);
    }

    [Theory]
    [InlineData(30, 1.0)]
    [InlineData(-20, 1.2)]
    public async Task IntegerScanEdgesKeepPrecisionAfterFixtureTransform(double angle, double scale)
    {
        using var reference = new Mat(30,70,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(reference,new Rect(20,0,25,30),Scalar.White,-1);
        double radians = angle * Math.PI / 180;
        double c = scale * Math.Cos(radians), s = scale * Math.Sin(radians);
        using var transform = Mat.FromArray(new double[,] { {c,-s,60},{s,c,60} });
        using var image = new Mat();
        Cv2.WarpAffine(reference,image,transform,new Size(170,170),InterpolationFlags.Linear);
        using var frame = Frame.CopyOf(image,"transformed");
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,70,30) with { Space = CoordinateSpace.Part },SearchDirection.LeftToRight,20,60)
            { UseProjection = true };
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"),new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings(60,60,angle,scale)) },
                new RecipeNode("caliper","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(scan) },new("between","dbi.distance.pixel") },
            Links = { new("image","frame","caliper","frame"),new("pose","value","caliper","pose"),
                new("caliper","edge0","between","point0"),new("caliper","edge1","between","point1") },
            Outputs = { new("distance","caliper","distance"),new("first","caliper","edge0"),new("last","caliper","edge1"),new("between","between","distance") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        var first = Assert.IsType<Point2d>(result.Outputs["first"]);
        var last = Assert.IsType<Point2d>(result.Outputs["last"]);
        double distance = Assert.IsType<Distance>(result.Outputs["distance"]).Value;
        Assert.InRange(Math.Abs(first.DistanceTo(last)-distance),0,1e-9);
        Assert.InRange(Math.Abs(Assert.IsType<Distance>(result.Outputs["between"]).Value-distance),0,1e-9);
    }

    [Theory]
    [InlineData(SearchDirection.LeftToRight)]
    [InlineData(SearchDirection.RightToLeft)]
    [InlineData(SearchDirection.TopToBottom)]
    [InlineData(SearchDirection.BottomToTop)]
    public async Task RefinesFractionalEdgesInBothScanDirections(SearchDirection direction)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        using var pixels = new Mat(horizontal ? 30 : 70,horizontal ? 70 : 30,MatType.CV_8UC1);
        for (int y = 0; y < pixels.Height; y++)
        for (int x = 0; x < pixels.Width; x++)
        {
            int position = horizontal ? x : y;
            double coverage = Math.Clamp(position + 0.5 - 20.25,0,1) - Math.Clamp(position + 0.5 - 45.75,0,1);
            pixels.Set(y,x,(byte)Math.Round(255*coverage));
        }
        using var frame = Frame.CopyOf(pixels,"fractional");
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,pixels.Width,pixels.Height) with { Space = CoordinateSpace.Part },direction,20,60)
            { UseProjection = true, UseSubpixel = true };
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"),new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("caliper","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(scan) },
                new RecipeNode("calibration","dbi.calibration.planar") { Parameters = JsonSerializer.SerializeToElement(new CalibrationSettings(CalibrationModel.Similarity,
                    [new(0,0,0,0),new(20,0,10,0),new(0,20,0,10)])) },new("metric","dbi.distance.calibrated") },
            Links = { new("image","frame","caliper","frame"),new("pose","value","caliper","pose"),
                new("calibration","calibration","metric","calibration"),new("caliper","edge0","metric","edge0"),new("caliper","edge1","metric","edge1") },
            Outputs = { new("distance","caliper","distance"),new("first","caliper","edge0"),new("last","caliper","edge1"),
                new("profile","caliper","profile"),new("mm","metric","distance") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        var first = Assert.IsType<Point2d>(result.Outputs["first"]);
        var last = Assert.IsType<Point2d>(result.Outputs["last"]);
        var positions = new[] { horizontal ? first.X : first.Y,horizontal ? last.X : last.Y }.Order().ToArray();
        Assert.InRange(positions[0],20.15,20.35);
        Assert.InRange(positions[1],45.65,45.85);
        Assert.InRange(Assert.IsType<Distance>(result.Outputs["distance"]).Value,25.3,25.7);
        Assert.InRange(Assert.IsType<Distance>(result.Outputs["mm"]).Value,12.65,12.85);
        var profile = Assert.IsType<CaliperProfile>(result.Outputs["profile"]);
        Assert.NotNull(profile.FirstPosition);
        Assert.NotNull(profile.SecondPosition);
        Assert.True(profile.FirstPosition < profile.SecondPosition);
    }
}
