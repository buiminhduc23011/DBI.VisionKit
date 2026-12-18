using System.IO;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.UI.Views;

internal static partial class GigECapture
{
    internal sealed record ImagingTrial(double Exposure,double? Gain,BitmapSource Image,double Score);

    internal static double ImageQuality(Mat pixels)
    {
        using var frame = Frame.CopyOf(pixels,"tune");
        using var gray = frame.Pixels8.Channels() == 1 ? frame.Pixels8.Clone()
            : frame.Pixels8.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var useful = gray.InRange(Scalar.All(4),Scalar.All(251));
        double clipped = 1 - Cv2.CountNonZero(useful) / (double)gray.Total();
        Cv2.MeanStdDev(gray,out var mean,out var contrast);
        using var edges = gray.Laplacian(MatType.CV_32F);
        Cv2.MeanStdDev(edges,out _,out var sharpness);
        return contrast.Val0 + Math.Min(30,sharpness.Val0 * 0.25) - clipped * 180 - Math.Abs(mean.Val0 - 128) * 0.15;
    }

    internal static ImagingTrial TuneImaging(CameraSource profile,CancellationToken token) =>
        WithCamera(profile.Device,camera =>
        {
            if (ReadFeature(camera,"PixelFormat") != profile.Format)
                throw new InvalidDataException("Select the camera's current pixel format for tuning.");
            var exposure = ReadExposure(camera) ?? throw new InvalidDataException("Manual exposure unavailable.");
            var gain = ReadLevel(camera,Level.Gain);
            int autoExposure = arv_camera_is_exposure_auto_available(camera,out var error);
            Check(error);
            string? exposureMode = autoExposure == 0 ? null : ReadFeature(camera,"ExposureAuto");
            string? gainMode = null;
            if (gain != null)
            {
                int autoGain = arv_camera_is_gain_auto_available(camera,out error);
                Check(error);
                if (autoGain != 0) gainMode = ReadFeature(camera,"GainAuto");
            }
            var start = profile.ExposureMs ?? exposure.CurrentMs;
            var times = new[] { 1,0.5,2,0.75,1.5 }.Select(k => Math.Clamp(start*k,exposure.MinimumMs,exposure.MaximumMs)).Distinct();
            var gains = new List<double?> { profile.Gain ?? gain?.Current };
            if (gain != null) gains.Add(gain.Min);
            ImagingTrial? best = null;
            token.ThrowIfCancellationRequested();
            try
            {
                if (exposureMode != null && exposureMode != "Off") WriteFeature(camera,"ExposureAuto","Off");
                foreach (var level in gains.Distinct())
                {
                    if (level is double value) ApplyLevel(camera,Level.Gain,value);
                    foreach (var time in times)
                    {
                        token.ThrowIfCancellationRequested();
                        arv_camera_set_exposure_time(camera,time*1000,out error);
                        Check(error);
                        var actual = ReadExposure(camera)!.CurrentMs;
                        var image = ReceiveFrame(camera,Math.Min(profile.TimeoutMs,5000),false,token);
                        using var pixels = ImageViewport.ToPixelMat(image);
                        double score = ImageQuality(pixels);
                        if (best == null || score > best.Score) best = new(actual,level,image,score);
                    }
                }
                return best!;
            }
            finally
            {
                var errors = new List<string>();
                void Restore(Action action)
                {
                    try { action(); }
                    catch (Exception ex) { errors.Add(ex.Message); }
                }
                Restore(() =>
                {
                    arv_camera_set_exposure_time(camera,exposure.CurrentMs*1000,out var failure);
                    Check(failure);
                });
                if (gain != null) Restore(() => ApplyLevel(camera,Level.Gain,gain.Current));
                if (exposureMode != null && exposureMode != "Off") Restore(() => WriteFeature(camera,"ExposureAuto",exposureMode));
                if (gainMode != null && gainMode != "Off") Restore(() => WriteFeature(camera,"GainAuto",gainMode));
                if (errors.Count != 0) throw new IOException("Check camera settings. Restore failed. " + string.Join(" ",errors));
            }
        });
}
