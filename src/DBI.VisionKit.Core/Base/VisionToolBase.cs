using System.Diagnostics;
using DBI.VisionKit.Core.Interfaces;
using OpenCvSharp;

namespace DBI.VisionKit.Core.Base;

/// <summary>
/// Base class for vision tools with common pre-processing methods
/// </summary>
public abstract class VisionToolBase : IVisionTool
{
    public abstract string Name { get; }
    public abstract string Description { get; }

    /// <summary>
    /// Execute the vision algorithm
    /// </summary>
    public VisionResult Execute(Mat source, VisionParameters parameters)
    {
        var stopwatch = Stopwatch.StartNew();
        
        try
        {
            if (source == null || source.Empty())
            {
                return VisionResult.Fail("Source image is null or empty");
            }

            var result = ExecuteCore(source, parameters);
            result.ExecutionTimeMs = stopwatch.Elapsed.TotalMilliseconds;
            return result;
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"Execution failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Execute the vision algorithm asynchronously
    /// </summary>
    public Task<VisionResult> ExecuteAsync(Mat source, VisionParameters parameters, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Execute(source, parameters), cancellationToken);
    }

    /// <summary>
    /// Core execution logic to be implemented by derived classes
    /// </summary>
    protected abstract VisionResult ExecuteCore(Mat source, VisionParameters parameters);

    #region Pre-processing Helpers

    /// <summary>
    /// Convert image to grayscale
    /// </summary>
    protected Mat ToGrayscale(Mat source)
    {
        if (source.Channels() == 1)
            return source.Clone();

        var gray = new Mat();
        Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);
        return gray;
    }

    /// <summary>
    /// Apply ROI cropping if enabled
    /// </summary>
    protected Mat ApplyRoi(Mat source, VisionParameters parameters)
    {
        return ApplyRoi(source, parameters, out _);
    }

    protected Mat ApplyRoi(Mat source, VisionParameters parameters, out Rect bounds)
    {
        bounds = parameters.UseRoi
            ? Frame.ClipBounds(parameters.GetRoiRect(), source.Size())
            : new Rect(0, 0, source.Width, source.Height);
        return parameters.UseRoi ? new Mat(source, bounds) : source.Clone();
    }

    /// <summary>
    /// Apply Gaussian blur
    /// </summary>
    protected Mat ApplyBlur(Mat source, int kernelSize)
    {
        // Ensure kernel size is odd
        kernelSize = kernelSize % 2 == 0 ? kernelSize + 1 : kernelSize;
        kernelSize = Math.Max(1, kernelSize);

        var blurred = new Mat();
        Cv2.GaussianBlur(source, blurred, new Size(kernelSize, kernelSize), 0);
        return blurred;
    }

    /// <summary>
    /// Apply threshold
    /// </summary>
    protected Mat ApplyThreshold(Mat source, VisionParameters parameters)
    {
        var gray = source.Channels() > 1 ? ToGrayscale(source) : source;
        var result = new Mat();

        if (parameters.UseAdaptiveThreshold)
        {
            Cv2.AdaptiveThreshold(gray, result, 255,
                AdaptiveThresholdTypes.GaussianC,
                parameters.ThresholdType == ThresholdTypes.BinaryInv 
                    ? ThresholdTypes.BinaryInv 
                    : ThresholdTypes.Binary,
                11, 2);
        }
        else
        {
            Cv2.Threshold(gray, result, parameters.ThresholdValue, 255, parameters.ThresholdType);
        }

        if (gray != source)
            gray.Dispose();

        return result;
    }

    /// <summary>
    /// Pre-process image with standard pipeline: Blur -> Grayscale -> Threshold
    /// </summary>
    protected Mat PreProcess(Mat source, VisionParameters parameters)
    {
        var blurred = ApplyBlur(source, parameters.BlurKernelSize);
        var gray = ToGrayscale(blurred);
        var binary = ApplyThreshold(gray, parameters);

        blurred.Dispose();
        if (gray != binary)
            gray.Dispose();

        return binary;
    }

    #endregion
}
