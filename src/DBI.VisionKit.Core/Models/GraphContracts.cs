using OpenCvSharp;

namespace DBI.VisionKit.Core;

public sealed class InvalidRegionException(string message) : ArgumentException(message);

/// <summary>An owned image snapshot. The input to CopyOf remains caller-owned.</summary>
public sealed class Frame : IDisposable
{
    private readonly Mat _pixels;
    public string FrameId { get; }
    /// <summary>Identifies the source image whose pixel coordinates this frame uses.</summary>
    public Guid ImageId { get; }
    public Pose2D FixtureToFrame { get; private init; }
    private readonly bool borrowed;
    public int Width => _pixels.Width;
    public int Height => _pixels.Height;
    /// <summary>Borrowed pixels, valid until this frame is disposed. Do not dispose or mutate.</summary>
    public Mat Pixels => _pixels;
    private readonly Lazy<Mat>? _legacyColor;
    /// <summary>Borrowed image for tools that operate on 8-bit intensity values.</summary>
    public Mat Pixels8 => _legacyColor?.Value ?? _pixels;
    private Frame(Frame source, Pose2D fixtureToFrame)
    {
        _pixels = source._pixels;
        _legacyColor = source._legacyColor;
        FrameId = source.FrameId;
        ImageId = source.ImageId;
        FixtureToFrame = fixtureToFrame;
        borrowed = true;
    }

    /// <summary>Shares the source pixels and lifetime. The pose maps fixture coordinates into source pixels.</summary>
    public Frame WithFixture(Pose2D fixtureToFrame) => new(this,fixtureToFrame);
    private Frame(Mat pixels, string frameId,Guid imageId)
    {
        _pixels = pixels;
        FrameId = frameId;
        ImageId = imageId;
        if (pixels.Type() == MatType.CV_16UC1 || pixels.Type() == MatType.CV_16UC3)
            _legacyColor = new Lazy<Mat>(() =>
            {
                using var gray = new Mat();
                // Select the high byte, as in OpenCV's 8-bit image-file decode.
                pixels.ConvertTo(gray, MatType.CV_8U, 1d / 256, -127.5 / 256);
                return pixels.Channels() == 1 ? gray.CvtColor(ColorConversionCodes.GRAY2BGR) : gray.Clone();
            });
    }
    public static Frame CopyOf(Mat source, string frameId) => CopyOf(source,frameId,default);

    public static Frame CopyOf(Mat source, string frameId, Pose2D fixtureToFrame)
    {
        ValidatePixels(source);
        if (string.IsNullOrWhiteSpace(frameId)) throw new ArgumentException("Frame ID required", nameof(frameId));
        return new(source.Clone(), frameId,Guid.NewGuid()) { FixtureToFrame = fixtureToFrame };
    }
    /// <summary>Copies pixels on the same coordinate grid while retaining source-image identity.</summary>
    public Frame WithPixels(Mat pixels)
    {
        ValidatePixels(pixels);
        if (pixels.Width != Width || pixels.Height != Height) throw new ArgumentException("Derived pixels must use the same coordinate grid.",nameof(pixels));
        return new(pixels.Clone(),FrameId,ImageId) { FixtureToFrame = FixtureToFrame };
    }
    private static void ValidatePixels(Mat source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Empty()) throw new ArgumentException("Empty image", nameof(source));
        if (source.Type() != MatType.CV_8UC1 && source.Type() != MatType.CV_8UC3 && source.Type() != MatType.CV_8UC4 && source.Type() != MatType.CV_16UC1 && source.Type() != MatType.CV_16UC3) throw new ArgumentException("Unsupported pixel format", nameof(source));
    }
    public FrameCrop Crop(Rect requested, bool requireComplete = false)
    {
        var bounds = ClipBounds(requested, _pixels.Size(), requireComplete);
        using var view = new Mat(_pixels,bounds);
        return new FrameCrop(view.Clone(),bounds);
    }
    internal static Rect ClipBounds(Rect requested, Size size, bool requireComplete = false)
    {
        if (requested.Width <= 0 || requested.Height <= 0) throw new InvalidRegionException("InvalidRegion");
        var x = Math.Max(0L, requested.X); var y = Math.Max(0L, requested.Y);
        var right = Math.Min((long)size.Width, (long)requested.X + requested.Width);
        var bottom = Math.Min((long)size.Height, (long)requested.Y + requested.Height);
        if (right <= x || bottom <= y) throw new InvalidRegionException("InvalidRegion");
        if (requireComplete && (x != requested.X || y != requested.Y || right != (long)requested.X + requested.Width || bottom != (long)requested.Y + requested.Height)) throw new InvalidRegionException("IncompleteRegion");
        return new Rect((int)x,(int)y,(int)(right-x),(int)(bottom-y));
    }
    public void Dispose()
    {
        if (borrowed) return;
        if (_legacyColor?.IsValueCreated == true) _legacyColor.Value.Dispose();
        _pixels.Dispose();
    }
}

public sealed class FrameCrop : IDisposable
{
    public Mat Pixels { get; }
    public Rect Bounds { get; }
    internal FrameCrop(Mat pixels, Rect bounds) { Pixels = pixels; Bounds = bounds; }
    public Point ToFrame(Point point) => new(point.X + Bounds.X,point.Y + Bounds.Y);
    public void Dispose() => Pixels.Dispose();
}

public enum PortType { Frame, Region, Pose2D, Distance, Text, Boolean, Verdict, Number, Point, Calibration, Histogram, Contours, BlobMeasurements, BlobImage, CaliperProfile }
public sealed record CaliperPeak(int Index, double Position, EdgePolarity Polarity, double Contrast);
public sealed record CaliperProfile(double[] Intensities,int FirstEdge,int SecondEdge,int[]? CandidateEdges = null,
    double? FirstPosition = null,double? SecondPosition = null,double[]? EdgeResponse = null,CaliperPeak[]? Peaks = null,CaliperPatternCandidate[]? Patterns = null);
public enum Verdict { OK, NG, Undetermined }
public record Distance(double Value, string Unit, CoordinateSpace Space);
/// <summary>A point in fixture coordinates together with its mapping into image coordinates.</summary>
public sealed record FixturePoint(OpenCvSharp.Point2d Position,Pose2D FixtureToFrame,Guid? ImageId = null);
public record InspectionDiagnostic(string Code, string Message, string? StepId = null, string? PortId = null);
public record PortDescriptor(string Id, PortType Type, bool Required = true, string? Unit = null);
public record ToolDescriptor(string TypeId, string Version, IReadOnlyList<PortDescriptor> Inputs, IReadOnlyList<PortDescriptor> Outputs);
