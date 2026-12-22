using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

/// <summary>Separates compact objects, including neighbors that share a boundary.</summary>
internal static class ObjectSegmentation
{
    internal sealed record Part(Point2d Center, Point[] Contour, int[] Pixels, double Angle,
        double Aspect, double Extent, int Color)
    {
        public int Area => Pixels.Length;
    }

    internal static Mat ToBgr(Mat image) => image.Channels() switch
    {
        1 => image.CvtColor(ColorConversionCodes.GRAY2BGR),
        4 => image.CvtColor(ColorConversionCodes.BGRA2BGR),
        _ => image.Clone()
    };

    private static int MedianColor(IEnumerable<Vec3b> pixels)
    {
        var histogram = new int[3, 256];
        int count = 0;
        foreach (var p in pixels)
        {
            histogram[0, p.Item0]++;
            histogram[1, p.Item1]++;
            histogram[2, p.Item2]++;
            count++;
        }
        int Channel(int i)
        {
            int n = 0;
            for (int k = 0; k < 256; k++)
                if ((n += histogram[i, k]) > count / 2) return k;
            return 255;
        }
        return Channel(2) << 16 | Channel(1) << 8 | Channel(0);
    }

    internal static (int Color, int Contrast) Background(Mat bgr)
    {
        // The outer border is less likely to contain parts than the sample rectangle.
        var rim = new List<Vec3b>();
        for (int x = 0; x < bgr.Width; x += Math.Max(1, bgr.Width / 512))
        {
            rim.Add(bgr.At<Vec3b>(0, x));
            rim.Add(bgr.At<Vec3b>(bgr.Height - 1, x));
        }
        for (int y = 0; y < bgr.Height; y += Math.Max(1, bgr.Height / 512))
        {
            rim.Add(bgr.At<Vec3b>(y, 0));
            rim.Add(bgr.At<Vec3b>(y, bgr.Width - 1));
        }
        int rgb = MedianColor(rim);
        var noise = rim.Select(p => Math.Max(Math.Abs(p.Item0 - (rgb & 255)),
            Math.Max(Math.Abs(p.Item1 - ((rgb >> 8) & 255)), Math.Abs(p.Item2 - (rgb >> 16))))).Order().ToArray();
        return (rgb, Math.Clamp(noise[noise.Length * 3 / 4] * 2 + 3, 10, 65));
    }

    internal static Mat Foreground(Mat bgr, int rgb, int contrast, double diameter)
    {
        Scalar Limit(int delta) => new((rgb & 255) + delta, ((rgb >> 8) & 255) + delta, (rgb >> 16) + delta);
        using var background = bgr.InRange(Limit(-contrast), Limit(contrast));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(background, labels, stats, centers);
        var value = new byte[n];
        value[0] = 255;
        // Fill small glints and printing within a part. Never fill the exterior.
        for (int i = 1; i < n; i++)
        {
            if (stats.At<int>(i, 4) >= .04 * diameter * diameter) continue;
            int left = stats.At<int>(i, 0), top = stats.At<int>(i, 1);
            if (left > 0 && top > 0 && left + stats.At<int>(i, 2) < bgr.Width && top + stats.At<int>(i, 3) < bgr.Height)
                value[i] = 255;
        }
        labels.GetArray(out int[] map);
        var pixels = new byte[map.Length];
        for (int i = 0; i < map.Length; i++) pixels[i] = value[map[i]];
        return Mat.FromPixelData(bgr.Height, bgr.Width, MatType.CV_8UC1, pixels);
    }

    internal static double EstimateDiameter(Mat mask, Rect box, CancellationToken token)
    {
        using var distance = Distance(mask);
        using var crop = new Mat(distance, box);
        Cv2.MinMaxLoc(crop, out _, out double max);
        int side = Math.Min(box.Width, box.Height);
        if (max < Math.Max(3, side * .12))
            throw new InvalidDataException("Choose one solid object on a plain background, leaving a small margin.");
        // Stabilize the scale against loose boxes and perspective using other similarly sized peaks.
        using var mark = new Mat(mask, box);
        double size = Math.Clamp(Math.Max(2 * max, .86 * Math.Sqrt(Cv2.CountNonZero(mark))), side * .60, side * 1.15);
        var neighbors = Peaks(distance, .16 * size, .25 * size, .44 * size, token)
            .Select(p => 2d * distance.At<float>(p.Y, p.X))
            .Where(d => d >= size * .62 && d <= size * 1.5).Order().ToArray();
        return neighbors.Length >= 3 ? neighbors[neighbors.Length / 2] : size;
    }

    private static Mat Distance(Mat mask)
    {
        using var padded = new Mat();
        Cv2.CopyMakeBorder(mask, padded, 1, 1, 1, 1, BorderTypes.Constant | BorderTypes.Isolated, Scalar.Black);
        using var distance = new Mat();
        Cv2.DistanceTransform(padded, distance, DistanceTypes.L2, DistanceTransformMasks.Mask5);
        using var inner = new Mat(distance, new Rect(1, 1, mask.Width, mask.Height));
        return inner.GaussianBlur(new Size(), 1);
    }

    private static Mat Disk(double radius)
    {
        int side = 2 * Math.Clamp((int)Math.Round(radius), 1, 32) + 1;
        return Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(side, side));
    }

    private static List<Point> Peaks(Mat scores, double radius, double minimum, double spacing, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var disk = Disk(radius);
        using var peaks = new Mat();
        using var high = scores.InRange(minimum, double.MaxValue);
        Cv2.Dilate(scores, peaks, disk);
        Cv2.Compare(scores, peaks, peaks, CmpType.GE);
        Cv2.BitwiseAnd(peaks, high, peaks);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(peaks, labels, stats, centers);
        var points = Enumerable.Range(1, n - 1).Select(i =>
            new Point((int)Math.Round(centers.At<double>(i, 0)), (int)Math.Round(centers.At<double>(i, 1))));
        var result = new List<Point>();
        using var suppressed = new Mat(scores.Size(), MatType.CV_8UC1, Scalar.Black);
        foreach (var p in points.OrderByDescending(p => scores.At<float>(p.Y, p.X)))
        {
            token.ThrowIfCancellationRequested();
            if (suppressed.At<byte>(p.Y, p.X) != 0) continue;
            result.Add(p);
            Cv2.Circle(suppressed, p, (int)Math.Round(spacing), Scalar.White, -1);
        }
        return result;
    }

    internal static List<Part> Separate(Mat bgr, Mat mask, double diameter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var distance = Distance(mask);
        // Favor a center far from the background and discount strong boundaries between colors.
        using var smooth = bgr.MedianBlur(2 * Math.Clamp((int)Math.Round(diameter * .11), 1, 24) + 1);
        using var disk = Disk(diameter * .10);
        using var gradient = new Mat();
        Cv2.MorphologyEx(smooth, gradient, MorphTypes.Gradient, disk);
        gradient.GetArray(out Vec3b[] edges);
        distance.GetArray(out float[] scores);
        for (int i = 0; i < scores.Length; i++)
        {
            var e = edges[i];
            scores[i] *= 1 - .4f * Math.Min(1, Math.Max(e.Item0, Math.Max(e.Item1, e.Item2)) / 200f);
        }
        using var weighted = Mat.FromPixelData(bgr.Height, bgr.Width, MatType.CV_32FC1, scores);
        Cv2.GaussianBlur(weighted, weighted, new Size(), Math.Clamp(diameter * .07, .5, 32));
        var seeds = Peaks(weighted, diameter * .21, diameter * .18, diameter * .60, token);
        if (seeds.Count == 0) return [];
        mask.GetArray(out byte[] foreground);
        bgr.GetArray(out Vec3b[] colors);
        var centers = seeds.Select(p => new Point2d(p.X, p.Y)).ToList();
        // Recenter once after splitting. Distance peaks can lie off-center on a printed part.
        int stride = bgr.Width;
        var owners = new int[foreground.Length];
        var best = new double[foreground.Length];
        var parts = new List<Part>();
        for (int pass = 0; pass < 2; pass++)
        {
            Array.Fill(best, double.MaxValue);
            Array.Clear(owners);
            parts.Clear();
            var windows = centers.Select(p => Window(p, diameter, bgr.Size())).ToArray();
            for (int i = 0; i < centers.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var r = windows[i];
                var p = centers[i];
                for (int y = r.Top; y < r.Bottom; y++)
                for (int x = r.Left; x < r.Right; x++)
                {
                    int index = y * stride + x;
                    if (foreground[index] == 0) continue;
                    double d = (x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y);
                    if (d >= best[index]) continue;
                    best[index] = d;
                    owners[index] = i + 1;
                }
            }
            for (int i = 0; i < centers.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Measure(owners, i + 1, windows[i], stride, colors, pass == 1) is {} part)
                    parts.Add(part);
            }
            centers = parts.Select(p => p.Center).ToList();
        }
        return parts;
    }

    private static Rect Window(Point2d p, double diameter, Size size)
    {
        int left = Math.Max(0, (int)(p.X - diameter)), top = Math.Max(0, (int)(p.Y - diameter));
        return new(left, top, Math.Min(size.Width, (int)(p.X + diameter) + 1) - left,
            Math.Min(size.Height, (int)(p.Y + diameter) + 1) - top);
    }

    private static Part? Measure(int[] owners, int id, Rect r, int stride, Vec3b[] colors, bool details)
    {
        var local = new byte[r.Width * r.Height];
        for (int y = 0; y < r.Height; y++)
        for (int x = 0; x < r.Width; x++)
            if (owners[(r.Y + y) * stride + r.X + x] == id) local[y * r.Width + x] = 255;
        using var region = Mat.FromPixelData(r.Height, r.Width, MatType.CV_8UC1, local);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(region, labels, stats, centers);
        if (count < 2) return null;
        int index = Enumerable.Range(1, count - 1).MaxBy(i => stats.At<int>(i, 4));
        int area = stats.At<int>(index, 4);
        if (area < 16) return null;
        var center = new Point2d(r.X + centers.At<double>(index, 0), r.Y + centers.At<double>(index, 1));
        if (!details) return new(center, [], [], 0, 0, 0, 0);
        using var shape = labels.InRange(index, index);
        Cv2.FindContours(shape, out Point[][] contours, out _, RetrievalModes.External,
            ContourApproximationModes.ApproxSimple, new Point(r.X, r.Y));
        var contour = contours.MaxBy(c => Cv2.ContourArea(c))!;
        var size = Cv2.MinAreaRect(contour).Size;
        if (Math.Min(size.Width, size.Height) < 1) return null;
        double aspect = Math.Max(size.Width, size.Height) / Math.Min(size.Width, size.Height);
        double extent = Cv2.ContourArea(contour) / (size.Width * size.Height);
        double angle = BlobInfo.PrincipalAngleDegrees(Cv2.Moments(shape, true));
        labels.GetArray(out int[] map);
        var pixels = new int[area];
        int next = 0;
        for (int k = 0; k < map.Length; k++)
            if (map[k] == index) pixels[next++] = (r.Y + k / r.Width) * stride + r.X + k % r.Width;
        return new(center, contour, pixels, angle, aspect, extent, MedianColor(pixels.Select(i => colors[i])));
    }
}
