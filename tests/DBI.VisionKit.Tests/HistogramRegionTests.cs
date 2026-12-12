using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class HistogramRegionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolygonOutsideImageReportsFaultAndPartialOverlapIsMeasured(bool outside)
    {
        using var pixels = new Mat(4,4,MatType.CV_8UC1,new Scalar(42));
        using var frame = Frame.CopyOf(pixels,"region");
        var vertices = outside
            ? new[] { new Point2d(10,10),new Point2d(12,10),new Point2d(10,12) }
            : new[] { new Point2d(-2,-2),new Point2d(2,-2),new Point2d(2,2),new Point2d(-2,2) };
        var settings = new HistogramSettings { UseRoi = true, PolygonRegion = Region.Polygon("area",vertices) };
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("histogram","dbi.histogram")
                { Parameters = JsonSerializer.SerializeToElement(settings) } },
            Links = { new("image","frame","histogram","frame") },
            Outputs = { new("count","histogram","count"), new("mean","histogram","mean") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        if (outside)
        {
            Assert.Equal(GraphRunStatus.Faulted,result.Status);
            Assert.Contains("contains no pixels",result.Nodes["histogram"].Diagnostic);
            Assert.Empty(result.Outputs);
        }
        else
        {
            Assert.Equal(GraphRunStatus.Completed,result.Status);
            Assert.Equal(9,Convert.ToInt32(result.Outputs["count"]));
            Assert.Equal(42,Convert.ToDouble(result.Outputs["mean"]));
        }
    }
}
