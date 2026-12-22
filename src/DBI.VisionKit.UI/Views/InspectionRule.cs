using System.Globalization;
using System.IO;
using System.Text.Json;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

// Guided checks use the same decision tools and wiring as the sequence editor.
internal sealed record InspectionRule(string Metric, string Output, string DecisionType)
{
    internal bool IsText => DecisionType == "dbi.compare.text";
    internal string Input => DecisionType == "dbi.tolerance.px" ? "distance" : "value";

    internal static InspectionRule? For(string typeId) => typeId switch
    {
        "dbi.blob" => new("Object count", "count", "dbi.tolerance.number"),
        "dbi.histogram" => new("Mean intensity", "mean", "dbi.tolerance.number"),
        "dbi.caliper.center" => new("Width (px)", "distance", "dbi.tolerance.px"),
        "dbi.image.colorrange" => new("Matching pixels", "matchedPixels", "dbi.tolerance.number"),
        "dbi.ocr" or "dbi.barcode" => new("Expected text", "text", "dbi.compare.text"),
        _ => null
    };

    internal JsonElement Parse(string minimum, string maximum, string expected, bool ignoreCase)
    {
        if (IsText)
        {
            if (string.IsNullOrWhiteSpace(expected)) throw new InvalidDataException("Enter the exact text to accept.");
            return JsonSerializer.SerializeToElement(new TextCompareSettings(expected,ignoreCase));
        }
        static double Read(string text)
        {
            if (!(double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out var value) ||
                  double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)) ||
                !double.IsFinite(value) || value < 0)
                throw new InvalidDataException("Enter a non-negative number for each limit.");
            return value;
        }
        var low = Read(minimum);
        var high = Read(maximum);
        if (low > high) throw new InvalidDataException("Minimum cannot exceed maximum.");
        if (Output is "count" or "matchedPixels" && (low % 1 != 0 || high % 1 != 0))
            throw new InvalidDataException("Use whole numbers for counts.");
        return JsonSerializer.SerializeToElement(new Limits(low,high));
    }

    internal string Describe(JsonElement settings)
    {
        if (IsText)
        {
            var text = settings.Deserialize<TextCompareSettings>()!;
            return $"Text equals “{text.Expected}”" + (text.IgnoreCase ? " (ignore case)" : "");
        }
        var limits = settings.Deserialize<Limits>()!;
        return limits.Minimum == limits.Maximum
            ? $"{Metric} = {limits.Minimum}" : $"{Metric} from {limits.Minimum} to {limits.Maximum}";
    }
}
