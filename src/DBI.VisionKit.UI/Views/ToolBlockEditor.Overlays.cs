using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using CvRect = OpenCvSharp.Rect;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private static readonly Brush AreaTint = FrozenTint(20, 0, 191, 255);
    private static readonly Brush EditTint = FrozenTint(12, 0, 166, 255);
    private static Brush FrozenTint(byte alpha,byte red,byte green,byte blue)
    {
        var tint = new SolidColorBrush(Color.FromArgb(alpha,red,green,blue));
        tint.Freeze();
        return tint;
    }
    private readonly Dictionary<string,RecipeNode> runNodes = new();
    private readonly Dictionary<string,Geometry> detectionBoxes = new();
    private bool operatorView;
    private (ImageSet Source, Rect Region)? resizeExample;

    internal void GuideExampleResize()
    {
        if (SourceSet.SelectedItem is not ImageSet source || EditableRoi is not {} box) return;
        resizeExample = (source,box);
        RefreshBoxGuide();
    }

    private bool ShowResizeHint => resizeExample is {} example && ReferenceEquals(example.Source,SourceSet.SelectedItem) &&
        FocusedInspection && Steps.SelectedItem is RecipeNode { TypeId: "dbi.blob" } &&
        EditorDock.IsEnabled && !operatorView && !BoxesHidden && !EditingRegion &&
        editableRoi == example.Region && RoiEditHandles.Visibility == Visibility.Visible;

    internal void SetOperatorView(bool active)
    {
        operatorView = active;
        CancelRegion();
        if (active && FocusedInspection && (BoxesHidden || !graphicsEnabled)) RestoreBoxes();
        else DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }

    internal bool EditingRegion => drawingRegion || roiDrag != null || pickCalibrationPoint != null;

    internal void ShowLiveResults()
    {
        if (FocusedInspection && (BoxesHidden || !graphicsEnabled)) RestoreBoxes();
    }
    // A taught template or sampled color is not a permanent search area.
    // Only identify the reference patch on the image on which it was drawn.
    private (string Node, ImageSource Source, CvRect Box)? referenceBox;

    private void RecordDetections(RecipeNode node, Frame frame, IReadOnlyDictionary<string,object?> outputs)
    {
        if (outputs.GetValueOrDefault("boxes") is OpenCvSharp.Point[][] { Length: > 0 } boxes)
            detectionBoxes[node.Id] = CreateContours(boxes);
        if (node.TypeId == "dbi.image.colorrange" && outputs.GetValueOrDefault("matchedPixels") is double and > 0)
        {
            var box = new RectangleGeometry(new Rect((double)outputs["bboxX"]!, (double)outputs["bboxY"]!,
                (double)outputs["bboxWidth"]!, (double)outputs["bboxHeight"]!));
            box.Freeze();
            detectionBoxes[node.Id] = box;
        }
        if (node.TypeId == "dbi.appearance" && outputs.GetValueOrDefault("heatmap") is BlobImage map &&
            outputs.GetValueOrDefault("changedCells") is int and > 0)
        {
            var settings = CaliperInspection.Settings<AppearanceSettings>(node);
            var roi = settings.UseRoi ? settings.GetRoiRect() : new CvRect(0,0,frame.Width,frame.Height);
            detectionBoxes[node.Id] = ChangedAreas(map,roi,settings.RegionInFixture ? frame.FixtureToFrame : default);
        }
    }

    // AppearanceTool samples the first and last pixel centers of the ROI.
    // Project the half-cell boundaries back through the same fixture transform.
    internal static StreamGeometry ChangedAreas(BlobImage map,CvRect roi,Pose2D pose)
    {
        const int side = AppearanceModel.Side;
        static double Boundary(int cell,int extent) => Math.Clamp((cell - 0.5) * (extent - 1) / (side - 1),-0.5,extent - 0.5);
        Point Corner(int column,int row)
        {
            var p = pose.ToFrame(new(roi.X + Boundary(column,roi.Width),roi.Y + Boundary(row,roi.Height)));
            return new(p.X + 0.5,p.Y + 0.5);
        }
        var areas = new StreamGeometry();
        using (var path = areas.Open())
        {
            for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                if (map.Pixels[y * side + x] == 0) continue;
                int start = x;
                while (x+1 < side && map.Pixels[y * side + x+1] != 0) x++;
                path.BeginFigure(Corner(start,y),true,true);
                path.LineTo(Corner(x+1,y),true,false);
                path.LineTo(Corner(x+1,y+1),true,false);
                path.LineTo(Corner(start,y+1),true,false);
            }
        }
        areas.Freeze();
        return areas;
    }

    private void UpdateOverlayScale()
    {
        ScaleOverlays(ImageViewer.Scale);
        if (roiDrag == null && editableRoi is {} box) DrawRoiOverlay(box);
    }

    // Keep graphics legible even when a multi-megapixel image is fitted to a small viewer.
    private void ScaleOverlays(double scale)
    {
        double pixel = 1 / Math.Max(scale, 1e-4);
        Outline.StrokeThickness = PolygonOutline.StrokeThickness = SearchRegionOutline.StrokeThickness = 2 * pixel;
        SampleOutline.StrokeThickness = 2.5 * pixel;
        BlobBoxes.StrokeThickness = DetectionBoxes.StrokeThickness = EdgePair.StrokeThickness = 2 * pixel;
        BlobBoxHalo.StrokeThickness = DetectionHalo.StrokeThickness = 4 * pixel;
        BlobContours.StrokeThickness = pixel;
        EdgeMarkers.StrokeThickness = pixel;
        PositionEdgeMarkers(scale);
    }

    private void PositionEdgeMarkers(double scale)
    {
        if (EdgePair.Visibility != Visibility.Visible) return;
        double radius = 4 / Math.Max(scale, 1e-4);
        var dots = new GeometryGroup { FillRule = FillRule.Nonzero };
        dots.Children.Add(new EllipseGeometry(new Point(EdgePair.X1,EdgePair.Y1),radius,radius));
        dots.Children.Add(new EllipseGeometry(new Point(EdgePair.X2,EdgePair.Y2),radius,radius));
        dots.Freeze();
        EdgeMarkers.Data = dots;
    }

    private static bool CanUseFullImage(string type) =>
        type is "dbi.ocr" or "dbi.barcode" or "dbi.blob" or "dbi.histogram" or "dbi.appearance";

    private bool NeedsColorImage => FocusedInspection && Steps.SelectedItem is RecipeNode { TypeId: "dbi.image.colorrange" } &&
        (sourceGray8 != null || nativeGray16?.Format == PixelFormats.Gray16);

    private bool CanDrawDirectly => FocusedInspection && !operatorView && !NeedsColorImage && Preview.Source != null && imagePath != null &&
        !drawingRegion && polygonDraft == null && pickCalibrationPoint == null && roiDrag == null &&
        ReferenceEquals(ImageRecords.SelectedItem,SelectedStep) && GraphicsLayer.Visibility == Visibility.Visible &&
        Steps.SelectedItem is RecipeNode tool && DrawRegion.Visibility == Visibility.Visible &&
        (tool.TypeId != "dbi.locate" || !recipe.Assets.ContainsKey(tool.Id + "/template.png"));

    private bool BoxesHidden => GraphicsLayer.Visibility != Visibility.Visible ||
        ReferenceEquals(ImageRecords.SelectedItem,InputImage) ||
        (BlobGraphics.Visibility == Visibility.Visible && ShowBlobBox.IsChecked != true);

    private void UpdateLegend(RecipeNode node)
    {
        bool search = node.TypeId == "dbi.locate" && SearchRegionOutline.Visibility == Visibility.Visible;
        bool fullImage = CanUseFullImage(node.TypeId) && editableRoi == null && !drawingRegion &&
            Outline.Visibility != Visibility.Visible && PolygonOutline.Visibility != Visibility.Visible && !BoxesHidden;
        AreaSwatch.Visibility = fullImage ? Visibility.Collapsed : Visibility.Visible;
        AreaSwatch.Stroke = search || teachingObject ? Brushes.DarkOrange : Brushes.SteelBlue;
        AreaLabel.Text = teachingObject ? "One object sample" : fullImage ? "Full image" : node.TypeId switch
        {
            "dbi.image.colorrange" => "Color sample",
            "dbi.locate" => search ? "Search area" : "Pattern",
            "dbi.caliper.center" => "Scan area",
            _ => "Inspection area"
        };
        ResultLabel.Text = node.TypeId switch
        {
            "dbi.blob" => "Counted objects",
            "dbi.caliper.center" => "Measured width",
            "dbi.ocr" => "Words",
            "dbi.barcode" => "Code location",
            "dbi.locate" => "Match",
            "dbi.image.colorrange" => "Matching pixels",
            "dbi.appearance" => "Changed areas",
            _ => ""
        };
        ResultSwatch.Visibility = ResultLabel.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultSwatch.Stroke = node.TypeId switch
        {
            "dbi.caliper.center" => Brushes.DarkGoldenrod, "dbi.appearance" => Brushes.Crimson, _ => Brushes.SeaGreen
        };
        ResultSwatch.Height = node.TypeId == "dbi.caliper.center" ? 3 : 11;
    }

    private static string DrawingInstruction(string type) => type switch
    {
        "dbi.locate" => "Drag a box around a distinctive pattern to teach it.",
        "dbi.caliper.center" => "Drag a narrow box across both edges to measure the gap.",
        "dbi.caliper.edge" => "Drag a box across the edge to measure.",
        "dbi.image.colorrange" => "Click a pixel or drag a box to see its color, RGB and HEX.",
        "dbi.ocr" => "Drag a box around the text or run on the full image.",
        "dbi.barcode" => "Drag a box around the code or run on the full image.",
        "dbi.blob" => "Drag a box around the objects or count the full image.",
        _ => "Drag a box on the image or use the full image."
    };

    private void RefreshBoxGuide()
    {
        var tool = Steps.SelectedItem as RecipeNode;
        bool count = FocusedInspection && tool?.TypeId == "dbi.blob" && Preview.Source != null;
        if (count) DrawRegion.Visibility = teachingObject || pickingObject ? Visibility.Collapsed : Visibility.Visible;
        bool supported = tool != null && DrawRegion.Visibility == Visibility.Visible;
        bool hidden = BoxesHidden;
        bool drawing = drawingRegion || roiDrag != null;
        ResizeHint.Visibility = ShowResizeHint ? Visibility.Visible : Visibility.Collapsed;
        BoxGuide.Visibility = Preview.Source != null && (supported || drawing || hidden) ? Visibility.Visible : Visibility.Collapsed;
        if (FocusedInspection && tool != null) UpdateLegend(tool);
        DrawRegion.IsEnabled = !drawing && !NeedsColorImage;
        TeachObject.Visibility = count && !drawing && !hidden ? Visibility.Visible : Visibility.Collapsed;
        TeachObject.Content = objectSample == null ? "Teach object" : "Re-teach";
        PickObject.Visibility = count && objectSample == null && !drawing && !hidden ? Visibility.Visible : Visibility.Collapsed;
        SamplePanel.IsEnabled = StrictSample.IsEnabled = !drawing;
        UndoObjectPick.Visibility = count && !drawing && beforeObjectPick != null ? Visibility.Visible : Visibility.Collapsed;
        if (BoxGuide.Visibility != Visibility.Visible) return;
        CancelBox.Visibility = drawing ? Visibility.Visible : Visibility.Collapsed;
        RestoreOverlays.Visibility = hidden && !drawing ? Visibility.Visible : Visibility.Collapsed;
        ClearBox.Visibility = !drawing && !hidden && tool != null && CanUseFullImage(tool.TypeId) &&
            (Outline.Visibility == Visibility.Visible || PolygonOutline.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
        if (teachingObject) BoxHint.Text = "Drag around ONE whole object. Release to count similar objects.";
        else if (pickingObject) BoxHint.Text = "Click the center of one object to set manual thresholds.";
        else if (polygonDraft != null) BoxHint.Text = "Click each corner. Double-click or press Enter to finish.";
        else if (drawingSearchRegion) BoxHint.Text = "Drag a box to limit where the pattern can be found.";
        else if (roiDrag != null) BoxHint.Text = "Release to apply the new position or size.";
        else if (drawingRegion) BoxHint.Text = "Drag on the image. Release to apply the box.";
        else if (hidden) BoxHint.Text = "Boxes are hidden in this view.";
        else if (NeedsColorImage) BoxHint.Text = "A color image is required to sample a color.";
        else if (FocusedInspection && !EditorDock.IsEnabled)
            BoxHint.Text = displayedRuns.Count == 0 ? "Inspecting the image…" : "Showing results. Stop playback to edit.";
        else if (FocusedInspection && tool?.TypeId == "dbi.caliper.center" && !displayedRuns.ContainsKey(tool.Id))
            BoxHint.Text = "Place the blue box across both edges. Drag inside to move it.";
        else if (ShowResizeHint) BoxHint.Text = "Drag the circled handle left to the center of the image.";
        else if (WaitingForObject)
            BoxHint.Text = editableRoi == null ? "Drag a box around ONE object to start. Draw area limits where to count."
                : "Select Teach object, then drag around ONE object inside the blue area.";
        else if (count && objectSample != null)
            BoxHint.Text = editableRoi == null ? "Counting across the full image. Draw area to limit the search."
                : "Counting inside the blue area. Drag a handle to resize it.";
        else if (editableRoi != null) BoxHint.Text = tool?.TypeId == "dbi.locate"
            ? "Orange marks the search area. Drag the handles to resize."
            : "Drag inside to move the box. Drag a handle to resize.";
        else if (tool?.TypeId == "dbi.locate" && recipe.Assets.ContainsKey(tool.Id + "/template.png"))
            BoxHint.Text = runRegions.ContainsKey(tool.Id) ? "Green marks the match." : "Pattern saved. Run to find the match.";
        else if (tool?.TypeId == "dbi.image.colorrange" && DetectionBoxes.Data != null)
            BoxHint.Text = "Blue samples color. Green spans all matches. Select Output for the exact mask.";
        else if (tool?.TypeId == "dbi.image.colorrange" && referenceBox?.Node == tool.Id)
            BoxHint.Text = "Color sampled. Run to find matching pixels across the image.";
        else if (PolygonOutline.Visibility == Visibility.Visible) BoxHint.Text = "The blue polygon limits the inspection.";
        else if (CanDrawDirectly) BoxHint.Text = DrawingInstruction(tool!.TypeId);
        else BoxHint.Text = "Select the drawing tool, then drag on the image.";
        BoxGuide.Background = (Brush)FindResource(drawing ? "StudioAccent" : "StudioDark");
        if (CanDrawDirectly && !Keyboard.IsKeyDown(Key.Space)) Surface.Cursor = Cursors.Cross;
        else if (!drawing && Surface.Cursor == Cursors.Cross) Surface.Cursor = null;
    }

    private void CancelBoxClick(object sender, RoutedEventArgs e)
    {
        bool editing = roiDrag != null;
        CancelRegion();
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
        Status.Text = editing ? "ROI edit cancelled." : "Region selection cancelled.";
    }

    private void RestoreOverlaysClick(object sender, RoutedEventArgs e) => RestoreBoxes();

    internal void RestoreBoxes()
    {
        ResetPreviewMode();
        ShowBlobBox.IsChecked = true;
        ImageRecords.SelectedItem = SelectedStep;
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }

    private void ClearBoxClick(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (Steps.SelectedItem is not RecipeNode node || !CanUseFullImage(node.TypeId)) return;
        var parameters = ReadObject(Settings.Text);
        parameters["UseRoi"] = false;
        parameters.Remove("PolygonRegion");
        if (node.TypeId == "dbi.appearance") parameters["RegionInFixture"] = false;
        CancelRegion();
        Settings.Text = parameters.ToJsonString(indented);
        Status.Text = "Using the full image. Run again to update results.";
    });
}
