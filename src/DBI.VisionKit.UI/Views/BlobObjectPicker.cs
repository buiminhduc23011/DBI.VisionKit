using System.IO;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.UI.Views;

// Suggest a fixed threshold and area interval for one connected, contrasting
// object. Counting is still performed by the normal Blob tool and its filters.
internal sealed record BlobObjectPicker(int Threshold, ThresholdTypes Polarity, int Minimum, int Maximum)
{
    internal static BlobObjectPicker Find(Mat pixels, VisionParameters settings, Point point,CancellationToken token)
    {
        var bounds = new Rect(0,0,pixels.Width,pixels.Height);
        var roi = settings.UseRoi ? settings.GetRoiRect().Intersect(bounds) : bounds;
        if (!roi.Contains(point))
            throw new InvalidDataException("Click inside the blue inspection area, or choose Full image first.");
        point -= roi.TopLeft;
        using var image = new Mat(pixels,roi);
        using var blurred = new Mat();
        int kernel = Math.Max(1,settings.BlurKernelSize | 1);
        Cv2.GaussianBlur(image,blurred,new Size(kernel,kernel),0);
        using var gray = blurred.Channels() == 1 ? blurred.Clone() : blurred.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var mask = new Mat();
        double split = Cv2.Threshold(gray,mask,0,255,ThresholdTypes.Otsu);
        int level = gray.At<byte>(point.Y,point.X);
        var polarity = level <= split ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary;
        // Move closer to the sample when distant features merge into one
        // background contour. Never propose counting the surrounding frame.
        foreach (double fraction in new[] { 0.5, 0.25, 1.0, 0.125 })
        {
            token.ThrowIfCancellationRequested();
            var threshold = (int)Math.Round(level + (split - level) * fraction);
            Cv2.Threshold(gray,mask,threshold,255,polarity);
            if (mask.At<byte>(point.Y,point.X) == 0) continue;
            Cv2.FindContours(mask,out Point[][] contours,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple);
            foreach (var contour in contours)
            {
                var box = Cv2.BoundingRect(contour);
                if (!box.Contains(point) || box.X == 0 || box.Y == 0 || box.Right == roi.Width || box.Bottom == roi.Height ||
                    Cv2.PointPolygonTest(contour,point,false) < 0) continue;
                double area = Cv2.ContourArea(contour);
                if (area < 3) continue;
                return new(threshold,polarity,(int)Math.Floor(area * 0.65),(int)Math.Ceiling(area * 1.35));
            }
        }
        throw new InvalidDataException("Could not separate that object. Draw a closer box with space around the object, then pick its center.");
    }
}
