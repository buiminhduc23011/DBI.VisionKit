using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

/// <summary>Portable description of one compact part, learned on a plain background.</summary>
public sealed record ObjectSample(int Background, int Contrast, double Diameter, int Area, double Aspect,
    double Extent, int Color, int PreviewWidth, int PreviewHeight, byte[] PreviewBgr,
    bool MatchColor = false, bool Strict = false)
{
    public void Validate()
    {
        if (Background is < 0 or > 0xffffff || Color is < 0 or > 0xffffff || Contrast is < 1 or > 255 ||
            !(Diameter >= 6 && Diameter <= 65536) || Area < 16 || !(Aspect >= 1 && Aspect <= 10) ||
            !(Extent > 0 && Extent <= 1.01) || PreviewWidth is < 1 or > 64 || PreviewHeight is < 1 or > 64 ||
            PreviewBgr?.Length != PreviewWidth * PreviewHeight * 3)
            throw new InvalidDataException("Invalid object sample. Draw a new box around one complete object.");
    }

    public static ObjectSample Teach(Frame frame, Rect box, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (box.X < 0 || box.Y < 0 || box.Width < 8 || box.Height < 8 ||
            (long)box.X + box.Width > frame.Width || (long)box.Y + box.Height > frame.Height)
            throw new InvalidDataException("Drag a box at least 8 pixels wide and high around one whole object.");

        using var bgr = ObjectSegmentation.ToBgr(frame.Pixels8);
        var (background, contrast) = ObjectSegmentation.Background(bgr);
        double expected = Math.Min(box.Width, box.Height);
        using var mask = ObjectSegmentation.Foreground(bgr, background, contrast, expected);
        double diameter = ObjectSegmentation.EstimateDiameter(mask, box, token);
        var objects = ObjectSegmentation.Separate(bgr, mask, diameter, token);
        var targets = objects.Where(o => Math.Abs(o.Center.X - box.X - box.Width / 2d) < box.Width * .42 &&
                                         Math.Abs(o.Center.Y - box.Y - box.Height / 2d) < box.Height * .42).ToArray();
        if (targets.Length > 1)
            throw new InvalidDataException("Several objects are inside this box. Draw around just one, with a small margin.");
        if (targets.Length == 0)
            throw new InvalidDataException("No clear object in the box. Choose one whole object against a plain background.");
        var part = targets[0];
        var bounds = Cv2.BoundingRect(part.Contour);
        var overlap = bounds.Intersect(box);
        if (part.Area < (double)box.Width * box.Height * .18 ||
            (double)overlap.Width * overlap.Height < (double)bounds.Width * bounds.Height * .65)
            throw new InvalidDataException("Fit the box to one whole object, leaving just a little background around it.");

        using var crop = new Mat(bgr, box);
        double scale = Math.Min(1, 64d / Math.Max(box.Width, box.Height));
        using var preview = crop.Resize(new Size(Math.Max(1, Math.Round(box.Width * scale)),
            Math.Max(1, Math.Round(box.Height * scale))), interpolation: InterpolationFlags.Area);
        using var bytes = preview.Reshape(1);
        bytes.GetArray(out byte[] pixels);
        var sample = new ObjectSample(background, contrast, diameter, part.Area, part.Aspect, part.Extent,
            part.Color, preview.Width, preview.Height, pixels);
        sample.Validate();
        return sample;
    }

    private bool Matches(ObjectSegmentation.Part part)
    {
        // Use ratios so a larger and a smaller example give the same decision.
        static double Ratio(double a, double b) => Math.Max(a, b) / Math.Min(a, b);
        return Ratio(Area, part.Area) <= (Strict ? 1.45 : 2.35) &&
               Ratio(Aspect, part.Aspect) <= (Strict ? 1.25 : 1.7) &&
               Math.Abs(Extent - part.Extent) <= (Strict ? .10 : .18) &&
               (!MatchColor || SimilarColor(Color, part.Color));
    }

    private static bool SimilarColor(int a, int b)
    {
        static (double Hue, double Saturation, int Value) Hsv(int rgb)
        {
            int r = rgb >> 16, g = (rgb >> 8) & 255, b = rgb & 255;
            int v = Math.Max(Math.Max(r, g), b), c = v - Math.Min(Math.Min(r, g), b);
            if (c == 0) return (0, 0, v);
            double h = v == r ? (g - b) / (double)c : v == g ? 2 + (b - r) / (double)c : 4 + (r - g) / (double)c;
            return ((360 + 60 * h) % 360, 255d * c / v, v);
        }
        var x = Hsv(a);
        var y = Hsv(b);
        // Hue is unreliable near gray. Compare RGB distances there instead.
        if (Math.Min(x.Saturation, y.Saturation) < 80)
        {
            int dr = (a >> 16) - (b >> 16), dg = ((a >> 8) & 255) - ((b >> 8) & 255), db = (a & 255) - (b & 255);
            return dr * dr + dg * dg + db * db <= 75 * 75;
        }
        double delta = Math.Abs(x.Hue - y.Hue);
        return Math.Min(delta, 360 - delta) <= 16 &&
               Math.Abs(x.Saturation - y.Saturation) < 95 && Math.Abs(x.Value - y.Value) < 75;
    }

    internal IReadOnlyDictionary<string, object?> Count(Frame frame, VisionParameters settings, CancellationToken token)
    {
        Validate();
        token.ThrowIfCancellationRequested();
        var bounds = new Rect(0, 0, frame.Width, frame.Height);
        if (settings.UseRoi)
        {
            var roi = settings.GetRoiRect();
            bounds = bounds.Intersect(roi);
            if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidRegionException("InvalidRegion");
        }
        using var input = new Mat(frame.Pixels8, bounds);
        using var bgr = ObjectSegmentation.ToBgr(input);
        using var mask = ObjectSegmentation.Foreground(bgr, Background, Contrast, Diameter);
        var candidates = ObjectSegmentation.Separate(bgr, mask, Diameter, token);
        var accepted = new List<BlobMeasurement>();
        var rejected = new List<BlobMeasurement>();
        mask.GetArray(out byte[] binary);
        var filtered = new byte[binary.Length];
        var offset = new Point(bounds.X, bounds.Y);
        foreach (var part in candidates.OrderBy(p => p.Center.Y).ThenBy(p => p.Center.X))
        {
            token.ThrowIfCancellationRequested();
            bool match = Matches(part);
            var list = match ? accepted : rejected;
            if (match)
                foreach (int pixel in part.Pixels) filtered[pixel] = 255;
            list.Add(new(list.Count, list.Count + 1, part.Area, part.Center.X + offset.X, part.Center.Y + offset.Y,
                Cv2.ArcLength(part.Contour, true))
            {
                Contour = part.Contour.Select(p => p + offset).ToArray(),
                PrincipalAngle = part.Angle, Included = match, SourceImageId = frame.ImageId
            });
        }
        return new Dictionary<string, object?>
        {
            ["count"] = accepted.Count, ["contours"] = accepted.Select(item => item.Contour).ToArray(),
            ["measurements"] = accepted.ToArray(),
            ["excluded"] = rejected.Select(r => r with { Index = r.Index + accepted.Count, Id = r.Id + accepted.Count }).ToArray(),
            ["holes"] = LegacyBlobGraphTool.MeasureHoles(mask, offset, accepted.Count + rejected.Count + 1,
                accepted.Count + rejected.Count, frame.ImageId, token),
            ["blobImage"] = new BlobImage(bounds, filtered),
            ["blobImageUnfiltered"] = new BlobImage(bounds, binary)
        };
    }
}
