using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;

namespace DBI.VisionKit.Tools.Blob;

/// <summary>
/// Blob detection tool using OpenCvSharp contour analysis
/// </summary>
public class BlobTool : VisionToolBase
{
    public override string Name => "Blob Detection";
    public override string Description => "Detect and analyze blobs (contours) in the image based on area filtering";

    private static int TailLevel(long[] histogram,long discard,bool upper)
    {
        for (int i = 0; i < histogram.Length; i++)
        {
            int level = upper ? histogram.Length - 1 - i : i;
            if (histogram[level] > discard) return level;
            discard -= histogram[level];
        }
        throw new InvalidOperationException("No pixel remains in the histogram.");
    }

    private static (int Low,int High) TailRange(Mat gray,VisionParameters parameters)
    {
        bool wide = gray.Type() == MatType.CV_16UC1;
        var histogram = new long[wide ? 65536 : 256];
        var bytes = new byte[gray.Width * (wide ? 2 : 1)];
        for (int y = 0; y < gray.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(gray.Ptr(y),bytes,0,bytes.Length);
            if (wide)
                foreach (ushort pixel in System.Runtime.InteropServices.MemoryMarshal.Cast<byte,ushort>(bytes)) histogram[pixel]++;
            else
                foreach (byte pixel in bytes) histogram[pixel]++;
        }
        long total = (long)gray.Width * gray.Height;
        return (TailLevel(histogram,(long)(total * parameters.BlobLeftTailPercent / 100),false),
            TailLevel(histogram,(long)(total * parameters.BlobRightTailPercent / 100),true));
    }

    private Mat Segment(Mat source,VisionParameters parameters,out double? threshold)
    {
        threshold = null;
        if (parameters.UseSoftBlobThreshold)
        {
            parameters.ValidateSoftBlobThreshold(source.Depth() == MatType.CV_16U ? 65535 : 255);
            using var smoothed = ApplyBlur(source,parameters.BlurKernelSize);
            using var intensity = ToGrayscale(smoothed);
            // Saturating unsigned arithmetic retains the exact weight numerator at both endpoints.
            bool darkObject = ((int)parameters.ThresholdType & 7) == (int)ThresholdTypes.BinaryInv;
            if (parameters.UseRelativeBlobThreshold)
            {
                var (left,right) = TailRange(intensity,parameters);
                double lowLevel = left + (right-left) * parameters.BlobSoftLowPercent / 100;
                double highLevel = left + (right-left) * parameters.BlobSoftHighPercent / 100;
                if (highLevel <= lowLevel) return new Mat(intensity.Size(),MatType.CV_16UC1,Scalar.Black);
                double slope = parameters.BlobSoftSteps / (highLevel - lowLevel);
                using var quantized = new Mat();
                intensity.ConvertTo(quantized,MatType.CV_16U,darkObject ? -slope : slope,
                    darkObject ? highLevel * slope : -lowLevel * slope);
                return quantized.Threshold(parameters.BlobSoftSteps,0,ThresholdTypes.Trunc);
            }
            using var ramp = new Mat();
            if (darkObject) Cv2.Subtract(Scalar.All(parameters.BlobSoftHigh),intensity,ramp);
            else Cv2.Subtract(intensity,Scalar.All(parameters.BlobSoftLow),ramp);
            return ramp.Threshold(parameters.BlobSoftHigh - parameters.BlobSoftLow,0,ThresholdTypes.Trunc);
        }
        if (!parameters.UseRelativeBlobThreshold && !parameters.UseDynamicBlobThreshold) return PreProcess(source,parameters);
        using var blurred = ApplyBlur(source,parameters.BlurKernelSize);
        using var gray = ToGrayscale(blurred);
        bool dark = ((int)parameters.ThresholdType & 7) == (int)ThresholdTypes.BinaryInv;
        var polarity = dark ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary;
        if (parameters.UseDynamicBlobThreshold && !parameters.UseRelativeBlobThreshold)
        {
            using var mask = new Mat();
            threshold = Cv2.Threshold(gray,mask,0,255,polarity | ThresholdTypes.Otsu);
            // FindContours consumes an 8-bit mask even when the threshold was computed at native depth.
            return mask.InRange(Scalar.All(255),Scalar.All(255));
        }
        parameters.ValidateRelativeBlobThreshold();
        var (low,high) = TailRange(gray,parameters);
        double value = low + (high - low) * parameters.BlobThresholdPercent / 100;
        threshold = value;
        using var thresholded = gray.Threshold(Math.Ceiling(value) - 1,255,polarity);
        return thresholded.InRange(Scalar.All(255),Scalar.All(255));
    }

    protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters)
    {
        // Apply ROI cropping if enabled
        using var roiImage = ApplyRoi(source, parameters);
        
        // Pre-process: blur -> grayscale -> threshold
        double? threshold = null;
        bool segmented = parameters.BlobUnitWeightLevel != 0;
        if (parameters.BlobUnitWeightLevel is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(parameters.BlobUnitWeightLevel));
        using var levels = segmented ? ToGrayscale(roiImage) : Segment(roiImage,parameters,out threshold);
        if (segmented && levels.Depth() == MatType.CV_8U && parameters.BlobUnitWeightLevel > 255)
            throw new ArgumentException("The unit weight level exceeds the 8-bit input range.");

        int unitWeight = segmented ? parameters.BlobUnitWeightLevel :
            parameters.UseSoftBlobThreshold ? (parameters.UseRelativeBlobThreshold ? parameters.BlobSoftSteps : parameters.BlobSoftHigh - parameters.BlobSoftLow) : 0;
        if (parameters.BlobMorphologySteps.Length > 0)
        {
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect,new Size(3,3));
            foreach (var step in parameters.BlobMorphologySteps)
            {
                var operation = step switch
                {
                    BlobMorphology.Erode => MorphTypes.Erode,
                    BlobMorphology.Dilate => MorphTypes.Dilate,
                    BlobMorphology.Open => MorphTypes.Open,
                    BlobMorphology.Close => MorphTypes.Close,
                    _ => throw new ArgumentOutOfRangeException(nameof(step))
                };
                Cv2.MorphologyEx(levels,levels,operation,kernel);
            }
        }

        using var binary = new Mat();
        if (unitWeight > 0) Cv2.Compare(levels,0,binary,CmpType.GT);
        else levels.CopyTo(binary);
        using var labels = new Mat();
        Dictionary<Point,(double Area,Point2d Center)>? weights = null;
        Dictionary<Point,double>? weightedAngles = null;
        if (unitWeight > 0)
        {
            weightedAngles = new();
            Cv2.ConnectedComponents(binary,labels);
            weights = new();
        }

        // Find contours
        Cv2.FindContours(binary, out Point[][] contours, out HierarchyIndex[] hierarchy,
            RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var blobs = new List<BlobInfo>();
        var excluded = new List<Point[]>();
        int id = 0;

        foreach (var contour in contours)
        {
            // Calculate area
            double area = Cv2.ContourArea(contour);

            var boundingBox = Cv2.BoundingRect(contour);
            Point2d? weightedCenter = null;
            if (weights != null)
            {
                var first = contour[0];
                int label = labels.At<int>(first.Y,first.X);
                using var labelBox = new Mat(labels,boundingBox);
                using var levelBox = new Mat(levels,boundingBox);
                using var mask = new Mat();
                Cv2.InRange(labelBox,Scalar.All(label),Scalar.All(label),mask);
                using var samples = new Mat();
                levelBox.CopyTo(samples,mask);
                Cv2.Threshold(samples,samples,unitWeight,0,ThresholdTypes.Trunc);
                var mass = Cv2.Moments(samples,false);
                area = mass.M00 / unitWeight;
                weightedCenter = new(boundingBox.X + mass.M10 / mass.M00,boundingBox.Y + mass.M01 / mass.M00);
                weights.Add(first,(area,weightedCenter.Value));
                weightedAngles!.Add(first,BlobInfo.PrincipalAngleDegrees(mass));
            }

            // Filter by area
            if (area < parameters.MinArea || area > parameters.MaxArea)
            {
                excluded.Add(contour);
                continue;
            }

            // Calculate properties
            double perimeter = Cv2.ArcLength(contour, true);
            var moments = Cv2.Moments(contour);

            // Calculate centroid
            Point2f centroid = moments.M00 != 0
                ? new Point2f((float)(moments.M10 / moments.M00), (float)(moments.M01 / moments.M00))
                : new Point2f(boundingBox.X + boundingBox.Width / 2f, boundingBox.Y + boundingBox.Height / 2f);

            // Calculate circularity: 4 * pi * area / perimeter^2
            double circularity = perimeter > 0
                ? (4 * Math.PI * area) / (perimeter * perimeter)
                : 0;

            // Calculate aspect ratio
            double aspectRatio = boundingBox.Height > 0
                ? (double)boundingBox.Width / boundingBox.Height
                : 0;

            blobs.Add(new BlobInfo
            {
                Id = id++,
                BoundingBox = boundingBox,
                Area = area,
                Perimeter = perimeter,
                Centroid = weightedCenter is {} center ? new Point2f((float)center.X,(float)center.Y) : centroid,
                Circularity = Math.Min(1.0, circularity), // Clamp to 1.0
                AspectRatio = aspectRatio,
                Contour = contour
            });
        }

        // Sort by area (largest first)
        blobs.Sort((a, b) => b.Area.CompareTo(a.Area));

        var result = VisionResult.Ok();
        result.Success = true;
        result.Blobs = blobs;
        result.BlobThreshold = threshold;
        result.BlobWeights = weights;
        result.BlobWeightedAngles = weightedAngles;
        result.ExcludedBlobContours = excluded;
        result.ProcessedImage = binary.Clone();

        return result;
    }
}
