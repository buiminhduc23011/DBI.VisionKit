using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private void ShowTextRegion(RecipeNode node, bool editing)
    {
        // Use the original input, regardless of the selected preview layer or the word boxes.
        if (node.TypeId == "dbi.ocr" && !editing && editableRoi is {} area && Preview.Source is BitmapSource image &&
            area.Width >= 1 && area.Height >= 1 && area.Right <= image.PixelWidth && area.Bottom <= image.PixelHeight)
        {
            var bounds = new Int32Rect((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height);
            if (OcrCrop.Source is not CroppedBitmap crop || !ReferenceEquals(crop.Source, image) || crop.SourceRect != bounds)
                OcrCrop.Source = new CroppedBitmap(image, bounds);
            OcrCropPanel.Visibility = Visibility.Visible;
            return;
        }
        OcrCropPanel.Visibility = Visibility.Collapsed;
        OcrCrop.Source = null;
    }

    private void BuildOcrFields(JsonObject data, Action commit, TextBox languageCode)
    {
        string[] codes = ["vie+eng", "vie", "eng"];
        var language = new ComboBox
        {
            Tag = "OcrLanguage",
            ItemsSource = new[] { "Việt + Anh", "Tiếng Việt", "English", "Custom…" },
            ToolTip = "Chọn Việt + Anh cho văn bản có dấu. Custom cho phép nhập mã ngôn ngữ riêng."
        };
        bool syncing = false;
        void UpdateLanguage()
        {
            syncing = true;
            int index = Array.IndexOf(codes, languageCode.Text.Trim());
            language.SelectedIndex = index < 0 ? codes.Length : index;
            languageCode.Visibility = index < 0 ? Visibility.Visible : Visibility.Collapsed;
            syncing = false;
        }
        UpdateLanguage();
        Fields.Children.Add(new Label { Content = "OCR language", Target = language });
        Fields.Children.Add(language);
        languageCode.TextChanged += (_, _) => UpdateLanguage();
        language.SelectionChanged += (_, _) =>
        {
            if (syncing || language.SelectedIndex < 0) return;
            if (language.SelectedIndex < codes.Length)
            {
                languageCode.Text = codes[language.SelectedIndex];
                UpdateLanguage();
                return;
            }
            languageCode.Visibility = Visibility.Visible;
            if (FocusedInspection) MoreParameters.IsExpanded = true;
            languageCode.Focus();
            languageCode.SelectAll();
        };

        var layout = new ComboBox
        {
            Tag = "TextLayout",
            ItemsSource = new[] { "Auto", "Single line", "Text block", "Single word", "Scattered text" },
            SelectedIndex = int.TryParse(data["TextLayout"]?.ToString(), out int index) ? index : 0
        };
        Fields.Children.Add(new Label { Content = "Text layout", Target = layout });
        Fields.Children.Add(layout);
        layout.SelectionChanged += (_, _) =>
        {
            if (layout.SelectedIndex < 0) return;
            data["TextLayout"] = layout.SelectedIndex;
            commit();
        };

        var enhance = new CheckBox
        {
            Tag = "EnhanceText", Content = "Enhance small text", Margin = new Thickness(3, 6, 0, 4),
            ToolTip = "Giữ nét mảnh và dấu tiếng Việt, tự phóng to chữ nhỏ. Tắt để dùng ngưỡng thủ công.",
            IsChecked = bool.TryParse(data["EnhanceText"]?.ToString(), out bool enabled) && enabled
        };
        Fields.Children.Add(enhance);
        enhance.Checked += (_, _) => ShowManualPreprocessing(false);
        enhance.Unchecked += (_, _) => ShowManualPreprocessing(true);
        enhance.Click += (_, _) =>
        {
            data["EnhanceText"] = enhance.IsChecked == true;
            commit();
        };
    }

    private void ShowManualPreprocessing(bool visible)
    {
        foreach (var field in Fields.Children.OfType<FrameworkElement>().Concat(ExtraFields.Children.OfType<FrameworkElement>()))
            if (field.Tag is "ThresholdValue" or "ReaderPolarity" or "BlurKernelSize" or "UseAdaptiveThreshold")
                field.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CopyOcrClick(object sender, RoutedEventArgs e) =>
        CopyReading(InspectionValue.Text, "Recognized text copied");
}
