using DBI.VisionKit.Core;
using DBI.VisionKit.Tools.Blob;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class RoiContractAdapter
{
    [Fact]
    public void TwoToolsReportFrameCoordinatesAndPreserveLegacyLocalCoordinates()
    {
        using var image = new Mat(70,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(image,new Rect(27,20,12,15),Scalar.White,-1);
        Cv2.Rectangle(image,new Rect(68,22,10,14),Scalar.White,-1);
        using var frame = Frame.CopyOf(image,"f");
        var p = new VisionParameters { BlurKernelSize=1, MinArea=1 };
        p.AddRoi(20,14,30,34); p.AddRoi(60,15,30,34);
        var tool = new BlobTool();
        var legacy = tool.Execute(image,p);
        using (legacy.ProcessedImage) Assert.Equal(new Rect(7,6,12,15), Assert.Single(legacy.Blobs!).BoundingBox);
        using var resultA = LegacyToolAdapter.Run(tool,frame,p,new Rect(20,14,30,34));
        using var resultB = LegacyToolAdapter.Run(new BlobTool(),frame,p,new Rect(60,15,30,34));
        Assert.Equal(new Rect(27,20,12,15),Assert.Single(resultA.Result.Blobs!).BoundingBox);
        Assert.Equal(new Rect(68,22,10,14),Assert.Single(resultB.Result.Blobs!).BoundingBox);
        Assert.Equal(2,p.RoiRegions.Count);
    }
}

public class RoiContractCaliper
{
    [Theory]
    [InlineData(20,20,20,20)]
    [InlineData(15,15,25,25)]
    public void AdapterUsesCropRatherThanConfiguredFrameSearchRegion(int x,int y,int w,int h)
    {
        using var image = new Mat(100,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(image,new Rect(25,25,10,10),Scalar.White,-1);
        using var frame = Frame.CopyOf(image,"f");
        var tool = new DBI.VisionKit.Tools.Caliper.CaliperTool();
        tool.SetSearchRegion(new Rect(20,20,20,20));
        using var result = LegacyToolAdapter.Run(tool,frame,new VisionParameters(),new Rect(x,y,w,h));
        Assert.True(result.Result.Success,result.Result.ErrorMessage);
        Assert.All(result.Result.EdgePoints!, p => Assert.InRange(p.X,24,35));
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ParameterRoiReturnsCoordinatesInInputImage(bool clipped, bool projection)
    {
        using var image = new Mat(80,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(image,new Rect(25,25,10,10),Scalar.White,-1);
        var parameters = new VisionParameters { CannyLowThreshold = 20, CannyHighThreshold = 40 };
        parameters.SetRoi(clipped ? new Rect(-10,20,55,20) : new Rect(20,20,25,20));
        var tool = new DBI.VisionKit.Tools.Caliper.CaliperTool { CenterLineOnly = true, UseProjection = projection, UseSubpixel = true };
        var result = tool.Execute(image,parameters);
        using var overlay = result.ProcessedImage;
        Assert.True(result.Success,result.ErrorMessage);
        Assert.Equal(new[] { 24,34 }, result.EdgePoints!.Select(p => p.X));
        Assert.All(result.EdgePoints!, p => Assert.Equal(30,p.Y));
        Assert.All(result.SubpixelEdgePoints!, p => Assert.Equal(30,p.Y));
        Assert.InRange(result.SubpixelEdgePoints![0].X,24,25);
        Assert.InRange(result.SubpixelEdgePoints![1].X,34,35);
    }

    [Fact]
    public void AdapterTranslatesSubpixelAndIntegerPointsToFrameCoordinates()
    {
        using var image = new Mat(80,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(image,new Rect(25,25,10,10),Scalar.White,-1);
        using var frame = Frame.CopyOf(image,"f");
        var tool = new DBI.VisionKit.Tools.Caliper.CaliperTool { CenterLineOnly = true, UseSubpixel = true };
        using var result = LegacyToolAdapter.Run(tool,frame,new VisionParameters { CannyLowThreshold = 20, CannyHighThreshold = 40 },new Rect(20,20,25,20));
        Assert.True(result.Result.Success,result.Result.ErrorMessage);
        Assert.Equal(new[] { 24,34 },result.Result.EdgePoints!.Select(p => p.X));
        Assert.InRange(result.Result.SubpixelEdgePoints![0].X,24,25);
        Assert.InRange(result.Result.SubpixelEdgePoints![1].X,34,35);
        Assert.All(result.Result.SubpixelEdgePoints!,p => Assert.Equal(30,p.Y));
    }
}
