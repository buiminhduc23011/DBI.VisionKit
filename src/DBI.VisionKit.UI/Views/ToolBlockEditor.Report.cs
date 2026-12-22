using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private string? inspectionProblem;

    internal void InspectionError(string message)
    {
        Status.Text = message;
        if (!FocusedInspection) return;
        inspectionProblem = message;
        UpdateInspectionReport();
    }

    private void UpdateInspectionReport()
    {
        if (!FocusedInspection || Steps.SelectedItem is not RecipeNode node) return;
        bool hasSource = SourceSet.SelectedItem != null || imageLink != null;
        bool needsTemplate = node.TypeId == "dbi.locate" && !recipe.Assets.ContainsKey(node.Id + "/template.png");
        int count = (SourceSet.SelectedItem as ImageSet)?.Files.Count ?? 0;
        RunImages.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (count > 1) RunImages.Content = $"Run set ({count})";
        var editing = drawingRegion || roiDrag != null;
        CopyOcrText.Visibility = Visibility.Collapsed;
        InspectionValue.TextWrapping = node.TypeId == "dbi.ocr" ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ShowTextRegion(node, editing);
        ShowColorSample(node, editing);
        bool chooseObject = WaitingForObject;
        TeachFirst.Visibility = chooseObject && !editing ? Visibility.Visible : Visibility.Collapsed;
        InspectionActions.Visibility = chooseObject ? Visibility.Collapsed : Visibility.Visible;
        if (node.TypeId == "dbi.blob")
        {
            SettingsPanel.Visibility = RulePanel.Visibility = chooseObject ? Visibility.Collapsed : Visibility.Visible;
            AutoTuneButton.Visibility = chooseObject || objectSample != null ? Visibility.Collapsed : Visibility.Visible;
        }
        RunInspection.IsEnabled = hasSource && !needsTemplate && !editing && !NeedsColorImage;
        bool sampleFirst = node.TypeId == "dbi.image.colorrange" && needsColorSample;
        RunInspection.Content = sampleFirst ? "Sample color" : "Run inspection";
        RunInspection.Tag = sampleFirst ? FluentIcons.Color : FluentIcons.Play;
        RunInspection.ToolTip = sampleFirst ? "Bấm một điểm hoặc kéo khung trên ảnh để đo màu." : "Check the current image with this inspection";
        RunImages.IsEnabled = hasSource && !needsTemplate && !editing && !sampleFirst && !NeedsColorImage;
        OpenToolResults.IsEnabled = displayedRuns.ContainsKey(node.Id);

        if (teachingObject)
        {
            SetReport("Teach one object", "", "Kéo khung quanh đúng một vật trên nền trơn. Thả chuột để đếm. Nhấn Esc để hủy.");
            return;
        }
        if (pickingObject)
        {
            SetReport("Pick one object", "", "Click inside one object. This sets the threshold and size limits and runs on this image. Press Esc to cancel.");
            return;
        }
        if (editing)
        {
            SetReport(roiDrag != null ? "Editing the box" : "Drawing on the image", "",
                polygonDraft != null ? "Click to add points and press Enter to finish. Esc cancels." :
                "Release the mouse to apply. Press Esc to keep the previous settings.");
            return;
        }
        if (inspectionProblem != null)
        {
            SetReport("Check setup", "", inspectionProblem, "StudioStop");
            return;
        }
        if (!hasSource)
        {
            SetReport("Add an image", "", "Open images or select a source above the viewer.");
            return;
        }
        if (Preview.Source == null)
        {
            SetReport("Waiting for an image", "", SourceSet.SelectedItem is ImageSet { Camera: not null }
                ? "Capture a preview in camera setup or run to acquire a frame."
                : "Check the image path or select a different source.");
            return;
        }
        if (NeedsColorImage)
        {
            SetReport("Choose a color image", "", "This image is grayscale. Select a color frame or choose Add images to sample a color.");
            return;
        }
        if (needsTemplate)
        {
            SetReport("Teach a pattern first", "", "Drag a box around a feature with clear contrast. The pattern will be saved in this inspection.");
            return;
        }
        if (sampleFirst)
        {
            SetReport("Chọn vùng cần đo", "", "Bấm một điểm hoặc kéo khung trên ảnh để xem tên màu, RGB và HEX.");
            return;
        }
        var failed = Records.Items.Cast<RunRecord>().FirstOrDefault(row => row.Status == NodeRunStatus.Faulted);
        if (failed != null)
        {
            SetReport("Inspection failed", failed.Detail, RecoveryHint(node.TypeId), "StudioStop");
            return;
        }
        if (!displayedRuns.TryGetValue(node.Id,out var run) || run.Outcome != NodeRunStatus.Completed)
        {
            var ready = editableRoi != null || referenceBox != null || PolygonOutline.Visibility == Visibility.Visible;
            if (node.TypeId == "dbi.caliper.center")
                SetReport("Position the scan box", "", SetupHint.Text);
            else if (node.TypeId == "dbi.locate")
                SetReport("Ready to run", "", "Pattern saved. Run to find it or draw a search area to limit matching.");
            else if (node.TypeId == "dbi.appearance")
                SetReport("Check the training images", "", SetupHint.Text);
            else if (node.TypeId == "dbi.image.colorrange" && colorSample != null)
                SetReport("Color sampled", "", "Run to find matching pixels on the full image. Draw again to replace the sample.");
            else if (node.TypeId == "dbi.image.colorrange")
                SetReport("Ready to run", "", "Chạy với khoảng RGB đã đặt hoặc kéo khung để lấy mẫu màu mới.");
            else if (node.TypeId == "dbi.ocr")
                SetReport("Read printed text", "", "Khoanh trọn dòng chữ, chừa khoảng trống trên và dưới dấu. Chọn Việt + Anh để đọc tiếng Việt.");
            else if (node.TypeId == "dbi.blob" && objectSample != null)
                SetReport("Sample ready", "", "Run to count objects matching this sample. The blue box limits the search area.");
            else if (chooseObject)
                SetReport("What should I count?", "", editableRoi == null
                    ? "Kéo khung quanh một vật mẫu trên nền trơn. Muốn giới hạn vùng đếm, chọn Draw area."
                    : "Chọn Teach object rồi khoanh đúng một vật. Khung xanh dương là vùng đếm.");
            else if (node.TypeId == "dbi.blob")
                SetReport("Count by threshold", "", "Use Pick object for a light or dark object, or Teach object to match a sample.");
            else SetReport(ready ? "Ready to run" : CanUseFullImage(node.TypeId) ? "Using the full image" : "Set up the check", "", SetupHint.Text);
            return;
        }
        var verdict = WorkspaceRunHistory.Result(GraphRunStatus.Completed,
            Records.Items.Cast<RunRecord>().SelectMany(row => row.Verdicts ?? []), !WorkspaceRunHasSkippedTools);
        var (value,advice) = Summarize(node.TypeId,run);
        if (node.TypeId == "dbi.ocr" && value.Length > 0)
        {
            CopyOcrText.Visibility = Visibility.Visible;
            if (double.TryParse(run.Outputs.FirstOrDefault(o => o.Port == "confidence")?.Value, out var score) && score < .8)
                advice = $"Độ tin cậy {score:P0}. Kiểm tra dấu và ngôn ngữ, khoanh trọn từng dòng hoặc chọn Single line.";
        }
        if (node.TypeId == "dbi.blob" && objectSample != null)
            advice = value == "0 objects"
                ? "Check the blue area and lighting. Try All colors or re-teach one complete object on a plain background."
                : objectSample.MatchColor
                    ? "Green boxes match the sample’s size, shape and color. Choose All colors to include other colors."
                    : "Green boxes match the sample’s size and shape. Choose Same color to filter by color.";
        if (node.TypeId == "dbi.blob" && beforeObjectPick != null && value != "0 objects")
            advice = "Check the green boxes. Adjust the area limits to refine the count or choose Undo pick.";
        if (verdict == "NG" && RuleNode != null)
        {
            string check = node.TypeId switch
            {
                "dbi.blob" when value != "0 objects" => "Check the inspection area and compare the green boxes with the part.",
                "dbi.image.colorrange" => "Check the part color and lighting. Select Output to see matching pixels.",
                "dbi.caliper.center" => "Check the two endpoints of the yellow line against the part.",
                _ => advice
            };
            advice = $"Required · {RuleDescription.Text}. {check}";
        }
        if (BoxesHidden)
            advice = "Select Show boxes above the image to see the overlays.";
        SetReport(verdict is "OK" or "NG" ? verdict : "Result", value, advice,
            verdict switch { "OK" => "StudioRun", "NG" => "StudioStop", _ => "StudioAccent" }, run.Elapsed);
    }

    private void SetReport(string state, string value, string advice, string style = "StudioAccent", string time = "")
    {
        InspectionState.Text = state;
        InspectionTime.Text = time;
        if (InspectionValue.Text != value) ReadingScroll.ScrollToTop();
        InspectionValue.Text = value;
        InspectionValue.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        InspectionAdvice.Text = advice;
        InspectionState.Foreground = (Brush)FindResource(style);
        InspectionReport.Background = (Brush)FindResource(style switch
        {
            "StudioStop" => "ReportError", "StudioRun" => "ReportOK", _ => "StudioTint"
        });
    }

    private static string RecoveryHint(string type) => type switch
    {
        "dbi.barcode" => "Include a margin around the code. Check polarity and focus, then try again.",
        "dbi.ocr" => "Draw around a single line of text. Check language, polarity and focus.",
        "dbi.caliper.center" => "Drag across both edges. Check the scan direction, edge polarity and minimum contrast.",
        "dbi.locate" => "Check the search area and minimum score, or teach a clearer feature.",
        "dbi.image.colorrange" => "Use a color image and sample a small patch of the target color.",
        _ => "Check the image and parameters, then run again."
    };

    private static (string Value,string Advice) Summarize(string type, ToolRunDisplay run)
    {
        string Output(string port) => run.Outputs.FirstOrDefault(v => v.Port == port)?.Value ?? "";
        string Number(string port, string format) => double.TryParse(Output(port).TrimEnd('%',' '),NumberStyles.Float,CultureInfo.CurrentCulture,out var v)
            ? v.ToString(format,CultureInfo.CurrentCulture) : Output(port);
        return type switch
        {
            "dbi.blob" when Output("count") == "0" =>
                ("0 objects", "Select Teach object and drag around one whole object. The blue area only sets where to count."),
            "dbi.blob" => (Output("count") == "1" ? "1 object" : $"{Output("count")} objects",
                "Green boxes show counted objects. Select Mask to see just the accepted pixels."),
            "dbi.caliper.center" => (Output("distance"), "The yellow line connects the two measured edges in the blue box."),
            "dbi.histogram" => ($"Mean   {Number("mean","0.##")}", $"{Output("count")} pixels sampled. Open details for the histogram."),
            "dbi.ocr" => (Output("text"), $"Confidence   {Number("confidence","P0")}    ·    " +
                (Output("boxes") is "" or "0 contours" ? "No word positions returned." : "Green boxes mark recognized words.")),
            "dbi.barcode" => (Output("text"), $"{Output("format")}   ·   " +
                (Output("boxes") is "" or "0 contours" ? "The reader returned no position." : "Green marks the code location.")),
            "dbi.image.colorrange" when Output("matchedPixels") == "0" =>
                ("No matching pixels", "Sample the color again or widen the channel ranges in More parameters."),
            "dbi.image.colorrange" => ($"{Number("coverage","0.##")}% toàn ảnh", $"{Number("matchedPixels","N0")} pixel khớp. Chọn Output để xem vùng khớp."),
            "dbi.locate" => ($"{Number("score","P1")} match", "Green marks the match. Limit the search if there are similar features."),
            "dbi.appearance" when Output("changedCells") == "" =>
                ("Review", "Use Auto Tune to teach at least two aligned OK images. Check that the region still matches the taught area."),
            "dbi.appearance" when Output("changedCells") == "0" =>
                ("0 changed cells", "All cells are within the range learned from the OK images."),
            "dbi.appearance" => ($"{Output("changedCells")} changed cells", "Red marks areas outside the range learned from the OK images."),
            _ => ("Completed", "Open Results to inspect the outputs.")
        };
    }
}
