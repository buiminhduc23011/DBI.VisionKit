using DBI.VisionKit.Core;
using DBI.VisionKit.Tools.Caliper;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class CaliperPairSelection
{
    [Theory]
    [InlineData(SearchDirection.LeftToRight)]
    [InlineData(SearchDirection.RightToLeft)]
    [InlineData(SearchDirection.TopToBottom)]
    [InlineData(SearchDirection.BottomToTop)]
    public void SelectsExpectedWidthAndPolarityInScanOrder(SearchDirection direction)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        bool reverse = direction is SearchDirection.RightToLeft or SearchDirection.BottomToTop;
        using var bars = new Mat(20,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(bars,new Rect(8,0,12,20),Scalar.White,-1);
        Cv2.Rectangle(bars,new Rect(40,0,22,20),Scalar.White,-1);
        Cv2.Rectangle(bars,new Rect(74,0,19,20),new Scalar(55),-1);
        using var image = new Mat();
        if (horizontal) bars.CopyTo(image); else Cv2.Transpose(bars,image);
        var tool = new CaliperTool { CenterLineOnly = true };
        var settings = new VisionParameters { FirstPolarity = EdgePolarity.DarkToLight, SecondPolarity = EdgePolarity.LightToDark,
            ExpectedWidth = 19, MinimumContrast = 80, CannyLowThreshold = 10, CannyHighThreshold = 20, SearchDirection = direction };
        var result = tool.Execute(image,settings);
        using var overlay = result.ProcessedImage;
        Assert.True(result.Success,result.ErrorMessage);
        Assert.Equal(22,result.MeasuredDistance);
        var coordinates = result.EdgePoints!.Select(p => horizontal ? p.X : p.Y);
        Assert.Equal(reverse ? new[] {61,39} : new[] {39,61},coordinates);

        settings.MinimumContrast = 0;
        result = tool.Execute(image,settings);
        using var weakOverlay = result.ProcessedImage;
        Assert.Equal(19,result.MeasuredDistance);

        settings.FirstPolarity = EdgePolarity.LightToDark;
        settings.SecondPolarity = EdgePolarity.DarkToLight;
        settings.ExpectedWidth = 20;
        result = tool.Execute(image,settings);
        using var gapOverlay = result.ProcessedImage;
        Assert.Equal(20,result.MeasuredDistance);
    }
    [Theory]
    [InlineData(SearchDirection.LeftToRight)]
    [InlineData(SearchDirection.RightToLeft)]
    [InlineData(SearchDirection.TopToBottom)]
    [InlineData(SearchDirection.BottomToTop)]
    public void SelectsFirstLastAndStrongestInScanOrder(SearchDirection direction)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        bool reverse = direction is SearchDirection.RightToLeft or SearchDirection.BottomToTop;
        using var bars = new Mat(20,80,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(bars,new Rect(10,0,10,20),new Scalar(90),-1);
        Cv2.Rectangle(bars,new Rect(30,0,10,20),new Scalar(240),-1);
        Cv2.Rectangle(bars,new Rect(50,0,10,20),new Scalar(150),-1);
        using var image = new Mat();
        if (horizontal) bars.CopyTo(image); else Cv2.Transpose(bars,image);
        var tool = new CaliperTool { CenterLineOnly = true };
        var settings = new VisionParameters { FirstPolarity = EdgePolarity.DarkToLight,
            SecondPolarity = EdgePolarity.LightToDark, CannyLowThreshold = 10, CannyHighThreshold = 20,
            SearchDirection = direction };
        foreach (var (selection, expected) in new[] {
            (EdgePairSelection.First, reverse ? 49 : 9),
            (EdgePairSelection.Last, reverse ? 9 : 49),
            (EdgePairSelection.Strongest, 29) })
        {
            settings.PairSelection = selection;
            var result = tool.Execute(image,settings);
            using var overlay = result.ProcessedImage;
            Assert.True(result.Success,result.ErrorMessage);
            var positions = result.EdgePoints!.Select(p => horizontal ? p.X : p.Y).OrderBy(p => p).ToArray();
            Assert.Equal(new[] { expected, expected + 10 }, positions);
        }
    }
}
