using System.Text.Json.Serialization;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public readonly record struct Rgb(int R, int G, int B)
{
    public Rgb Display(int max) => max == 255 ? this :
        new((int)Math.Round(255d * R / max), (int)Math.Round(255d * G / max), (int)Math.Round(255d * B / max));

    public string Hex(int max)
    {
        var color = Display(max);
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    public bool Valid(int max) => R >= 0 && G >= 0 && B >= 0 && R <= max && G <= max && B <= max;
}

/// <summary>Measurements from the original pixels. Overlays and masks never contribute to a sample.</summary>
public sealed record ColorSample(int X, int Y, int Width, int Height, int ImageWidth, int ImageHeight, int Maximum,
    Rgb Mean, Rgb Dominant, Rgb Low, Rgb High, Rgb MainLow, Rgb MainHigh)
{
    [JsonIgnore] public Rect Box => new(X, Y, Width, Height);

    internal void Validate()
    {
        if (X < 0 || Y < 0 || Width <= 0 || Height <= 0 || (long)X + Width > ImageWidth ||
            (long)Y + Height > ImageHeight || Maximum is not (255 or 65535) ||
            !Mean.Valid(Maximum) || !Dominant.Valid(Maximum) || !Low.Valid(Maximum) || !High.Valid(Maximum) ||
            !MainLow.Valid(Maximum) || !MainHigh.Valid(Maximum))
            throw new InvalidDataException("Invalid color sample. Draw a new sample on a color image.");
    }

    public static ColorSample Measure(Mat source, Rect box, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (source.Channels() is not (3 or 4)) throw new InvalidDataException("Color sampling requires a color image.");
        if (box.Width <= 0 || box.Height <= 0 || box.X < 0 || box.Y < 0 ||
            (long)box.X + box.Width > source.Width || (long)box.Y + box.Height > source.Height)
            throw new InvalidDataException("Select a sample inside the image.");

        using var patch = new Mat(source, box);
        int maximum = source.Depth() == MatType.CV_16U ? 65535 : 255;
        using var bgr = new Mat();
        if (patch.Channels() == 4) Cv2.CvtColor(patch, bgr, ColorConversionCodes.BGRA2BGR);
        else patch.CopyTo(bgr);
        var mean = Cv2.Mean(bgr);
        var average = new Rgb((int)Math.Round(mean.Val2), (int)Math.Round(mean.Val1), (int)Math.Round(mean.Val0));

        // Count coarsely quantized colors together so sensor noise and shading don't
        // make a single exact background value look like the dominant color.
        using var display = new Mat();
        if (maximum == 255) bgr.CopyTo(display);
        else bgr.ConvertTo(display, MatType.CV_8UC3, 1d / 257);
        display.GetArray(out Vec3b[] pixels);
        var counts = new int[4096];
        static int Bin(Vec3b c) => ((c.Item2 >> 4) << 8) | ((c.Item1 >> 4) << 4) | (c.Item0 >> 4);
        foreach (var pixel in pixels) counts[Bin(pixel)]++;
        int peak = Array.IndexOf(counts, counts.Max());
        var selected = new byte[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
            if (Bin(pixels[i]) == peak) selected[i] = 255;
        using var group = Mat.FromPixelData(box.Height, box.Width, MatType.CV_8UC1, selected);
        var mode = Cv2.Mean(bgr, group);
        var dominant = new Rgb((int)Math.Round(mode.Val2), (int)Math.Round(mode.Val1), (int)Math.Round(mode.Val0));

        // Use the closest 80% of pixels, up to 32 display levels from the dominant
        // shade. A second unrelated color should never widen the search to both.
        var center = dominant.Display(maximum);
        static int Delta(Vec3b p, Rgb c) => Math.Max(Math.Abs(p.Item0 - c.B),
            Math.Max(Math.Abs(p.Item1 - c.G), Math.Abs(p.Item2 - c.R)));
        var distances = new int[256];
        foreach (var p in pixels) distances[Delta(p, center)]++;
        int radius = 0, accumulated = distances[0];
        while (radius < 32 && accumulated < .8 * pixels.Length) accumulated += distances[++radius];
        for (int i = 0; i < pixels.Length; i++)
            selected[i] = Delta(pixels[i], center) <= radius ? (byte)255 : (byte)0;

        var low = new int[3];
        var high = new int[3];
        var mainLow = new int[3];
        var mainHigh = new int[3];
        using var channel = new Mat();
        for (int i = 0; i < 3; i++)
        {
            token.ThrowIfCancellationRequested();
            Cv2.ExtractChannel(bgr, channel, i);
            Cv2.MinMaxLoc(channel, out double minimum, out double maximumValue);
            Cv2.MinMaxLoc(channel, out double lower, out double upper, out _, out _, group);
            low[i] = (int)minimum;
            high[i] = (int)maximumValue;
            mainLow[i] = (int)lower;
            mainHigh[i] = (int)upper;
        }

        static Rgb FromBgr(int[] values) => new(values[2], values[1], values[0]);
        return new(box.X, box.Y, box.Width, box.Height, source.Width, source.Height, maximum, average, dominant,
            FromBgr(low), FromBgr(high), FromBgr(mainLow), FromBgr(mainHigh));
    }

    public ColorRangeSettings Range(int tolerance, bool mainOnly)
    {
        Validate();
        if (tolerance is < 0 or > 65535) throw new InvalidDataException("Sample tolerance must be between 0 and 65535.");
        Rgb low = mainOnly ? MainLow : Low, high = mainOnly ? MainHigh : High;
        return new(Math.Max(0, low.R - tolerance), Math.Min(Maximum, high.R + tolerance),
            Math.Max(0, low.G - tolerance), Math.Min(Maximum, high.G + tolerance),
            Math.Max(0, low.B - tolerance), Math.Min(Maximum, high.B + tolerance), tolerance)
        {
            Sample = this, MainColorOnly = mainOnly
        };
    }
}
