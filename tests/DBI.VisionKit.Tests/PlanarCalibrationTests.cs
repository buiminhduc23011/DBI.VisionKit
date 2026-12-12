using DBI.VisionKit.Runtime;
using Xunit;

namespace DBI.VisionKit.Tests;

public class PlanarCalibrationTests
{
    [Fact]
    public void SimilarityFitsRotatedKnownPointsAndReportsResidualInPixels()
    {
        // A 90 degree rotation at 2 px/mm, with an inconsistent repeat at the origin.
        var fit = PlanarCalibration.Fit(new(CalibrationModel.Similarity,[
            new(11,20,0,0),new(9,20,0,0),new(10,24,2,0),new(4,20,0,3)]));
        var point = fit.Map(6,22);
        Assert.Equal(1,point.X,10);
        Assert.Equal(2,point.Y,10);
        Assert.Equal(Math.Sqrt(.5),fit.RmsErrorPixels,10);
    }

    [Fact]
    public void AffineFitsSkewReflectionAndNonUniformScale()
    {
        var fit = PlanarCalibration.Fit(new(CalibrationModel.Affine,[
            new(7,9,0,0),new(11,9,2,0),new(10,0,0,3),new(14,0,2,3)]));
        var point = fit.Map(11,3);
        Assert.Equal(1,point.X,10);
        Assert.Equal(2,point.Y,10);
        Assert.Equal(0,fit.RmsErrorPixels,10);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(100000000.0)]
    public void PerspectiveMapsHeldOutMeasurementsAtDifferentDepths(double origin)
    {
        static (double X,double Y) Project(double x,double y) =>
            ((140+4*x+0.4*y)/(1+0.009*y),(80+0.6*x+3*y)/(1+0.009*y));
        var pairs = new List<CalibrationPair>();
        foreach (double x in new[]{0d,25,50})
        foreach (double y in new[]{0d,30,60})
        {
            var pixel = Project(x,y);
            pairs.Add(new(pixel.X,pixel.Y,origin+x,origin+y));
        }
        var fit = PlanarCalibration.Fit(new(CalibrationModel.Perspective,pairs.ToArray()));
        Assert.InRange(fit.RmsErrorPixels,0,1e-4);
        foreach (double y in new[]{7d,53})
        {
            var first = Project(6,y);
            var last = Project(26,y);
            var p = fit.Map(first.X,first.Y);
            var q = fit.Map(last.X,last.Y);
            Assert.InRange(p.DistanceTo(q),19.99999,20.00001);
            Assert.InRange(Math.Abs(origin+y-p.Y),0,1e-5);
            Assert.InRange(Math.Abs(fit.Reproject(origin+26,origin+y).X-last.X),0,1e-5);
        }
    }

    [Fact]
    public void RectifiedRasterSamplesPixelCentersAtUniformWorldPitch()
    {
        static CalibrationPair Pair(double x,double y)
        {
            double w = 1 + y/100;
            return new((20+2*x)/w,(10+2*y)/w,x,y);
        }
        var fit = PlanarCalibration.Fit(new(CalibrationModel.Perspective,[Pair(0,0),Pair(30,0),Pair(0,30),Pair(30,30)]));
        using var source = new OpenCvSharp.Mat(100,100,OpenCvSharp.MatType.CV_8UC1);
        for (int y=0; y<100; y++)
        for (int x=0; x<100; x++) source.Set(y,x,(byte)(x+y));
        using var output = fit.Rectify(source,new(3,5),new(14,11),1.5);
        Assert.Equal((14,11),(output.Width,output.Height));
        foreach (int row in new[]{0,5,10})
        foreach (int col in new[]{0,7,13})
        {
            var point = Pair(3+1.5*col,5+1.5*row);
            Assert.InRange(Math.Abs(output.At<byte>(row,col)-(point.PixelX+point.PixelY)),0,0.6);
        }
    }

    [Fact]
    public void PerspectiveRejectsDegenerateLayoutsAndHorizon()
    {
        var bad = new CalibrationPair[] {new(0,0,0,0),new(1,0,1,0),new(2,0,2,0),new(10,5,10,5),new(10,5,10,5)};
        Assert.Throws<InvalidDataException>(() => PlanarCalibration.Fit(new(CalibrationModel.Perspective,bad)));
        var fit = PlanarCalibration.Fit(new(CalibrationModel.Perspective,[
            new(0,0,0,0),new(10,0,10,0),new(0,5,0,10),new(5,5,10,10)]));
        Assert.Throws<InvalidDataException>(() => fit.Map(0,11));
    }

    [Fact]
    public void CheckerboardFindsInnerCornersAndPhysicalPitch()
    {
        using var image = new OpenCvSharp.Mat(180,240,OpenCvSharp.MatType.CV_8UC3,OpenCvSharp.Scalar.White);
        for (int y=0; y<6; y++)
            for (int x=0; x<8; x++)
                if ((x+y)%2 == 0) OpenCvSharp.Cv2.Rectangle(image,new OpenCvSharp.Rect(24+24*x,18+24*y,24,24),OpenCvSharp.Scalar.Black,-1);
        var pairs = PlanarCalibration.DetectCheckerboard(image,7,5,2.5);
        Assert.Equal(35,pairs.Length);
        var fit = PlanarCalibration.Fit(new(CalibrationModel.Affine,pairs));
        Assert.InRange(fit.RmsErrorPixels,0,0.2);
        var a = fit.Map(40,50);
        var b = fit.Map(88,50);
        Assert.InRange(a.DistanceTo(b),4.98,5.02);
        using var empty = new OpenCvSharp.Mat(100,100,OpenCvSharp.MatType.CV_8UC1,OpenCvSharp.Scalar.Black);
        Assert.Throws<InvalidDataException>(() => PlanarCalibration.DetectCheckerboard(empty,4,3,2.5));
    }

    [Fact]
    public void RejectsInsufficientOrDegenerateCalibration()
    {
        Assert.Throws<InvalidDataException>(() => PlanarCalibration.Fit(new(CalibrationModel.Similarity,[])));
        Assert.Throws<InvalidDataException>(() => PlanarCalibration.Fit(new(CalibrationModel.Similarity,[new(0,0,0,0),new(0,0,1,1)])));
        Assert.Throws<InvalidDataException>(() => PlanarCalibration.Fit(new(CalibrationModel.Affine,[new(0,0,0,0),new(1,0,1,1),new(0,1,2,2)])));
        Assert.Throws<InvalidDataException>(() => PlanarCalibration.Fit(new(CalibrationModel.Affine,[new(0,0,0,0),new(1,1,1,0),new(2,2,0,1)])));
    }
}
