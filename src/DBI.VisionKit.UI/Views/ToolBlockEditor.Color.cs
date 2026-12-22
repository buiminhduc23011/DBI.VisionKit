using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private ColorSample? colorSample;
    private (BitmapSource Source, ColorSample Sample)? measuredColor;
    private string displayedHex = "";
    private bool updatingColorRange;
    private bool needsColorSample;

    private void BuildColorSampleFields(JsonObject data, Action commit)
    {
        try
        {
            var settings = data.Deserialize<ColorRangeSettings>();
            settings?.Validate();
            colorSample = settings?.Sample;
            needsColorSample = settings is { Sample: null, RedMin: 0, GreenMin: 0, BlueMin: 0,
                RedMax: 65535, GreenMax: 65535, BlueMax: 65535 };
        }
        catch (Exception ex) when (ex is JsonException or System.IO.InvalidDataException)
        {
            // Leave the fields available while a draft is incomplete.
        }
        var main = new CheckBox
        {
            Tag = "MainColorOnly", Content = "Main color only", Margin = new Thickness(3, 6, 0, 6),
            ToolTip = "Chỉ tìm màu chủ đạo để giảm ảnh hưởng của nền và đốm sáng. Bỏ chọn để lấy toàn bộ khoảng màu trong mẫu.",
            IsChecked = bool.TryParse(data["MainColorOnly"]?.ToString(), out bool enabled) && enabled
        };
        main.Click += (_, _) =>
        {
            data["MainColorOnly"] = main.IsChecked == true;
            UpdateColorLimits(data);
            commit();
        };
        Fields.Children.Add(main);
    }

    private static ColorSample MeasurePatch(BitmapSource image, OpenCvSharp.Rect box)
    {
        // Copy only the original pixels under the box, even when the preview is scaled or tinted.
        var crop = new CroppedBitmap(image, new Int32Rect(box.X, box.Y, box.Width, box.Height));
        using var pixels = ImageViewport.ToPixelMat(crop);
        return ColorSample.Measure(pixels, new(0, 0, box.Width, box.Height)) with
        {
            X = box.X, Y = box.Y, ImageWidth = image.PixelWidth, ImageHeight = image.PixelHeight
        };
    }

    private void RestoreColorBox(RecipeNode node)
    {
        // The rectangle is a reference, not a search area. Restore it when reloading the
        // same patch. On another frame only show it once the tool has measured that patch.
        if (referenceBox?.Node == node.Id) referenceBox = null;
        if (colorSample is not {} sample || Preview.Source == null || NeedsColorImage) return;
        try
        {
            var image = TeachingInputImage(node);
            if (image.PixelWidth != sample.ImageWidth || image.PixelHeight != sample.ImageHeight) return;
            if (measuredColor is not {} measurement || !ReferenceEquals(measurement.Source, image) ||
                measurement.Sample.Box != sample.Box)
                measuredColor = (image, MeasurePatch(image, sample.Box));
            if (measuredColor.Value.Sample == sample ||
                displayedRuns.GetValueOrDefault(node.Id)?.Outputs.Any(o => o.Port == "sampleCoverage") == true)
                referenceBox = (node.Id, Preview.Source, sample.Box);
        }
        catch (System.IO.InvalidDataException) { /* The connected color image has not been produced yet. */ }
    }

    private static void ApplyColorLimits(JsonObject data, ColorSample sample, int tolerance)
    {
        bool main = bool.TryParse(data["MainColorOnly"]?.ToString(), out bool enabled) && enabled;
        var range = sample.Range(tolerance, main);
        data["RedMin"] = range.RedMin;
        data["RedMax"] = range.RedMax;
        data["GreenMin"] = range.GreenMin;
        data["GreenMax"] = range.GreenMax;
        data["BlueMin"] = range.BlueMin;
        data["BlueMax"] = range.BlueMax;
    }

    private void UpdateColorLimits(JsonObject data)
    {
        if (colorSample == null || !int.TryParse(data["SampleTolerance"]?.ToString() ?? "0", out int tolerance) ||
            tolerance is < 0 or > 65535) return;
        ApplyColorLimits(data, colorSample, tolerance);
        updatingColorRange = true;
        try
        {
            foreach (var input in Fields.Children.OfType<TextBox>().Concat(ExtraFields.Children.OfType<TextBox>()))
                if (input.Tag is string key and ("RedMin" or "RedMax" or "GreenMin" or "GreenMax" or "BlueMin" or "BlueMax"))
                    input.Text = data[key]!.ToString();
        }
        finally { updatingColorRange = false; }
    }

    // Group colors by hue, using the original channel values to identify near-neutrals.
    internal static string ColorName(Rgb rgb)
    {
        int r = rgb.R, g = rgb.G, b = rgb.B;
        int v = Math.Max(r, Math.Max(g, b)), c = v - Math.Min(r, Math.Min(g, b));
        if (v <= 25) return "Đen";
        if (c < 7 && v >= 246) return "Trắng";
        if (c < 7) return v switch { >= 180 => "Xám nhạt", <= 90 => "Xám đậm", _ => "Xám" };
        double h = (360 + 60 * (v == r ? (g - b) / (double)c :
            v == g ? 2 + (b - r) / (double)c : 4 + (r - g) / (double)c)) % 360;
        string hue = h switch
        {
            < 15 or >= 345 => "đỏ", < 42 => "cam", < 70 => "vàng", < 160 => "xanh lá",
            < 195 => "xanh ngọc", < 250 => "xanh dương", < 290 => "tím", _ => "hồng"
        };
        if (c < .12 * v) return $"Xám {hue}" + (v >= 175 ? " nhạt" : "");
        if (h is >= 12 and < 45 && v < 180) return "Nâu";
        if (h is > 325 or < 12 && v > 180 && c < .60 * v) hue = "hồng";
        string suffix = v < 115 ? " đậm" : c < .36 * v ? " nhạt" : "";
        return char.ToUpperInvariant(hue[0]) + hue[1..] + suffix;
    }

    private void ShowColorSample(RecipeNode node, bool editing)
    {
        ColorReadout.Visibility = Visibility.Collapsed;
        if (node.TypeId != "dbi.image.colorrange" || colorSample is not {} target || editing || NeedsColorImage) return;
        string Output(string key) => displayedRuns.GetValueOrDefault(node.Id)?.Outputs.FirstOrDefault(v => v.Port == key)?.Value ?? "";
        bool current = referenceBox?.Node == node.Id && ReferenceEquals(referenceBox.Value.Source, Preview.Source);
        var sample = current && measuredColor is {} measuredPatch ? measuredPatch.Sample : target;
        var dominant = sample.Dominant.Display(sample.Maximum);
        var average = sample.Mean.Display(sample.Maximum);
        ColorReadout.Visibility = Visibility.Visible;
        ColorSampleCaption.Text = (current ? "Màu chủ đạo" : "Màu mẫu đã lưu") + $"  ·  {sample.Width} × {sample.Height} px";
        DominantSwatch.Background = Swatch(dominant);
        MeanSwatch.Background = Swatch(average);
        DominantName.Text = ColorName(dominant);
        displayedHex = sample.Dominant.Hex(sample.Maximum);
        DominantCode.Text = $"{displayedHex}   ·   {Code(sample.Dominant)}";
        MeanCode.Text = $"Trung bình   {sample.Mean.Hex(sample.Maximum)}  ·  {Code(sample.Mean)}";
        string coverage = Output("sampleCoverage").TrimEnd('%', ' ');
        bool measured = double.TryParse(coverage, NumberStyles.Float, CultureInfo.CurrentCulture, out double percent);
        ColorSampleCoverage.Text = measured ? $"Khớp trong khung   {percent:0.##}%" : "";
        if (current && sample.Dominant != target.Dominant)
            ColorSampleCoverage.Text += $"   ·   Mẫu gốc   {target.Dominant.Hex(target.Maximum)}";
        if (!current && Preview.Source != null && (Surface.Width != target.ImageWidth || Surface.Height != target.ImageHeight))
            ColorSampleCoverage.Text = "Kích thước ảnh đã đổi. Kéo khung mới để đo màu trên ảnh này.";
        ColorSampleCoverage.Visibility = ColorSampleCoverage.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        string Code(Rgb c) => $"{(sample.Maximum == 255 ? "RGB" : "RGB16")} {c.R}, {c.G}, {c.B}";
        static SolidColorBrush Swatch(Rgb c) => new(Color.FromRgb((byte)c.R, (byte)c.G, (byte)c.B));
    }

    private void CopyColorClick(object sender, RoutedEventArgs e)
    {
        CopyReading(displayedHex, "HEX copied");
    }

    private void CopyReading(string value, string message) => Try(() =>
    {
        if (string.IsNullOrEmpty(value)) return;
        Clipboard.SetText(value);
        Status.Text = message;
    });
}
