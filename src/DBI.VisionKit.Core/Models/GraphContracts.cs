using OpenCvSharp;

namespace DBI.VisionKit.Core;

public sealed class InvalidRegionException(string message) : ArgumentException(message);

/// <summary>An owned image snapshot. The input to CopyOf remains caller-owned.</summary>
public sealed class Frame : IDisposable
{
    private readonly Mat _pixels;
    public string FrameId { get; }
    public int Width => _pixels.Width;
    public int Height => _pixels.Height;
    /// <summary>Borrowed pixels, valid until this frame is disposed. Do not dispose or mutate.</summary>
    public Mat Pixels => _pixels;
    private Frame(Mat pixels, string frameId) { _pixels = pixels; FrameId = frameId; }
    public static Frame CopyOf(Mat source, string frameId)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Empty()) throw new ArgumentException("Empty image", nameof(source));
        if (source.Type() != MatType.CV_8UC1 && source.Type() != MatType.CV_8UC3 && source.Type() != MatType.CV_8UC4) throw new ArgumentException("Unsupported pixel format", nameof(source));
        if (string.IsNullOrWhiteSpace(frameId)) throw new ArgumentException("Frame ID required", nameof(frameId));
        return new(source.Clone(), frameId);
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
    public void Dispose() => _pixels.Dispose();
}

public sealed class FrameCrop : IDisposable
{
    public Mat Pixels { get; }
    public Rect Bounds { get; }
    internal FrameCrop(Mat pixels, Rect bounds) { Pixels = pixels; Bounds = bounds; }
    public Point ToFrame(Point point) => new(point.X + Bounds.X,point.Y + Bounds.Y);
    public void Dispose() => Pixels.Dispose();
}

public enum PortType { Frame, Region, Pose2D, Distance, Text, Boolean, Verdict, Number }
public enum Verdict { OK, NG, Undetermined }
public record Distance(double Value, string Unit, CoordinateSpace Space);
public record InspectionDiagnostic(string Code, string Message, string? StepId = null, string? PortId = null);
public record PortDescriptor(string Id, PortType Type, bool Required = true, string? Unit = null);
public record ToolDescriptor(string TypeId, string Version, IReadOnlyList<PortDescriptor> Inputs, IReadOnlyList<PortDescriptor> Outputs);
