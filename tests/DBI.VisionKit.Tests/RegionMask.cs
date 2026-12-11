using DBI.VisionKit.Core;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class RegionMask
{
    [Fact]
    public void IncludesUnionAndExcludeWinsAtImageBoundary()
    {
        var set = new RegionSet(false, new[] {
            Region.Rectangle("a", 0, 0, 5, 5), Region.Rectangle("b", 3, 0, 5, 5),
            Region.Circle("cut", 4, 2, 1, RegionRole.Exclude)
        });
        using var mask = set.CreateMask(8, 6);
        Assert.Equal(255, mask.At<byte>(0, 0));
        Assert.Equal(255, mask.At<byte>(0, 7));
        Assert.Equal(0, mask.At<byte>(2, 4));
        Assert.Equal(0, mask.At<byte>(5, 0));
    }

    [Fact]
    public void ShapeRoundTripAndPartTranslation()
    {
        var shapes = new[] { Region.Rectangle("r", 1, 1, 3, 2), Region.RotatedRectangle("rr", 3, 3, 3, 2, 30), Region.Circle("c", 3, 3, 2), Region.Ellipse("e", 3, 3, 2, 1, 30), Region.Polygon("p", new[] {new Point2d(1,1), new Point2d(4,1), new Point2d(2,4)}) };
        foreach (var shape in shapes)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(shape);
            var loaded = System.Text.Json.JsonSerializer.Deserialize<Region>(json)!;
            Assert.Equal(shape.Kind, loaded.Kind);
            using var original = new RegionSet(false, new[] { loaded with { Space = CoordinateSpace.Part } }).CreateMask(16, 16, new Pose2D(2, 0, 0));
            using var baseline = new RegionSet(false, new[] { loaded }).CreateMask(16, 16);
            Assert.Equal(baseline.At<byte>(3, 3), original.At<byte>(3, 5));
        }
    }

    [Fact]
    public void SelfIntersectingPolygonIsRejected()
    {
        Assert.Throws<ArgumentException>(() => Region.Polygon("bad", new[] {new Point2d(1,1),new Point2d(5,5),new Point2d(1,5),new Point2d(5,1)}));
    }
}

public class RegionMaskRotation
{
    [Fact]
    public void PartPolygonRotatesAboutOriginWithoutMutatingRecipe()
    {
        var region = Region.Polygon("p", new[] {new Point2d(1,1),new Point2d(4,1),new Point2d(1,3)}) with { Space = CoordinateSpace.Part };
        using var mask = new RegionSet(false, new[] {region}).CreateMask(10,10,new Pose2D(6,1,90));
        Assert.Equal(255,mask.At<byte>(3,5));
        Assert.Equal(0,mask.At<byte>(5,5));
        Assert.Equal(1,region.Vertices[0].X);
        Assert.Throws<InvalidOperationException>(() => new RegionSet(false,new[] {region}).CreateMask(10,10));
    }
    [Fact]
    public void EmptyIncludeAndFullFrameAreExplicit()
    {
        var outside = Region.Rectangle("outside",20,20,2,2);
        Assert.Contains("EmptyRegion",Assert.Throws<InvalidOperationException>(() => new RegionSet(false,new[] {outside}).CreateMask(4,4)).Message);
        using var mask = new RegionSet(true,new[] {Region.Rectangle("x",0,0,1,1,RegionRole.Exclude)}).CreateMask(4,4);
        Assert.Equal(0,mask.At<byte>(0,0));
        Assert.Equal(255,mask.At<byte>(3,3));
    }
}

public class RegionMaskSmallPolygon
{
    [Fact]
    public void SmallNonCollinearPolygonIsValidButCollinearIsNot()
    {
        Region.Polygon("small",new[] {new Point2d(0,0),new Point2d(0.000001,0),new Point2d(0,0.000001)});
        Assert.Throws<ArgumentException>(() => Region.Polygon("line",new[] {new Point2d(0,0),new Point2d(1,1),new Point2d(2,2)}));
    }
}

public class RegionMaskTranslatedPolygon
{
    [Theory]
    [InlineData(0,0.00001)]
    [InlineData(1000,0.00001)]
    [InlineData(100000000,1)]
    public void TranslationDoesNotMakeTriangleDegenerate(double origin,double side)
    {
        Region.Polygon("p",new[] {new Point2d(origin,origin),new Point2d(origin+side,origin),new Point2d(origin,origin+side)});
    }
}

public class RegionMaskRectangles
{
    [Fact]
    public void FractionalAndClippedRectanglesMatchPixelCenterRule()
    {
        var regions = new[] { Region.Rectangle("a",-1.2,0.4,4.5,3.2), Region.Rectangle("b",2,2,4,4), Region.Rectangle("cut",2.2,1.5,1.5,3,RegionRole.Exclude) };
        using var mask=new RegionSet(false,regions).CreateMask(6,5);
        for(int y=0;y<5;y++) for(int x=0;x<6;x++)
        {
            var p=new Point2d(x,y);
            var expected=regions.Take(2).Any(r=>r.Contains(p)) && !regions[2].Contains(p);
            Assert.Equal(expected ? 255 : 0,mask.At<byte>(y,x));
        }
    }
}
