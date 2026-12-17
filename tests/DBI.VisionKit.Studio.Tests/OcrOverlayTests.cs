using DBI.VisionKit.Core;
using DBI.VisionKit.Tools.Ocr;
using OpenCvSharp;
using Xunit;

public class OcrOverlayTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsLightCaptionsOnTexturedMidtones(bool gradient)
    {
        using var tool = new OcrTool();
        using var input = new Mat(500, 640, MatType.CV_8UC3, Scalar.Black);
        var settings = new VisionParameters();
        settings.SetRoi(new Rect(200, 100, 400, 390));
        using var crop = new Mat(input, settings.GetRoiRect());
        crop.SetTo(Scalar.All(156));
        if (gradient)
            for (int y = 0; y < crop.Height; y++)
                Cv2.Line(crop, new Point(0, y), new Point(crop.Width - 1, y), Scalar.All(175 - y * 70 / crop.Height));
        for (int y = 0; y < crop.Height; y += 25)
            for (int x = 0; x < crop.Width; x += 48)
                Cv2.Ellipse(crop, new Point(x, y), new Size(19, 5), -28, 0, 360, Scalar.All(136), 2);
        Cv2.PutText(crop, "Day 1", new Point(100, 154), HersheyFonts.HersheySimplex, 1.8, Scalar.White, 3, LineTypes.AntiAlias);
        Cv2.PutText(crop, "63/100K", new Point(45, 230), HersheyFonts.HersheySimplex, 2, Scalar.White, 3, LineTypes.AntiAlias);
        var result = tool.Execute(input, settings);
        using var overlay = result.ProcessedImage;
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("Day", result.Text);
        Assert.Contains("63/100K", result.Text);
        using var green = new Mat();
        Cv2.InRange(overlay!, new Scalar(0, 140, 0), new Scalar(130, 255, 90), green);
        var bounds = Cv2.BoundingRect(green);
        Assert.InRange(bounds.X, 230, 260);
        Assert.InRange(bounds.Y, 195, 225);
    }

    [Fact]
    public void WordBoxesUseOriginalCoordinatesAndLeaveInputIntact()
    {
        using var tool = new OcrTool();
        using var input = new Mat(360, 900, MatType.CV_8UC3, Scalar.White);
        Cv2.PutText(input, "LOT   842100", new Point(320, 245), HersheyFonts.HersheySimplex, 2, Scalar.Black, 4);
        using var original = input.Clone();
        var settings = new VisionParameters { UseRoi = true };
        settings.SetRoi(new Rect(260, 150, 600, 150));
        var result = tool.Execute(input, settings);
        using var overlay = result.ProcessedImage;
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("842100", result.Text);
        Assert.Equal(input.Size(), overlay!.Size());
        Assert.Equal(0, Cv2.Norm(original, input));
        using var green = new Mat();
        Cv2.InRange(overlay, new Scalar(0, 140, 0), new Scalar(130, 255, 90), green);
        Cv2.FindContours(green, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        Assert.Equal(2, contours.Length);
        Assert.All(contours, c => Assert.True(Cv2.BoundingRect(c).X > 300 && Cv2.BoundingRect(c).Y > 180));
    }
}
