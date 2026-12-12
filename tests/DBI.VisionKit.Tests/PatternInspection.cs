using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Tools.Pattern;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class PatternInspection
{
    [Fact]
    public void PresetTemplateMatchesInsideOffsetRoiAndDrawsInFrameCoordinates()
    {
        using var frame = new Mat(60, 80, MatType.CV_8UC3, Scalar.Black);
        var box = new Rect(40, 30, 10, 8);
        Cv2.Rectangle(frame, new Rect(42, 31, 5, 4), Scalar.White, -1);
        frame.Set(35, 41, new Vec3b(110, 110, 110));
        using var template = new Mat(frame, box);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        try
        {
            Cv2.ImWrite(path, template);
            var settings = new VisionParameters { TemplatePath = path };
            settings.AddRoi(20, 15, 40, 35);
            var preset = JsonSerializer.Deserialize<VisionParameters>(JsonSerializer.Serialize(settings))!;
            using var tool = new PatternMatchTool();
            var result = tool.Execute(frame, preset.Clone());
            using var overlay = result.ProcessedImage;
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(new Rect(20, 15, 10, 8), result.MatchLocation);
            Assert.Equal((byte)Scalar.Green.Val1, overlay!.At<Vec3b>(box.Y, box.X).Item1);
            Assert.Equal((byte)0, frame.At<Vec3b>(box.Y, box.X).Item1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SearchOutsideFrameFailsEvenWhenTemplateMatchesInside()
    {
        using var image = new Mat(20, 30, MatType.CV_8UC1, Scalar.White);
        image.Set(0, 0, (byte)0);
        using var template = new Mat(image, new Rect(0, 0, 2, 2));
        using var tool = new PatternMatchTool();
        tool.SetTemplate(template);
        var settings = new VisionParameters();
        settings.AddRoi(-10, 0, 5, 5);
        var result = tool.Execute(image, settings);
        using var overlay = result.ProcessedImage;
        Assert.False(result.Success);
        Assert.Contains("InvalidRegion", result.ErrorMessage);
    }

    [Fact]
    public void DefaultMatcherRejectsFlatTemplate()
    {
        using var image = new Mat(20, 30, MatType.CV_8UC1, Scalar.White);
        using var tool = new PatternMatchTool();
        tool.SetTemplate(image);
        var result = tool.Execute(image, new VisionParameters());
        using var overlay = result.ProcessedImage;
        Assert.False(result.Success);
        Assert.Contains("contrast", result.ErrorMessage);
    }
}
