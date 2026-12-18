using System.Text.Json.Serialization;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public readonly record struct AreaSample(int Area, double Brightness, bool Clipped);

/// <summary>Optional decision on the largest accepted connected component in a taught ROI.</summary>
public sealed record BlobAreaRule([property: JsonRequired] double Cutoff, [property: JsonRequired] bool LargerIsOk,
    [property: JsonRequired] double MinLight, [property: JsonRequired] double MaxLight,
    [property: JsonRequired] int Width, [property: JsonRequired] int Height, [property: JsonRequired] bool AllowEmptyOk)
{
    public string? SettingsHash { get; init; }

    public static string Fingerprint(VisionParameters settings)
    {
        var roi = settings.UseRoi ? settings.GetRoiRect() : default;
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            settings.ThresholdValue, settings.ThresholdType, settings.BlurKernelSize, settings.UseAdaptiveThreshold,
            settings.UseDynamicBlobThreshold, settings.UseRelativeBlobThreshold, settings.UseSoftBlobThreshold,
            settings.BlobUnitWeightLevel, settings.BlobMorphologySteps, settings.MinArea, settings.MaxArea,
            settings.UseRoi, roi.X, roi.Y, roi.Width, roi.Height
        });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    public static AreaSample Measure(Frame frame, VisionParameters settings, IReadOnlyDictionary<string,object?> outputs)
    {
        var roi = settings.UseRoi ? settings.GetRoiRect() : new Rect(0,0,frame.Width,frame.Height);
        if (roi.Width <= 0 || roi.Height <= 0 || roi.X < 0 || roi.Y < 0 ||
            (long)roi.X + roi.Width > frame.Width || (long)roi.Y + roi.Height > frame.Height ||
            outputs.GetValueOrDefault("measurements") is not BlobMeasurement[] blobs)
            return new(0,0,true);

        using var region = new Mat(frame.Pixels8,roi);
        using var gray = region.Channels() == 1 ? region.Clone() : region.CvtColor(ColorConversionCodes.BGR2GRAY);
        var largest = blobs.MaxBy(b => b.Area);
        bool clipped = largest?.Contour.Any(p => p.X <= roi.X || p.Y <= roi.Y ||
            p.X >= roi.Right - 1 || p.Y >= roi.Bottom - 1) == true;
        return new(largest?.Area ?? 0,Cv2.Mean(gray).Val0,clipped);
    }

    public Verdict Decide(AreaSample sample)
    {
        if (!double.IsFinite(Cutoff) || Cutoff <= 0 || !double.IsFinite(MinLight) || !double.IsFinite(MaxLight)
            || MinLight > MaxLight || Width <= 0 || Height <= 0)
            throw new InvalidDataException("Invalid taught area or illumination range.");
        if (sample.Clipped || !double.IsFinite(sample.Brightness) || sample.Brightness < MinLight ||
            sample.Brightness > MaxLight || sample.Area == Cutoff) return Verdict.Undetermined;
        if ((sample.Area > Cutoff) != LargerIsOk) return Verdict.NG;
        return sample.Area == 0 && !AllowEmptyOk ? Verdict.Undetermined : Verdict.OK;
    }
}
