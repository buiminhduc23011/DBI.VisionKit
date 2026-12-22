using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using Point = System.Windows.Point;
using Rect = OpenCvSharp.Rect;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private bool writingFields;
    private bool drawingRegion;
    private List<Point2d>? polygonDraft;
    private Point? regionStart;
    private Action<Point>? pickCalibrationPoint;

    private static JsonObject ReadObject(string json) => JsonNode.Parse(json) switch
    {
        null => new JsonObject(),
        JsonObject obj => obj,
        _ => throw new JsonException("Parameters must be an object.")
    };

    private void BuildFields(RecipeNode? node)
    {
        colorSample = null;
        needsColorSample = false;
        ColorReadout.Visibility = Visibility.Collapsed;
        ClearCalibrationPreview();
        objectSample = null;
        SamplePanel.Visibility = StrictSample.Visibility = Visibility.Collapsed;
        SamplePreview.Source = null;
        SettingsHeading.Text = "PARAMETERS";
        Fields.Children.Clear();
        Fields.RowDefinitions.Clear();
        ExtraFields.Children.Clear();
        ExtraFields.RowDefinitions.Clear();
        MoreParameters.Visibility = Visibility.Collapsed;
        Outline.Visibility = Visibility.Collapsed;
        DrawPolygon.Visibility = node?.TypeId == "dbi.histogram" ? Visibility.Visible : Visibility.Collapsed;
        DrawSearchRegion.Visibility = node?.TypeId == "dbi.locate" ? Visibility.Visible : Visibility.Collapsed;
        PickPosePoint.Visibility = node?.TypeId == "dbi.pose.point" ? Visibility.Visible : Visibility.Collapsed;
        DrawRegion.ToolTip = (node?.TypeId == "dbi.image.colorrange" ? "Sample color from image..." : node?.TypeId == "dbi.histogram" ? "Draw rectangle on image..." : "Draw region on image...") +
            " You can also drag the existing ROI on the image.";
        DrawRegion.Content = node?.TypeId switch
        {
            "dbi.image.colorrange" => "Sample color",
            "dbi.locate" => "Teach pattern",
            "dbi.blob" when FocusedInspection => "Draw area",
            "dbi.caliper.center" or "dbi.caliper.edge" => "Draw scan box",
            _ => "Draw box"
        };
        DrawRegion.Visibility = node?.TypeId is "dbi.appearance" or "dbi.histogram" or "dbi.blob" or "dbi.ocr" or "dbi.barcode" or "dbi.locate" or "dbi.caliper.center" or "dbi.caliper.edge" or "dbi.image.colorrange"
            ? Visibility.Visible : Visibility.Collapsed;
        if (node == null || node.TypeId is "dbi.frame" or "dbi.distance.calibrated" or "dbi.distance.pixel" or "dbi.distance.fixture") return;
        JsonObject data;
        try { data = ReadObject(Settings.Text); }
        catch (JsonException)
        {
            Fields.Children.Add(new TextBlock { Text = "Correct the advanced parameters to edit these fields.", TextWrapping = TextWrapping.Wrap });
            return;
        }

        void Commit()
        {
            if (ReferenceEquals(node, newCounter)) newCounter = null;
            foreach (var residual in calibrationResiduals) residual.Text = "";
            CalibratedPixels.Source = null;
            if (CalibratedTab.IsSelected) ImageTab.IsSelected = true;
            CalibratedTab.Visibility = Visibility.Collapsed;
            writingFields = true;
            try { Settings.Text = data.ToJsonString(indented); }
            finally { writingFields = false; }
        }

        TextBox Field(string key, string label, object fallback, JsonObject? parent = null)
        {
            var owner = parent ?? data;
            string current = owner[key]?.ToString() ?? Convert.ToString(fallback,CultureInfo.InvariantCulture)!;
            var input = new TextBox { Text = current, Tag = key };
            AutomationProperties.SetName(input,label);
            Fields.Children.Add(new Label { Content = label, Target = input });
            Fields.Children.Add(input);
            input.TextChanged += (_, _) =>
            {
                if (updatingColorRange) return;
                var text = input.Text;
                owner[key] = fallback switch
                {
                    int when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) => JsonValue.Create(n),
                    double when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) => JsonValue.Create(n),
                    _ => JsonValue.Create(text)
                };
                if (key == "SampleTolerance" && colorSample != null)
                    UpdateColorLimits(data);
                Commit();
            };
            return input;
        }

        ComboBox Choice<T>(string key,string label,JsonObject? parent = null) where T : struct, Enum
        {
            var owner = parent ?? data;
            var picker = new ComboBox { ItemsSource = Enum.GetValues<T>(), Tag = key };
            if (Enum.TryParse<T>(owner[key]?.ToString() ?? "0",out var current)) picker.SelectedItem = current;
            Fields.Children.Add(new Label { Content = label, Target = picker });
            Fields.Children.Add(picker);
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is T value)
                {
                    owner[key] = Convert.ToInt32(value);
                    Commit();
                }
            };
            return picker;
        }

        switch (node.TypeId)
        {
            case "dbi.locate":
                Field("ReferenceX","Reference X (px)",0);
                Field("ReferenceY","Reference Y (px)",0);
                Field("Threshold","Minimum match score (0 to 1)",0.9);
                Field("AngleLimit","Rotation limit (+/- degrees)",0);
                Field("AngleStep","Rotation step (degrees)",5);
                Field("MinScalePercent","Minimum scale (%)",100);
                Field("MaxScalePercent","Maximum scale (%)",100);
                Field("ScaleStepPercent","Scale step (%)",5);
                var useSearch = new CheckBox { Content = "Limit search region", IsChecked = bool.TryParse(data["UseSearchRegion"]?.ToString(),out bool searchEnabled) && searchEnabled };
                Fields.Children.Add(useSearch);
                useSearch.Click += (_,_) => { data["UseSearchRegion"] = useSearch.IsChecked == true; Commit(); };
                Field("SearchX","Search X (px)",0);
                Field("SearchY","Search Y (px)",0);
                Field("SearchWidth","Search width (px)",0);
                Field("SearchHeight","Search height (px)",0);
                break;
            case "dbi.caliper.edge":
            case "dbi.caliper.center":
                if (data["Roi"] is JsonObject roi)
                {
                    Field("X","Part X (px)",0,roi);
                    Field("Y","Part Y (px)",0,roi);
                    Field("Width","Scan width (px)",40,roi);
                    Field("Height","Scan height (px)",10,roi);
                }
                Choice<SearchDirection>("Direction","Scan direction");
                Choice<EdgePolarity>("FirstPolarity","First edge polarity");
                if (node.TypeId == "dbi.caliper.center")
                {
                Choice<EdgePolarity>("SecondPolarity","Second edge polarity");
                var pairSelection = Choice<EdgePairSelection>("PairSelection","Edge pair selection");
                var expectedPairWidth = Field("ExpectedWidth","Expected pair width (px, 0 = widest)",0d);
                expectedPairWidth.IsEnabled = data["Scoring"] is JsonObject || pairSelection.SelectedItem is EdgePairSelection.WidestOrExpected;
                pairSelection.SelectionChanged += (_,_) => expectedPairWidth.IsEnabled = data["Scoring"] is JsonObject || pairSelection.SelectedItem is EdgePairSelection.WidestOrExpected;
                }
                Field("MinimumContrast","Minimum edge contrast (0 to 255)",0);
                var projection = new CheckBox { Content = "Average across scan width", IsChecked = bool.TryParse(data["UseProjection"]?.ToString(),out bool useProjection) && useProjection };
                Fields.Children.Add(projection);
                projection.Click += (_,_) => { data["UseProjection"] = projection.IsChecked == true; Commit(); };
                var subpixel = new CheckBox { Content = "Refine edges to subpixel", IsChecked = bool.TryParse(data["UseSubpixel"]?.ToString(),out bool useSubpixel) && useSubpixel };
                Fields.Children.Add(subpixel);
                subpixel.Click += (_,_) => { data["UseSubpixel"] = subpixel.IsChecked == true; Commit(); };
                var filterHalfSize = Field("FilterHalfSize","Gaussian derivative half size (0 = Canny, 1 to 64)",0);
                var cannyLow = Field("Low","Canny low threshold",50d);
                var cannyHigh = Field("High","Canny high threshold",150d);
                void EnableCanny() => cannyLow.IsEnabled = cannyHigh.IsEnabled = filterHalfSize.Text == "0";
                EnableCanny();
                filterHalfSize.TextChanged += (_,_) => EnableCanny();
                var scoringEnabled = new CheckBox { Content = "Score edge patterns", IsChecked = data["Scoring"] is JsonObject, Margin = new Thickness(0,8,0,0) };
                Fields.Children.Add(scoringEnabled);
                scoringEnabled.Click += (_,_) =>
                {
                    data["Scoring"] = scoringEnabled.IsChecked == true
                        ? JsonSerializer.SerializeToNode(new CaliperScoringSettings([new(CaliperScoreType.Position,50,10,0,0,1)])) : null;
                    Commit();
                    BuildFields(node);
                };
                if (data["Scoring"] is JsonObject scoring)
                {
                    Fields.Children.Add(new TextBlock { Text = "Position and size use scan pixels, or model-width units for relative methods. Contrast is normalized to 0 to 1; straddle is 0 or 1. The total is the geometric mean.", TextWrapping = TextWrapping.Wrap });
                    Field("MaximumResults","Maximum results (1 to 100)",10,scoring);
                    Field("MinimumScore","Minimum score (0 to 1)",0d,scoring);
                    if (scoring["Rules"] is JsonArray rules)
                    {
                        foreach (var item in rules.ToArray())
                        {
                            if (item is not JsonObject rule) continue;
                            Fields.Children.Add(new Separator { Margin = new Thickness(0,6,0,6) });
                            var method = Choice<CaliperScoreType>("Type","Scoring method",rule);
                            method.SelectionChanged += (_,_) =>
                            {
                                bool increasing = method.SelectedItem is CaliperScoreType.Contrast or CaliperScoreType.Straddle;
                                bool relative = method.SelectedItem is CaliperScoreType.PositionRelative or CaliperScoreType.SizeRelative;
                                rule["Cutoff"] = increasing ? 0 : relative ? 2 : 50;
                                rule["X1"] = increasing ? 0 : relative ? 1 : 10;
                                rule["X0"] = increasing ? 1 : 0;
                                rule["Y1"] = 0;
                                rule["Y0"] = 1;
                                Commit();
                                BuildFields(node);
                            };
                            Field("Cutoff","Cutoff",50d,rule);
                            Field("X1","Input X1",10d,rule);
                            Field("X0","Input X0",0d,rule);
                            Field("Y1","Output Y1 (0 to 1)",0d,rule);
                            Field("Y0","Output Y0 (0 to 1)",1d,rule);
                            var removeRule = new Button { Content = "Remove scoring method" };
                            Fields.Children.Add(removeRule);
                            removeRule.Click += (_,_) => { rules.Remove(rule); Commit(); BuildFields(node); };
                        }
                        var addRule = new Button { Content = "Add scoring method", Margin = new Thickness(0,6,0,0) };
                        Fields.Children.Add(addRule);
                        addRule.Click += (_,_) => { rules.Add(JsonSerializer.SerializeToNode(new CaliperScoreRule(CaliperScoreType.Position,50,10,0,0,1))); Commit(); BuildFields(node); };
                    }
                }
                break;
            case "dbi.blob.point":
                Choice<BlobSelectionSpace>("Space","Selection coordinates");
                var blobSelection = Choice<BlobSelectionMode>("Mode","Blob selection");
                var blobIndex = Field("Index","Blob index (zero-based)",0);
                blobIndex.IsEnabled = blobSelection.SelectedItem is BlobSelectionMode.Index;
                blobSelection.SelectionChanged += (_,_) => blobIndex.IsEnabled = blobSelection.SelectedItem is BlobSelectionMode.Index;
                break;
            case "dbi.calibration.planar":
                Choice<CalibrationModel>("Model","Calibration model");
                AddCheckerboardControls(data);
                AddCalibrationFields(data,Commit);
                break;
            case "dbi.image.colorrange":
                BuildColorSampleFields(data, Commit);
                Fields.Children.Add(new TextBlock { Text = "Channel range 0–255 (8-bit) or 0–65535 (16-bit).", TextWrapping = TextWrapping.Wrap });
                Field("RedMin","Red minimum",0); Field("RedMax","Red maximum",65535);
                Field("GreenMin","Green minimum",0); Field("GreenMax","Green maximum",65535);
                Field("BlueMin","Blue minimum",0); Field("BlueMax","Blue maximum",65535);
                Field("SampleTolerance","Extra tolerance (levels)",0);
                break;
            case "dbi.image.channel":
                Choice<ImageChannel>("Channel","Image channel");
                break;
            case "dbi.image.morphology":
                Choice<ImageMorphology>("Operation","Operation");
                Choice<ImageKernelShape>("Shape","Kernel shape");
                Field("KernelSize","Kernel size (odd, 1 to 31)",3);
                Field("Iterations","Iterations (1 to 10)",1);
                break;
            case "dbi.image.smooth":
                var smoothMode = Choice<SmoothImageMode>("Mode","Smoothing mode");
                Field("KernelSize","Kernel size (odd, 1 to 31; 16-bit median: max 5)",3);
                var sigma = Field("Sigma","Gaussian sigma (0 = automatic)",0d);
                sigma.IsEnabled = smoothMode.SelectedItem is SmoothImageMode.Gaussian;
                smoothMode.SelectionChanged += (_,_) => sigma.IsEnabled = smoothMode.SelectedItem is SmoothImageMode.Gaussian;
                break;
            case "dbi.image.threshold":
                var thresholdValue = Field("Threshold","Threshold (0 to 255 for 8-bit, 0 to 65535 for 16-bit)",127);
                var automatic = new CheckBox { Content = "Automatic threshold (Otsu)",
                    IsChecked = bool.TryParse(data["Auto"]?.ToString(),out bool auto) && auto };
                Fields.Children.Add(automatic);
                thresholdValue.IsEnabled = automatic.IsChecked != true;
                automatic.Click += (_,_) =>
                {
                    data["Auto"] = automatic.IsChecked == true;
                    thresholdValue.IsEnabled = automatic.IsChecked != true;
                    Commit();
                };
                var invert = new CheckBox { Content = "Invert output",
                    IsChecked = bool.TryParse(data["Invert"]?.ToString(),out bool inverted) && inverted };
                Fields.Children.Add(invert);
                invert.Click += (_,_) => { data["Invert"] = invert.IsChecked == true; Commit(); };
                break;
            case "dbi.pose.point":
                Field("X","Point X in fixture (px)",0d);
                Field("Y","Point Y in fixture (px)",0d);
                break;
            case "dbi.pose.offset":
                Field("X","Offset X (part px)",0d);
                Field("Y","Offset Y (part px)",0d);
                Field("AngleDegrees","Offset angle (degrees)",0d);
                Field("Scale","Relative scale",1d);
                break;
            case "dbi.input.pose":
                Field("X","Default X (px)",0d);
                Field("Y","Default Y (px)",0d);
                Field("AngleDegrees","Default angle (degrees)",0d);
                Field("Scale","Default scale",1d);
                break;
            case "dbi.input.number":
                Field("Value","Default value",0d);
                break;
            case "dbi.input.text":
                Field("Value","Default text","");
                break;
            case "dbi.compare.text":
                Field("Expected","Expected text","");
                var ignoreCase = new CheckBox { Content = "Ignore case",
                    IsChecked = bool.TryParse(data["IgnoreCase"]?.ToString(),out bool ignore) && ignore };
                Fields.Children.Add(ignoreCase);
                ignoreCase.Click += (_,_) => { data["IgnoreCase"] = ignoreCase.IsChecked == true; Commit(); };
                break;
            case "dbi.tolerance.number":
                Field("Minimum","Minimum value",0d);
                Field("Maximum","Maximum value",1d);
                break;
            case "dbi.tolerance.part":
            case "dbi.tolerance.mm":
            case "dbi.tolerance.px":
                bool metric = node.TypeId.EndsWith(".mm",StringComparison.Ordinal);
                string unit = metric ? "mm" : node.TypeId == "dbi.tolerance.part" ? "taught px" : "px";
                Field("Minimum",$"Minimum distance ({unit})",metric ? 0d : 18d);
                Field("Maximum",$"Maximum distance ({unit})",metric ? 1d : 22d);
                break;
            default:
                if (node.TypeId == "dbi.histogram")
                {
                    var mode = Choice<HistogramBinMode>("BinMode","Bin mode");
                    var count = Field("NumBins","Number of bins",256);
                    count.IsEnabled = mode.SelectedItem is not HistogramBinMode.Auto;
                    mode.SelectionChanged += (_, _) => count.IsEnabled = mode.SelectedItem is not HistogramBinMode.Auto;
                }
                if (node.TypeId == "dbi.ocr")
                {
                    BuildOcrFields(data, Commit, Field("Language","Language code","eng"));
                    Field("TessdataPath","OCR language data folder","./tessdata");
                }
                if (node.TypeId is "dbi.ocr" or "dbi.barcode")
                {
                    var threshold = Field("ThresholdValue",node.TypeId == "dbi.barcode"
                        ? "Binary threshold (0 disables fixed threshold)" : "Binary threshold (0 to 255)",127);
                    var adaptive = new CheckBox { Content = "Adaptive threshold", Tag = "UseAdaptiveThreshold",
                        IsChecked = bool.TryParse(data["UseAdaptiveThreshold"]?.ToString(),out bool value) && value };
                    var fixtureRegion = new CheckBox { Content = "Region uses fixture coordinates",
                        IsChecked = bool.TryParse(data["RegionInFixture"]?.ToString(),out bool inFixture) && inFixture };
                    Fields.Children.Add(fixtureRegion);
                    fixtureRegion.Click += (_,_) => { data["RegionInFixture"] = fixtureRegion.IsChecked == true; Commit(); };
                    Fields.Children.Add(adaptive);
                    threshold.IsEnabled = adaptive.IsChecked != true;
                    adaptive.Click += (_,_) =>
                    {
                        data["UseAdaptiveThreshold"] = adaptive.IsChecked == true;
                        threshold.IsEnabled = adaptive.IsChecked != true;
                        Commit();
                    };
                    var polarity = new ComboBox { Tag = "ReaderPolarity", ItemsSource = new[] { "Dark on light", "Light on dark" },
                        SelectedIndex = int.TryParse(data["ThresholdType"]?.ToString(),out int kind) && (kind & 7) == 1 ? 1 : 0 };
                    Fields.Children.Add(new Label { Content = "Text or code polarity", Target = polarity });
                    Fields.Children.Add(polarity);
                    polarity.SelectionChanged += (_,_) => { data["ThresholdType"] = polarity.SelectedIndex; Commit(); };
                }
                if (node.TypeId == "dbi.appearance")
                {
                    Field("NoiseMargin","Intensity margin (0 to 254)",15);
                    Field("DefectCells","Reject at changed cells (1 to 4096)",8);
                    var aligned = new CheckBox { Content = "Region uses fixture coordinates",
                        IsChecked = bool.TryParse(data["RegionInFixture"]?.ToString(),out var useFixture) && useFixture };
                    Fields.Children.Add(aligned);
                    aligned.Click += (_,_) => { data["RegionInFixture"] = aligned.IsChecked == true; Commit(); };
                }
                if (node.TypeId is not ("dbi.appearance" or "dbi.histogram" or "dbi.blob")) Field("BlurKernelSize","Blur kernel (px)",5);
                if (node.TypeId == "dbi.blob")
                {
                    BuildObjectSampleFields(data);
                    if (!FocusedInspection && data.ContainsKey("ObjectSample"))
                    {
                        var matchColor = new CheckBox { Content = "Match sample color", IsChecked = objectSample?.MatchColor == true };
                        matchColor.Click += (_,_) =>
                        {
                            if (objectSample == null) return;
                            objectSample = objectSample with { MatchColor = matchColor.IsChecked == true };
                            data["ObjectSample"] = JsonSerializer.SerializeToNode(objectSample);
                            Commit();
                        };
                        Fields.Children.Add(matchColor);
                        var clear = new Button { Content = "Clear object sample" };
                        clear.Click += ClearSampleClick;
                        Fields.Children.Add(clear);
                    }
                }
                if (node.TypeId == "dbi.blob" && !data.ContainsKey("ObjectSample"))
                {
                    bool Enabled(string key) => bool.TryParse(data[key]?.ToString(),out var value) && value;
                    var mode = new ComboBox { Tag = "BlobSegmentation", ItemsSource = new[] {
                        "Hard fixed threshold", "Hard relative threshold", "Soft fixed threshold", "Previously segmented image", "Soft relative threshold", "Hard dynamic threshold" },
                        SelectedIndex = int.TryParse(data["BlobUnitWeightLevel"]?.ToString(),out var unitValue) && unitValue > 0 ? 3 :
                            Enabled("UseSoftBlobThreshold") ? (Enabled("UseRelativeBlobThreshold") ? 4 : 2) : Enabled("UseRelativeBlobThreshold") ? 1 : Enabled("UseDynamicBlobThreshold") ? 5 : 0 };
                    Fields.Children.Add(new Label { Content = "Segmentation mode",Target = mode });
                    Fields.Children.Add(mode);
                    var blur = Field("BlurKernelSize","Blur kernel (px)",5);
                    var unitLevel = Field("BlobUnitWeightLevel","Presegmented input level for weight 1",0);
                    var softLow = Field("BlobSoftLow","Lower soft threshold",64);
                    var softHigh = Field("BlobSoftHigh","Upper soft threshold",192);
                    var softLowPercent = Field("BlobSoftLowPercent","Lower threshold between tails (%)",25d);
                    var softHighPercent = Field("BlobSoftHighPercent","Upper threshold between tails (%)",75d);
                    var steps = Field("BlobSoftSteps","Softness steps",16);
                    var fixedThreshold = Field("ThresholdValue","Binary threshold (0 to 255)",127);
                    var leftTail = Field("BlobLeftTailPercent","Left tail (%)",5d);
                    var rightTail = Field("BlobRightTailPercent","Right tail (%)",5d);
                    var fraction = Field("BlobThresholdPercent","Threshold between tails (%)",50d);
                    var polarity = AddBlobSegmentationFields(data,Commit);
                    void SetMode()
                    {
                        // IsEnabled is inherited from the temporarily disabled editor during playback.
                        static void Show(bool visible,params TextBox[] fields)
                        {
                            foreach (var field in fields)
                            {
                                field.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                                field.IsEnabled = visible;
                            }
                        }
                        polarity.IsEnabled = mode.SelectedIndex != 3;
                        Show(mode.SelectedIndex != 3,blur);
                        Show(mode.SelectedIndex == 3,unitLevel);
                        Show(mode.SelectedIndex == 0,fixedThreshold);
                        Show(mode.SelectedIndex is 1 or 4,leftTail,rightTail);
                        Show(mode.SelectedIndex == 1,fraction);
                        Show(mode.SelectedIndex == 4,softLowPercent,softHighPercent,steps);
                        Show(mode.SelectedIndex == 2,softLow,softHigh);
                    }
                    SetMode();
                    mode.SelectionChanged += (_,_) =>
                    {
                        data["UseRelativeBlobThreshold"] = mode.SelectedIndex is 1 or 4;
                        data["UseSoftBlobThreshold"] = mode.SelectedIndex is 2 or 4;
                        data["UseDynamicBlobThreshold"] = mode.SelectedIndex == 5;
                        unitLevel.Text = mode.SelectedIndex == 3 ? "255" : "0";
                        SetMode();
                        Commit();
                    };
                    Field("MinArea","Minimum area (px²)",100d);
                    Field("MaxArea","Maximum area (px²)",100000d);
                }
                var useRoi = new CheckBox { Content = "Use image region", Margin = new Thickness(0,8,0,0),
                    IsChecked = bool.TryParse(data["UseRoi"]?.ToString(),out bool enabled) && enabled };
                Fields.Children.Add(useRoi);
                useRoi.Click += (_, _) => { data["UseRoi"] = useRoi.IsChecked == true; Commit(); };
                if (node.TypeId == "dbi.histogram" && data["PolygonRegion"] is JsonObject polygon)
                {
                    Fields.Children.Add(new TextBlock { Text = $"Polygon ({(polygon["Vertices"] as JsonArray)?.Count ?? 0} vertices)" });
                    break;
                }
                // Existing multi-region presets use the first rectangle for these tools.
                var firstRegion = (data["RoiRegions"] as JsonArray)?.FirstOrDefault() as JsonObject;
                string prefix = firstRegion == null ? "Roi" : "";
                Field(prefix + "X","Region X (px)",0,firstRegion);
                Field(prefix + "Y","Region Y (px)",0,firstRegion);
                Field(prefix + "Width","Region width (px)",100,firstRegion);
                Field(prefix + "Height","Region height (px)",100,firstRegion);
                break;
        }
        if (FocusedInspection) GroupInspectionSettings();
        if (node.TypeId == "dbi.ocr")
            ShowManualPreprocessing(Fields.Children.OfType<CheckBox>().Single(c => c.Tag is "EnhanceText").IsChecked != true);
        ArrangeFields(Fields);
    }

    private ComboBox AddBlobSegmentationFields(JsonObject data, Action commit)
    {
        int.TryParse(data["ThresholdType"]?.ToString(),out int threshold);
        var polarity = new ComboBox { Tag = "BlobPolarity", ItemsSource = new[] { "Light objects", "Dark objects" },
            SelectedIndex = (threshold & 7) switch { 0 => 0, 1 => 1, _ => -1 } };
        Fields.Children.Add(new Label { Content = "Foreground polarity", Target = polarity });
        Fields.Children.Add(polarity);
        polarity.SelectionChanged += (_,_) =>
        {
            data["ThresholdType"] = (threshold & ~7) | polarity.SelectedIndex;
            commit();
        };

        var picker = new ComboBox { Tag = "MorphologyOperation", ItemsSource = Enum.GetValues<BlobMorphology>(), SelectedIndex = 0 };
        Fields.Children.Add(new Label { Content = "Morphology operations (3 x 3)", Target = picker });
        Fields.Children.Add(picker);
        var steps = new ListBox { MinHeight = 24 };
        if (data["BlobMorphologySteps"] is JsonArray saved)
            foreach (var item in saved) steps.Items.Add(Enum.TryParse<BlobMorphology>(item?.ToString(),out var value)
                ? value : (object)(item?.ToString() ?? ""));
        Fields.Children.Add(steps);
        var actions = new WrapPanel();
        Fields.Children.Add(actions);
        void Save()
        {
            data["BlobMorphologySteps"] = JsonSerializer.SerializeToNode(steps.Items.Cast<object>().ToArray());
            commit();
        }
        void Button(string name, Action action)
        {
            var button = new Button { Content = name };
            button.Click += (_,_) => action();
            actions.Children.Add(button);
        }
        void Move(int offset)
        {
            int index = steps.SelectedIndex;
            if (index < 0 || index + offset < 0 || index + offset >= steps.Items.Count) return;
            var item = steps.SelectedItem;
            steps.Items.RemoveAt(index);
            steps.Items.Insert(index + offset,item);
            steps.SelectedIndex = index + offset;
            Save();
        }
        Button("Add operation",() => { steps.SelectedIndex = steps.Items.Add(picker.SelectedItem); Save(); });
        Button("Move up",() => Move(-1));
        Button("Move down",() => Move(1));
        Button("Remove operation",() =>
        {
            if (steps.SelectedIndex < 0) return;
            steps.Items.RemoveAt(steps.SelectedIndex);
            Save();
        });
        return polarity;
    }

    private void AddCheckerboardControls(JsonObject data)
    {
        var panel = new StackPanel();
        TextBox Entry(string label,string initial)
        {
            var field = new TextBox { Text = initial };
            panel.Children.Add(new Label { Content = label, Target = field });
            panel.Children.Add(field);
            return field;
        }
        var columns = Entry("Inner corners across",data["BoardColumns"]?.ToString() ?? "7");
        var rows = Entry("Inner corners down",data["BoardRows"]?.ToString() ?? "5");
        var pitch = Entry("Square pitch (mm)",data["PitchMm"]?.ToString() ?? "");
        var detect = new Button { Content = "Detect grid on image", HorizontalAlignment = HorizontalAlignment.Left };
        detect.Click += async (_, e) =>
        {
            if (imagePath == null) ChooseImage(detect,e);
            if (imagePath == null) return;
            await Busy(async () =>
            {
                if (!int.TryParse(columns.Text,out var nx) || !int.TryParse(rows.Text,out var ny) ||
                    !double.TryParse(pitch.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var spacing))
                    throw new InvalidDataException("Enter the grid dimensions and square pitch.");
                using var image = ((System.Windows.Media.Imaging.BitmapSource)Preview.Source).ToMat();
                var pairs = await Task.Run(() => PlanarCalibration.DetectCheckerboard(image,nx,ny,spacing));
                data["BoardColumns"] = nx;
                data["BoardRows"] = ny;
                data["PitchMm"] = spacing;
                data["Points"] = JsonSerializer.SerializeToNode(pairs);
                Settings.Text = data.ToJsonString(indented);
                CalibrationMarks.Children.Clear();
                foreach (var pair in pairs)
                {
                    var dot = new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Fill = System.Windows.Media.Brushes.Lime };
                    Canvas.SetLeft(dot,pair.PixelX-1.5);
                    Canvas.SetTop(dot,pair.PixelY-1.5);
                    CalibrationMarks.Children.Add(dot);
                }
                foreach (var (index,label) in new[] { (0,"O"),(nx-1,"+X"),((ny-1)*nx,"+Y") })
                {
                    var mark = new TextBlock { Text = label, Background = System.Windows.Media.Brushes.Black, Foreground = System.Windows.Media.Brushes.White };
                    Canvas.SetLeft(mark,pairs[index].PixelX+3);
                    Canvas.SetTop(mark,pairs[index].PixelY);
                    CalibrationMarks.Children.Add(mark);
                }
                ImageTab.IsSelected = true;
                Status.Text = $"{pairs.Length} points. Calibration RMS: {PlanarCalibration.Fit(data.Deserialize<CalibrationSettings>()!).RmsErrorPixels:G5} px";
            });
        };
        panel.Children.Add(detect);
        Fields.Children.Add(new Expander { Header = "Checkerboard", Content = panel });
    }

    private void ClearCalibrationPreview()
    {
        CalibratedPixels.Source = null;
        if (CalibratedTab.IsSelected) ImageTab.IsSelected = true;
        CalibratedTab.Visibility = Visibility.Collapsed;
        calibrationResiduals.Clear();
    }

    private readonly List<TextBlock> calibrationResiduals = new();

    private void SaveCalibratedImage(object sender,RoutedEventArgs e)
    {
        if (CalibratedPixels.Source is not System.Windows.Media.Imaging.BitmapSource) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG image|*.png", DefaultExt = ".png" };
        if (dialog.ShowDialog(System.Windows.Window.GetWindow(this)) == true)
            Try(() => SaveCalibratedImageTo(dialog.FileName));
    }

    internal void SaveCalibratedImageTo(string path)
    {
        if (CalibratedPixels.Source is not System.Windows.Media.Imaging.BitmapSource source)
            throw new InvalidOperationException("No calibrated image is available.");
        using var pixels = ImageViewport.ToPixelMat(source);
        if (!pixels.SaveImage(path)) throw new IOException("Could not save the calibrated image.");
    }
    private void AddCalibrationFields(JsonObject data,Action commit)
    {
        if (data["Points"] is not JsonArray points)
        {
            Fields.Children.Add(new TextBlock { Text = "Enter a Points array in advanced parameters." });
            return;
        }
        var grid = new Grid();
        string[] keys = ["PixelX","PixelY","WorldX","WorldY"];
        string[] labels = ["X (px)","Y (px)","X (mm)","Y (mm)"];
        void Cell(UIElement element,int row,int column)
        {
            Grid.SetRow(element,row);
            Grid.SetColumn(element,column);
            grid.Children.Add(element);
        }
        for (int i=0; i<7; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i < 4 ? new GridLength(1,GridUnitType.Star) : GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i=0; i<labels.Length; i++) Cell(new TextBlock { Text = labels[i] },0,i);
        Cell(new TextBlock { Text = "Error (px)" },0,6);
        for (int i=0; i<points.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (points[i] is not JsonObject pair) continue;
            for (int j=0; j<keys.Length; j++)
            {
                var key = keys[j];
                var field = new TextBox { Text = pair[key]?.ToString() ?? "", MinWidth = 32 };
                AutomationProperties.SetName(field,$"Point {i+1} {labels[j]}");
                field.TextChanged += (_, _) =>
                {
                    pair[key] = double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value) && double.IsFinite(value)
                        ? JsonValue.Create(value) : JsonValue.Create(field.Text);
                    commit();
                };
                Cell(field,i+1,j);
            }
            var pick = new Button { Content = "Pick", ToolTip = "Pick pixel on reference image" };
            pick.Click += (_, e) =>
            {
                if (imagePath == null) ChooseImage(pick,e);
                if (imagePath == null) return;
                ImageTab.IsSelected = true;
                Surface.Cursor = Cursors.Cross;
                Status.Text = "Click the point on the reference image.";
                pickCalibrationPoint = position =>
                {
                    pair["PixelX"] = Math.Clamp(Math.Floor(position.X),0,Surface.Width-1);
                    pair["PixelY"] = Math.Clamp(Math.Floor(position.Y),0,Surface.Height-1);
                    Settings.Text = data.ToJsonString(indented);
                    SetupTab.IsSelected = true;
                };
            };
            Cell(pick,i+1,4);
            var remove = new Button { Content = "Remove" };
            remove.Click += (_, _) => { points.Remove(pair); Settings.Text = data.ToJsonString(indented); };
            Cell(remove,i+1,5);
            var residual = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            calibrationResiduals.Add(residual);
            Cell(residual,i+1,6);
        }
        Fields.Children.Add(grid);
        var add = new Button { Content = "Add point pair", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) =>
        {
            points.Add(JsonSerializer.SerializeToNode(new CalibrationPair(0,0,0,0)));
            Settings.Text = data.ToJsonString(indented);
        };
        Fields.Children.Add(add);
        var fit = new Button { Content = "Compute calibration", HorizontalAlignment = HorizontalAlignment.Left };
        fit.Click += (_, _) => Try(() =>
        {
            var settings = data.Deserialize<CalibrationSettings>() ?? throw new InvalidDataException("Missing calibration points.");
            var transform = PlanarCalibration.Fit(settings);
            for (int i=0; i<settings.Points.Length; i++)
            {
                var p = settings.Points[i];
                var prediction = transform.Reproject(p.WorldX,p.WorldY);
                calibrationResiduals[i].Text = prediction.DistanceTo(new Point2d(p.PixelX,p.PixelY)).ToString("G5");
            }
            Status.Text = $"Calibration RMS: {transform.RmsErrorPixels:G5} px";
        });
        Fields.Children.Add(fit);
        var extent = new ComboBox { ItemsSource = new[] { "Full input image", "Calibration points" },
            SelectedIndex = data["PreviewExtent"]?.ToString() == "points" ? 1 : 0 };
        Fields.Children.Add(new Label { Content = "Calibrated image extent", Target = extent });
        Fields.Children.Add(extent);
        var pitch = new TextBox { Text = data["PreviewPitchMm"]?.ToString() ?? "" };
        Fields.Children.Add(new Label { Content = "Calibrated image pitch (mm/pixel)", Target = pitch });
        Fields.Children.Add(pitch);
        var rectify = new Button { Content = "Show calibrated image", HorizontalAlignment = HorizontalAlignment.Left };
        rectify.Click += async (_, e) =>
        {
            if (imagePath == null) ChooseImage(rectify,e);
            if (imagePath == null) return;
            await Busy(async () =>
            {
                if (!double.TryParse(pitch.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var spacing) ||
                    !double.IsFinite(spacing) || spacing <= 0)
                    throw new InvalidDataException("Enter a positive output pitch in mm/pixel.");
                var settings = data.Deserialize<CalibrationSettings>() ?? throw new InvalidDataException("Missing calibration points.");
                var transform = PlanarCalibration.Fit(settings);
                Point2d[] bounds = extent.SelectedIndex == 1
                    ? settings.Points.Select(p => new Point2d(p.WorldX,p.WorldY)).ToArray()
                    : [transform.Map(0,0),transform.Map(Surface.Width-1,0),
                       transform.Map(0,Surface.Height-1),transform.Map(Surface.Width-1,Surface.Height-1)];
                var origin = new Point2d(bounds.Min(p => p.X),bounds.Min(p => p.Y));
                double width = Math.Ceiling((bounds.Max(p => p.X)-origin.X)/spacing)+1;
                double height = Math.Ceiling((bounds.Max(p => p.Y)-origin.Y)/spacing)+1;
                if (width*height > 16777216 || width > 32766 || height > 32766)
                    throw new InvalidDataException("Increase the pitch to keep the preview within 16 megapixels and 32766 pixels per side.");
                using var image = ImageViewport.ToPixelMat(nativeGray16 ?? (System.Windows.Media.Imaging.BitmapSource)Preview.Source);
                using var corrected = await Task.Run(() => transform.Rectify(image,origin,new OpenCvSharp.Size((int)width,(int)height),spacing));
                data["PreviewExtent"] = extent.SelectedIndex == 1 ? "points" : "image";
                data["PreviewPitchMm"] = spacing;
                Settings.Text = data.ToJsonString(indented);
                CalibratedPixels.Source = corrected.ToBitmapSource();
                CalibratedScale.Text = $"Origin ({origin.X:G5}, {origin.Y:G5}) mm   {spacing:G5} mm/pixel   {width} x {height} px";
                CalibratedTab.Visibility = Visibility.Visible;
                CalibratedTab.IsSelected = true;
            });
        };
        Fields.Children.Add(rectify);
    }

    private static void ValidateImageParameters(RecipeNode node)
    {
        VisionParameters parameters;
        try
        {
            if (node.TypeId == "dbi.histogram")
            {
                var histogram = node.Parameters?.Deserialize<HistogramSettings>() ?? new();
                histogram.BinCount(65536);
                if (histogram.ActivePolygon() != null) return;
                parameters = histogram;
            }
            else parameters = node.Parameters?.Deserialize<VisionParameters>() ?? new();
            if (node.TypeId == "dbi.blob" && node.Parameters is {} options && options.TryGetProperty("ObjectSample", out var data))
            {
                var sample = data.Deserialize<ObjectSample>() ?? throw new InvalidDataException("Missing object sample.");
                sample.Validate();
                if (options.TryGetProperty("AreaRule", out _) || options.TryGetProperty("Teaching", out _))
                    throw new InvalidDataException("Use separate Count objects steps for an object sample and Auto Tune.");
            }
        }
        catch (JsonException ex) { throw new InvalidDataException($"{node.Id}: {ex.Path} has an invalid value.",ex); }
        if (node.TypeId == "dbi.blob" && parameters.BlobUnitWeightLevel is < 0 or > 65535)
            throw new InvalidDataException($"{node.Id}: unit weight level must be between 0 and 65535.");
        if (node.TypeId == "dbi.blob" && parameters.BlobUnitWeightLevel == 0 && parameters.UseSoftBlobThreshold)
        {
            try { parameters.ValidateSoftBlobThreshold(65535); }
            catch (ArgumentException ex) { throw new InvalidDataException($"{node.Id}: {ex.Message}",ex); }
        }
        else if (node.TypeId == "dbi.blob" && parameters.BlobUnitWeightLevel == 0 && parameters.UseRelativeBlobThreshold)
        {
            try { parameters.ValidateRelativeBlobThreshold(); }
            catch (ArgumentException ex) { throw new InvalidDataException($"{node.Id}: {ex.Message}",ex); }
        }
        if (node.TypeId == "dbi.blob" && (parameters.BlobMorphologySteps == null || parameters.BlobMorphologySteps.Any(step => !Enum.IsDefined(step))))
            throw new InvalidDataException($"{node.Id}: choose a valid morphology operation.");
        if (node.TypeId == "dbi.blob" && (parameters.MinArea < 0 || parameters.MaxArea < parameters.MinArea))
            throw new InvalidDataException($"{node.Id}: check the area limits.");
        if (node.TypeId == "dbi.ocr" && !Enum.IsDefined(parameters.TextLayout))
            throw new InvalidDataException($"{node.Id}: choose a text layout.");
        if (node.TypeId == "dbi.ocr" && string.IsNullOrWhiteSpace(parameters.Language))
            throw new InvalidDataException($"{node.Id}: choose an OCR language.");
        if (parameters.UseRoi && (parameters.GetRoiRect().Width <= 0 || parameters.GetRoiRect().Height <= 0))
            throw new InvalidDataException($"{node.Id}: the region needs a positive width and height.");
    }

    private void StartPolygon(object sender, RoutedEventArgs e)
    {
        StartRegion(sender,e);
        if (!drawingRegion) return;
        polygonDraft = [];
        RefreshBoxGuide();
        Surface.Focus();
        Status.Text = "Click polygon vertices. Double-click or press Enter to finish. Escape cancels.";
    }

    private void RegionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (drawingRegion || pickCalibrationPoint != null || roiDrag != null))
        {
            CancelBoxClick(sender,e);
            e.Handled = true;
            return;
        }
        if (roiDrag == null && !drawingRegion && polygonDraft == null && pickCalibrationPoint == null &&
            Surface.IsKeyboardFocusWithin && editableRoi != null && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
            int dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
            int dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
            if (!TryNudgeEditableRoi(dx,dy)) Status.Text = "ROI is already at the image edge.";
            e.Handled = true;
            return;
        }
        if (polygonDraft == null || e.Key != Key.Enter) return;
        Try(() => TeachPolygon(polygonDraft.ToArray()));
        e.Handled = true;
    }

    internal void TeachPolygon(Point2d[] points)
    {
        if (Steps.SelectedItem is not RecipeNode { TypeId: "dbi.histogram" } || imagePath == null)
            throw new InvalidDataException("Select Histogram and load an image.");
        if (points.Any(p => p.X < 0 || p.X >= Surface.Width || p.Y < 0 || p.Y >= Surface.Height))
            throw new InvalidDataException("Choose points inside the image.");
        var polygon = Region.Polygon("histogram",points);
        var data = ReadObject(Settings.Text);
        data["UseRoi"] = true;
        data["PolygonRegion"] = JsonSerializer.SerializeToNode(polygon);
        CancelRegion();
        Settings.Text = data.ToJsonString(indented);
        ShowPolygon(points);
        RefreshBoxGuide();
        Status.Text = $"Histogram polygon: {points.Length} vertices";
    }

    private void ShowPolygon(IEnumerable<Point2d> points)
    {
        PolygonOutline.Points = new System.Windows.Media.PointCollection(points.Select(p => new Point(p.X + 0.5,p.Y + 0.5)));
        PolygonOutline.Visibility = Visibility.Visible;
    }

    private void StartRegion(object sender, RoutedEventArgs e)
    {
        if (imagePath == null)
        {
            if (SourceSet.SelectedItem is ImageSet { Camera: not null })
            {
                InspectionError("Capture a frame in camera setup before drawing a box.");
                return;
            }
            ChooseImage(sender,e);
            if (imagePath == null) return;
        }
        ArmDrawing();
    }

    private void ArmDrawing()
    {
        CancelElectricRun();
        CancelRegion();
        ResetPreviewMode();
        ImageRecords.SelectedItem = SelectedStep;
        ImageTab.IsSelected = true;
        DrawRunRegion(null);
        if (Steps.SelectedItem is RecipeNode { TypeId: "dbi.image.colorrange" or "dbi.locate" or "dbi.appearance" or "dbi.histogram" or "dbi.blob" or "dbi.ocr" or "dbi.barcode" or "dbi.caliper.center" or "dbi.caliper.edge" or "dbi.pose.point" } colorNode)
        {
            System.Windows.Media.Imaging.BitmapSource sample;
            try { sample = colorNode.TypeId == "dbi.pose.point" ? PosePointTeachingImage(colorNode) : TeachingInputImage(colorNode); }
            catch (InvalidDataException ex) { DrawRunRegion(colorNode); InspectionError(ex.Message); return; }
            Canvas.SetLeft(RecordImageLayer,0);
            Canvas.SetTop(RecordImageLayer,0);
            RecordImageLayer.Width = sample.PixelWidth;
            RecordImageLayer.Height = sample.PixelHeight;
            RecordImageLayer.Source = sample;
            RecordImageLayer.Tag = sample;
            RecordBackground.Visibility = Visibility.Visible;
            ImageViewer.SetSampleImage(sample);
        }
        if (FocusedInspection) SetupScroll.ScrollToTop();
        drawingRegion = true;
        Surface.Focus();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => { if (drawingRegion) Surface.Focus(); }));
        Surface.Cursor = Cursors.Cross;
        RefreshBoxGuide();
        UpdateInspectionReport();
        Status.Text = Steps.SelectedItem is RecipeNode { TypeId: "dbi.caliper.center" or "dbi.caliper.edge" }
            ? "Drag a scan box across the edges. Press Escape to cancel."
            : "Drag a rectangle on the image. Press Escape to cancel.";
    }

    private void BeginRegion(object sender, MouseButtonEventArgs e) =>
        e.Handled = BeginRegionAt(e.GetPosition(Surface),e.ClickCount);

    internal bool BeginRegionAt(Point cursor, int clicks = 1)
    {
        if (!EditorDock.IsEnabled) return false;
        if (pickingObject)
        {
            CancelRegion();
            DrawRunRegion(Steps.SelectedItem as RecipeNode);
            _ = StartPlayback(Playback.Once,pick:cursor,useCurrentFrame:true);
            return true;
        }
        if (CompletePointPick(cursor) || !drawingRegion && BeginRoiDrag(cursor)) return true;
        if (CanDrawDirectly)
        {
            bool teach = WaitingForObject && editableRoi == null;
            ArmDrawing();
            if (teach && drawingRegion) ArmObjectTeach();
        }
        if (!drawingRegion) return false;
        if (polygonDraft != null)
        {
            var point = new Point2d(Math.Clamp(Math.Floor(cursor.X),0,Surface.Width - 1),
                Math.Clamp(Math.Floor(cursor.Y),0,Surface.Height - 1));
            if (polygonDraft.Count == 0 || polygonDraft[^1] != point) polygonDraft.Add(point);
            ShowPolygon(polygonDraft);
            if (clicks == 2) Try(() => TeachPolygon(polygonDraft.ToArray()));
            return true;
        }
        regionStart = cursor;
        if (Surface.CaptureMouse()) return true;
        CancelRegion();
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
        return false;
    }

    private Rect Selection(Point end)
    {
        var start = regionStart!.Value;
        int left = (int)Math.Clamp(Math.Floor(Math.Min(start.X,end.X)),0,Surface.Width);
        int top = (int)Math.Clamp(Math.Floor(Math.Min(start.Y,end.Y)),0,Surface.Height);
        int right = (int)Math.Clamp(Math.Ceiling(Math.Max(start.X,end.X)),0,Surface.Width);
        int bottom = (int)Math.Clamp(Math.Ceiling(Math.Max(start.Y,end.Y)),0,Surface.Height);
        return new(left,top,right-left,bottom-top);
    }

    private void ShowOutline(Rect box)
    {
        Outline.RenderTransform = System.Windows.Media.Transform.Identity;
        Canvas.SetLeft(Outline,box.X);
        Canvas.SetTop(Outline,box.Y);
        Outline.Width = box.Width;
        Outline.Height = box.Height;
        Outline.Visibility = Visibility.Visible;
    }

    private void MoveRegion(object sender, MouseEventArgs e)
    {
        if (roiDrag != null)
        {
            UpdateRoiDrag(e.GetPosition(Surface));
            e.Handled = true;
            return;
        }
        var cursor = e.GetPosition(Surface);
        if (polygonDraft is { Count: > 0 })
        {
            ShowPolygon(polygonDraft.Append(new Point2d(cursor.X - 0.5,cursor.Y - 0.5)));
            Status.Text = $"Polygon  {polygonDraft.Count + 1} vertices   Double-click or press Enter to finish, Esc cancels.";
        }
        if (regionStart is {} start)
        {
            var end = cursor;
            var box = Selection(end);
            if (teachingObject)
            {
                Canvas.SetLeft(SampleOutline,box.X);
                Canvas.SetTop(SampleOutline,box.Y);
                SampleOutline.Width = box.Width;
                SampleOutline.Height = box.Height;
                SampleOutline.Visibility = Visibility.Visible;
                BoxHint.Text = $"{box.Width} × {box.Height} px    ·    Release to count similar objects";
                Status.Text = "Include one entire object with a small margin. Esc cancels.";
                return;
            }
            if (RotatedRegionTeachingPose() is {} pose)
                ShowFixtureDrag(new(start.X,start.Y),new(end.X,end.Y),pose);
            else ShowOutline(box);
            BoxHint.Text = $"{box.Width} × {box.Height} px    ·    Release to apply";
            Status.Text = $"{(drawingSearchRegion ? "Search region" : "Region")}  X {box.X}  Y {box.Y}  W {box.Width}  H {box.Height} px   (release to apply, Esc cancels)";
        }
        else if (!drawingRegion && polygonDraft == null) UpdateRoiHoverCursor(cursor);
    }

    private void EndRegion(object sender, MouseButtonEventArgs e)
    {
        if (roiDrag == null && regionStart == null) return;
        EndRegionAt(e.GetPosition(Surface));
        e.Handled = true;
    }

    internal void EndRegionAt(Point end)
    {
        if (roiDrag != null)
        {
            FinishRoiDrag(end);
            return;
        }
        if (!regionStart.HasValue) return;
        var start = regionStart.Value;
        var box = Selection(end);
        var pose = RotatedRegionTeachingPose();
        bool search = drawingSearchRegion;
        bool teach = teachingObject;
        CancelRegion();
        if (teach)
        {
            DrawRunRegion(Steps.SelectedItem as RecipeNode);
            _ = StartPlayback(Playback.Once, useCurrentFrame:true, sampleBox:box);
            return;
        }
        if (Math.Abs(end.X - start.X) * ImageViewer.Scale < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(end.Y - start.Y) * ImageViewer.Scale < SystemParameters.MinimumVerticalDragDistance)
        {
            if (Steps.SelectedItem is RecipeNode { TypeId: "dbi.image.colorrange" })
            {
                Try(() => TeachRegion(new Rect((int)Math.Floor(start.X), (int)Math.Floor(start.Y), 1, 1)));
                DrawRunRegion(Steps.SelectedItem as RecipeNode);
                return;
            }
            DrawRunRegion(Steps.SelectedItem as RecipeNode);
            Status.Text = "Drag across the image to draw a box.";
            return;
        }
        Try(() => { if (search) TeachSearchRegion(box); else if (pose is {} rotated) TeachFixtureDrag(new(start.X,start.Y),new(end.X,end.Y),rotated); else TeachRegion(box); });
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }

    private void ReleaseRegion(object sender, MouseEventArgs e)
    {
        CancelRegion();
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }

    private void CancelRegion()
    {
        pickCalibrationPoint = null;
        drawingRegion = false;
        pickingObject = false;
        teachingObject = false;
        SampleOutline.Visibility = Visibility.Collapsed;
        drawingSearchRegion = false;
        polygonDraft = null;
        roiDrag = null;
        roiDraft = null;
        editableRoi = null;
        RunGraphics.Visibility = Visibility.Visible;
        HideRoiOverlay();
        PolygonOutline.Visibility = Visibility.Collapsed;
        regionStart = null;
        Surface.Cursor = null;
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        Outline.Visibility = Visibility.Collapsed;
        RefreshBoxGuide();
    }

    internal void TeachRegion(Rect box)
    {
        if (Steps.SelectedItem is not RecipeNode node || Preview.Source == null) throw new InvalidDataException("Select a tool and a reference image.");
        if (box.X < 0 || box.Y < 0 || box.Width <= 0 || box.Height <= 0 ||
            (long)box.X + box.Width > Surface.Width || (long)box.Y + box.Height > Surface.Height)
            throw new InvalidDataException("Draw a nonempty rectangle inside the image.");
        var data = ReadObject(Settings.Text);
        switch (node.TypeId)
        {
            case "dbi.image.colorrange":
                var colorImage = TeachingInputImage(node);
                var toleranceText = data["SampleTolerance"]?.ToString() ?? "0";
                if (!int.TryParse(toleranceText,out int tolerance) || tolerance is < 0 or > 65535)
                    throw new InvalidDataException("Sample tolerance must be between 0 and 65535.");
                var sample = MeasurePatch(colorImage, box);
                measuredColor = (colorImage, sample);
                data["Sample"] = JsonSerializer.SerializeToNode(sample);
                ApplyColorLimits(data, sample, tolerance);
                Settings.Text = data.ToJsonString(indented);
                referenceBox = (node.Id,Preview.Source,box);
                DrawRunRegion(node);
                Status.Text = $"Color sample   {box.Width} × {box.Height} px";
                return;
            case "dbi.locate":
                using (var pixels = ImageViewport.ToPixelMat(TeachingInputImage(node)))
                using (var input = DBI.VisionKit.Core.Frame.CopyOf(pixels,"locator teaching"))
                using (var crop = new Mat(input.Pixels8,box))
                using (var gray = new Mat())
                {
                    if (crop.Channels() == 1) crop.CopyTo(gray);
                    else Cv2.CvtColor(crop,gray,ColorConversionCodes.BGR2GRAY);
                    Cv2.MeanStdDev(gray,out _,out Scalar deviation);
                    if (deviation.Val0 == 0) throw new InvalidDataException("Template needs grayscale contrast.");
                    recipe.Assets[node.Id + "/template.png"] = gray.ImEncode(".png");
                }
                data["ReferenceX"] = box.X;
                data["ReferenceY"] = box.Y;
                break;
            case "dbi.caliper.edge":
            case "dbi.caliper.center":
                var link = recipe.Links.SingleOrDefault(l => l.ToNode == node.Id && l.ToPort == "pose");
                Pose2D? teachingPose = null;
                if (link?.FromPort == "fixturePose" && recipe.Nodes.Any(n => n.Id == link.FromNode && n.TypeId == "dbi.frame"))
                    teachingPose = sourcePose;
                else if (link != null && recipe.Nodes.FirstOrDefault(n => n.Id == link.FromNode &&
                    ((n.TypeId == "dbi.input.pose" && link.FromPort == "value") || (n.TypeId == "dbi.pose.offset" && link.FromPort == "pose"))) is {} poseInput)
                    teachingPose = PoseInputForTeaching(poseInput);
                if (teachingPose == null && link?.FromPort == "pose" &&
                    recipe.Nodes.Any(n => n.Id == link.FromNode && n.TypeId == "dbi.locate") &&
                    poseTeachingValues.TryGetValue((link.FromNode,link.FromPort),out var locatedPose))
                    teachingPose = locatedPose;
                if (teachingPose is {} pose)
                {
                    var origin = pose.ToPart(new(box.X,box.Y));
                    var width = Math.Max(1,(int)Math.Round(box.Width / pose.Scale));
                    var height = Math.Max(1,(int)Math.Round(box.Height / pose.Scale));
                    data["Roi"] = JsonSerializer.SerializeToNode(Region.Rectangle("scan",Math.Round(origin.X),Math.Round(origin.Y),width,height)
                        with { Space = CoordinateSpace.Part });
                    Settings.Text = data.ToJsonString(indented);
                    PoseOverlay.Place(Outline,pose.ToFrame(new(Math.Round(origin.X),Math.Round(origin.Y))),width,height,pose.AngleDegrees,pose.Scale);
                    Status.Text = $"{node.Id}: {width} x {height} fixture pixels";
                    return;
                }
                var locator = recipe.Nodes.FirstOrDefault(n => n.Id == link?.FromNode && n.TypeId == "dbi.locate");
                if (locator == null || !recipe.Assets.ContainsKey(locator.Id + "/template.png"))
                    throw new InvalidDataException("Connect a trained locator to the pose input first.");
                var settings = drafts.TryGetValue(locator.Id,out var draft)
                    ? JsonSerializer.Deserialize<LocatorSettings>(draft) : CaliperInspection.Settings<LocatorSettings>(locator);
                if (settings == null) throw new InvalidDataException("Missing locator settings.");
                if (!LocatorReferenceMatches(locator,settings))
                    throw new InvalidDataException($"Run {locator.Id} on the current image before teaching the region.");
                data["Roi"] = JsonSerializer.SerializeToNode(Region.Rectangle("scan",box.X-settings.ReferenceX,box.Y-settings.ReferenceY,
                    box.Width,box.Height) with { Space = CoordinateSpace.Part });
                break;
            case "dbi.appearance" or "dbi.histogram" or "dbi.blob" or "dbi.ocr" or "dbi.barcode":
                if (node.TypeId == "dbi.histogram") data.Remove("PolygonRegion");
                if (node.TypeId is "dbi.appearance" or "dbi.ocr" or "dbi.barcode" && data["RegionInFixture"]?.GetValue<bool>() == true)
                {
                    var fixturePose = ReaderFixturePose(node) ?? throw new InvalidDataException("Run the connected image tool before drawing its region.");
                    var partOrigin = fixturePose.ToPart(new(box.X,box.Y));
                    var partX = (int)Math.Round(partOrigin.X);
                    var partY = (int)Math.Round(partOrigin.Y);
                    var partWidth = Math.Max(1,(int)Math.Round(box.Width / fixturePose.Scale));
                    var partHeight = Math.Max(1,(int)Math.Round(box.Height / fixturePose.Scale));
                    data["UseRoi"] = true;
                    data["RoiX"] = partX;
                    data["RoiY"] = partY;
                    data["RoiWidth"] = partWidth;
                    data["RoiHeight"] = partHeight;
                    if (data["RoiRegions"] is JsonArray fixtureRegions && fixtureRegions.FirstOrDefault() is JsonObject firstFixture)
                    {
                        firstFixture["X"] = partX; firstFixture["Y"] = partY;
                        firstFixture["Width"] = partWidth; firstFixture["Height"] = partHeight;
                    }
                    Settings.Text = data.ToJsonString(indented);
                    PoseOverlay.Place(Outline,fixturePose.ToFrame(new(partX,partY)),partWidth,partHeight,fixturePose.AngleDegrees,fixturePose.Scale);
                    Status.Text = $"{node.Id}: ({partX}, {partY}), {partWidth} x {partHeight} fixture pixels";
                    return;
                }
                data["UseRoi"] = true;
                data["RoiX"] = box.X;
                data["RoiY"] = box.Y;
                data["RoiWidth"] = box.Width;
                data["RoiHeight"] = box.Height;
                if (data["RoiRegions"] is JsonArray regions && regions.FirstOrDefault() is JsonObject first)
                {
                    first["X"] = box.X;
                    first["Y"] = box.Y;
                    first["Width"] = box.Width;
                    first["Height"] = box.Height;
                }
                break;
            default: throw new InvalidDataException("This tool has no image region.");
        }
        Settings.Text = data.ToJsonString(indented);
        if (node.TypeId == "dbi.locate") referenceBox = (node.Id,Preview.Source,box);
        ShowOutline(box);
        RefreshBoxGuide();
        Status.Text = $"{node.Id}: ({box.X}, {box.Y}), {box.Width} x {box.Height} px";
    }
}
