using OpenCvSharp;

namespace DBI.VisionKit.Core.Interfaces;

/// <summary>
/// Core interface for all vision processing tools
/// </summary>
public interface IVisionTool
{
    /// <summary>
    /// Display name of the tool
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Description of what the tool does
    /// </summary>
    string Description { get; }

    /// <summary>
    /// Execute the vision processing algorithm
    /// </summary>
    /// <param name="source">Source image</param>
    /// <param name="parameters">Tuning parameters</param>
    /// <returns>Processing result</returns>
    VisionResult Execute(Mat source, VisionParameters parameters);

    /// <summary>
    /// Execute the vision processing algorithm asynchronously
    /// </summary>
    Task<VisionResult> ExecuteAsync(Mat source, VisionParameters parameters, CancellationToken cancellationToken = default);
}
