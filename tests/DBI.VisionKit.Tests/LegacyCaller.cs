using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class LegacyCaller
{
    private sealed class CropTool : VisionToolBase
    {
        public override string Name => "crop";
        public override string Description => "legacy";
        protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters) => new() { Success = true, ProcessedImage = ApplyRoi(source, parameters) };
    }
    [Fact]
    public async Task InputRemainsOwnedByCallerAndLegacyCropRemainsLocal()
    {
        using var source = new Mat(70,100,MatType.CV_8UC1,Scalar.Black);
        source.Set(20,27,(byte)123);
        var p = new VisionParameters(); p.AddRoi(20,14,30,34);
        var tool = new CropTool();
        var r = await tool.ExecuteAsync(source,p);
        using (var crop = r.ProcessedImage!) Assert.Equal(123,crop.At<byte>(6,7));
        Assert.Equal(123,source.At<byte>(20,27));
    }
}

public class FrameCropContract
{
    [Fact]
    public void CropIntersectsAndMapsLocalCoordinatesOnce()
    {
        using var input = new Mat(70,100,MatType.CV_8UC1,Scalar.Black);
        using var frame = Frame.CopyOf(input, "frame-a");
        using var crop = frame.Crop(new Rect(-2, 14, 30, 34));
        Assert.Equal(new Rect(0,14,28,34),crop.Bounds);
        Assert.Equal(new Point(7,20),crop.ToFrame(new Point(7,6)));
        Assert.Throws<InvalidRegionException>(() => frame.Crop(new Rect(100,0,1,1)));
        using var pixel = frame.Crop(new Rect(99,69,1,1));
        Assert.Equal(new Point(99,69),pixel.ToFrame(new Point(0,0)));
    }
}
