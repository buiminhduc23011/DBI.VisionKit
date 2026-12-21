using System.IO;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;

namespace DBI.VisionKit.UI.Views;

internal static partial class GigECapture
{
    private static readonly object UsbGate = new();
    private static readonly Dictionary<int,VideoCapture> UsbCaptures = new();

    internal static GigECamera[] UsbCameras(CancellationToken token)
    {
        var found = new List<GigECamera>();
        for (int index = 0; index < 6; index++)
        {
            token.ThrowIfCancellationRequested();
            if (!ProbeUsbCamera(index,out var detail)) continue;
            found.Add(new GigECamera("USB Video Class",detail,$"USB{index}",$"USB Camera {index}",
                $"USB{index}",$"USB:{index}",index));
        }
        return found.ToArray();
    }

    internal static bool ProbeUsbCamera(int index,out string detail)
    {
        detail = "";
        try
        {
            using var capture = new VideoCapture(index,VideoCaptureAPIs.DSHOW);
            if (!capture.IsOpened()) return false;
            using var frame = new Mat();
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (!capture.Read(frame) || frame.Empty()) continue;
                detail = $"{frame.Width} x {frame.Height}";
                return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is OpenCVException or DllNotFoundException or TypeInitializationException or IOException)
        {
            return false;
        }
    }

    private static BitmapSource AcquireUsb(int index,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (UsbGate)
        {
            token.ThrowIfCancellationRequested();
            if (!UsbCaptures.TryGetValue(index,out var capture))
            {
                capture = new VideoCapture(index,VideoCaptureAPIs.DSHOW);
                if (!capture.IsOpened())
                {
                    capture.Dispose();
                    throw new IOException($"USB camera {index} is not available.");
                }
                UsbCaptures[index] = capture;
            }
            try
            {
                using var frame = new Mat();
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    if (capture.Read(frame) && !frame.Empty())
                    {
                        token.ThrowIfCancellationRequested();
                        var bitmap = frame.ToBitmapSource();
                        bitmap.Freeze();
                        return bitmap;
                    }
                    Thread.Sleep(25);
                }
                throw new IOException($"USB camera {index} did not return a frame.");
            }
            catch
            {
                capture.Dispose();
                UsbCaptures.Remove(index);
                throw;
            }
        }
    }

    internal static void CloseUsbCaptures()
    {
        lock (UsbGate)
        {
            foreach (var capture in UsbCaptures.Values) capture.Dispose();
            UsbCaptures.Clear();
        }
    }
}
