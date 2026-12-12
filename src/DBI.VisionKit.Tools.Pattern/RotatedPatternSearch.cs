using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Tools.Pattern;

/// <summary>Matches a taught grayscale pattern over sampled rotations and uniform scales. The pose origin is the first template pixel.</summary>
public static class RotatedPatternSearch
{
    public static (Pose2D Pose,double Score) Find(Mat imageGray,Mat templateGray,int angleLimit,int angleStep,CancellationToken token)
    {
        return Find(imageGray,templateGray,angleLimit,angleStep,100,100,5,token);
    }

    public static (Pose2D Pose,double Score) Find(Mat imageGray,Mat templateGray,int angleLimit,int angleStep,
        int minScalePercent,int maxScalePercent,int scaleStepPercent,CancellationToken token)
    {
        ValidateScaleRange(minScalePercent,maxScalePercent,scaleStepPercent);
        if (angleLimit is < 0 or > 180 || angleStep is < 1 or > 180)
            throw new ArgumentOutOfRangeException(nameof(angleStep),"Angle limit must be 0..180 and step 1..180 degrees.");
        if (imageGray.Type() != MatType.CV_8UC1 || templateGray.Type() != MatType.CV_8UC1)
            throw new ArgumentException("Rotation search requires 8-bit grayscale images.");
        Cv2.MeanStdDev(templateGray,out _,out var contrast);
        if (contrast.Val0 == 0) throw new InvalidDataException("Template has no grayscale contrast.");

        if (angleLimit == 0 && minScalePercent == 100 && maxScalePercent == 100)
        {
            token.ThrowIfCancellationRequested();
            if (templateGray.Width > imageGray.Width || templateGray.Height > imageGray.Height)
                throw new InvalidDataException("Template is larger than source image.");
            using var response = new Mat();
            Cv2.MatchTemplate(imageGray,templateGray,response,TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(response,out _,out var score,out _,out var location);
            return (new Pose2D(location.X,location.Y,0),score);
        }

        using var image = new Mat();
        imageGray.ConvertTo(image,MatType.CV_32F,1,-128);
        using var squared = new Mat();
        Cv2.Multiply(image,image,squared);
        using var support = new Mat(templateGray.Size(),MatType.CV_8UC1,Scalar.White);
        double best = double.NegativeInfinity;
        Pose2D pose = default;
        double templateDiagonal = Math.Sqrt(Math.Pow(templateGray.Width-1d,2) + Math.Pow(templateGray.Height-1d,2));
        double imageDiagonal = Math.Sqrt(Math.Pow(image.Width-1d,2) + Math.Pow(image.Height-1d,2));
        double maxFittingPercent = 100*imageDiagonal/templateDiagonal;
        foreach (int percent in Scales(minScalePercent,maxScalePercent,scaleStepPercent,maxFittingPercent))
        foreach (int angle in Angles(angleLimit,angleStep))
        {
            token.ThrowIfCancellationRequested();
            double rad = angle*Math.PI/180;
            double scale = percent/100d;
            double c = scale*Math.Round(Math.Cos(rad),14), s = scale*Math.Round(Math.Sin(rad),14);
            double w = templateGray.Width-1, h = templateGray.Height-1;
            double left = Math.Floor(Math.Min(0,c*w)+Math.Min(0,-s*h));
            double top = Math.Floor(Math.Min(0,s*w)+Math.Min(0,c*h));
            int width = checked(1+(int)(Math.Ceiling(Math.Max(0,c*w)+Math.Max(0,-s*h))-left));
            int height = checked(1+(int)(Math.Ceiling(Math.Max(0,s*w)+Math.Max(0,c*h))-top));
            if (width > image.Width || height > image.Height) continue;
            using var transform = Mat.FromArray(new double[,] { {c,-s,-left},{s,c,-top} });
            using var rotated = new Mat();
            using var mask = new Mat();
            Cv2.WarpAffine(templateGray,rotated,transform,new Size(width,height));
            Cv2.WarpAffine(support,mask,transform,rotated.Size());
            Cv2.Threshold(mask,mask,254,255,ThresholdTypes.Binary);
            using var scores = new Mat();
            if (Cv2.CountNonZero(mask) == (long)width*height)
            {
                Cv2.MeanStdDev(rotated,out _,out var deviation);
                if (deviation.Val0 == 0) continue;
                Cv2.MatchTemplate(imageGray,rotated,scores,TemplateMatchModes.CCoeffNormed);
            }
            else if (!MaskedCorrelation(image,squared,rotated,mask,scores)) continue;
            Cv2.MinMaxLoc(scores,out _,out double score,out _,out Point location);
            score = Math.Min(1,score);
            if (score <= best) continue;
            best = score;
            pose = new(location.X-left,location.Y-top,angle) { Scale = scale };
        }
        if (!double.IsFinite(best)) throw new InvalidDataException("No usable template fits the image in the configured angle and scale range.");
        // Resampling a scaled or turned template can put its taught origin between image pixels.
        // Re-render the winning hypothesis at half-pixel offsets and compare only its valid support.
        if (best < 0.999999 && (pose.Scale != 1 || pose.AngleDegrees % 90 != 0))
        {
            var coarse = pose;
            foreach (var dx in new[] {-0.5,0,0.5})
            foreach (var dy in new[] {-0.5,0,0.5})
            {
                token.ThrowIfCancellationRequested();
                if (dx == 0 && dy == 0) continue;
                var candidate = coarse with { X = coarse.X+dx, Y = coarse.Y+dy };
                double score = ScoreAt(imageGray,templateGray,support,candidate);
                if (score > best+1e-6) { pose = candidate; best = score; }
            }
        }
        return (pose,best);
    }

    private static double ScoreAt(Mat source,Mat template,Mat support,Pose2D pose)
    {
        var corners = new[] {pose.ToFrame(new(0,0)),pose.ToFrame(new(template.Width-1,0)),
            pose.ToFrame(new(0,template.Height-1)),pose.ToFrame(new(template.Width-1,template.Height-1))};
        int x = (int)Math.Floor(corners.Min(p => p.X)+1e-9), y = (int)Math.Floor(corners.Min(p => p.Y)+1e-9);
        int right = (int)Math.Ceiling(corners.Max(p => p.X)-1e-9), bottom = (int)Math.Ceiling(corners.Max(p => p.Y)-1e-9);
        if (x < 0 || y < 0 || right >= source.Width || bottom >= source.Height) return -1;
        var box = new Rect(x,y,right-x+1,bottom-y+1);
        double rad = pose.AngleDegrees*Math.PI/180;
        double c = pose.Scale*Math.Cos(rad), s = pose.Scale*Math.Sin(rad);
        using var matrix = Mat.FromArray(new double[,] { {c,-s,pose.X-x},{s,c,pose.Y-y} });
        using var mask = new Mat();
        using var sample = new Mat();
        using var patch = new Mat(source,box);
        Cv2.WarpAffine(support,mask,matrix,box.Size);
        Cv2.Threshold(mask,mask,254,255,ThresholdTypes.Binary);
        Cv2.WarpAffine(template,sample,matrix,box.Size);
        Cv2.MeanStdDev(patch,out var ma,out var sa,mask);
        Cv2.MeanStdDev(sample,out var mb,out var sb,mask);
        if (sa.Val0 == 0 || sb.Val0 == 0) return -1;
        using var product = new Mat();
        Cv2.Multiply(patch,sample,product,1,MatType.CV_32F);
        return Math.Clamp((Cv2.Mean(product,mask).Val0-ma.Val0*mb.Val0)/(sa.Val0*sb.Val0),-1,1);
    }

    public static void ValidateScaleRange(int minimum,int maximum,int step)
    {
        if (minimum < 1 || maximum < minimum || step < 1)
            throw new ArgumentOutOfRangeException(nameof(minimum),"Enter positive scale percentages with minimum <= maximum and a positive step.");
    }

    private static IEnumerable<int> Scales(int minimum,int maximum,int step,double fitLimit)
    {
        // Test the taught scale first to make ties deterministic, even when the percent grid omits 100.
        if (minimum <= 100 && maximum >= 100 && fitLimit >= 100) yield return 100;
        for (long percent = minimum; percent < maximum && percent <= fitLimit; percent += step)
            if (percent != 100) yield return (int)percent;
        if (maximum != 100 && maximum <= fitLimit) yield return maximum;
    }

    private static IEnumerable<int> Angles(int limit,int step)
    {
        yield return 0;
        for (int angle=step; angle<limit; angle+=step)
        {
            yield return angle;
            yield return -angle;
        }
        if (limit == 0) yield break;
        yield return limit;
        if (limit != 180) yield return -limit;
    }

    private static bool MaskedCorrelation(Mat image,Mat squared,Mat rotated,Mat mask,Mat scores)
    {
        // Zero-mean normalized correlation over the template support, excluding the padded corners.
        int count = Cv2.CountNonZero(mask);
        if (count < 2) return false;
        Cv2.MeanStdDev(rotated,out var mean,out var deviation,mask);
        if (deviation.Val0 == 0) return false;
        using var weights = new Mat();
        mask.ConvertTo(weights,MatType.CV_32F,1d/255);
        using var kernel = new Mat();
        rotated.ConvertTo(kernel,MatType.CV_32F,1,-mean.Val0);
        Cv2.Multiply(kernel,weights,kernel);
        Cv2.MatchTemplate(image,kernel,scores,TemplateMatchModes.CCorr);
        using var sum = new Mat();
        using var variance = new Mat();
        Cv2.MatchTemplate(image,weights,sum,TemplateMatchModes.CCorr);
        Cv2.MatchTemplate(squared,weights,variance,TemplateMatchModes.CCorr);
        Cv2.Multiply(sum,sum,sum,1d/count);
        Cv2.Subtract(variance,sum,variance);
        using var flat = variance.LessThan(count*0.01);
        variance.SetTo(Scalar.All(1),flat);
        Cv2.Sqrt(variance,variance);
        Cv2.Multiply(variance,Math.Sqrt(count)*deviation.Val0,variance);
        Cv2.Divide(scores,variance,scores);
        scores.SetTo(Scalar.All(-1),flat);
        return true;
    }
}
