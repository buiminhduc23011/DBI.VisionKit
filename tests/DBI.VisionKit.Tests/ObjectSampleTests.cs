using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class ObjectSampleTests
{
    private static readonly Scalar Red = new(24, 32, 212);
    private static readonly Rect TeachBox = new(13, 22, 55, 55);

    private static Frame Examples()
    {
        using var image = new Mat(150, 330, MatType.CV_8UC3, Scalar.White);
        Cv2.Circle(image, new(40, 50), 22, Red, -1);
        // The next two overlap slightly and would be a single connected component.
        Cv2.Circle(image, new(120, 50), 22, Scalar.Blue, -1);
        Cv2.Circle(image, new(160, 50), 22, Red, -1);
        Cv2.Rectangle(image, new Rect(218, 27, 45, 45), Red, -1);
        Cv2.Circle(image, new(301, 64), 6, Red, -1);
        Cv2.Circle(image, new(152, 113), 22, Red, -1);
        return Frame.CopyOf(image, "sample");
    }

    private static Task<IReadOnlyDictionary<string, object?>> Inspect(Frame frame, ObjectSample sample,
        bool roi = false, CancellationToken token = default)
    {
        var tool = new LegacyBlobGraphTool(() => throw new InvalidOperationException("Unexpected threshold mode."));
        var node = new RecipeNode("count", "dbi.blob")
        {
            Parameters = JsonSerializer.SerializeToElement(new
            {
                ObjectSample = sample,
                UseRoi = roi, RoiX = 80, RoiY = 10, RoiWidth = 130, RoiHeight = 80
            })
        };
        return tool.ExecuteAsync(node, new Dictionary<string, object?> { ["frame"] = frame }, token);
    }

    [Fact]
    public async Task MatchesByShapeAndOptionalColorAndSplitsTouchingObjects()
    {
        using var frame = Examples();
        var sample = ObjectSample.Teach(frame, TeachBox);
        var result = await Inspect(frame, sample);
        Assert.Equal(4, result["count"]);
        var found = Assert.IsType<BlobMeasurement[]>(result["measurements"]);
        var boxes = found.Select(m => Cv2.BoundingRect(m.Contour)).ToArray();
        Assert.Equal(4, boxes.Length);
        foreach (Point center in new Point[] { new(40, 50), new(120, 50), new(160, 50), new(152, 113) })
            Assert.Single(boxes, box => box.Contains(center));
        Assert.All(found, m => Assert.Equal(frame.ImageId, m.SourceImageId));
        var same = await Inspect(frame, sample with { MatchColor = true });
        Assert.Equal(3, same["count"]);
        var accepted = Assert.IsType<BlobImage>(same["blobImage"]);
        var binary = Assert.IsType<BlobImage>(same["blobImageUnfiltered"]);
        Assert.Equal(0, accepted.Pixels[50 * frame.Width + 120]);
        Assert.Equal(255, binary.Pixels[50 * frame.Width + 120]);
        Assert.Equal(255, accepted.Pixels[50 * frame.Width + 160]);
        Assert.Equal(0, accepted.Pixels[50 * frame.Width + 235]);
        Assert.Equal(0, accepted.Pixels[64 * frame.Width + 301]);
        Assert.Equal(accepted.Pixels.Count(p => p != 0), ((BlobMeasurement[])same["measurements"]!).Sum(m => m.Area));
    }

    [Fact]
    public async Task SearchRegionIsIndependentOfSampleAndOutputsUseOriginalImageCoordinates()
    {
        using var frame = Examples();
        var sample = ObjectSample.Teach(frame, TeachBox);
        var result = await Inspect(frame, sample with { MatchColor = true }, roi:true);
        Assert.Equal(1, result["count"]);
        var region = Assert.IsType<BlobImage>(result["blobImage"]);
        Assert.Equal(new Rect(80, 10, 130, 80), region.Bounds);
        Assert.Equal(130 * 80, region.Pixels.Length);
        var part = Assert.Single(Assert.IsType<BlobMeasurement[]>(result["measurements"]));
        Assert.InRange(part.CenterX, 158, 163);
        Assert.InRange(part.CenterY, 48, 52);
        Assert.True(Cv2.BoundingRect(part.Contour).Contains(new Point(160, 50)));
        Assert.Single(Assert.IsType<BlobMeasurement[]>(result["excluded"]));
    }

    [Fact]
    public async Task SizeToleranceAndRotationWorkOnADifferentImage()
    {
        using var image = new Mat(140, 370, MatType.CV_8UC3, new Scalar(22, 24, 26));
        Cv2.Ellipse(image, new(56, 55), new(28, 20), 0, 0, 360, Scalar.Yellow, -1);
        using var reference = Frame.CopyOf(image, "reference");
        var sample = ObjectSample.Teach(reference, new(22, 28, 68, 54));
        image.SetTo(new Scalar(24, 26, 27));
        Cv2.Ellipse(image, new(91, 66), new(28, 20), 80, 0, 360, Scalar.Yellow, -1);
        Cv2.Ellipse(image, new(225, 63), new(37, 27), -35, 0, 360, Scalar.Yellow, -1);
        using var next = Frame.CopyOf(image, "rotated");
        Assert.Equal(2, (await Inspect(next, sample))["count"]);
        Assert.Equal(1, (await Inspect(next, sample with { Strict = true }))["count"]);
        image.SetTo(new Scalar(24, 26, 27));
        using var empty = Frame.CopyOf(image, "empty");
        Assert.Equal(0, (await Inspect(empty, sample))["count"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(16)]
    public async Task GrayscaleColorAlphaAnd16BitInputSupportBothPolarities(int channels)
    {
        var type = channels == 16 ? MatType.CV_16UC1 : MatType.CV_8UC(channels);
        using var image = new Mat(100, 180, type, Scalar.Black);
        var bright = Scalar.All(channels == 16 ? 57000 : 225);
        Cv2.Circle(image, new(40, 50), 22, bright, -1);
        Cv2.Circle(image, new(115, 50), 22, bright, -1);
        using var frame = Frame.CopyOf(image, "gray");
        var sample = ObjectSample.Teach(frame, TeachBox);
        Assert.Equal(2, (await Inspect(frame, sample with { MatchColor = true }))["count"]);
    }

    [Fact]
    public async Task RejectsBadExamplesAndDamagedSettingsAndHonorsCancellation()
    {
        using var frame = Examples();
        Assert.Throws<InvalidDataException>(() => ObjectSample.Teach(frame, new(0, 0, 1, 1)));
        Assert.Throws<InvalidDataException>(() => ObjectSample.Teach(frame, new(0, 90, 50, 50)));
        Assert.Throws<InvalidDataException>(() => ObjectSample.Teach(frame, new(91, 20, 96, 60)));
        var sample = ObjectSample.Teach(frame, TeachBox);
        await Assert.ThrowsAsync<InvalidDataException>(() => Inspect(frame, sample with { PreviewBgr = [] }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Inspect(frame, sample with { Diameter = 0 }));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ObjectSample.Teach(frame, TeachBox, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Inspect(frame, sample, token:stop.Token));
    }
}
