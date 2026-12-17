using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;
using ZXing;
using ZXing.Common;

namespace DBI.VisionKit.Tools.Barcode;

/// <summary>
/// Barcode/QR code scanner using ZXing.Net with OpenCvSharp pre-processing
/// </summary>
public class BarcodeTool : VisionToolBase
{
    public override string Name => "Barcode Scanner";
    public override string Description => "Detect and decode 1D/2D barcodes (QR, EAN, Code128, etc.)";

    protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters)
    {
        try
        {
            // Apply ROI cropping if enabled
            using var roiImage = ApplyRoi(source, parameters, out var bounds);
            
            // Pre-process for better barcode detection
            using var processed = PreProcessForBarcode(roiImage, parameters);

            // Decode barcode
            var barcodeResult = DecodeBarcode(processed);

            if (barcodeResult != null)
            {
                var result = VisionResult.Ok();
                result.BarcodeValue = barcodeResult.Text;
                result.BarcodeFormat = barcodeResult.BarcodeFormat.ToString();
                result.ProcessedImage = processed.Clone();

                // Calculate bounding box from result points
                var points = barcodeResult.ResultPoints?.Where(p => p != null).ToArray();
                if (points is { Length: >= 2 })
                {
                    int minX = (int)points.Min(p => p.X);
                    int minY = (int)points.Min(p => p.Y);
                    int maxX = (int)points.Max(p => p.X);
                    int maxY = (int)points.Max(p => p.Y);
                    // QR points are finder centres, not the outside edges of the code.
                    if (points is [ZXing.QrCode.Internal.FinderPattern first, var origin, var last, ..])
                    {
                        var fourthX = first.X + last.X - origin.X;
                        var fourthY = first.Y + last.Y - origin.Y;
                        int margin = (int)Math.Ceiling(3.5 * first.EstimatedModuleSize);
                        minX = Math.Max(0, Math.Min(minX, (int)fourthX) - margin);
                        minY = Math.Max(0, Math.Min(minY, (int)fourthY) - margin);
                        maxX = Math.Min(bounds.Width, Math.Max(maxX, (int)fourthX) + margin);
                        maxY = Math.Min(bounds.Height, Math.Max(maxY, (int)fourthY) + margin);
                    }
                    result.MatchLocation = new Rect(minX + bounds.X, minY + bounds.Y, maxX - minX, maxY - minY);
                }

                return result;
            }

            return VisionResult.Fail("No barcode found");
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"Barcode detection failed: {ex.Message}");
        }
    }

    private Mat PreProcessForBarcode(Mat source, VisionParameters parameters)
    {
        // Convert to grayscale
        var gray = ToGrayscale(source);

        // Optional: Apply threshold for better contrast
        if (parameters.ThresholdValue > 0 || parameters.UseAdaptiveThreshold)
        {
            using var blurred = ApplyBlur(gray, parameters.BlurKernelSize);
            gray.Dispose();
            return ApplyThreshold(blurred, parameters);
        }

        return gray;
    }

    private Result? DecodeBarcode(Mat mat)
    {
        // Convert Mat to byte array in RGB format
        using var rgb = new Mat();
        if (mat.Channels() == 1)
        {
            Cv2.CvtColor(mat, rgb, ColorConversionCodes.GRAY2RGB);
        }
        else
        {
            Cv2.CvtColor(mat, rgb, ColorConversionCodes.BGR2RGB);
        }

        var width = rgb.Width;
        var height = rgb.Height;
        
        // Copy pixel data
        var bytes = new byte[width * height * 3];
        System.Runtime.InteropServices.Marshal.Copy(rgb.Data, bytes, 0, bytes.Length);

        // Create luminance source
        var luminanceSource = new RGBLuminanceSource(bytes, width, height);
        var binaryBitmap = new BinaryBitmap(new HybridBinarizer(luminanceSource));

        // Create reader with hints
        var hints = new Dictionary<DecodeHintType, object>
        {
            { DecodeHintType.TRY_HARDER, true },
            { DecodeHintType.POSSIBLE_FORMATS, new List<BarcodeFormat>
                {
                    BarcodeFormat.QR_CODE,
                    BarcodeFormat.DATA_MATRIX,
                    BarcodeFormat.CODE_128,
                    BarcodeFormat.CODE_39,
                    BarcodeFormat.EAN_13,
                    BarcodeFormat.EAN_8,
                    BarcodeFormat.UPC_A,
                    BarcodeFormat.UPC_E,
                    BarcodeFormat.PDF_417
                }
            }
        };

        var reader = new MultiFormatReader();
        try
        {
            return reader.decode(binaryBitmap, hints);
        }
        catch
        {
            return null;
        }
    }
}
