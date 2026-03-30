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
            using var roiImage = ApplyRoi(source, parameters);
            
            // Pre-process for better barcode detection
            using var processed = PreProcessForBarcode(roiImage, parameters);

            // Decode barcode
            var barcodeResult = DecodeBarcode(processed);

            if (barcodeResult != null)
            {
                var result = VisionResult.Ok();
                result.BarcodeValue = barcodeResult.Text;
                result.BarcodeFormat = barcodeResult.BarcodeFormat.ToString();

                // Create visualization with BLACK background
                Mat visualization;
                int roiOffsetX = 0;
                int roiOffsetY = 0;

                if (parameters.UseRoi)
                {
                    // Create black image of original size
                    visualization = new Mat(source.Size(), MatType.CV_8UC3, Scalar.Black);
                    
                    // Get ROI info
                    var roiRect = parameters.GetRoiRect();
                    roiOffsetX = roiRect.X;
                    roiOffsetY = roiRect.Y;
                    
                    // Copy ROI content from source to visualization at correct position
                    using var roiSource = new Mat(source, roiRect);
                    if (roiSource.Channels() == 1)
                    {
                        using var roiColor = new Mat();
                        Cv2.CvtColor(roiSource, roiColor, ColorConversionCodes.GRAY2BGR);
                        roiColor.CopyTo(new Mat(visualization, roiRect));
                    }
                    else
                    {
                        roiSource.CopyTo(new Mat(visualization, roiRect));
                    }
                    
                    // Draw ROI border
                    Cv2.Rectangle(visualization, roiRect, new Scalar(0, 255, 255), 2);
                }
                else
                {
                    // No ROI -> Show full image
                    visualization = source.Clone();
                    if (visualization.Channels() == 1)
                    {
                        Cv2.CvtColor(visualization, visualization, ColorConversionCodes.GRAY2BGR);
                    }
                }

                // Calculate bounding box from result points
                if (barcodeResult.ResultPoints != null && barcodeResult.ResultPoints.Length >= 2)
                {
                    var points = barcodeResult.ResultPoints;
                    int minX = (int)points.Min(p => p.X);
                    int minY = (int)points.Min(p => p.Y);
                    int maxX = (int)points.Max(p => p.X);
                    int maxY = (int)points.Max(p => p.Y);
                    result.MatchLocation = new Rect(minX, minY, maxX - minX, maxY - minY);
                    
                    // Draw barcode region in green (offset by ROI)
                    var absRect = new Rect(result.MatchLocation.Value.X + roiOffsetX, result.MatchLocation.Value.Y + roiOffsetY,
                                           result.MatchLocation.Value.Width, result.MatchLocation.Value.Height);
                    
                    Cv2.Rectangle(visualization, absRect, Scalar.Green, 2);
                    
                    // Draw decoded text
                    Cv2.PutText(visualization, barcodeResult.Text, 
                        new Point(absRect.X, absRect.Y - 10), 
                        HersheyFonts.HersheySimplex, 0.6, Scalar.Yellow, 2);
                }

                result.ProcessedImage = visualization;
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
        if (parameters.ThresholdValue > 0)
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
