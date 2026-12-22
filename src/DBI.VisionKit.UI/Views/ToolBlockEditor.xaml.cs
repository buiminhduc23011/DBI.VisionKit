using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using Microsoft.Win32;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using Rect = OpenCvSharp.Rect;
using Window = System.Windows.Window;
using Media = System.Windows.Media;
using BitmapSource = System.Windows.Media.Imaging.BitmapSource;
using Frame = DBI.VisionKit.Core.Frame;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor : UserControl
{
    private bool drawingSearchRegion;

    private void StartSearchRegion(object sender, RoutedEventArgs e)
    {
        StartRegion(sender,e);
        if (!drawingRegion) return;
        drawingSearchRegion = true;
        Status.Text = "Drag the locator search region on the image. Press Escape to cancel.";
        RefreshBoxGuide();
    }

    internal void TeachSearchRegion(Rect box)
    {
        if (Steps.SelectedItem is not RecipeNode { TypeId: "dbi.locate" } node || Preview.Source == null)
            throw new InvalidDataException("Select a locator and a reference image.");
        if (box.X < 0 || box.Y < 0 || box.Width <= 0 || box.Height <= 0 ||
            (long)box.X + box.Width > Surface.Width || (long)box.Y + box.Height > Surface.Height)
            throw new InvalidDataException("Draw a nonempty rectangle inside the image.");
        var data = ReadObject(Settings.Text);
        data["UseSearchRegion"] = true;
        data["SearchX"] = box.X;
        data["SearchY"] = box.Y;
        data["SearchWidth"] = box.Width;
        data["SearchHeight"] = box.Height;
        Settings.Text = data.ToJsonString(indented);
        Status.Text = $"{node.Id}: search ({box.X}, {box.Y}), {box.Width} x {box.Height} px";
    }

    private readonly ToolRegistry registry = ToolBlockCatalog.CreateRegistry();
    private readonly RecipeStore store = new();
    internal Func<CameraSource,CancellationToken,Task<System.Windows.Media.Imaging.BitmapSource>> AcquireCamera { get; set; } =
        (camera,token) => Task.Run(() => GigECapture.Acquire(camera,token),token);
    private Recipe recipe = new() { Nodes = [new("image", "dbi.frame")] };
    private readonly Dictionary<string, string> drafts = new();
    private readonly JsonSerializerOptions indented = new() { WriteIndented = true };
    internal sealed record RunRecord(string Step, NodeRunStatus Status, string? Time, string Detail, Verdict[]? Verdicts = null);
    internal bool WorkspaceRunHasSkippedTools => Records.Items.Cast<RunRecord>().Any(record => record.Status == NodeRunStatus.Skipped &&
        recipe.Nodes.Any(node => node.Id == record.Step && node.TypeId != "dbi.frame"));
    private readonly Dictionary<string,(Point2d Origin, OpenCvSharp.Size Size,double Angle,double Scale)> runRegions = new();
    private readonly Dictionary<string,(Point2d First,Point2d Last)> runEdges = new();
    private readonly Dictionary<string,Point2d> runPoints = new();
    private readonly Dictionary<string,Pose2D> runPointPoses = new();

    private sealed record HistogramDisplay(HistogramBin[] Bins, int MeanBin, int MedianBin);
    private readonly Dictionary<string,HistogramDisplay> histograms = new();
    private readonly Dictionary<string,CaliperProfile> caliperProfiles = new();

    internal sealed record ImageRecord(string Label, RecipeNode? Node = null, BlobImage? Mask = null);
    private static readonly ImageRecord SelectedStep = new("Selected tool");
    private static readonly ImageRecord InputImage = new("Current.InputImage");
    private readonly Dictionary<string,System.Windows.Media.StreamGeometry> blobContours = new();

    private sealed record BlobDisplay(BlobMeasurement[] Rows, BlobMeasurement[] AllRows, BlobMeasurement[] Holes);
    private readonly Dictionary<string,(BlobImage Filtered,BlobImage Unfiltered)> blobImages = new();
    private readonly Dictionary<string,BlobDisplay> blobResults = new();

    private void BlobGraphicsChanged(object sender,RoutedEventArgs e)
    {
        DrawBlobGraphics();
        RefreshBoxGuide();
        UpdateInspectionReport();
    }

    private void DrawBlobGraphics()
    {
        BlobContours.Visibility = ShowBlobBoundary.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PrincipalBoxes.Data = BlobBoxes.Data = BlobCenters.Data = null;
        if (BlobResults.ItemsSource is not BlobMeasurement[] rows) return;
        var boxes = ShowBlobBox.IsChecked == true ? new Media.GeometryGroup() : null;
        var centers = ShowBlobCenter.IsChecked == true ? new Media.GeometryGroup() : null;
        var principal = ShowPrincipalBox.IsChecked == true ? new Media.GeometryGroup() : null;
        if (boxes == null && centers == null && principal == null) return;
        foreach (var row in rows)
        {
            if (boxes != null && row.Included && row.ConnectivityLabel == BlobConnectivityLabel.Blob && row.Contour.Length > 0)
            {
                var bounds = Cv2.BoundingRect(row.Contour);
                boxes.Children.Add(new Media.RectangleGeometry(new System.Windows.Rect(bounds.X,bounds.Y,bounds.Width,bounds.Height)));
            }
            if (principal != null && row.Contour.Length > 0) principal.Children.Add(PrincipalBox(row));
            if (centers != null)
            {
                double x = row.CenterX + 0.5, y = row.CenterY + 0.5;
                centers.Children.Add(new Media.LineGeometry(new(x - 2,y),new(x + 2,y)));
                centers.Children.Add(new Media.LineGeometry(new(x,y - 2),new(x,y + 2)));
            }
        }
        principal?.Freeze();
        PrincipalBoxes.Data = principal;
        boxes?.Freeze();
        centers?.Freeze();
        BlobBoxes.Data = boxes;
        BlobCenters.Data = centers;
    }

    private void BlobFilterChanged(object sender, RoutedEventArgs e) => ShowBlobRows(BlobResults.Tag as BlobDisplay);

    private static Media.RectangleGeometry PrincipalBox(BlobMeasurement row)
    {
        double radians = row.PrincipalAngle * Math.PI / 180;
        double c = Math.Cos(radians), s = Math.Sin(radians);
        double left = double.PositiveInfinity, top = left, right = double.NegativeInfinity, bottom = right;
        foreach (var point in row.Contour)
        {
            double x = point.X + 0.5, y = point.Y + 0.5;
            double u = x * c + y * s, v = -x * s + y * c;
            left = Math.Min(left,u);
            right = Math.Max(right,u);
            top = Math.Min(top,v);
            bottom = Math.Max(bottom,v);
        }
        double pixelSpan = Math.Abs(c) + Math.Abs(s);
        var rect = new System.Windows.Rect(left - pixelSpan/2,top - pixelSpan/2,
            right - left + pixelSpan,bottom - top + pixelSpan);
        return new Media.RectangleGeometry(rect) { Transform = new Media.RotateTransform(row.PrincipalAngle) };
    }

    private void ShowBlobRows(BlobDisplay? display)
    {
        var selected = BlobResults.SelectedItem as BlobMeasurement;
        BlobResults.Tag = display;
        var rows = IncludeExcludedBlobs.IsChecked == true ? display?.AllRows : display?.Rows;
        if (rows != null && IncludeHoles.IsChecked == true && display!.Holes.Length != 0)
            rows = [..rows,..display.Holes];
        BlobResults.ItemsSource = rows;
        BlobGraphics.Visibility = display == null ? Visibility.Collapsed : Visibility.Visible;
        DrawBlobGraphics();
        if (selected != null && rows?.Contains(selected) == true) BlobResults.SelectedItem = selected;
    }

    private void BlobSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshSelectedContour();
    }

    private void RefreshSelectedContour()
    {
        var row = BlobResults.SelectedItem as BlobMeasurement;
        ShowBlob.IsEnabled = row != null;
        SelectedContour.Data = row != null ? CreateContours([row.Contour]) : null;
    }

    private void ShowSelectedBlob(object sender, RoutedEventArgs e)
    {
        if (BlobResults.SelectedItem != null) ImageTab.IsSelected = true;
    }

    private void SetImageRecords(IEnumerable<RecipeNode> nodes, string? preferred = null)
    {
        var choices = new List<ImageRecord> { SelectedStep, InputImage };
        foreach (var node in nodes)
        {
            if (fixtureImages.ContainsKey(node.Id))
                choices.Add(new($"LastRun.{node.Id}.OutputImage",node));
            if (inputImages.ContainsKey(node.Id) || runEdges.ContainsKey(node.Id) || runPoints.ContainsKey(node.Id))
                choices.Add(new($"LastRun.{node.Id}.InputImage",node));
            if (blobImages.TryGetValue(node.Id,out var images))
            {
                choices.Add(new($"LastRun.{node.Id}.BlobImage",node,images.Filtered));
                choices.Add(new($"LastRun.{node.Id}.BlobImageUnfiltered",node,images.Unfiltered));
            }
        }
        ImageRecords.ItemsSource = choices;
        ImageRecords.SelectedItem = choices.Find(item => item.Label == preferred) ?? SelectedStep;
    }

    private void ImageRecordChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ImageRecords.SelectedItem == null) return;
        if (!ReferenceEquals(ImageRecords.SelectedItem,SelectedStep)) ResetPreviewMode();
        CancelRegion();
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }

    private static System.Windows.Media.StreamGeometry CreateContours(OpenCvSharp.Point[][] contours)
    {
        var geometry = new System.Windows.Media.StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var points in contours)
            {
                if (points.Length == 0) continue;
                context.BeginFigure(new(points[0].X + 0.5,points[0].Y + 0.5),false,true);
                foreach (var p in points.AsSpan(1)) context.LineTo(new(p.X + 0.5,p.Y + 0.5),true,false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private void DrawRunRegion(RecipeNode? node)
    {
        DrawRunGraphics(node);
        RefreshBoxGuide();
        UpdateInspectionReport();
    }

    private void DrawRunGraphics(RecipeNode? node)
    {
        bool showTrueColor = Steps.SelectedItem is RecipeNode { TypeId: "dbi.image.colorrange" or "dbi.ocr" };
        Outline.Fill = showTrueColor ? null : AreaTint;
        RoiEditFrame.Fill = showTrueColor ? null : EditTint;
        var display = node == null ? null : histograms.GetValueOrDefault(node.Id);
        HistogramData.ItemsSource = display?.Bins;
        if (display != null) DrawHistogram(display);
        HistogramTab.Visibility = HistogramData.ItemsSource == null ? Visibility.Collapsed : Visibility.Visible;
        var record = ResolvePreview(ImageRecords.SelectedItem as ImageRecord,node);
        if (node?.TypeId == "dbi.image.colorrange" && ReferenceEquals(node, Steps.SelectedItem)) RestoreColorBox(node);
        UpdateRoiEditor(node,record);
        var displayedNode = record == InputImage ? null : record?.Node ?? node;
        // A decision has no pixels of its own. Show the measurement that fed it.
        if (record == SelectedStep && node?.TypeId is "dbi.compare.text" or "dbi.tolerance.number" or "dbi.tolerance.px" or "dbi.tolerance.part" or "dbi.tolerance.mm")
        {
            var producer = recipe.Links.FirstOrDefault(link => link.ToNode == node.Id)?.FromNode;
            if (producer != null && runNodes.TryGetValue(producer,out var measured))
            {
                displayedNode = measured;
                record = new ImageRecord($"LastRun.{producer}.InputImage",measured);
            }
        }
        var profile = displayedNode == null ? null : caliperProfiles.GetValueOrDefault(displayedNode.Id);
        CaliperProfileTab.Visibility = profile == null ? Visibility.Collapsed : Visibility.Visible;
        if (profile != null) CaliperProfileGraph.Draw(profile,CaliperProfileCurve,CaliperResponseCurve,CaliperFirstMarker,CaliperSecondMarker,CaliperCandidates,CaliperProfileSummary,CaliperPeakTable,CaliperPatternTable);
        else { CaliperProfileCurve.Points.Clear(); CaliperResponseCurve.Points.Clear(); CaliperCandidates.Data = null; CaliperPeakTable.ItemsSource = null; CaliperPatternTable.ItemsSource = null; }
        var showInput = record == SelectedStep || record?.Label.EndsWith(".InputImage",StringComparison.Ordinal) == true && record.Node != null;
        var inputImage = showInput && displayedNode != null && inputImages.TryGetValue(displayedNode.Id,out var inputFrame)
            ? inputFrame.Pixels : null;
        var outputImage = record?.Node is {} outputNode && record.Label.EndsWith(".OutputImage",StringComparison.Ordinal) &&
            fixtureImages.TryGetValue(outputNode.Id,out var outputFrame) ? outputFrame.Pixels : null;
        var displayedImage = outputImage ?? inputImage;
        if (GrayMode.IsChecked == true)
            displayedImage = Grayscale(inputImage ?? nativeGray16 ?? sourceGray8 ?? Preview.Source as System.Windows.Media.Imaging.BitmapSource);
        object? selectedLayer = (object?)record?.Mask ?? displayedImage;
        if (!ReferenceEquals(RecordImageLayer.Tag,selectedLayer))
        {
            RecordImageLayer.Tag = selectedLayer;
            RecordImageLayer.Source = null;
            RecordBackground.Visibility = Visibility.Collapsed;
            if (record?.Mask is {} mask)
            {
                var bounds = mask.Bounds;
                Canvas.SetLeft(RecordImageLayer,bounds.X);
                Canvas.SetTop(RecordImageLayer,bounds.Y);
                RecordImageLayer.Width = bounds.Width;
                RecordImageLayer.Height = bounds.Height;
                RecordImageLayer.Source = System.Windows.Media.Imaging.BitmapSource.Create(bounds.Width,bounds.Height,96,96,
                    System.Windows.Media.PixelFormats.Gray8,null,mask.Pixels,bounds.Width);
                RecordBackground.Visibility = Visibility.Visible;
            }
            else if (displayedImage != null)
            {
                Canvas.SetLeft(RecordImageLayer,0);
                Canvas.SetTop(RecordImageLayer,0);
                RecordImageLayer.Width = displayedImage.PixelWidth;
                RecordImageLayer.Height = displayedImage.PixelHeight;
                RecordImageLayer.Source = displayedImage;
                RecordBackground.Visibility = Visibility.Visible;
            }
        }
        if (record == InputImage) node = null;
        if (record?.Node is {} recorded) node = recorded;
        Pose2D? fixture = null;
        if ((inputImage != null || record?.Mask != null) && node != null && inputImages.TryGetValue(node.Id,out var inputImageInfo)) fixture = inputImageInfo.Pose;
        else if (node != null && fixtureImages.TryGetValue(node.Id,out var output)) fixture = output.Pose;
        else if ((record == InputImage || node?.TypeId == "dbi.frame") && imageLink?.Fixture == true && imagePath != null)
            fixture = sourcePose;
        if (node?.TypeId is "dbi.blob.point" or "dbi.distance.fixture" or "dbi.pose.point" && runPointPoses.TryGetValue(node.Id,out var selectionPose)) fixture = selectionPose;
        ShowFixtureAxes(FocusedInspection && fixture == default(Pose2D) ? null : fixture);
        var calibration = node == null ? null : runCalibrations.GetValueOrDefault(node.Id);
        if (record?.Mask is {} selectedMask && RecordImageLayer.Source is System.Windows.Media.Imaging.BitmapSource maskPixels)
            ImageViewer.SetSampleImage(maskPixels,new Int32Rect(selectedMask.Bounds.X,selectedMask.Bounds.Y,maskPixels.PixelWidth,maskPixels.PixelHeight),
                (int)Surface.Width,(int)Surface.Height);
        else if (displayedImage != null) ImageViewer.SetSampleImage(displayedImage,fixture: fixture,calibration: calibration);
        else ImageViewer.SetSampleImage(nativeGray16 ?? sourceGray8 ?? Preview.Source as System.Windows.Media.Imaging.BitmapSource,
            fixture: fixture,calibration: calibration);
        var blobs = node == null ? null : blobResults.GetValueOrDefault(node.Id);
        ShowBlobRows(blobs);
        BlobTab.Visibility = blobs == null ? Visibility.Collapsed : Visibility.Visible;
        if (Diagnostics.SelectedItem is TabItem { Visibility: Visibility.Collapsed }) LastRunTab.IsSelected = true;
        RefreshSelectedContour();
        BlobContours.Data = node == null ? null : blobContours.GetValueOrDefault(node.Id);
        var detection = node == null ? null : detectionBoxes.GetValueOrDefault(node.Id);
        ChangedCells.Data = node?.TypeId == "dbi.appearance" ? detection : null;
        DetectionBoxes.Data = node?.TypeId == "dbi.appearance" ? null : detection;
        Outline.Stroke = Media.Brushes.DeepSkyBlue;
        EdgeMarkers.Data = null;
        CalibrationMarks.Visibility = record == null || record == SelectedStep ? Visibility.Visible : Visibility.Collapsed;
        Outline.Visibility = EdgePair.Visibility = PolygonOutline.Visibility = SearchRegionOutline.Visibility = SelectedPoint.Visibility = Visibility.Collapsed;
        if (node != null && runPoints.TryGetValue(node.Id,out var selectedPoint))
        {
            Canvas.SetLeft(SelectedPoint,selectedPoint.X + 0.5);
            Canvas.SetTop(SelectedPoint,selectedPoint.Y + 0.5);
            SelectedPoint.Visibility = Visibility.Visible;
        }
        if (node?.TypeId == "dbi.locate" && Preview.Source != null)
        {
            try
            {
                var settings = record?.Node is {} snapshot ? snapshot.Parameters?.Deserialize<LocatorSettings>() : JsonSerializer.Deserialize<LocatorSettings>(Settings.Text);
                if (settings is { UseSearchRegion: true, SearchX: >= 0, SearchY: >= 0, SearchWidth: > 0, SearchHeight: > 0 })
                {
                    Canvas.SetLeft(SearchRegionOutline,settings.SearchX);
                    Canvas.SetTop(SearchRegionOutline,settings.SearchY);
                    SearchRegionOutline.Width = settings.SearchWidth;
                    SearchRegionOutline.Height = settings.SearchHeight;
                    SearchRegionOutline.Visibility = Visibility.Visible;
                }
            }
            catch (JsonException) { /* Incomplete parameter draft. */ }
        }
        if (node?.TypeId is "dbi.histogram" or "dbi.blob" && Preview.Source != null)
        {
            try
            {
                var json = record?.Node is {} snapshot ? snapshot.Parameters?.GetRawText() : Settings.Text;
                VisionParameters? settings = node.TypeId == "dbi.blob"
                    ? JsonSerializer.Deserialize<VisionParameters>(json ?? "null")
                    : JsonSerializer.Deserialize<HistogramSettings>(json ?? "null");
                if (settings?.UseRoi == true)
                {
                    if (settings is HistogramSettings { PolygonRegion.Vertices: { Length: >= 3 } vertices }) ShowPolygon(vertices);
                    else if (settings.GetRoiRect() is { Width: > 0, Height: > 0 } box) ShowOutline(box);
                }
            }
            catch (JsonException) { /* Incomplete parameter draft. */ }
        }
        if (node?.TypeId is "dbi.appearance" or "dbi.ocr" or "dbi.barcode" && Preview.Source != null)
        {
            try
            {
                var settings = record?.Node is {} snapshot ? snapshot.Parameters?.Deserialize<ReaderSettings>() : JsonSerializer.Deserialize<ReaderSettings>(Settings.Text);
                if (settings is { UseRoi: true } && settings.GetRoiRect() is { Width: > 0, Height: > 0 } box)
                {
                    if (!settings.RegionInFixture) ShowOutline(box);
                    else if (ReaderFixturePose(node) is {} fixturePose)
                        PoseOverlay.Place(Outline,fixturePose.ToFrame(new(box.X,box.Y)),box.Width,box.Height,fixturePose.AngleDegrees,fixturePose.Scale);
                }
            }
            catch (JsonException) { /* Incomplete parameter draft. */ }
        }
        if (node == null) return;
        if (runRegions.TryGetValue(node.Id,out var region))
        {
            PoseOverlay.Place(Outline,region.Origin,region.Size.Width,region.Size.Height,region.Angle,region.Scale);
            if (node.TypeId == "dbi.locate") Outline.Stroke = DetectionBoxes.Stroke;
        }
        else if (referenceBox is { } reference && reference.Node == node.Id && ReferenceEquals(reference.Source,Preview.Source))
            ShowOutline(reference.Box);
        else if (node.TypeId is "dbi.caliper.center" or "dbi.caliper.edge" && Preview.Source != null)
        {
            try
            {
                var link = recipe.Links.SingleOrDefault(item => item.ToNode == node.Id && item.ToPort == "pose");
                var input = recipe.Nodes.FirstOrDefault(item => item.Id == link?.FromNode && item.TypeId is "dbi.input.pose" or "dbi.pose.offset");
                var settings = record?.Node is {} snapshot ? snapshot.Parameters?.Deserialize<ScanSettings>() : JsonSerializer.Deserialize<ScanSettings>(Settings.Text);
                if (settings?.Roi is not { Width: >= 1 and <= int.MaxValue, Height: >= 1 and <= int.MaxValue }) return;
                if (input != null && link?.FromPort == (input.TypeId == "dbi.input.pose" ? "value" : "pose") && settings?.Roi is {} roi)
                {
                    var pose = PoseInputForTeaching(input);
                    PoseOverlay.Place(Outline,pose.ToFrame(new(roi.X,roi.Y)),(int)roi.Width,(int)roi.Height,pose.AngleDegrees,pose.Scale);
                }
                else if (link?.FromPort == "pose" && settings?.Roi is {} locatedRoi &&
                    recipe.Nodes.Any(item => item.Id == link.FromNode && item.TypeId == "dbi.locate") &&
                    poseTeachingValues.TryGetValue((link.FromNode,link.FromPort),out var locatedPose))
                    PoseOverlay.Place(Outline,locatedPose.ToFrame(new(locatedRoi.X,locatedRoi.Y)),
                        (int)locatedRoi.Width,(int)locatedRoi.Height,locatedPose.AngleDegrees,locatedPose.Scale);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException) { }
        }
        if (!runEdges.TryGetValue(node.Id,out var pair)) return;
        EdgePair.X1 = pair.First.X + 0.5;
        EdgePair.Y1 = pair.First.Y + 0.5;
        EdgePair.X2 = pair.Last.X + 0.5;
        EdgePair.Y2 = pair.Last.Y + 0.5;
        EdgePair.Visibility = Visibility.Visible;
        PositionEdgeMarkers(ImageViewer.Scale);
    }

    private void ShowFixtureAxes(Pose2D? fixture)
    {
        FixtureAxes.Visibility = fixture.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (fixture is not {} pose) { ImageViewer.FixtureReadout.Text = ""; return; }
        var transform = Media.Matrix.Identity;
        transform.Scale(pose.Scale,pose.Scale);
        transform.Rotate(pose.AngleDegrees);
        transform.Translate(pose.X + 0.5,pose.Y + 0.5);
        FixtureAxes.RenderTransform = new Media.MatrixTransform(transform);
        ImageViewer.FixtureReadout.Text = $"Origin ({pose.X:G6}, {pose.Y:G6}) px    Rotation {pose.AngleDegrees:G6}°    Scale {pose.Scale:G6}";
    }

    private void DrawHistogram(HistogramDisplay display)
    {
        var bins = display.Bins;
        double width = 512d / bins.Length;
        double peak = bins.Max(b => b.Count);
        var histogram = new System.Windows.Media.PointCollection();
        var cumulative = new System.Windows.Media.PointCollection();
        int columns = Math.Min(512,bins.Length);
        for (int column = 0; column < columns; column++)
        {
            int start = column * bins.Length / columns;
            int end = (column + 1) * bins.Length / columns;
            long highest = bins[start].Count;
            for (int i = start + 1; i < end; i++) highest = Math.Max(highest,bins[i].Count);
            double left = width * start;
            double right = width * end;
            double top = 149 - 148 * highest / peak;
            histogram.Add(new(left,top));
            histogram.Add(new(right,top));
            double y = 149 - 1.48 * bins[end - 1].CumulativePercent;
            cumulative.Add(new(left,y));
            cumulative.Add(new(right,y));
        }
        HistogramCurve.Points = histogram;
        CumulativeCurve.Points = cumulative;
        MeanMarker.X1 = MeanMarker.X2 = width * (display.MeanBin + 0.5);
        MedianMarker.X1 = MedianMarker.X2 = width * (display.MedianBin + 0.5);
        SetHistogramVisibility();
    }

    private void HistogramGraphicChanged(object sender, RoutedEventArgs e) => SetHistogramVisibility();

    private void SetHistogramVisibility()
    {
        HistogramCurve.Visibility = ShowHistogram.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CumulativeCurve.Visibility = ShowCumulative.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        MeanMarker.Visibility = ShowMean.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        MedianMarker.Visibility = ShowMedian.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly Dictionary<string,ToolResultsWindow> resultWindows = new();
    private readonly Dictionary<string,ToolRunDisplay> displayedRuns = new();

    private void OpenResultsClick(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is RecipeNode step) OpenResults(step.Id);
    }

    internal ToolResultsWindow OpenResults(string id)
    {
        if (resultWindows.TryGetValue(id,out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }
        var window = new ToolResultsWindow(id) { Owner = Window.GetWindow(this) };
        resultWindows.Add(id,window);
        window.Closed += (_,_) => resultWindows.Remove(id);
        window.Display(displayedRuns.GetValueOrDefault(id));
        window.Show();
        return window;
    }

    private void CloseResultWindows()
    {
        foreach (var window in resultWindows.Values.ToArray()) window.Close();
    }

    private void InvalidateRecords(bool clearSet = true, bool preserveFixtureTeaching = false, bool preserveImageTeaching = false, bool preservePoseTeaching = false, bool keepRegion = false)
    {
        inspectionProblem = null;
        fixtureImages.Clear();
        inputImages.Clear();
        if (!preserveFixtureTeaching) fixtureTeachingPoses.Clear();
        if (!preserveImageTeaching) imageTeachingFrames.Clear();
        if (!preservePoseTeaching) poseTeachingValues.Clear();
        runCalibrations.Clear();
        CalibrationMarks.Children.Clear();
        if (clearSet) imageResults.Clear();
        Records.ItemsSource = null;
        displayedRuns.Clear();
        numberValues.Clear();
        textValues.Clear();
        poseValues.Clear();
        RefreshBlockOutputs();
        RefreshPortResults();
        RefreshBlockInputBinding();
        foreach (var window in resultWindows.Values) window.Display(null);
        runRegions.Clear();
        runNodes.Clear();
        detectionBoxes.Clear();
        runEdges.Clear();
        runPoints.Clear();
        runPointPoses.Clear();
        histograms.Clear();
        caliperProfiles.Clear();
        blobContours.Clear();
        blobImages.Clear();
        blobResults.Clear();
        SetImageRecords([]);
        DrawRunRegion(keepRegion ? Steps.SelectedItem as RecipeNode : null);
        Status.Text = "";
        ResultsInvalidated?.Invoke();
    }

    private bool rendering;
    private System.Windows.Media.Imaging.BitmapSource? nativeGray16;
    private System.Windows.Media.Imaging.BitmapSource? sourceGray8;
    private string? imagePath;
    private sealed record OutputPort(string Node, string Port)
    {
        public override string ToString() => $"{Node}.{Port}";
    }

    internal sealed record BlockOutputRow(string Name,string Source,string? Value);

    private void RefreshBlockOutputs()
    {
        var selected = (BlockOutputs.SelectedItem as BlockOutputRow)?.Name;
        var rows = recipe.Outputs.Select(output => new BlockOutputRow(output.Name,$"{output.FromNode}.{output.FromPort}",
            displayedRuns.GetValueOrDefault(output.FromNode)?.Outputs.FirstOrDefault(v => v.Port == output.FromPort)?.Value)).ToArray();
        BlockOutputs.ItemsSource = rows;
        BlockOutputs.SelectedItem = rows.FirstOrDefault(row => row.Name == selected);
    }

    private void AddBlockOutput(object sender,RoutedEventArgs e)
    {
        if (OutputSource.SelectedItem is not OutputPort port) return;
        var name = OutputName.Text.Trim();
        if (name.Length == 0 || recipe.Outputs.Any(o => o.Name == name))
        {
            Status.Text = "Enter a unique, nonempty block output name.";
            return;
        }
        recipe.Outputs.Add(new(name,port.Node,port.Port));
        RefreshBlockOutputs();
        BlockOutputs.SelectedIndex = recipe.Outputs.Count - 1;
        Status.Text = "";
    }

    private void RemoveBlockOutput(object sender,RoutedEventArgs e)
    {
        if (BlockOutputs.SelectedItem is not BlockOutputRow row) return;
        recipe.Outputs.RemoveAll(o => o.Name == row.Name);
        RefreshBlockOutputs();
        ResultsInvalidated?.Invoke();
    }

    private readonly ObservableCollection<ImageSet> imageSets;
    private readonly ObservableCollection<ImageRun> imageResults = new();
    private int frameIndex;
    private BlockImageLink? imageLink;
    private ToolBlockEditor? imageProducer;
    private event Action<string,string>? ToolRenamed;
    private Action<string,string>? sourceRenameHandler;
    private Action? sourceInvalidatedHandler;
    private readonly Dictionary<string,(System.Windows.Media.Imaging.BitmapSource Pixels,Pose2D Pose)> fixtureImages = new();
    private readonly Dictionary<string,(System.Windows.Media.Imaging.BitmapSource Pixels,Pose2D Pose)> inputImages = new();
    private readonly Dictionary<string,System.Windows.Media.Imaging.BitmapSource> imageTeachingFrames = new();
    private readonly Dictionary<string,Pose2D> fixtureTeachingPoses = new();
    private Pose2D sourcePose;
    private Pose2D? ReaderFixturePose(RecipeNode node)
    {
        var link = recipe.Links.SingleOrDefault(l => l.ToNode == node.Id && l.ToPort == "frame");
        var source = recipe.Nodes.FirstOrDefault(n => n.Id == link?.FromNode);
        if (source?.TypeId == "dbi.frame") return sourcePose;
        return link?.FromPort == "outputImage" && source != null && fixtureTeachingPoses.TryGetValue(source.Id,out var pose)
            ? pose : null;
    }
    private System.Windows.Media.Imaging.BitmapSource TeachingInputImage(RecipeNode node)
    {
        var link = recipe.Links.SingleOrDefault(l => l.ToNode == node.Id && l.ToPort == "frame");
        var source = recipe.Nodes.FirstOrDefault(n => n.Id == link?.FromNode);
        if (source?.TypeId == "dbi.frame" || link == null && node.TypeId != "dbi.image.colorrange")
            return nativeGray16 ?? sourceGray8 ?? Preview.Source as System.Windows.Media.Imaging.BitmapSource
                ?? throw new InvalidDataException("Load an image before sampling.");
        if (link?.FromPort == "outputImage" && source != null && imageTeachingFrames.TryGetValue(source.Id,out var output))
            return output;
        throw new InvalidDataException("Run the connected image tool before sampling.");
    }
    private bool LocatorReferenceMatches(RecipeNode locator,LocatorSettings settings)
    {
        if (!recipe.Assets.TryGetValue(locator.Id + "/template.png",out var bytes)) return false;
        using var template = Cv2.ImDecode(bytes,ImreadModes.Grayscale);
        if (template.Empty() || settings.ReferenceX < 0 || settings.ReferenceY < 0) return false;
        using var pixels = ImageViewport.ToPixelMat(TeachingInputImage(locator));
        using var frame = Frame.CopyOf(pixels,"reference comparison");
        if ((long)settings.ReferenceX + template.Width > frame.Width || (long)settings.ReferenceY + template.Height > frame.Height) return false;
        using var crop = new Mat(frame.Pixels8,new Rect(settings.ReferenceX,settings.ReferenceY,template.Width,template.Height));
        using var gray = new Mat();
        if (crop.Channels() == 1) crop.CopyTo(gray);
        else Cv2.CvtColor(crop,gray,ColorConversionCodes.BGR2GRAY);
        return Cv2.Norm(gray,template,NormTypes.L1) == 0;
    }
    private readonly Dictionary<string,PlanarCalibration> runCalibrations = new();
    private readonly Dictionary<(string Node,string Port),double> numberValues = new();
    private readonly Dictionary<(string Node,string Port),string> textValues = new();
    private readonly Dictionary<(string Node,string Port),Pose2D> poseValues = new();
    private readonly Dictionary<(string Node,string Port),Pose2D> poseTeachingValues = new();
    private readonly Dictionary<string,(ToolBlockEditor Producer,BlockNumberLink Link)> numberLinks = new();
    private readonly Dictionary<string,(ToolBlockEditor Producer,BlockTextLink Link)> textLinks = new();
    private readonly Dictionary<string,(ToolBlockEditor Producer,BlockPoseLink Link)> poseLinks = new();
    private readonly Dictionary<ToolBlockEditor,Action> numberSourceHandlers = new();
    internal event Action? ResultsInvalidated;

    private void UpdateNumberSources()
    {
        var sources = numberLinks.Values.Select(binding => binding.Producer).Concat(textLinks.Values.Select(binding => binding.Producer))
            .Concat(poseLinks.Values.Select(binding => binding.Producer)).ToHashSet();
        foreach (var producer in numberSourceHandlers.Keys.Where(source => !sources.Contains(source)).ToArray())
        {
            producer.ResultsInvalidated -= numberSourceHandlers[producer];
            numberSourceHandlers.Remove(producer);
        }
        foreach (var producer in sources.Where(source => !numberSourceHandlers.ContainsKey(source)))
        {
            var target = new WeakReference<ToolBlockEditor>(this);
            Action? handler = null;
            handler = () =>
            {
                if (target.TryGetTarget(out var editor))
                {
                    if (!editor.awaitingWorkspaceFrame) editor.InvalidateRecords();
                }
                else producer.ResultsInvalidated -= handler;
            };
            numberSourceHandlers.Add(producer,handler);
            producer.ResultsInvalidated += handler;
        }
    }
    internal IEnumerable<string> NumberInputs => recipe.Nodes.Where(n => n.TypeId == "dbi.input.number").Select(n => n.Id);
    internal IEnumerable<RecipeOutput> NumberOutputs => recipe.Outputs.Where(output =>
        Describe(recipe.Nodes.First(n => n.Id == output.FromNode)).Outputs.Any(port =>
            port.Id == output.FromPort && port.Type == PortType.Number && port.Unit == null));

    internal void LinkNumber(ToolBlockEditor producer,BlockNumberLink link)
    {
        numberLinks[link.Input] = (producer,link);
        UpdateNumberSources();
        InvalidateRecords();
    }

    internal bool HasNumberLink(string input) => numberLinks.ContainsKey(input);
    internal void UnlinkNumber(string input)
    {
        numberLinks.Remove(input);
        UpdateNumberSources();
        InvalidateRecords();
    }

    private Dictionary<string,double> ResolveNumberInputs(Recipe block)
    {
        var inputs = new Dictionary<string,double>();
        foreach (var node in block.Nodes.Where(n => n.TypeId == "dbi.input.number"))
        {
            if (!numberLinks.TryGetValue(node.Id,out var connection)) continue;
            var (producer,link) = connection;
            var output = producer.NumberOutputs.FirstOrDefault(o => o.Name == link.Output);
            if (producer.awaitingWorkspaceFrame || output == null || !producer.numberValues.TryGetValue((output.FromNode,output.FromPort),out var value))
                throw new InvalidDataException($"{node.Id}: ToolBlock {link.BlockIndex + 1}.{link.Output} has no numeric result.");
            inputs.Add(node.Id,value);
        }
        return inputs;
    }
    internal IEnumerable<string> TextInputs => recipe.Nodes.Where(n => n.TypeId == "dbi.input.text").Select(n => n.Id);
    internal IEnumerable<RecipeOutput> TextOutputs => recipe.Outputs.Where(output =>
        Describe(recipe.Nodes.First(n => n.Id == output.FromNode)).Outputs.Any(port => port.Id == output.FromPort && port.Type == PortType.Text));
    internal void LinkText(ToolBlockEditor producer,BlockTextLink link)
    {
        textLinks[link.Input] = (producer,link);
        UpdateNumberSources();
        InvalidateRecords();
    }
    internal bool HasTextLink(string input) => textLinks.ContainsKey(input);
    internal void UnlinkText(string input)
    {
        textLinks.Remove(input);
        UpdateNumberSources();
        InvalidateRecords();
    }
    private void RefreshBlockInputBinding()
    {
        if (BlockInputBinding == null) return;
        var node = Steps.SelectedItem as RecipeNode;
        string? source = null;
        if (node != null && numberLinks.TryGetValue(node.Id,out var number))
            source = $"ToolBlock {number.Link.BlockIndex + 1}.{number.Link.Output}";
        if (node != null && textLinks.TryGetValue(node.Id,out var text))
            source = $"ToolBlock {text.Link.BlockIndex + 1}.{text.Link.Output}";
        if (node != null && poseLinks.TryGetValue(node.Id,out var pose))
            source = $"ToolBlock {pose.Link.BlockIndex + 1}.{pose.Link.Output}";
        BlockInputBinding.Visibility = source == null ? Visibility.Collapsed : Visibility.Visible;
        BlockInputSource.Text = source == null ? "" : $"Source: {source}. The default value is used after disconnecting.";
    }
    private void DisconnectBlockInput(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode node) return;
        if (numberLinks.ContainsKey(node.Id)) UnlinkNumber(node.Id);
        else if (textLinks.ContainsKey(node.Id)) UnlinkText(node.Id);
        else if (poseLinks.ContainsKey(node.Id)) UnlinkPose(node.Id);
    }
    private Dictionary<string,string> ResolveTextInputs(Recipe block)
    {
        var inputs = new Dictionary<string,string>();
        foreach (var node in block.Nodes.Where(n => n.TypeId == "dbi.input.text"))
        {
            if (!textLinks.TryGetValue(node.Id,out var connection)) continue;
            var (producer,link) = connection;
            var output = producer.TextOutputs.FirstOrDefault(o => o.Name == link.Output);
            if (producer.awaitingWorkspaceFrame || output == null || !producer.textValues.TryGetValue((output.FromNode,output.FromPort),out var value))
                throw new InvalidDataException($"{node.Id}: ToolBlock {link.BlockIndex + 1}.{link.Output} has no text result.");
            inputs.Add(node.Id,value);
        }
        return inputs;
    }
    internal IEnumerable<string> PoseInputs => recipe.Nodes.Where(n => n.TypeId == "dbi.input.pose").Select(n => n.Id);
    internal IEnumerable<RecipeOutput> PoseOutputs => recipe.Outputs.Where(output =>
        Describe(recipe.Nodes.First(n => n.Id == output.FromNode)).Outputs.Any(port => port.Id == output.FromPort && port.Type == PortType.Pose2D));
    internal void LinkPose(ToolBlockEditor producer,BlockPoseLink link)
    {
        poseLinks[link.Input] = (producer,link);
        UpdateNumberSources();
        InvalidateRecords();
    }
    internal bool HasPoseLink(string input) => poseLinks.ContainsKey(input);
    internal void UnlinkPose(string input)
    {
        poseLinks.Remove(input);
        UpdateNumberSources();
        InvalidateRecords();
    }
    private Dictionary<string,Pose2D> ResolvePoseInputs(Recipe block)
    {
        var inputs = new Dictionary<string,Pose2D>();
        foreach (var node in block.Nodes.Where(n => n.TypeId == "dbi.input.pose"))
        {
            if (!poseLinks.TryGetValue(node.Id,out var connection)) continue;
            var (producer,link) = connection;
            var output = producer.PoseOutputs.FirstOrDefault(o => o.Name == link.Output);
            if (producer.awaitingWorkspaceFrame || output == null || !producer.poseValues.TryGetValue((output.FromNode,output.FromPort),out var value))
                throw new InvalidDataException($"{node.Id}: ToolBlock {link.BlockIndex + 1}.{link.Output} has no pose result.");
            inputs.Add(node.Id,value);
        }
        return inputs;
    }
    private Pose2D PoseInputForTeaching(RecipeNode node,HashSet<string>? visited = null)
    {
        visited ??= new(StringComparer.Ordinal);
        if (!visited.Add(node.Id)) throw new InvalidDataException("Pose connection contains a cycle.");
        if (node.TypeId == "dbi.pose.offset")
        {
            var link = recipe.Links.SingleOrDefault(item => item.ToNode == node.Id && item.ToPort == "pose")
                ?? throw new InvalidDataException("Connect a pose to the offset tool.");
            var source = recipe.Nodes.FirstOrDefault(item => item.Id == link.FromNode)
                ?? throw new InvalidDataException("Pose source is unavailable.");
            Pose2D origin;
            if (source.TypeId is "dbi.input.pose" or "dbi.pose.offset") origin = PoseInputForTeaching(source,visited);
            else if (source.TypeId == "dbi.frame" && link.FromPort == "fixturePose") origin = sourcePose;
            else if (!poseTeachingValues.TryGetValue((source.Id,link.FromPort),out origin))
                throw new InvalidDataException($"Run {source.Id} before teaching the region.");
            return PoseSettingsForTeaching(node).ApplyTo(origin);
        }
        if (poseLinks.TryGetValue(node.Id,out var connection))
        {
            var (producer,link) = connection;
            var output = producer.PoseOutputs.FirstOrDefault(item => item.Name == link.Output);
            if (output == null || !producer.poseValues.TryGetValue((output.FromNode,output.FromPort),out var value))
                throw new InvalidDataException($"Run ToolBlock {link.BlockIndex + 1}.{link.Output} before teaching the region.");
            return value;
        }
        return PoseSettingsForTeaching(node).ToPose();
    }
    private PoseInputSettings PoseSettingsForTeaching(RecipeNode node)
    {
        try
        {
            var settings = drafts.TryGetValue(node.Id,out var draft) ? JsonSerializer.Deserialize<PoseInputSettings>(draft)
                : node.Parameters?.Deserialize<PoseInputSettings>();
            return settings ?? throw new InvalidDataException("Pose input settings are missing.");
        }
        catch (JsonException ex) { throw new InvalidDataException($"Invalid pose input: {ex.Message}",ex); }
    }
    internal IEnumerable<BlockImageLink> ImageOutputs(int blockIndex)
    {
        foreach (var node in recipe.Nodes)
        {
            if (node.TypeId == "dbi.fixture") yield return new(blockIndex,node.Id,false,true);
            if (node.TypeId is "dbi.image.threshold" or "dbi.image.smooth" or "dbi.image.morphology" or "dbi.image.channel" or "dbi.image.colorrange") yield return new(blockIndex,node.Id,false,true,node.TypeId);
            if (node.TypeId != "dbi.blob") continue;
            yield return new(blockIndex,node.Id,false);
            yield return new(blockIndex,node.Id,true);
        }
    }

    internal void LinkImage(ToolBlockEditor producer, BlockImageLink link)
    {
        SourceSet.SelectedIndex = -1;
        DetachImageProducer();
        imageProducer = producer;
        imageLink = link;
        var target = new WeakReference<ToolBlockEditor>(this);
        Action<string,string>? handler = null;
        handler = (oldId,newId) =>
        {
            if (!target.TryGetTarget(out var editor))
            {
                producer.ToolRenamed -= handler;
                return;
            }
            if (editor.imageLink?.Node != oldId) return;
            editor.imageLink = editor.imageLink with { Node = newId };
            editor.imageResults.Clear();
            editor.Try(() => editor.DisplayFrame(0));
        };
        sourceRenameHandler = handler;
        producer.ToolRenamed += handler;
        Action? invalidated = null;
        invalidated = () =>
        {
            if (!target.TryGetTarget(out var editor))
            {
                producer.ResultsInvalidated -= invalidated;
                return;
            }
            if (editor.awaitingWorkspaceFrame) return;
            editor.imageResults.Clear();
            editor.Try(() => editor.DisplayFrame(0));
        };
        sourceInvalidatedHandler = invalidated;
        producer.ResultsInvalidated += invalidated;
        imageResults.Clear();
        Try(() => DisplayFrame(0));
    }

    private void DetachImageProducer()
    {
        if (imageProducer != null && sourceRenameHandler != null)
            imageProducer.ToolRenamed -= sourceRenameHandler;
        if (imageProducer != null && sourceInvalidatedHandler != null)
            imageProducer.ResultsInvalidated -= sourceInvalidatedHandler;
        sourceRenameHandler = null;
        sourceInvalidatedHandler = null;
        imageProducer = null;
    }

    internal void RemoveBlockReference(int removedIndex)
    {
        bool changed = false;
        foreach (var (input,binding) in numberLinks.ToArray())
        {
            if (binding.Link.BlockIndex == removedIndex) { numberLinks.Remove(input); changed = true; }
            else if (binding.Link.BlockIndex > removedIndex) numberLinks[input] = (binding.Producer,binding.Link with { BlockIndex = binding.Link.BlockIndex - 1 });
        }
        foreach (var (input,binding) in textLinks.ToArray())
        {
            if (binding.Link.BlockIndex == removedIndex) { textLinks.Remove(input); changed = true; }
            else if (binding.Link.BlockIndex > removedIndex) textLinks[input] = (binding.Producer,binding.Link with { BlockIndex = binding.Link.BlockIndex - 1 });
        }
        foreach (var (input,binding) in poseLinks.ToArray())
        {
            if (binding.Link.BlockIndex == removedIndex) { poseLinks.Remove(input); changed = true; }
            else if (binding.Link.BlockIndex > removedIndex) poseLinks[input] = (binding.Producer,binding.Link with { BlockIndex = binding.Link.BlockIndex - 1 });
        }
        UpdateNumberSources();
        if (imageLink?.BlockIndex == removedIndex)
        {
            imageLink = null;
            DetachImageProducer();
            ClearImageSource();
            changed = true;
        }
        else if (imageLink is {} link && link.BlockIndex > removedIndex)
        {
            imageLink = link with { BlockIndex = link.BlockIndex - 1 };
            if (imagePath != null) imagePath = LinkLabel;
            FrameLabel.Text = $"1 / 1   {LinkLabel}";
            FrameLabel.ToolTip = LinkLabel;
        }
        if (changed) InvalidateRecords();
        else RefreshBlockInputBinding();
    }

    internal void DetachFromWorkspace()
    {
        CancelElectricRun();
        DetachImageProducer();
        numberLinks.Clear();
        textLinks.Clear();
        poseLinks.Clear();
        UpdateNumberSources();
        CloseResultWindows();
    }

    private string LinkLabel => imageLink!.Label;

    private Mat ReadLinkedImage(out Pose2D pose)
    {
        pose = default;
        if (imageProducer?.awaitingWorkspaceFrame == true)
            throw new InvalidDataException($"Run {LinkLabel} before using its output.");
        if (imageProducer == null || !imageProducer.recipe.Nodes.Any(node => node.Id == imageLink!.Node &&
            node.TypeId == (imageLink.ToolType ?? (imageLink.Fixture ? "dbi.fixture" : "dbi.blob"))))
            throw new InvalidDataException($"The source tool for {LinkLabel} is unavailable. Choose another block output.");
        if (imageLink!.Fixture)
        {
            if (!imageProducer!.fixtureImages.TryGetValue(imageLink.Node,out var image))
                throw new InvalidDataException($"Run {LinkLabel} before using its output.");
            pose = image.Pose;
            return ImageViewport.ToPixelMat(image.Pixels);
        }
        if (imageProducer?.Preview.Source is not System.Windows.Media.Imaging.BitmapSource preview ||
            !imageProducer.blobImages.TryGetValue(imageLink!.Node,out var images))
            throw new InvalidDataException($"Run {LinkLabel} before using its output.");
        var mask = imageLink.Unfiltered ? images.Unfiltered : images.Filtered;
        var full = new Mat(preview.PixelHeight,preview.PixelWidth,MatType.CV_8UC1,Scalar.Black);
        using var region = new Mat(full,mask.Bounds);
        using var data = Mat.FromPixelData(mask.Bounds.Height,mask.Bounds.Width,MatType.CV_8UC1,mask.Pixels);
        data.CopyTo(region);
        return full;
    }
    internal sealed record ImageRun(int Index, string FileName, string Status, string Detail, string Outcome);

    private void InitializeImageReview()
    {
        SetResults.ItemsSource = imageResults;
        RadioButton[] filters = [FilterAll,FilterNg,FilterFault,FilterReview,FilterOk];
        var counts = filters.ToDictionary(button => (string)button.Tag,_ => 0);
        void UpdateSummary()
        {
            counts["All"] = imageResults.Count;
            foreach (var button in filters)
                button.Content = $"{button.Tag}  {counts[(string)button.Tag]}";
            EmptyResults.Visibility = SetResults.HasItems ? Visibility.Collapsed : Visibility.Visible;
            EmptyResults.Text = imageResults.Count == 0 ? "Choose an image source and select Run set." :
                "No matching images. Select All to see every result.";
        }
        foreach (var button in filters)
            button.Checked += (_,_) =>
            {
                SetResults.Items.Filter = button == FilterAll ? null : item => ((ImageRun)item).Outcome == (string)button.Tag;
                UpdateSummary();
            };
        imageResults.CollectionChanged += (_,change) =>
        {
            if (change.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                ImageStrip.ClearOutcomes();
                foreach (var key in counts.Keys) counts[key] = 0;
                FilterAll.IsChecked = true;
            }
            if (change.OldItems != null)
                foreach (ImageRun row in change.OldItems) counts[row.Outcome]--;
            if (change.NewItems != null)
                foreach (ImageRun row in change.NewItems)
                {
                    counts[row.Outcome]++;
                    ImageStrip.SetOutcome(row.Index,row.Outcome);
                }
            UpdateSummary();
        };
        UpdateSummary();
    }

    public ToolBlockEditor() : this(new ObservableCollection<ImageSet>()) { }

    internal ToolBlockEditor(ObservableCollection<ImageSet> sources)
    {
        imageSets = sources;
        InitializeComponent();
        var staging = (System.Windows.Controls.Panel)Surface.Parent;
        staging.Children.Remove(Surface);
        staging.Children.Remove(RecordSelector);
        ImageViewer.RecordHost.Content = RecordSelector;
        ImageViewer.ImageSurface = Surface;
        ImageViewer.ScaleChanged += UpdateOverlayScale;
        UpdateOverlayScale();
        ImageViewer.GraphicsCaptureStarting += () =>
        {
            roiChromeWasVisible = RoiEditFrame.Visibility == Visibility.Visible || RoiEditHandles.Visibility == Visibility.Visible;
            if (roiChromeWasVisible) RoiEditFrame.Visibility = RoiEditHandles.Visibility = Visibility.Collapsed;
            ResizeHint.Visibility = Visibility.Collapsed;
            ScaleOverlays(1);
        };
        ImageViewer.GraphicsCaptureCompleted += () =>
        {
            ScaleOverlays(ImageViewer.Scale);
            if (roiChromeWasVisible && editableRoi is {} box) DrawRoiOverlay(box);
            ResizeHint.Visibility = ShowResizeHint ? Visibility.Visible : Visibility.Collapsed;
            roiChromeWasVisible = false;
        };
        SourceSet.ItemsSource = imageSets;
        ImageStrip.FrameSelected += SelectLocalFrame;
        EditorDock.IsEnabledChanged += (_,_) =>
        {
            RoiEditHandles.Visibility = EditorDock.IsEnabled ? RoiEditFrame.Visibility : Visibility.Collapsed;
            RefreshBoxGuide();
        };
        InitializeImageReview();
        Unloaded += (_, _) => { CancelElectricRun(); repeating?.Cancel(); CloseResultWindows(); };
        Palette.ItemsSource = new PaletteEntry[] {
            new("Image source", "dbi.frame"), new("Blob", "dbi.blob"), new("Pattern locator", "dbi.locate"),
            new("Caliper", "dbi.caliper.center"), new("Distance limits", "dbi.tolerance.px"),
            new("OCR", "dbi.ocr"), new("Barcode", "dbi.barcode"),
            new("Planar calibration", "dbi.calibration.planar"), new("Calibrated distance","dbi.distance.calibrated"),
            new("Distance limits (mm)", "dbi.tolerance.mm"), new("Distance limits (taught pixels)", "dbi.tolerance.part"), new("Histogram", "dbi.histogram"),
            new("Text input","dbi.input.text"), new("Text comparison","dbi.compare.text"),
            new("Pose input","dbi.input.pose"),
            new("Pose offset","dbi.pose.offset"),
            new("Threshold image","dbi.image.threshold"),
            new("Smooth image","dbi.image.smooth"),
            new("Morphology image","dbi.image.morphology"),
            new("Color channel","dbi.image.channel"),
            new("Color range","dbi.image.colorrange"),
            new("Blob center","dbi.blob.point"),
            new("Point from pose","dbi.pose.point"),
            new("Point-to-point distance (px)","dbi.distance.pixel"),
            new("Point-to-point distance (fixture)","dbi.distance.fixture"),
            new("Caliper single edge","dbi.caliper.edge"),
            new("Appearance check","dbi.appearance"),
            new("Number input","dbi.input.number"), new("Number limits","dbi.tolerance.number"), new("Fixture","dbi.fixture")
        };
        Palette.SelectedIndex = 1;
        Refresh(recipe.Nodes[0]);
    }

    private ToolDescriptor Describe(RecipeNode node)
    {
        if (registry.TryDescribe(node.TypeId, out var descriptor)) return descriptor!;
        throw new InvalidDataException($"Unknown tool type {node.TypeId}");
    }

    private void Refresh(RecipeNode? selected)
    {
        referenceBox = null;
        ClearCalibrationPreview();
        InvalidateRecords();
        QuickList.ItemsSource = Steps.ItemsSource = recipe.Nodes.ToArray();
        var previousPort = OutputSource.SelectedItem as OutputPort;
        var ports = recipe.Nodes.SelectMany(node => Describe(node).Outputs.Select(port => new OutputPort(node.Id,port.Id))).ToArray();
        OutputSource.ItemsSource = ports;
        OutputSource.SelectedItem = ports.FirstOrDefault(port => port == previousPort) ?? ports.FirstOrDefault();
        Steps.SelectedItem = selected;
        GuidedSetup.Visibility = IsSingleInspection && !FocusedInspection ? Visibility.Visible : Visibility.Collapsed;
        UpdateMoveButtons(selected);
        Status.Text = "";
    }

    private void UpdateMoveButtons(RecipeNode? node)
    {
        int index = node == null ? -1 : recipe.Nodes.IndexOf(node);
        MoveToolUp.IsEnabled = index > 0;
        MoveToolDown.IsEnabled = index >= 0 && index + 1 < recipe.Nodes.Count;
    }

    private string AvailableId(string stem)
    {
        string id = stem;
        for (int i = 2; recipe.Nodes.Any(n => n.Id == id) || recipe.Assets.ContainsKey(id + "/template.png"); i++) id = stem + i;
        return id;
    }

    private void NameKeyDown(object sender,KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        RenameClick(sender,e);
        e.Handled = true;
    }

    private void RenameClick(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode node) return;
        var id = StepName.Text.Trim();
        if (id == node.Id) return;
        if (id.Length == 0 || id.Any(char.IsControl) || recipe.Nodes.Any(n => n.Id == id) || recipe.Assets.ContainsKey(id + "/template.png"))
        {
            Status.Text = "Enter a unique, nonempty tool name.";
            return;
        }
        var renamed = node with { Id = id };
        if (numberLinks.Remove(node.Id,out var binding)) numberLinks[id] = (binding.Producer,binding.Link with { Input = id });
        if (textLinks.Remove(node.Id,out var textBinding)) textLinks[id] = (textBinding.Producer,textBinding.Link with { Input = id });
        if (poseLinks.Remove(node.Id,out var poseBinding)) poseLinks[id] = (poseBinding.Producer,poseBinding.Link with { Input = id });
        for (int i = 0; i < recipe.Outputs.Count; i++)
            if (recipe.Outputs[i].FromNode == node.Id) recipe.Outputs[i] = recipe.Outputs[i] with { FromNode = id };
        recipe.Nodes[recipe.Nodes.IndexOf(node)] = renamed;
        for (int i = 0; i < recipe.Links.Count; i++)
        {
            var link = recipe.Links[i];
            if (link.FromNode == node.Id) link = link with { FromNode = id };
            if (link.ToNode == node.Id) link = link with { ToNode = id };
            recipe.Links[i] = link;
        }
        if (drafts.Remove(node.Id,out var draft)) drafts[id] = draft;
        if (recipe.Assets.Remove(node.Id + "/template.png",out var template)) recipe.Assets[id + "/template.png"] = template;
        if (resultWindows.TryGetValue(node.Id,out var window)) window.Close();
        Refresh(renamed);
        ToolRenamed?.Invoke(node.Id,id);
    }

    private const string ToolClipboardFormat = "DBI.VisionKit.Tool.v1";
    private sealed record ClipboardTool(RecipeNode Node, string? Draft, byte[]? Template);

    private void CanTransferTool(object sender, CanExecuteRoutedEventArgs e)
    {
        e.Handled = true;
        if (!Steps.IsEnabled) return;
        if (e.Command != ApplicationCommands.Paste)
        {
            e.CanExecute = Steps.SelectedItem is RecipeNode;
            return;
        }
        try { e.CanExecute = Clipboard.ContainsData(ToolClipboardFormat); }
        catch (System.Runtime.InteropServices.ExternalException) { e.CanExecute = false; }
    }

    private void TransferTool(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        try
        {
            if (e.Command == ApplicationCommands.Paste)
            {
                if (Clipboard.GetData(ToolClipboardFormat) is string json) PasteTool(json);
            }
            else if (Steps.SelectedItem is RecipeNode node)
            {
                Clipboard.SetData(ToolClipboardFormat, SerializeTool(node));
                if (e.Command == ApplicationCommands.Cut) RemoveClick(sender, e);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or JsonException or InvalidDataException)
        {
            Status.Text = ex.Message;
        }
    }

    internal string SerializeTool(RecipeNode node) =>
        JsonSerializer.Serialize(new ClipboardTool(node, drafts.GetValueOrDefault(node.Id),
            recipe.Assets.GetValueOrDefault(node.Id + "/template.png")));

    internal void PasteTool(string json)
    {
        var data = JsonSerializer.Deserialize<ClipboardTool>(json);
        if (data?.Node is not {} source || string.IsNullOrWhiteSpace(source.Id) ||
            string.IsNullOrEmpty(source.TypeId) || !registry.TryDescribe(source.TypeId, out _))
            throw new InvalidDataException("The clipboard contains an unknown tool.");
        var node = source with { Id = AvailableId(source.Id) };
        var index = Steps.SelectedIndex;
        recipe.Nodes.Insert(index < 0 ? recipe.Nodes.Count : index + 1, node);
        if (data.Draft != null) drafts[node.Id] = data.Draft;
        if (data.Template != null) recipe.Assets[node.Id + "/template.png"] = data.Template;
        Refresh(node);
    }

    private void DuplicateClick(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode node) return;
        var copy = node with { Id = AvailableId(node.Id + " copy") };
        var inputs = recipe.Links.Where(l => l.ToNode == node.Id).Select(l => l with { ToNode = copy.Id }).ToArray();
        recipe.Nodes.Insert(recipe.Nodes.IndexOf(node) + 1,copy);
        recipe.Links.AddRange(inputs);
        if (drafts.TryGetValue(node.Id,out var draft)) drafts[copy.Id] = draft;
        if (recipe.Assets.TryGetValue(node.Id + "/template.png",out var template)) recipe.Assets[copy.Id + "/template.png"] = template.ToArray();
        Refresh(copy);
    }

    private void MoveTool(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode node) return;
        int index = recipe.Nodes.IndexOf(node);
        int target = index + (sender == MoveToolUp ? -1 : 1);
        if (target < 0 || target >= recipe.Nodes.Count) return;
        recipe.Nodes.RemoveAt(index);
        recipe.Nodes.Insert(target,node);
        Refresh(node);
    }

    private void PaletteDoubleClick(object sender, MouseButtonEventArgs e) => AddClick(sender, e);
    private void AddClick(object sender, RoutedEventArgs e)
        => AddPaletteTool(Palette.SelectedItem);

    internal void AddPaletteTool(object? item)
    {
        if (item is not PaletteEntry entry || !EditorDock.IsEnabled) return;
        string id = AvailableId(entry.TypeId.Split('.')[1]);
        var node = NewTool(id,entry.TypeId);
        recipe.Nodes.Add(node);
        Refresh(node);
        SetupTab.IsSelected = true;
        Steps.ScrollIntoView(node);
    }

    private static RecipeNode NewTool(string id,string typeId)
    {
        object? parameters = typeId switch
        {
            "dbi.locate" => new LocatorSettings(0, 0, 0.9),
            "dbi.caliper.center" or "dbi.caliper.edge" => new ScanSettings(Region.Rectangle("scan",0,0,40,10) with { Space = CoordinateSpace.Part }, SearchDirection.LeftToRight,50,150),
            "dbi.calibration.planar" => new CalibrationSettings(CalibrationModel.Similarity,[]),
            "dbi.tolerance.mm" => new Limits(0,1),
            "dbi.tolerance.number" => new Limits(0,1),
            "dbi.input.number" => new NumberInputSettings(0),
            "dbi.input.text" => new TextInputSettings(""),
            "dbi.input.pose" => new PoseInputSettings(),
            "dbi.pose.offset" => new PoseInputSettings(),
            "dbi.pose.point" => new PosePointSettings(),
            "dbi.compare.text" => new TextCompareSettings(""),
            "dbi.image.threshold" => new ThresholdImageSettings(),
            "dbi.image.smooth" => new SmoothImageSettings(),
            "dbi.image.morphology" => new MorphologyImageSettings(),
            "dbi.image.channel" => new ColorChannelSettings(),
            "dbi.image.colorrange" => new ColorRangeSettings(),
            "dbi.blob.point" => new BlobPointSettings(),
            "dbi.tolerance.px" or "dbi.tolerance.part" => new Limits(18,22),
            "dbi.ocr" => new { Language = "vie+eng", EnhanceText = true },
            "dbi.histogram" or "dbi.barcode" => new { UseRoi = false },
            "dbi.appearance" => new { UseRoi = false, NoiseMargin = 15, DefectCells = 8 },
            "dbi.blob" => new { ThresholdValue = 127, MinArea = 100, MaxArea = 100000 },
            _ => null
        };
        return new RecipeNode(id,typeId) { Parameters = parameters is null ? null : JsonSerializer.SerializeToElement(parameters) };
    }

    private void ApplyTool(RecipeNode previous,RecipeNode replacement,byte[]? template)
    {
        CancelElectricRun();
        drafts.Remove(previous.Id);
        string key = previous.Id + "/template.png";
        if (template == null) recipe.Assets.Remove(key);
        else recipe.Assets[key] = template;
        recipe.Nodes[recipe.Nodes.IndexOf(previous)] = replacement;
        // WPF may retain an equal record as its selection when only the draft or asset changed.
        Steps.SelectedIndex = -1;
        Refresh(replacement);
    }

    private void ResetToolClick(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is RecipeNode node) ApplyTool(node,NewTool(node.Id,node.TypeId),null);
    }

    private const string ToolFilter = "Vision Kit tool settings|*.tool.json|JSON|*.json";
    private sealed record SavedTool(int Version,string TypeId,JsonElement? Parameters,byte[]? Template);

    private async void SaveToolClick(object sender,RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = ToolFilter,DefaultExt = ".tool.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Busy(() => SaveToolTo(dialog.FileName));
    }

    internal Task SaveToolTo(string path)
    {
        if (Steps.SelectedItem is not RecipeNode node) throw new InvalidOperationException("Select a tool.");
        var parameters = drafts.TryGetValue(node.Id,out var json) ? JsonSerializer.Deserialize<JsonElement>(json) : node.Parameters;
        var saved = new SavedTool(1,node.TypeId,parameters,recipe.Assets.GetValueOrDefault(node.Id + "/template.png"));
        return RecipeStore.WriteJsonAsync(path,saved);
    }

    private async void LoadToolClick(object sender,RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = ToolFilter };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Busy(() => LoadToolFrom(dialog.FileName));
    }

    internal async Task LoadToolFrom(string path)
    {
        if (Steps.SelectedItem is not RecipeNode node) throw new InvalidOperationException("Select a tool.");
        await using var stream = File.OpenRead(path);
        var saved = await JsonSerializer.DeserializeAsync<SavedTool>(stream);
        if (saved?.Version != 1 || saved.TypeId != node.TypeId)
            throw new InvalidDataException($"Choose a Vision Kit settings file for {node.TypeId}.");
        if (saved.Parameters is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null) })
            throw new InvalidDataException("Tool parameters must be a JSON object.");
        if (saved.Template != null)
        {
            if (node.TypeId != "dbi.locate") throw new InvalidDataException("Only locators use template images.");
            var check = new Recipe();
            check.Assets[node.Id + "/template.png"] = saved.Template;
            CaliperInspection.ValidateToolSettings(check,node with { Parameters = saved.Parameters });
        }
        if (!ReferenceEquals(Steps.SelectedItem,node)) throw new InvalidOperationException("The selected tool changed.");
        ApplyTool(node,node with { Parameters = saved.Parameters },saved.Template);
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode node) return;
        if (resultWindows.TryGetValue(node.Id,out var window)) window.Close();
        recipe.Nodes.Remove(node);
        numberLinks.Remove(node.Id);
        textLinks.Remove(node.Id);
        poseLinks.Remove(node.Id);
        UpdateNumberSources();
        recipe.Outputs.RemoveAll(o => o.FromNode == node.Id);
        recipe.Links.RemoveAll(l => l.FromNode == node.Id || l.ToNode == node.Id);
        recipe.Assets.Remove(node.Id + "/template.png");
        drafts.Remove(node.Id);
        Refresh(recipe.Nodes.FirstOrDefault());
    }

    private System.Windows.Point dragOrigin;
    private RecipeNode? dragSource;
    private sealed record Terminal(RecipeNode Node,PortDescriptor Port,bool IsInput);
    private Terminal? dragTerminal;
    private readonly HashSet<Expander> expandedPorts = new();
    private readonly HashSet<Expander> portContainers = new();
    private System.Windows.Shapes.Path? connectionLines;
    private List<(System.Windows.Point From,System.Windows.Point To,double Bend)> drawnConnections = [];

    private void ConnectionsLoaded(object sender,RoutedEventArgs e)
    {
        connectionLines = (System.Windows.Shapes.Path)sender;
        connectionLines.LayoutUpdated += PositionConnections;
    }

    private void ConnectionsUnloaded(object sender,RoutedEventArgs e)
    {
        var path = (System.Windows.Shapes.Path)sender;
        path.LayoutUpdated -= PositionConnections;
        if (connectionLines != path) return;
        connectionLines = null;
        drawnConnections.Clear();
        path.Data = null;
    }

    private void PositionConnections(object? sender,EventArgs e)
    {
        if (connectionLines?.Parent is not Canvas canvas || !canvas.IsVisible) return;
        var terminals = new Dictionary<(string Node,string Port,bool Input),System.Windows.Point>();
        foreach (var expander in expandedPorts)
        {
            if (!expander.IsVisible || !Steps.IsAncestorOf(expander)) continue;
            foreach (TextBlock row in ((StackPanel)expander.Content).Children)
                if (row.Tag is Terminal terminal && row.IsVisible && row.ActualHeight > 0)
                    terminals[(terminal.Node.Id,terminal.Port.Id,terminal.IsInput)] =
                        row.TranslatePoint(new(row.ActualWidth + 2,row.ActualHeight / 2),canvas);
        }
        var right = terminals.Count == 0 ? 0 : terminals.Values.Max(p => p.X);
        var lanes = new Dictionary<(string Node,string Port),int>();
        var routes = new List<(System.Windows.Point From,System.Windows.Point To,double Bend)>();
        foreach (var link in recipe.Links)
        {
            if (!terminals.TryGetValue((link.FromNode,link.FromPort,false),out var from) ||
                !terminals.TryGetValue((link.ToNode,link.ToPort,true),out var to)) continue;
            var output = (link.FromNode,link.FromPort);
            if (!lanes.ContainsKey(output)) lanes.Add(output,lanes.Count);
            routes.Add((from,to,right + 8 + 6 * lanes[output]));
        }
        if (Steps.Template.FindName("PortItems",Steps) is ItemsPresenter items)
        {
            var margin = new Thickness(0,0,lanes.Count == 0 ? 0 : 10 + 6 * lanes.Count,0);
            if (items.Margin != margin) items.Margin = margin;
        }
        if (drawnConnections.SequenceEqual(routes)) return;
        drawnConnections = routes;
        var geometry = new Media.StreamGeometry();
        using (var context = geometry.Open())
            foreach (var (from,to,bend) in routes)
            {
                context.BeginFigure(from,false,false);
                context.LineTo(new(bend,from.Y),true,false);
                context.LineTo(new(bend,to.Y),true,false);
                context.LineTo(to,true,false);
                context.LineTo(new(to.X + 4,to.Y - 3),true,false);
                context.BeginFigure(to,false,false);
                context.LineTo(new(to.X + 4,to.Y + 3),true,false);
            }
        geometry.Freeze();
        connectionLines.Data = routes.Count == 0 ? null : geometry;
    }

    private sealed record StepSummary(string Number, string Inputs, Visibility FromPrevious, Visibility ToNext);

    private void UpdateStepHeader(Expander expander)
    {
        if (expander.DataContext is not RecipeNode node) return;
        expander.Tag = displayedRuns.GetValueOrDefault(node.Id);
        if (ItemsControl.ContainerFromElement(Steps, expander) is not ListBoxItem item) return;
        int index = Steps.ItemContainerGenerator.IndexFromContainer(item);
        if (index < 0 || index >= recipe.Nodes.Count) return;
        var inputs = recipe.Links.Where(link => link.ToNode == node.Id).Select(link => link.FromNode).Distinct().ToArray();
        // Adjacent arrows denote an actual dependency. Other branches are named under the tool.
        bool previous = index > 0 && inputs.Contains(recipe.Nodes[index - 1].Id);
        bool next = index + 1 < recipe.Nodes.Count && recipe.Links.Any(link =>
            link.FromNode == node.Id && link.ToNode == recipe.Nodes[index + 1].Id);
        string sources = inputs.Length > 0 ? "\u2190 " + string.Join(", ", inputs)
            : Describe(node).Inputs.Any() ? "Disconnected" : "Source";
        var summary = new StepSummary((index + 1).ToString("00"), sources,
            previous ? Visibility.Visible : Visibility.Collapsed, next ? Visibility.Visible : Visibility.Collapsed);
        if (!summary.Equals(item.Tag)) item.Tag = summary;
    }

    private void PortContainerLoaded(object sender,RoutedEventArgs e)
    {
        var expander = (Expander)sender;
        portContainers.Add(expander);
        UpdateStepHeader(expander);
        if (expander.IsExpanded) PortsExpanded(sender,e);
    }

    private void PortContainerUnloaded(object sender,RoutedEventArgs e)
    {
        portContainers.Remove((Expander)sender);
        PortContainerClosed(sender,e);
    }

    private void RefreshPortResults()
    {
        foreach (var expander in portContainers)
        {
            UpdateStepHeader(expander);
        }
        foreach (var expander in expandedPorts) RenderPorts(expander);
    }

    private void PortContainerClosed(object sender,RoutedEventArgs e) => expandedPorts.Remove((Expander)sender);

    private void PortsExpanded(object sender,RoutedEventArgs e)
    {
        var expander = (Expander)sender;
        expandedPorts.Add(expander);
        RenderPorts(expander);
    }

    private void RenderPorts(Expander expander)
    {
        var panel = (StackPanel)expander.Content;
        panel.Children.Clear();
        if (expander.DataContext is not RecipeNode node) return;
        var descriptor = Describe(node);
        foreach (var input in descriptor.Inputs) AddTerminal(input,true);
        foreach (var output in descriptor.Outputs) AddTerminal(output,false);

        void AddTerminal(PortDescriptor port,bool input)
        {
            var source = input ? recipe.Links.FirstOrDefault(l => l.ToNode == node.Id && l.ToPort == port.Id) : null;
            var label = (input ? "←  " : "→  ") + port.Id;
            if (source != null) label += $"   ← {source.FromNode}.{source.FromPort}";
            var tip = $"{(input ? "Input" : "Output")} · {port.Type} {port.Unit}".TrimEnd();
            if (!input || source != null)
            {
                var run = displayedRuns.GetValueOrDefault(source?.FromNode ?? node.Id);
                var value = run?.Outputs.FirstOrDefault(output => output.Port == (source?.FromPort ?? port.Id));
                if (value != null) tip += $"{Environment.NewLine}{(input ? "Source value" : "Last value")}: {value.Value}";
            }
            var row = new TextBlock { Text = label, Tag = new Terminal(node,port,input), HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = input ? Media.Brushes.DarkMagenta : Media.Brushes.DarkCyan,
                ToolTip = tip };
            panel.Children.Add(row);
            if (!input)
            {
                var publish = new MenuItem { Header = "Expose as block output..." };
                publish.Click += (_,_) =>
                {
                    OutputSource.SelectedItem = new OutputPort(node.Id,port.Id);
                    OutputName.Text = port.Id;
                    OutputsTab.IsSelected = true;
                    OutputName.SelectAll();
                    OutputName.Focus();
                };
                row.ContextMenu = new ContextMenu();
                row.ContextMenu.Items.Add(publish);
            }
        }
    }

    private RecipeNode? StepUnderPointer(DependencyObject? source) =>
        source != null && ItemsControl.ContainerFromElement(Steps,source) is ListBoxItem item
            ? item.Content as RecipeNode : null;

    private void StepPressed(object sender, MouseButtonEventArgs e)
    {
        dragOrigin = e.GetPosition(Steps);
        dragSource = StepUnderPointer(e.OriginalSource as DependencyObject);
        dragTerminal = (e.OriginalSource as FrameworkElement)?.Tag as Terminal;
        if (dragSource != null) Steps.SelectedItem = dragSource;
    }

    private void StepDragged(object sender, MouseEventArgs e)
    {
        if (dragSource is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(Steps) - dragOrigin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (dragTerminal?.IsInput == true) return;
        var data = dragTerminal == null ? new DataObject(typeof(RecipeNode),dragSource) :
            new DataObject(typeof(Terminal),dragTerminal);
        dragSource = null;
        DragDrop.DoDragDrop(Steps, data, DragDropEffects.Link);
    }

    private void StepDropped(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(PaletteEntry)) is PaletteEntry entry)
        {
            AddPaletteTool(entry);
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }
        var from = e.Data.GetData(typeof(Terminal)) as Terminal;
        var to = (e.OriginalSource as FrameworkElement)?.Tag as Terminal;
        var source = from?.Node ?? e.Data.GetData(typeof(RecipeNode)) as RecipeNode;
        if (source == null || to?.IsInput == false ||
            StepUnderPointer(e.OriginalSource as DependencyObject) is not RecipeNode target || source == target) return;
        e.Handled = ConnectTerminals(source,from?.Port.Id,target,to?.Port.Id);
    }

    internal bool ConnectTerminals(RecipeNode source,string? outputId,RecipeNode target,string? inputId)
    {
        if (!recipe.Nodes.Any(node => ReferenceEquals(node, source)) ||
            !recipe.Nodes.Any(node => ReferenceEquals(node, target)))
        {
            Status.Text = "Connect tools in the same ToolBlock.";
            return false;
        }
        // Dropping the image source on a tool connects its acquired image.
        // Dropping onto an explicit terminal still resolves by that terminal's type.
        if (source.TypeId == "dbi.frame" && outputId == null && inputId == null &&
            Describe(target).Inputs.Any(input => input.Type == PortType.Frame))
            outputId = "frame";
        var links = (from output in Describe(source).Outputs
                     from input in Describe(target).Inputs
                     where output.Type == input.Type && output.Unit == input.Unit
                        && (outputId == null || output.Id == outputId) && (inputId == null || input.Id == inputId)
                     select new RecipeLink(source.Id, output.Id, target.Id, input.Id)).ToArray();
        if (links.Length != 1)
        {
            Status.Text = "Choose a compatible port in Tool setup.";
            return false;
        }
        var link = links[0];
        recipe.Links.RemoveAll(l => l.ToNode == link.ToNode && l.ToPort == link.ToPort);
        recipe.Links.Add(link);
        InvalidateRecords();
        Steps.SelectedIndex = -1;
        Steps.SelectedItem = target;
        return true;
    }

    private void StepSelected(object sender, SelectionChangedEventArgs e)
    {
        beforeObjectPick = null;
        QuickList.SelectedItem = Steps.SelectedItem;
        ResetPreviewMode();
        CancelElectricRun();
        ElectricMode.IsChecked = false;
        CancelRegion();
        CalibrationMarks.Children.Clear();
        rendering = true;
        try
        {
            InputControls.Children.Clear();
            var node = Steps.SelectedItem as RecipeNode;
            if (FocusedInspection && (!IsSingleInspection || node != null && node != InspectionNode)) ShowSequence();
            if (shortArea && node != null)
                InputsPanel.IsExpanded = Describe(node).Inputs.Any(port => !recipe.Links.Any(link => link.ToNode == node.Id && link.ToPort == port.Id));
            RefreshBlockInputBinding();
            StepName.Text = node?.Id ?? "";
            ElectricMode.IsEnabled = node != null && node.TypeId != "dbi.frame";
            OpenToolResults.IsEnabled = RunToolButton.IsEnabled = node != null;
            AutoTuneButton.Visibility = node?.TypeId is "dbi.appearance" or "dbi.blob" or "dbi.locate" or "dbi.caliper.center"
                ? Visibility.Visible : Visibility.Collapsed;
            StepName.IsEnabled = RenameTool.IsEnabled = CopyTool.IsEnabled = RemoveTool.IsEnabled = node != null;
            ToolSettingsActions.Visibility = FocusedInspection || node == null || node.TypeId is "dbi.frame" or "dbi.distance.calibrated" or "dbi.distance.pixel" or "dbi.distance.fixture" ? Visibility.Collapsed : Visibility.Visible;
            UpdateMoveButtons(node);
            var label = Palette.Items.OfType<PaletteEntry>().FirstOrDefault(item => item.TypeId == node?.TypeId)?.Label;
            ToolName.Text = node == null ? "Select a tool" : $"{label ?? node.TypeId}   /   {node.Id}";
            ToolName.ToolTip = node?.TypeId;
            var task = InspectionTasks.FirstOrDefault(t => t.TypeId == node?.TypeId);
            SetupHint.Text = task?.Hint;
            SetupHint.Visibility = task == null ? Visibility.Collapsed : Visibility.Visible;
            HintPanel.Visibility = FocusedInspection ? Visibility.Collapsed : SetupHint.Visibility;
            SetupScroll.ScrollToTop();
            InputSummary.Text = node?.TypeId == "dbi.frame" ? "Select the image source in the block toolbar." : "No input ports";
            InputSummary.Visibility = node == null || !Describe(node).Inputs.Any() ? Visibility.Visible : Visibility.Collapsed;
            FixtureDistanceHint.Visibility = node?.TypeId == "dbi.distance.fixture" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPanel.Visibility = node is null || node.TypeId is "dbi.frame" or "dbi.distance.calibrated" or "dbi.distance.pixel" or "dbi.distance.fixture" ? Visibility.Collapsed : Visibility.Visible;
            TemplateButton.Visibility = node?.TypeId == "dbi.locate" ? Visibility.Visible : Visibility.Collapsed;
            Settings.Text = node is null ? "" : drafts.GetValueOrDefault(node.Id) ?? JsonSerializer.Serialize(node.Parameters, indented);
            UpdateRestoreButton();
            BuildFields(node);
            DrawRunRegion(node);
            if (node is null) return;
            foreach (var input in Describe(node).Inputs)
            {
                var picker = new ComboBox();
                InputControls.Children.Add(new Label { Content = $"{input.Id} ({input.Type}{(input.Unit == null ? "" : ", " + input.Unit)})", Target = picker });
                picker.Items.Add("(disconnected)");
                foreach (var source in recipe.Nodes.Where(n => n.Id != node.Id)
                    .OrderBy(n => input.Type == PortType.Pose2D && n.TypeId == "dbi.frame"))
                    foreach (var output in Describe(source).Outputs.Where(p => p.Type == input.Type && p.Unit == input.Unit))
                        picker.Items.Add(new OutputPort(source.Id,output.Id));
                var link = recipe.Links.SingleOrDefault(l => l.ToNode == node.Id && l.ToPort == input.Id);
                picker.SelectedItem = link is null ? picker.Items[0] : new OutputPort(link.FromNode,link.FromPort);
                picker.SelectionChanged += (_, _) =>
                {
                    recipe.Links.RemoveAll(l => l.ToNode == node.Id && l.ToPort == input.Id);
                    if (picker.SelectedItem is OutputPort port)
                        recipe.Links.Add(new(port.Node, port.Port, node.Id, input.Id));
                    InvalidateRecords();
                    ScheduleElectricRun();
                };
                InputControls.Children.Add(picker);
            }
            ArrangeFields(InputControls);
        }
        finally { rendering = false; }
    }

    private void SettingsChanged(object sender, TextChangedEventArgs e)
    {
        if (!rendering && Steps.SelectedItem is RecipeNode node)
        {
            beforeObjectPick = null;
            if (referenceBox?.Node == node.Id && node.TypeId != "dbi.image.colorrange") referenceBox = null;
            InvalidateRecords(preserveFixtureTeaching: node.TypeId is "dbi.appearance" or "dbi.ocr" or "dbi.barcode",
                preserveImageTeaching: node.TypeId is "dbi.appearance" or "dbi.image.colorrange" or "dbi.locate" or "dbi.histogram" or "dbi.blob" or "dbi.ocr" or "dbi.barcode" or "dbi.caliper.center" or "dbi.caliper.edge" or "dbi.pose.point",
                preservePoseTeaching: node.TypeId is "dbi.caliper.center" or "dbi.caliper.edge" or "dbi.pose.point");
            if (node.TypeId == "dbi.calibration.planar") ClearCalibrationPreview();
            drafts[node.Id] = Settings.Text;
            UpdateRestoreButton();
            if (!writingFields) BuildFields(node);
            if (node.TypeId is "dbi.appearance" or "dbi.locate" or "dbi.caliper.center" or "dbi.caliper.edge" or "dbi.blob" or "dbi.histogram" or "dbi.ocr" or "dbi.barcode" or "dbi.image.colorrange")
                DrawRunRegion(node);
            Status.Text = "";
            ScheduleElectricRun();
        }
    }

    private void ChooseTemplate(object sender, RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode node || PickImage() is not {} path) return;
        Try(() =>
        {
            using var image = Cv2.ImRead(path, ImreadModes.Grayscale);
            if (image.Empty()) throw new InvalidDataException("Cannot read template image.");
            Cv2.MeanStdDev(image,out _,out Scalar deviation);
            if (deviation.Val0 == 0) throw new InvalidDataException("Template needs grayscale contrast.");
            recipe.Assets[node.Id + "/template.png"] = image.ImEncode(".png");
            InvalidateRecords();
            Status.Text = $"Loaded template for {node.Id}";
            ScheduleElectricRun();
        });
    }

    private string? PickImage()
    {
        var dialog = new OpenFileDialog { Filter = "Images|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff" };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private void ChooseImage(object sender, RoutedEventArgs e)
    {
        if (ImageSet.Choose(Window.GetWindow(this)) is {} images) Assign(images);
    }

    internal void LoadImage(string path) => LoadImages([path]);
    internal void LoadImages(string[] paths) => Assign(new ImageSet(paths));

    private void Assign(ImageSet images)
    {
        imageSets.Add(images);
        SourceSet.SelectedItem = images;
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        imageResults.Clear();
        if (SourceSet.SelectedItem is ImageSet)
        {
            imageLink = null;
            DetachImageProducer();
            Try(() => DisplayFrame(0));
        }
        else if (e.RemovedItems.Count > 0)
        {
            imageLink = null;
            DetachImageProducer();
            ClearImageSource();
            InvalidateRecords();
        }
        UpdateImageStrip();
        UpdateInspectionReport();
    }

    private void ClearImageSource()
    {
        resizeExample = null;
        CancelElectricRun();
        imagePath = null;
        nativeGray16 = null;
        sourceGray8 = null;
        sourcePose = default;
        ClearPreviewPixels();
        ImageViewer.SetSampleImage(null);
        FramePicker.ItemsSource = null;
        FramePicker.Tag = null;
        FramePicker.Visibility = Visibility.Collapsed;
        FrameLabel.Text = "";
        FrameLabel.ToolTip = null;
        PreviousFrame.IsEnabled = NextFrame.IsEnabled = false;
        frameIndex = 0;
        ClearCalibrationPreview();
    }

    internal void CameraSourceChanged(ImageSet source)
    {
        if (!ReferenceEquals(SourceSet.SelectedItem,source)) return;
        imageResults.Clear();
        Try(() => DisplayFrame(0));
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => SelectLocalFrame(frameIndex - 1);
    private sealed record FrameChoice(string Name,string Path);

    private void FramePicked(object sender,SelectionChangedEventArgs e)
    {
        if (FramePicker.SelectedIndex >= 0 && FramePicker.SelectedIndex != frameIndex && SourceSet.SelectedItem is ImageSet)
            SelectLocalFrame(FramePicker.SelectedIndex);
    }
    private void NextClick(object sender, RoutedEventArgs e) => SelectLocalFrame(frameIndex + 1);

    private async void SelectLocalFrame(int index)
    {
        // Recalculate a reviewed file using its current pixels. Never replay a camera or a linked block.
        bool replay = FocusedInspection && EditorDock.IsEnabled && imageLink == null &&
            SourceSet.SelectedItem is ImageSet { Camera: null } && imageResults.Any(row => row.Index == index);
        Try(() => DisplayFrame(index));
        if (replay && imagePath != null) await StartPlayback(Playback.Once);
    }

    private void ReviewImage(object sender, MouseButtonEventArgs e) => ReviewSelectedImage();

    private void ReviewImageKeyDown(object sender,KeyEventArgs e)
    {
        if (e.Key != Key.Enter || SetResults.SelectedItem is not ImageRun) return;
        ReviewSelectedImage();
        e.Handled = true;
    }

    private void ReviewSelectedImage()
    {
        if (SetResults.SelectedItem is not ImageRun row || imageLink == null && SourceSet.SelectedItem == null) return;
        if (SourceSet.SelectedItem is not ImageSet { Camera: not null }) SelectLocalFrame(row.Index);
        ImageTab.IsSelected = true;
    }

    // Decoding is independent of presentation. Publish the pixels and their overlays
    // together, after processing, so the viewer never paints intermediate frames.
    private sealed record FrameImage(BitmapSource Preview, BitmapSource? Original, Pose2D Pose)
    {
        public BitmapSource ProcessingPixels(bool preserveGray) =>
            Original != null && (preserveGray || Original.Format.BitsPerPixel is 16 or 48) ? Original : Preview;
    }

    private FrameImage ReadFrame(string path, BitmapSource? captured)
    {
        if (captured?.Format == Media.PixelFormats.Rgb24)
            captured = new System.Windows.Media.Imaging.FormatConvertedBitmap(captured,Media.PixelFormats.Bgr24,null,0);
        Pose2D pose = default;
        using var image = captured != null ? ImageViewport.ToPixelMat(captured) : imageLink == null ?
            Cv2.ImRead(path,ImreadModes.AnyColor | ImreadModes.AnyDepth) : ReadLinkedImage(out pose);
        if (image.Empty()) throw new InvalidDataException($"Cannot read image: {path}");
        if (image.Type() == MatType.CV_16UC1 || image.Type() == MatType.CV_16UC3)
        {
            using var frame = Frame.CopyOf(image,path);
            return new(frame.Pixels8.ToBitmapSource(),image.ToBitmapSource(),pose);
        }
        if (image.Type() == MatType.CV_8UC1)
        {
            using var color = image.CvtColor(ColorConversionCodes.GRAY2BGR);
            return new(color.ToBitmapSource(),image.ToBitmapSource(),pose);
        }
        if (image.Type() == MatType.CV_8UC3) return new(image.ToBitmapSource(),null,pose);
        using var fallback = Cv2.ImRead(path);
        if (fallback.Empty()) throw new InvalidDataException($"Cannot read image: {path}");
        return new(fallback.ToBitmapSource(),null,pose);
    }

    private void DisplayFrame(int index)
    {
        CancelElectricRun();
        var source = SourceSet.SelectedItem as ImageSet;
        IReadOnlyList<string> files = imageLink != null ? [LinkLabel] : source!.Camera == null ? source.Files : [source.Name];
        var captured = source?.CameraPreview;
        FrameImage? image = null;
        try
        {
            if (source?.Camera == null || captured != null) image = ReadFrame(files[index],captured);
        }
        finally { PresentFrame(index,files,image); }
        PlaceInitialScan();
        if (image == null) Status.Text = "Run to acquire a camera image.";
        else ScheduleElectricRun();
    }

    private void PresentFrame(int index, IReadOnlyList<string> files, FrameImage? image)
    {
        CalibratedPixels.Source = null;
        ImageTab.IsSelected = true;
        CalibratedTab.Visibility = Visibility.Collapsed;
        frameIndex = index;
        if (!ReferenceEquals(FramePicker.Tag,files))
        {
            FramePicker.Tag = files;
            FramePicker.ItemsSource = files.Count > 1 ? files.Select(file => new FrameChoice(Path.GetFileName(file),file)).ToArray() : null;
            FramePicker.Visibility = files.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        FramePicker.SelectedIndex = files.Count > 1 ? index : -1;
        if (FocusedInspection && !shortArea) ImageStrip.ShowFrame(files,index);
        string path = files[index];
        CancelRegion();
        InvalidateRecords(false);
        imagePath = null;
        ShowFixtureAxes(null);
        nativeGray16 = null;
        sourceGray8 = null;
        ImageViewer.SetSampleImage(null);
        sourcePose = default;
        ClearPreviewPixels();
        FrameLabel.Text = $"{index + 1} / {files.Count}   {Path.GetFileName(path)}";
        FrameLabel.ToolTip = path;
        PreviousFrame.IsEnabled = index > 0;
        NextFrame.IsEnabled = index + 1 < files.Count;
        if (image == null) return;
        if (image.Original?.Format == Media.PixelFormats.Gray8) sourceGray8 = image.Original;
        else nativeGray16 = image.Original;
        sourcePose = image.Pose;
        Preview.Source = image.Preview;
        Surface.Width = Preview.Width = image.Preview.PixelWidth;
        Surface.Height = Preview.Height = image.Preview.PixelHeight;
        imagePath = path;
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }
    private void Try(Action action)
    {
        try { action(); } catch (Exception ex) { InspectionError(ex.Message); }
    }

    private async Task Busy(Func<Task> action)
    {
        CancelElectricRun();
        EditorDock.IsEnabled = false;
        try { await action(); } catch (Exception ex) { Status.Text = ex.Message; }
        finally { EditorDock.IsEnabled = true; }
    }

    private Recipe Snapshot(string? targetId = null)
    {
        var copy = JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(recipe))!;
        if (targetId != null)
        {
            var incoming = copy.Links.ToLookup(link => link.ToNode);
            var required = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(targetId);
            while (pending.TryPop(out var id))
            {
                if (!required.Add(id)) continue;
                foreach (var link in incoming[id]) pending.Push(link.FromNode);
            }
            copy.Nodes.RemoveAll(node => !required.Contains(node.Id));
            copy.Outputs.RemoveAll(output => !required.Contains(output.FromNode));
            copy.Links.RemoveAll(link => !required.Contains(link.ToNode));
        }
        for (int i = 0; i < copy.Nodes.Count; i++)
        {
            var node = copy.Nodes[i];
            if (drafts.TryGetValue(node.Id, out var json))
            {
                try { copy.Nodes[i] = node with { Parameters = JsonSerializer.Deserialize<JsonElement>(json) }; }
                catch (JsonException ex) { throw new InvalidDataException($"{node.Id}: {ex.Message}", ex); }
            }
        }
        Validate(copy);
        return copy;
    }

    private void Validate(Recipe block)
    {
        if (block.Nodes.Count == 0) throw new InvalidDataException("Add a tool.");
        var errors = new GraphValidator(registry).Validate(block);
        foreach (var node in block.Nodes)
        {
            CaliperInspection.ValidateToolSettings(block,node);
            if (node.TypeId == "dbi.calibration.planar") PlanarCalibration.Fit(CaliperInspection.Settings<CalibrationSettings>(node));
            if (node.TypeId is "dbi.histogram" or "dbi.blob" or "dbi.ocr" or "dbi.barcode") ValidateImageParameters(node);
        }
        if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors.Select(e => $"{e.StepId}.{e.PortId}: {e.Message}")));
    }

    private CancellationTokenSource? electricRun;
    private readonly SemaphoreSlim electricSlot = new(1,1);

    private void ElectricModeOff(object sender,RoutedEventArgs e) => CancelElectricRun();

    private void CancelElectricRun()
    {
        if (electricRun == null) return;
        electricRun.Cancel();
        electricRun = null;
        if (Status.Text == "Running...") Status.Text = "";
    }

    private async void ScheduleElectricRun()
    {
        CancelElectricRun();
        if (ElectricMode.IsChecked != true || !EditorDock.IsEnabled || imagePath == null ||
            Steps.SelectedItem is not RecipeNode node) return;
        if (FocusedInspection && (NeedsColorImage || WaitingForObject ||
            node.TypeId == "dbi.locate" && !recipe.Assets.ContainsKey(node.Id + "/template.png"))) return;
        using var request = new CancellationTokenSource();
        electricRun = request;
        try
        {
            await Task.Delay(250,request.Token);
            await electricSlot.WaitAsync(request.Token);
            try
            {
                request.Token.ThrowIfCancellationRequested();
                await RunFrames(Playback.Once,request.Token,FocusedInspection ? null : node.Id);
            }
            finally { electricSlot.Release(); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) InspectionError(ex.Message);
        }
        finally
        {
            if (ReferenceEquals(electricRun,request)) electricRun = null;
        }
    }

    private async void RunToolClick(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is RecipeNode node) await StartPlayback(Playback.Once,node.Id);
    }

    internal Task RunSelectedTool() => Steps.SelectedItem is RecipeNode node
        ? RunFrames(Playback.Once,CancellationToken.None,node.Id)
        : throw new InvalidOperationException("Select a tool to run.");

    private async void RunOnce(object sender, RoutedEventArgs e)
    {
        if (sender == RunInspection && needsColorSample) StartRegion(sender, e);
        else await StartPlayback(Playback.Once);
    }

    private CancellationTokenSource? repeating;
    internal event Action? PlaybackChanged;
    internal event Action? PaletteRequested;
    internal bool IsPlaying => repeating != null;
    internal void StopPlayback() => repeating?.Cancel();
    internal Action CurrentStop
    {
        get
        {
            var session = repeating;
            return () => { if (session == repeating) StopPlayback(); };
        }
    }
    private void StopClick(object sender, RoutedEventArgs e) => repeating?.Cancel();

    private enum Playback { Once, Set, Continuous }

    private async void RunSetClick(object sender, RoutedEventArgs e) => await StartPlayback(Playback.Set);
    private async void RepeatClick(object sender, RoutedEventArgs e) => await StartPlayback(Playback.Continuous);

    private async Task StartPlayback(Playback playback,string? targetId = null,System.Windows.Point? pick = null,
        bool useCurrentFrame = false, Rect? sampleBox = null)
    {
        if (repeating != null) return;
        if (playback != Playback.Once) ShowLiveResults();
        using var stop = new CancellationTokenSource();
        repeating = stop;
        PlaybackChanged?.Invoke();
        StopButton.Visibility = Visibility.Visible;
        CancelElectricRun();
        EditorDock.IsEnabled = false;
        try
        {
            if (pick != null) await SuggestBlobSettings(pick.Value,stop.Token);
            if (sampleBox != null) await TeachObjectSample(sampleBox.Value,stop.Token);
            await RunFrames(playback,stop.Token,targetId,useCurrentFrame:useCurrentFrame);
            if (stop.IsCancellationRequested) Status.Text = "Stopped";
        }
        catch (Exception ex) { if (stop.IsCancellationRequested) Status.Text = "Stopped"; else InspectionError(ex.Message); }
        finally
        {
            StopButton.Visibility = Visibility.Collapsed;
            repeating = null;
            EditorDock.IsEnabled = true;
            PlaybackChanged?.Invoke();
        }
    }

    internal Task RunBlock() => RunFrames(Playback.Once,CancellationToken.None);

    // Downstream blocks must wait for this cycle's outputs even while the viewer
    // still shows the last completed frame.
    private bool awaitingWorkspaceFrame;

    internal void PrepareWorkspaceCycle()
    {
        CancelElectricRun();
        awaitingWorkspaceFrame = true;
    }

    internal void FinishWorkspaceFrame(bool discard = false)
    {
        if (!awaitingWorkspaceFrame) return;
        awaitingWorkspaceFrame = false;
        if (discard) InvalidateRecords(keepRegion: true);
    }

    internal Task<GraphRunStatus> RunWorkspaceFrame(CancellationToken token,bool refreshSource = false,WorkspaceFrameCache? frameCache = null,WorkspaceImageSequence? sequence = null)
        => RunFrames(Playback.Once,token,refreshSource: refreshSource,frameCache: frameCache,sequence: sequence);

    private async Task<GraphRunStatus> RunFrames(Playback playback, CancellationToken token,string? targetId = null,bool refreshSource = false,WorkspaceFrameCache? frameCache = null,WorkspaceImageSequence? sequence = null,bool useCurrentFrame = false)
    {
        if (electricRun?.Token != token) CancelElectricRun();
        var block = Snapshot(targetId);
        // A standalone color check must reject monochrome input. Keep the
        // existing BGR8 contract for image chains that process an 8-bit preview.
        bool preserveGray = InspectionNode?.TypeId == "dbi.image.colorrange";
        bool hasImage = imageLink != null || SourceSet.SelectedItem is ImageSet;
        if (!hasImage && block.Nodes.Any(n => n.TypeId == "dbi.frame" &&
            (!block.Nodes.Any(step => step.TypeId is "dbi.input.number" or "dbi.input.text" or "dbi.input.pose") || block.Links.Any(l => l.FromNode == n.Id) ||
             block.Outputs.Any(o => o.FromNode == n.Id)))) throw new InvalidDataException("Choose an image source.");
        var liveSource = SourceSet.SelectedItem as ImageSet;
        IReadOnlyList<string> files = imageLink != null ? [LinkLabel] : liveSource?.Camera != null ? [liveSource.Name] :
            (SourceSet.SelectedItem as ImageSet)?.Files ?? ["Block inputs"];
        var runtime = new VisionRuntime(registry);
        var outputPorts = block.Nodes.ToDictionary(n => n.Id,n => Describe(n).Outputs.ToDictionary(p => p.Id));
        var templateSizes = block.Nodes.Where(n => n.TypeId == "dbi.locate").ToDictionary(n => n.Id,n =>
        {
            using var template = Cv2.ImDecode(block.Assets[n.Id + "/template.png"],ImreadModes.Grayscale);
            return template.Size();
        });
        var preferredRecord = targetId == null ? (ImageRecords.SelectedItem as ImageRecord)?.Label : SelectedStep.Label;
        if (playback != Playback.Once) imageResults.Clear();
        int runs = 0;
        var status = GraphRunStatus.Completed;
        int index = playback == Playback.Set ? 0 : frameIndex;
        if (sequence != null && imageLink == null && liveSource is { Camera: null }) index = sequence.GetIndex(liveSource,index);
        Status.Text = "Running...";
        do
        {
            FrameImage? pending = null;
            try
            {
                if (liveSource?.Camera is {} live && !((electricRun?.Token == token || useCurrentFrame) && imagePath != null))
                {
                    var image = frameCache == null ? await AcquireCamera(live,token)
                        : await frameCache.Get(liveSource,token);
                    if (token.IsCancellationRequested || SourceSet.SelectedItem != liveSource) return GraphRunStatus.Cancelled;
                    pending = ReadFrame(files[index],image);
                }
                else if (hasImage && frameCache != null && imageLink == null && liveSource?.Camera == null)
                {
                    var image = await frameCache.GetFile(files[index],token);
                    pending = ReadFrame(files[index],image);
                }
                else if (hasImage && (refreshSource || playback != Playback.Once || index != frameIndex || imagePath == null || imageLink != null))
                    pending = ReadFrame(files[index],null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return GraphRunStatus.Cancelled; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OpenCVException or DllNotFoundException)
            {
                PresentFrame(index,files,null);
                if (liveSource?.Camera != null) liveSource.CameraPreview = null;
                if (targetId == null) RecordImage(index,files[index],"Faulted",ex.Message,"Faulted");
                InspectionError(ex.Message);
                status = GraphRunStatus.Faulted;
                if (playback != Playback.Set) return status;
                runs++;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                index++;
                continue;
            }
            Dictionary<string,double> inputs;
            Dictionary<string,string> texts;
            Dictionary<string,Pose2D> poses;
            try
            {
                inputs = ResolveNumberInputs(block);
                texts = ResolveTextInputs(block);
                poses = ResolvePoseInputs(block);
            }
            catch (InvalidDataException ex)
            {
                if (pending != null) PresentFrame(index,files,pending);
                else InvalidateRecords(false,keepRegion:true);
                if (targetId == null) RecordImage(index,files[index],"Faulted",ex.Message,"Faulted");
                InspectionError(ex.Message);
                status = GraphRunStatus.Faulted;
                if (playback != Playback.Set) return status;
                runs++;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                index++;
                continue;
            }
            using var pixels = hasImage ? ImageViewport.ToPixelMat(pending?.ProcessingPixels(preserveGray) ??
                nativeGray16 ?? (preserveGray ? sourceGray8 : null) ?? (BitmapSource)Preview.Source!) : null;
            using var frame = pixels == null ? null : Frame.CopyOf(pixels,files[index],pending?.Pose ?? sourcePose);
            using var result = await Task.Run(() => runtime.RunWithInputsAsync(block,inputs,texts,frame,token,poses));
            if (token.IsCancellationRequested || result.Status == GraphRunStatus.Cancelled)
            {
                status = GraphRunStatus.Cancelled;
                break;
            }
            if (pending != null) PresentFrame(index,files,pending);
            else InvalidateRecords(false,keepRegion:true);
            if (result.Status == GraphRunStatus.Faulted) status = result.Status;
            runs++;
            var records = result.Nodes.Select(pair =>
            {
                var run = pair.Value;
                var values = run.Outputs.Select(p => new ToolOutputValue(p.Key,FormatOutput(p.Value,outputPorts[pair.Key][p.Key].Unit))).ToArray();
                var elapsed = run.Duration?.TotalMilliseconds.ToString("0.00");
                var status = $"{Path.GetFileName(imagePath)}   {run.Status}   {elapsed} ms";
                if (run.Diagnostic != null) status += $"   {run.Diagnostic}";
                var verdictsForStep = run.Outputs.Values.OfType<Verdict>().ToArray();
                var display = new ToolRunDisplay(run.Status,status,values,run.Outputs.GetValueOrDefault("measurements") as BlobMeasurement[],
                    run.Outputs.GetValueOrDefault("bins") as HistogramBin[],run.Outputs.GetValueOrDefault("profile") as CaliperProfile ?? run.DiagnosticProfile,
                    elapsed == null ? "" : $"{elapsed} ms",string.Join(", ",verdictsForStep));
                displayedRuns[pair.Key] = display;
                if (resultWindows.TryGetValue(pair.Key,out var window)) window.Display(display);
                return new RunRecord(pair.Key,run.Status,elapsed,run.Diagnostic ?? string.Join(", ",values.Select(v => $"{v.Port} = {v.Value}")),
                    verdictsForStep);
            }).ToArray();
            Records.ItemsSource = records;
            RefreshBlockOutputs();
            RefreshPortResults();
            var inputBitmaps = new Dictionary<Frame,System.Windows.Media.Imaging.BitmapSource>(ReferenceEqualityComparer.Instance);
            foreach (var node in block.Nodes)
            {
                var nodeOutputs = result.Nodes[node.Id].Outputs;
                runNodes[node.Id] = node;
                var imageNode = node;
                if (node.TypeId == "dbi.blob.point" && block.Links.FirstOrDefault(link => link.ToNode == node.Id && link.ToPort == "blobs") is {} blobLink &&
                    block.Nodes.FirstOrDefault(item => item.Id == blobLink.FromNode && item.TypeId == "dbi.blob") is {} blobSource)
                    imageNode = blobSource;
                if (node.TypeId == "dbi.pose.point")
                {
                    var current = node;
                    while (block.Links.FirstOrDefault(link => link.ToNode == current.Id && link.ToPort == "pose") is {} poseLink &&
                        block.Nodes.FirstOrDefault(item => item.Id == poseLink.FromNode) is {} source)
                    {
                        if (source.TypeId == "dbi.locate") { imageNode = source; break; }
                        if (source.TypeId != "dbi.pose.offset") break;
                        current = source;
                    }
                }
                var frameLink = block.Links.FirstOrDefault(link => link.ToNode == imageNode.Id &&
                    Describe(imageNode).Inputs.Any(port => port.Id == link.ToPort && port.Type == PortType.Frame));
                if (frameLink != null && result.Nodes[frameLink.FromNode].Outputs.GetValueOrDefault(frameLink.FromPort) is Frame inputFrame)
                {
                    if (!inputBitmaps.TryGetValue(inputFrame,out var bitmap))
                        inputBitmaps[inputFrame] = bitmap = inputFrame.Pixels.ToBitmapSource();
                    inputImages[node.Id] = (bitmap,inputFrame.FixtureToFrame);
                    RecordDetections(node,inputFrame,nodeOutputs);
                }
                if (nodeOutputs.GetValueOrDefault("calibration") is PlanarCalibration calibration)
                    runCalibrations[node.Id] = calibration;
                foreach (var port in outputPorts[node.Id].Values.Where(p => p.Type == PortType.Number && p.Unit == null))
                    if (nodeOutputs.TryGetValue(port.Id,out var value)) numberValues[(node.Id,port.Id)] = Convert.ToDouble(value);
                foreach (var port in outputPorts[node.Id].Values.Where(p => p.Type == PortType.Text))
                    if (nodeOutputs.TryGetValue(port.Id,out var value) && value is string text) textValues[(node.Id,port.Id)] = text;
                foreach (var port in outputPorts[node.Id].Values.Where(p => p.Type == PortType.Pose2D))
                    if (nodeOutputs.TryGetValue(port.Id,out var value) && value is Pose2D outputPose)
                    {
                        poseValues[(node.Id,port.Id)] = outputPose;
                        poseTeachingValues[(node.Id,port.Id)] = outputPose;
                    }
                if (nodeOutputs.GetValueOrDefault("outputImage") is Frame fixtured)
                {
                    fixtureImages[node.Id] = (fixtured.Pixels.ToBitmapSource(),fixtured.FixtureToFrame);
                    imageTeachingFrames[node.Id] = fixtureImages[node.Id].Pixels;
                    fixtureTeachingPoses[node.Id] = fixtured.FixtureToFrame;
                }
                if (nodeOutputs.GetValueOrDefault("blobImage") is BlobImage filtered &&
                    nodeOutputs.GetValueOrDefault("blobImageUnfiltered") is BlobImage unfiltered)
                    blobImages[node.Id] = (filtered,unfiltered);
                if (result.Nodes[node.Id].Outputs.GetValueOrDefault("contours") is OpenCvSharp.Point[][] contours)
                {
                    blobContours[node.Id] = CreateContours(contours);
                    if (result.Nodes[node.Id].Outputs.GetValueOrDefault("measurements") is BlobMeasurement[] rows)
                    {
                        var excluded = result.Nodes[node.Id].Outputs.GetValueOrDefault("excluded") as BlobMeasurement[];
                        var holes = result.Nodes[node.Id].Outputs.GetValueOrDefault("holes") as BlobMeasurement[];
                        blobResults[node.Id] = new(rows,excluded is { Length: > 0 } ? [..rows,..excluded] : rows,holes ?? []);
                    }
                }
                if (result.Nodes[node.Id].Outputs.GetValueOrDefault("bins") is HistogramBin[] bins)
                {
                    var settings = node.Parameters?.Deserialize<HistogramSettings>() ?? new();
                    var outputs = result.Nodes[node.Id].Outputs;
                    histograms[node.Id] = new(bins,settings.BinIndex((double)outputs["mean"]!,bins.Length,pixels?.Depth() == MatType.CV_16U ? 65536 : 256),(int)outputs["median"]!);
                }
                if ((nodeOutputs.GetValueOrDefault("profile") as CaliperProfile ?? result.Nodes[node.Id].DiagnosticProfile) is {} profile)
                    caliperProfiles[node.Id] = profile;
                if (templateSizes.TryGetValue(node.Id,out var size) &&
                    result.Nodes[node.Id].Outputs.GetValueOrDefault("pose") is Pose2D pose)
                    runRegions[node.Id] = (new(pose.X,pose.Y),size,pose.AngleDegrees,pose.Scale);
                if (node.TypeId is "dbi.caliper.center" or "dbi.caliper.edge" && result.Nodes[node.Id].Status == NodeRunStatus.Completed)
                {
                    var outputs = result.Nodes[node.Id].Outputs;
                    static Point2d DisplayPoint(object? value) => value switch
                    {
                        OpenCvSharp.Point point => new(point.X,point.Y),
                        Point2d point => point,
                        _ => throw new InvalidDataException("Invalid caliper point.")
                    };
                    if (node.TypeId == "dbi.caliper.edge") runPoints[node.Id] = DisplayPoint(outputs["edge"]);
                    else runEdges[node.Id] = (DisplayPoint(outputs["edge0"]),DisplayPoint(outputs["edge1"]));
                    var input = block.Links.Single(l => l.ToNode == node.Id && l.ToPort == "pose");
                    if (result.Nodes[input.FromNode].Outputs.GetValueOrDefault(input.FromPort) is Pose2D origin)
                    {
                        var roi = CaliperInspection.Settings<ScanSettings>(node).Roi;
                        runRegions[node.Id] = (origin.ToFrame(new(roi.X,roi.Y)),new((int)roi.Width,(int)roi.Height),origin.AngleDegrees,origin.Scale);
                    }
                }
                if (node.TypeId is "dbi.distance.pixel" or "dbi.distance.fixture" && nodeOutputs.GetValueOrDefault("start") is Point2d start &&
                    nodeOutputs.GetValueOrDefault("end") is Point2d end)
                {
                    runEdges[node.Id] = (start,end);
                    if (node.TypeId == "dbi.distance.fixture" && block.Links.SingleOrDefault(link => link.ToNode == node.Id && link.ToPort == "pose") is {} poseLink &&
                        result.Nodes[poseLink.FromNode].Outputs.GetValueOrDefault(poseLink.FromPort) is Pose2D fixturePose)
                        runPointPoses[node.Id] = fixturePose;
                }
                if (node.TypeId is "dbi.blob.point" or "dbi.pose.point" &&
                    nodeOutputs.GetValueOrDefault(node.TypeId == "dbi.blob.point" ? "center" : "point") is Point2d center)
                {
                    runPoints[node.Id] = center;
                    var poseLink = block.Links.SingleOrDefault(link => link.ToNode == node.Id && link.ToPort == "pose");
                    if (poseLink != null && result.Nodes[poseLink.FromNode].Outputs.GetValueOrDefault(poseLink.FromPort) is Pose2D selectionPose)
                        runPointPoses[node.Id] = selectionPose;
                }
            }
            SetImageRecords(block.Nodes,preferredRecord);
            DrawRunRegion(Steps.SelectedItem as RecipeNode);
            var fault = records.FirstOrDefault(row => row.Status == NodeRunStatus.Faulted);
            string runLabel = targetId == null ? $"Run {runs}" : $"Tool {targetId}";
            Status.Text = fault is null ? $"{runLabel}   {result.Status}" : $"{runLabel}   {fault.Step}: {fault.Detail}";
            if (targetId != null)
            {
                if (result.Nodes[targetId].Outputs.GetValueOrDefault("verdict") is Verdict decision)
                    Status.Text += decision == Verdict.Undetermined ? "   Review" : $"   {decision}";
                return status;
            }
            var outputsByTool = result.Nodes.Where(n => block.Nodes.Any(step => step.Id == n.Key && step.TypeId != "dbi.frame"));
            var verdicts = outputsByTool.SelectMany(n => n.Value.Outputs.Values.OfType<Verdict>().Select(v => $"{n.Key} = {v}")).ToArray();
            var measurements = records.Where(r => block.Nodes.Any(step => step.Id == r.Step && step.TypeId != "dbi.frame"))
                .Select(r => $"{r.Step}: {r.Detail}");
            var detail = verdicts.Length > 0 ? string.Join(", ",verdicts) : string.Join(", ",measurements);
            if (FocusedInspection && result.Status == GraphRunStatus.Completed && InspectionValue.Text.Length > 0)
                detail = InspectionValue.Text + (RuleNode == null ? "" : "   ·   " + RuleDescription.Text);
            var outcome = result.Status == GraphRunStatus.Faulted ? "Faulted" :
                WorkspaceRunHistory.Result(result.Status,records.SelectMany(row => row.Verdicts ?? []),!WorkspaceRunHasSkippedTools);
            RecordImage(index,files[index],result.Status.ToString(),
                fault is null ? detail : $"{fault.Step}: {fault.Detail}",outcome == "Undetermined" ? "Review" : outcome);
            if (result.Status == GraphRunStatus.Faulted && playback != Playback.Set) return status;
            index = (index + 1) % files.Count;
            if (playback != Playback.Once)
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        } while (!token.IsCancellationRequested && (playback == Playback.Continuous || playback == Playback.Set && runs < files.Count));
        if (playback == Playback.Set && !token.IsCancellationRequested)
        {
            ImageSetTab.IsSelected = true;
            if (!FocusedInspection || shortArea || ImageStrip.Visibility != Visibility.Visible) SetPanelsHidden(false);
            Status.Text = $"Inspected {runs} images. Faulted: {imageResults.Count(r => r.Status == "Faulted")}. " +
                $"NG: {imageResults.Count(r => r.Outcome == "NG")}. " +
                (panelsHidden ? "Select a thumbnail to review. Show details for all results." : "Double-click a row or press Enter to review.");
        }
        if (token.IsCancellationRequested) Status.Text += Environment.NewLine + "Stopped";
        return token.IsCancellationRequested ? GraphRunStatus.Cancelled : status;
    }

    private static string FormatOutput(object? value,string? unit) => value switch
    {
        OpenCvSharp.Point[][] contours => $"{contours.Length} contours",
        BlobImage mask => $"{mask.Bounds.Width} x {mask.Bounds.Height} mask",
        BlobMeasurement[] blobs => $"{blobs.Length} measurements",
        HistogramBin[] bins => $"{bins.Length} bins",
        CaliperProfile profile => $"{profile.Intensities.Length} scan samples",
        Frame frame => $"{frame.Width} x {frame.Height} px",
        Distance distance => $"{distance.Value:G6} {distance.Unit}",
        FixturePoint point => $"({point.Position.X:G6}, {point.Position.Y:G6}) {unit}",
        OpenCvSharp.Point p => $"({p.X}, {p.Y}) {unit}",
        Point2d p => $"({p.X:G6}, {p.Y:G6}) {unit}",
        double n when unit != null => $"{n:G6} {unit}",
        _ => value?.ToString() ?? ""
    };

    private void RecordImage(int index,string path,string status,string detail,string outcome)
    {
        var row = new ImageRun(index,Path.GetFileName(path),status,detail,outcome);
        var existing = imageResults.FirstOrDefault(r => r.Index == index);
        if (existing == null) imageResults.Add(row);
        else imageResults[imageResults.IndexOf(existing)] = row;
    }

    internal BlockSession CaptureSession()
    {
        var copy = JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(recipe))!;
        return new(copy,new(drafts),SourceSet.SelectedIndex,frameIndex,(Steps.SelectedItem as RecipeNode)?.Id,imageLink,numberLinks.Values.Select(v => v.Link).ToArray(),textLinks.Values.Select(v => v.Link).ToArray(),poseLinks.Values.Select(v => v.Link).ToArray());
    }

    internal void RestoreSession(BlockSession state)
    {
        var graph = state.Recipe;
        if (graph.Nodes == null || graph.Links == null || graph.Assets == null ||
            graph.Nodes.Any(n => string.IsNullOrEmpty(n?.Id) || string.IsNullOrEmpty(n.TypeId)) ||
            graph.Links.Any(l => l?.FromNode == null || l.ToNode == null) || graph.Assets.Values.Any(v => v == null))
            throw new InvalidDataException("Invalid ToolBlock in workspace.");
        var errors = new GraphValidator(registry).Validate(graph);
        var error = errors.FirstOrDefault(e => e.Code is not ("MissingRequiredInput" or "Cycle"));
        if (error != null) throw new InvalidDataException($"{error.StepId}: {error.Message}");
        CloseResultWindows();
        recipe = graph;
        drafts.Clear();
        foreach (var draft in state.Drafts) drafts.Add(draft.Key,draft.Value);
        Refresh(recipe.Nodes.FirstOrDefault(n => n.Id == state.SelectedStep) ?? recipe.Nodes.FirstOrDefault());
        SourceSet.SelectedIndex = state.SourceIndex;
        if (state.SourceIndex >= 0 && state.FrameIndex != 0) Try(() => DisplayFrame(state.FrameIndex));
    }

    internal const string Filter = "VisionKit ToolBlock|*.vision.json|JSON|*.json";
    private async void OpenBlock(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Filter, Title = "Open ToolBlock" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Busy(() => LoadBlock(dialog.FileName));
    }

    internal async Task LoadBlock(string path)
    {
        var loaded = await store.LoadAsync(path);
        Validate(loaded);
        CloseResultWindows();
        recipe = loaded;
        numberLinks.Clear();
        textLinks.Clear();
        poseLinks.Clear();
        UpdateNumberSources();
        drafts.Clear();
        Refresh(recipe.Nodes.FirstOrDefault());
        Status.Text = Path.GetFileName(path);
    }

    private async void SaveBlock(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".vision.json", Title = "Save ToolBlock as" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Busy(() => SaveTo(dialog.FileName));
    }

    internal async Task SaveTo(string path)
    {
        var block = Snapshot();
        block.Revision++;
        await store.SaveAsync(path,block);
        recipe.Revision = block.Revision;
        Status.Text = Path.GetFileName(path);
    }
}
