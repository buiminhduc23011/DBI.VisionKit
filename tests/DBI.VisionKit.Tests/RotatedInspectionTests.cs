using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class RotatedInspectionTests
{
    [Theory]
    [InlineData(-90)]
    [InlineData(-30)]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(0,75)]
    [InlineData(-30,80)]
    [InlineData(45,125)]
    [InlineData(90,150)]
    public async Task TrainedOriginScanDirectionAndEndpointsFollowThePart(int angle,int percent = 100)
    {
        using var reference = new Mat(100,130,MatType.CV_8UC1,Scalar.All(20));
        Cv2.Rectangle(reference,new Rect(17,14,6,17),Scalar.White,-1);
        Cv2.Circle(reference,new Point(32,16),4,Scalar.All(170),-1);
        Cv2.Rectangle(reference,new Rect(26,26,13,4),Scalar.All(130),-1);
        Cv2.Rectangle(reference,new Rect(58,20,20,25),Scalar.White,-1);
        var taught = new Rect(14,10,28,24);
        using var template = new Mat(reference,taught);
        var inspection = new CaliperInspection();
        var scan = Region.Rectangle("scan",35,15,38,9) with { Space = CoordinateSpace.Part };
        var recipe = inspection.Create(template.ImEncode(".png"),new(taught.X,taught.Y,0.8) { AngleLimit = 180, AngleStep = 15,
            MinScalePercent = Math.Min(100,percent), MaxScalePercent = Math.Max(100,percent), ScaleStepPercent = 10 },
            new(scan,SearchDirection.LeftToRight,50,150),new(18,22));
        var expected = new Pose2D(100,90,angle) { Scale = percent/100d };
        var translate = expected.ToFrame(new(-taught.X,-taught.Y));
        double a = angle*Math.PI/180;
        using var matrix = Mat.FromArray(new double[,] { {expected.Scale*Math.Cos(a),-expected.Scale*Math.Sin(a),translate.X},{expected.Scale*Math.Sin(a),expected.Scale*Math.Cos(a),translate.Y} });
        using var rotated = new Mat();
        Cv2.WarpAffine(reference,rotated,matrix,new Size(240,220),InterpolationFlags.Linear,BorderTypes.Constant,Scalar.All(20));
        using var frame = Frame.CopyOf(rotated,"rotated");
        using var result = await inspection.RunAsync(recipe,frame);
        Assert.True(result.Status == GraphRunStatus.Completed,string.Join(", ",result.Nodes.Values.Select(n => n.Diagnostic)));
        var pose = Assert.IsType<Pose2D>(result.Nodes["locate"].Outputs["pose"]);
        Assert.Equal(expected,pose);
        var outputs = result.Nodes["measure"].Outputs;
        var normalized = Assert.IsType<Distance>(outputs["partDistance"]);
        var measured = Assert.IsType<Distance>(outputs["distance"]);
        Assert.Equal(("part-px",CoordinateSpace.Part),(normalized.Unit,normalized.Space));
        Assert.InRange(normalized.Value,19,21);
        Assert.Equal(normalized.Value*expected.Scale,measured.Value,8);
        Assert.Equal(percent == 100 ? Verdict.OK : Verdict.NG,result.Nodes["judge"].Outputs["verdict"]);
        static Point2d PointValue(object? value) => value switch { Point p => new(p.X,p.Y), Point2d p => p, _ => throw new InvalidOperationException("Expected point") };
        var first = PointValue(outputs["edge0"]);
        var last = PointValue(outputs["edge1"]);
        var partFirst = expected.ToPart(new(first.X,first.Y));
        var partLast = expected.ToPart(new(last.X,last.Y));
        Assert.InRange(partFirst.X,42,45);
        Assert.InRange(partLast.X,62,65);
        Assert.InRange(partFirst.Y,18.2,19.8);
        Assert.InRange(partLast.Y,18.2,19.8);
    }
}
