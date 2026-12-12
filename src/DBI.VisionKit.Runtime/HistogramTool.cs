using System.Runtime.InteropServices;
using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public sealed record HistogramBin(int Level, long Count, double CumulativePercent);

public enum HistogramBinMode { Auto, Uniform, Compatibility }

public sealed class HistogramSettings : VisionParameters
{
    public Region? PolygonRegion { get; set; }

    public Region? ActivePolygon()
    {
        if (!UseRoi || PolygonRegion == null) return null;
        if (PolygonRegion.Kind != RegionKind.Polygon || PolygonRegion.Space != CoordinateSpace.Frame ||
            PolygonRegion.Role != RegionRole.Include)
            throw new InvalidDataException("A histogram polygon must include pixels in frame coordinates.");
        PolygonRegion.Validate();
        return PolygonRegion;
    }

    public HistogramBinMode BinMode { get; set; }
    public int NumBins { get; set; } = 256;

    public int BinCount(int levels = 256)
    {
        if (BinMode == HistogramBinMode.Auto) return levels;
        if (!Enum.IsDefined(BinMode) || NumBins < 1 || NumBins > levels)
            throw new InvalidDataException($"Choose a valid bin mode and a bin count from 1 to {levels}.");
        return NumBins;
    }

    public int BinIndex(double level, int count, int levels = 256) => BinMode == HistogramBinMode.Uniform
        ? (int)(level * count / levels) : Math.Min((int)level, count - 1);
}

public sealed class HistogramTool : IGraphTool
{
    public static void Register(ToolRegistry registry)
    {
        var outputs = new[] { "minimum", "maximum", "median", "mode", "mean", "standardDeviation", "variance", "count" }
            .Select(name => new PortDescriptor(name, PortType.Number)).Append(new("bins", PortType.Histogram)).ToArray();
        registry.Register(new("dbi.histogram", "1", [new("frame", PortType.Frame)], outputs), () => new HistogramTool());
    }

    public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node,
        IReadOnlyDictionary<string, object?> inputs, CancellationToken token)
    {
        var frame = (Frame)inputs["frame"]!;
        var settings = node.Parameters?.Deserialize<HistogramSettings>() ?? new();
        int levels = frame.Pixels.Depth() == MatType.CV_16U ? 65536 : 256;
        int binCount = settings.BinCount(levels);
        var polygon = settings.ActivePolygon();
        using var mask = polygon == null ? null : CreatePolygonMask(polygon,frame.Width,frame.Height);
        var maskRow = mask == null ? null : new byte[frame.Width];
        using var crop = settings.UseRoi && polygon == null ? frame.Crop(settings.GetRoiRect()) : null;
        var pixels = crop?.Pixels ?? frame.Pixels;
        using var converted = new Mat();
        if (pixels.Channels() > 1)
            Cv2.CvtColor(pixels, converted, ColorConversionCodes.BGR2GRAY);
        var gray = converted.Empty() ? pixels : converted;
        var counts = new long[levels];
        if (levels == 65536)
        {
            var samples = new short[gray.Width];
            for (int y = 0; y < gray.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.Copy(gray.Ptr(y), samples, 0, samples.Length);
                if (maskRow != null) Marshal.Copy(mask!.Ptr(y),maskRow,0,maskRow.Length);
                for (int x = 0; x < samples.Length; x++)
                    if (maskRow == null || maskRow[x] != 0) counts[unchecked((ushort)samples[x])]++;
            }
        }
        else
        {
            var row = new byte[gray.Width];
            for (int y = 0; y < gray.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.Copy(gray.Ptr(y), row, 0, row.Length);
                if (maskRow != null) Marshal.Copy(mask!.Ptr(y),maskRow,0,maskRow.Length);
                for (int x = 0; x < row.Length; x++)
                    if (maskRow == null || maskRow[x] != 0) counts[row[x]]++;
            }
        }
        long total = counts.Sum();
        double mean = counts.Select((count, level) => count * (double)level).Sum() / total;
        double variance = counts.Select((count, level) => count * (level - mean) * (level - mean)).Sum() / total;
        var grouped = new long[binCount];
        for (int level = 0; level < counts.Length; level++)
            grouped[settings.BinIndex(level, binCount, levels)] += counts[level];
        long cumulative = 0;
        int median = 0;
        var bins = new HistogramBin[binCount];
        for (int level = 0; level < bins.Length; level++)
        {
            if (cumulative < (total + 1) / 2) median = level;
            cumulative += grouped[level];
            bins[level] = new(level, grouped[level], 100.0 * cumulative / total);
        }
        return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>
        {
            ["minimum"] = Array.FindIndex(grouped, c => c > 0), ["maximum"] = Array.FindLastIndex(grouped, c => c > 0),
            ["median"] = median, ["mode"] = Array.IndexOf(grouped, grouped.Max()), ["mean"] = mean,
            ["standardDeviation"] = Math.Sqrt(variance), ["variance"] = variance, ["count"] = total, ["bins"] = bins
        });
    }

    private static Mat CreatePolygonMask(Region polygon, int width, int height)
    {
        try { return new RegionSet(false,[polygon]).CreateMask(width,height); }
        catch (InvalidOperationException ex) when (ex.Message == "EmptyRegion")
        {
            throw new InvalidRegionException("Histogram region contains no pixels in the image.");
        }
    }
}
