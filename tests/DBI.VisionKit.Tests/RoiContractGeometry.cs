using DBI.VisionKit.Core;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class RoiContractGeometry
{
    [Theory]
    [InlineData(20,14,30,34,7,6,27,20)]
    [InlineData(60,15,30,34,8,7,68,22)]
    [InlineData(-3,-2,4,3,0,0,0,0)]
    public void CropMapsCoordinates(int x,int y,int w,int h,int localX,int localY,int frameX,int frameY)
    {
        using var image = new Mat(70,100,MatType.CV_8UC1,Scalar.Black);
        image.Set(frameY,frameX,(byte)191);
        using var frame = Frame.CopyOf(image, "id");
        using var crop = frame.Crop(new Rect(x,y,w,h));
        Assert.Equal(new Point(frameX,frameY),crop.ToFrame(new Point(localX,localY)));
        Assert.Equal(191,crop.Pixels.At<byte>(localY,localX));
    }
    [Fact]
    public void RejectsEmptyOutsideAndIncomplete()
    {
        using var image = new Mat(10,10,MatType.CV_8UC1,Scalar.Black);
        using var frame = Frame.CopyOf(image, "id");
        Assert.Throws<InvalidRegionException>(() => frame.Crop(new Rect(0,0,0,2)));
        Assert.Throws<InvalidRegionException>(() => frame.Crop(new Rect(-3,0,2,2)));
        Assert.Contains("IncompleteRegion",Assert.Throws<InvalidRegionException>(() => frame.Crop(new Rect(-1,0,2,2),true)).Message);
        using var one = frame.Crop(new Rect(-1,0,2,2));
        Assert.Equal(1,one.Pixels.Width);
    }
}
