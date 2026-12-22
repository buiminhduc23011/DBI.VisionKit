using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using Microsoft.Win32;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using Point = System.Windows.Point;
using Frame = DBI.VisionKit.Core.Frame;
using Rect = OpenCvSharp.Rect;

namespace DBI.VisionKit.UI.Views;

public partial class InspectionWindow : System.Windows.Window
{
    private readonly CaliperInspection inspection = new();
    private readonly RecipeStore store = new();
    private readonly CancellationTokenSource lifetime = new();
    private Mat? image;
    private byte[]? template;
    private Rect reference;
    private bool teaching;
    private Point? start;
    private Pose2D? pose;
    private string recipeId = Guid.NewGuid().ToString();
    private int revision;
    private string[] imageFiles = [];
    private int imageIndex;
    private string frameId = "studio";
    private const string ImageFilter = "Images|*.png;*.bmp;*.jpg;*.jpeg;*.tif";
    private const string RecipeFilter = "VisionKit inspection|*.vision.json|JSON|*.json";

    public InspectionWindow()
    {
        InitializeComponent();
        ((System.Windows.Controls.Panel)Surface.Parent).Children.Remove(Surface);
        ImageViewer.ImageSurface = Surface;
        ImageViewer.ScaleChanged += () => ScaleGraphics(ImageViewer.Scale);
        ImageViewer.GraphicsCaptureStarting += () => ScaleGraphics(1);
        ImageViewer.GraphicsCaptureCompleted += () => ScaleGraphics(ImageViewer.Scale);
        ScaleGraphics(ImageViewer.Scale);
        PickTemplate.Checked += (_,_) => GuideDrawing();
        PickScan.Checked += (_,_) => GuideDrawing();
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key != Key.Escape || start == null) return;
            CancelDrag(this,e);
            e.Handled = true;
        };
        Direction.ItemsSource = Enum.GetValues<SearchDirection>();
        Direction.SelectedIndex = 0;
        FirstPolarity.ItemsSource = SecondPolarity.ItemsSource = Enum.GetValues<EdgePolarity>();
        FirstPolarity.SelectedIndex = SecondPolarity.SelectedIndex = 0;
        PairSelection.ItemsSource = Enum.GetValues<EdgePairSelection>();
        PairSelection.SelectedIndex = 0;
        PairSelection.SelectionChanged += (_,_) => ExpectedWidth.IsEnabled = PairSelection.SelectedItem is EdgePairSelection.WidestOrExpected;
        Closed += (_, _) => { lifetime.Cancel(); image?.Dispose(); lifetime.Dispose(); };
        GuideDrawing();
    }

    private void ScaleGraphics(double scale)
    {
        Selection.StrokeThickness = Marker.StrokeThickness = Measurement.StrokeThickness =
            EdgePair.StrokeThickness = 2 / Math.Max(1e-4,scale);
    }

    private void GuideDrawing()
    {
        PickTemplate.IsEnabled = teaching;
        PickScan.IsEnabled = teaching && template != null;
        RunButton.IsEnabled = image != null && template != null && !string.IsNullOrWhiteSpace(Box.Text) && start == null;
        Surface.Cursor = teaching ? Cursors.Cross : Cursors.Arrow;
        DrawGuide.Text = (image, template, teaching) switch
        {
            _ when start != null => "Release to apply the box. Press Esc to cancel.",
            (null, null, _) => "Start with a reference image or open a saved recipe.",
            (null, _, _) => "Recipe loaded. Open test images, then select Run once.",
            _ when EdgePair.Visibility == Visibility.Visible => "Green marks the match. The yellow line spans the measured edges inside the blue box.",
            (_, null, false) => "Open a recipe or a reference image before inspecting test images.",
            (_, _, false) => "Test image. Select Run once to find the part and measure it. Open a reference image to edit boxes.",
            _ when PickTemplate.IsChecked == true => "1   Drag a box around a distinctive feature to locate the part.",
            _ when Measurement.Visibility != Visibility.Visible => "2   Drag a narrow box across both edges to measure the gap.",
            _ => "3   Check the blue scan box and select Run once. Drag again to replace the box."
        };
    }

    private CaliperScoringSettings? scoring;

    private void ReferenceClick(object sender, RoutedEventArgs e) => PickImage(true);
    private void ImageClick(object sender, RoutedEventArgs e) => PickImage(false);
    private void PickImage(bool referenceImage)
    {
        var dialog = new OpenFileDialog { Filter = ImageFilter, Multiselect = !referenceImage };
        if (dialog.ShowDialog(this) != true) return;
        if (referenceImage) LoadImage(dialog.FileName, true);
        else LoadSequence(dialog.FileNames);
    }

    internal void LoadSequence(string[] paths)
    {
        if (paths.Length == 0) return;
        imageFiles = paths.ToArray();
        ShowFrame(0);
    }

    private void FirstClick(object sender, RoutedEventArgs e) => ShowFrame(0);
    private void LastClick(object sender, RoutedEventArgs e) => ShowFrame(imageFiles.Length - 1);
    private void PreviousClick(object sender, RoutedEventArgs e) => ShowFrame(imageIndex - 1);
    private void NextClick(object sender, RoutedEventArgs e) => ShowFrame(imageIndex + 1);

    private void ShowFrame(int index)
    {
        imageIndex = index;
        DisplayImage(imageFiles[index], false);
        PreviousImage.IsEnabled = index > 0;
        NextImage.IsEnabled = index + 1 < imageFiles.Length;
        FrameLabel.Text = $"{index + 1} / {imageFiles.Length}   {System.IO.Path.GetFileName(imageFiles[index])}";
    }

    internal void LoadImage(string path, bool referenceImage)
    {
        imageFiles = [];
        PreviousImage.IsEnabled = NextImage.IsEnabled = false;
        FrameLabel.Text = System.IO.Path.GetFileName(path);
        DisplayImage(path, referenceImage);
    }

    private void DisplayImage(string path, bool referenceImage)
    {
        frameId = path;
        image?.Dispose();
        image = null;
        Pixels.Source = null;
        ImageViewer.SetSampleImage(null);
        teaching = false;
        InvalidateRun();
        try
        {
            image = Cv2.ImRead(path);
            if (image.Empty()) throw new InvalidDataException("image: unreadable " + path);
            Pixels.Source = image.ToBitmapSource();
            ImageViewer.SetSampleImage((System.Windows.Media.Imaging.BitmapSource)Pixels.Source);
            Surface.Width = Pixels.Width = image.Width;
            Surface.Height = Pixels.Height = image.Height;
            teaching = referenceImage;
            if (teaching) PickTemplate.IsChecked = true;
            Draw();
            Report.Text = System.IO.Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            image?.Dispose();
            image = null;
            Pixels.Source = null;
            ImageViewer.SetSampleImage(null);
            Report.Text = ex.Message;
        }
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (!teaching || image is null) return;
        Surface.Focus();
        if (!Surface.CaptureMouse()) return;
        start = e.GetPosition(Surface);
        GuideDrawing();
        e.Handled = true;
    }

    private void CancelDrag(object sender,RoutedEventArgs e)
    {
        if (start == null) return;
        start = null;
        Selection.Visibility = Visibility.Collapsed;
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        GuideDrawing();
    }

    private Rect DragBox(Point end)
    {
        var first = start!.Value;
        int x = (int)Math.Clamp(Math.Floor(Math.Min(first.X,end.X)),0,Surface.Width);
        int y = (int)Math.Clamp(Math.Floor(Math.Min(first.Y,end.Y)),0,Surface.Height);
        int right = (int)Math.Clamp(Math.Ceiling(Math.Max(first.X,end.X)),0,Surface.Width);
        int bottom = (int)Math.Clamp(Math.Ceiling(Math.Max(first.Y,end.Y)),0,Surface.Height);
        return new(x,y,right-x,bottom-y);
    }

    private void MoveDrag(object sender, MouseEventArgs e)
    {
        if (start.HasValue) Place(Selection, DragBox(e.GetPosition(Surface)));
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (!start.HasValue) return;
        var box = DragBox(e.GetPosition(Surface));
        CancelDrag(sender,e);
        if (box.Width == 0 || box.Height == 0) return;
        try { Teach(box, PickTemplate.IsChecked == true); }
        catch (Exception ex) { Report.Text = ex.Message; }
    }

    internal void Teach(Rect box, bool locator)
    {
        InvalidateRun();
        if (!teaching || image is null) throw new InvalidOperationException("Select a reference image.");
        if (locator)
        {
            using var crop = new Mat(image, box);
            template = crop.ImEncode(".png");
            reference = box;
            Preview.Source = crop.ToBitmapSource();
            PickScan.IsEnabled = true;
            PickScan.IsChecked = true;
        }
        else
        {
            if (template is null) throw new InvalidOperationException("locate: draw a template first.");
            Box.Text = $"{box.X-reference.X}, {box.Y-reference.Y}, {box.Width}, {box.Height}";
        }
        Draw();
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) InvalidateRun();
    }

    private void InvalidateRun()
    {
        RunRecords.ItemsSource = null;
        MeasurementResult.Visibility = Visibility.Collapsed;
        pose = null;
        Report.Text = "";
        Draw();
    }

    private static void Place(Rectangle shape, Rect box)
    {
        Canvas.SetLeft(shape,box.X);
        Canvas.SetTop(shape,box.Y);
        shape.Width = box.Width;
        shape.Height = box.Height;
        shape.Visibility = Visibility.Visible;
    }

    private Region ReadRoi()
    {
        var parts = Box.Text.Split(',');
        var values = new int[4];
        if (parts.Length != 4 || !parts.Select((s,i) => int.TryParse(s,out values[i])).All(ok => ok) ||
            values[2] <= 0 || values[3] <= 0)
            throw new InvalidDataException("measure: enter x, y, positive width and height in pixels.");
        return Region.Rectangle("scan",values[0],values[1],values[2],values[3]) with { Space = CoordinateSpace.Part };
    }

    private void Draw()
    {
        Marker.Visibility = Measurement.Visibility = EdgePair.Visibility = Visibility.Collapsed;
        GuideDrawing();
        var origin = pose ?? (teaching ? new Pose2D(reference.X,reference.Y,0) : null);
        if (template is null || origin is not {} p) return;
        PoseOverlay.Place(Marker,new(p.X,p.Y),reference.Width,reference.Height,p.AngleDegrees,p.Scale);
        try
        {
            var roi = ReadRoi();
            PoseOverlay.Place(Measurement,p.ToFrame(new(roi.X,roi.Y)),(int)roi.Width,(int)roi.Height,p.AngleDegrees,p.Scale);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { }
        GuideDrawing();
    }

    private static double Number(TextBox field,string name) =>
        double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture,out var value) && double.IsFinite(value)
        ? value : throw new InvalidDataException(name + ": enter a number using a decimal point.");

    private Recipe BuildRecipe()
    {
        if (!int.TryParse(FilterHalfSize.Text,out int filterHalfSize))
            throw new InvalidDataException("measure: enter a filter half size from 0 to 64.");
        if (!int.TryParse(MinimumContrast.Text,out int contrast))
            throw new InvalidDataException("measure: enter an integer contrast from 0 to 255.");
        if (!int.TryParse(AngleLimit.Text,out int angleLimit) || !int.TryParse(AngleStep.Text,out int angleStep))
            throw new InvalidDataException("locate: enter whole degrees for angle limit and step.");
        if (!int.TryParse(MinScalePercent.Text,out int minScale) || !int.TryParse(MaxScalePercent.Text,out int maxScale) ||
            !int.TryParse(ScaleStepPercent.Text,out int scaleStep))
            throw new InvalidDataException("locate: enter whole percentages for scale limits and step.");
        var recipe = inspection.Create(template ?? throw new InvalidDataException("locate: select a template."),
            new(reference.X,reference.Y,Number(Threshold,"locate threshold")) { AngleLimit = angleLimit, AngleStep = angleStep,
                MinScalePercent = minScale, MaxScalePercent = maxScale, ScaleStepPercent = scaleStep },
            new(ReadRoi(),(SearchDirection)Direction.SelectedItem,Number(Low,"measure low"),Number(High,"measure high"))
            {
                PairSelection = (EdgePairSelection)PairSelection.SelectedItem, UseProjection = UseProjection.IsChecked == true, UseSubpixel = UseSubpixel.IsChecked == true, FilterHalfSize = filterHalfSize, Scoring = scoring,
                ExpectedWidth = Number(ExpectedWidth,"expected pair width"), MinimumContrast = contrast,
                FirstPolarity = (EdgePolarity)FirstPolarity.SelectedItem, SecondPolarity = (EdgePolarity)SecondPolarity.SelectedItem
            },
            new(Number(Minimum,"judge minimum"),Number(Maximum,"judge maximum")),
            LimitSpace.SelectedIndex == 1 ? CoordinateSpace.Part : CoordinateSpace.Frame);
        recipe.RecipeId = recipeId;
        recipe.Revision = revision;
        return recipe;
    }

    private async void OpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = RecipeFilter };
        if (dialog.ShowDialog(this) == true) await Busy(() => OpenRecipe(dialog.FileName));
    }

    internal async Task OpenRecipe(string path)
    {
        var recipe = await store.LoadAsync(path);
        inspection.Validate(recipe);
        var locator = CaliperInspection.Settings<LocatorSettings>(recipe.Nodes.Single(n => n.Id == "locate"));
        var scan = CaliperInspection.Settings<ScanSettings>(recipe.Nodes.Single(n => n.Id == "measure"));
        var limits = CaliperInspection.Settings<Limits>(recipe.Nodes.Single(n => n.Id == "judge"));
        teaching = false;
        template = recipe.Assets[CaliperInspection.TemplateAsset];
        using var mat = Cv2.ImDecode(template,ImreadModes.Color);
        Preview.Source = mat.ToBitmapSource();
        reference = new(locator.ReferenceX,locator.ReferenceY,mat.Width,mat.Height);
        Threshold.Text = Invariant(locator.Threshold);
        AngleLimit.Text = Invariant(locator.AngleLimit);
        AngleStep.Text = Invariant(locator.AngleStep);
        MinScalePercent.Text = Invariant(locator.MinScalePercent);
        MaxScalePercent.Text = Invariant(locator.MaxScalePercent);
        ScaleStepPercent.Text = Invariant(locator.ScaleStepPercent);
        Direction.SelectedItem = scan.Direction;
        FirstPolarity.SelectedItem = scan.FirstPolarity;
        SecondPolarity.SelectedItem = scan.SecondPolarity;
        PairSelection.SelectedItem = scan.PairSelection;
        scoring = scan.Scoring;
        UseProjection.IsChecked = scan.UseProjection;
        UseSubpixel.IsChecked = scan.UseSubpixel;
        ExpectedWidth.Text = Invariant(scan.ExpectedWidth);
        MinimumContrast.Text = Invariant(scan.MinimumContrast);
        FilterHalfSize.Text = Invariant(scan.FilterHalfSize);
        Box.Text = FormattableString.Invariant($"{scan.Roi.X}, {scan.Roi.Y}, {scan.Roi.Width}, {scan.Roi.Height}");
        Low.Text = Invariant(scan.Low);
        High.Text = Invariant(scan.High);
        LimitSpace.SelectedIndex = recipe.Nodes.Single(n => n.Id == "judge").TypeId == "dbi.tolerance.part" ? 1 : 0;
        Minimum.Text = Invariant(limits.Minimum);
        Maximum.Text = Invariant(limits.Maximum);
        recipeId = recipe.RecipeId;
        revision = recipe.Revision;
        InvalidateRun();
        Report.Text = "Opened " + System.IO.Path.GetFileName(path);
    }
    private static string Invariant(double value) => value.ToString("R",CultureInfo.InvariantCulture);

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = RecipeFilter, DefaultExt = ".vision.json" };
        if (dialog.ShowDialog(this) == true) await Busy(() => SaveRecipe(dialog.FileName));
    }

    internal async Task SaveRecipe(string path)
    {
        var recipe = BuildRecipe();
        recipe.Revision++;
        await store.SaveAsync(path,recipe);
        revision = recipe.Revision;
        Report.Text = "Saved " + System.IO.Path.GetFileName(path);
    }

    private async void RunClick(object sender, RoutedEventArgs e) => await Busy(RunInspection);

    private async Task Busy(Func<Task> action)
    {
        Editor.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { Report.Text = ex.Message; }
        finally { Editor.IsEnabled = true; }
    }

    internal async Task RunInspection()
    {
        InvalidateRun();
        var recipe = BuildRecipe();
        using var frame = Frame.CopyOf(image ?? throw new InvalidDataException("image: load a frame."),frameId);
        Report.Text = "Running...";
        var token = lifetime.Token;
        using var result = await Task.Run(() => inspection.RunAsync(recipe,frame,token));
        RunRecords.ItemsSource = result.Nodes.Select(node => new
        {
            Tool = node.Key,
            Status = node.Value.Status,
            Milliseconds = node.Value.Duration?.TotalMilliseconds.ToString("0.00"),
            Detail = node.Value.Diagnostic ?? string.Join(", ", node.Value.Outputs.Select(output =>
                $"{output.Key} = {FormatOutput(output.Value)}"))
        }).ToArray();
        if (result.Nodes["locate"].Outputs.TryGetValue("pose",out var found)) pose = (Pose2D)found!;
        Draw();
        var position = pose is {} p ? $"Locator ({p.X}, {p.Y}) px, {p.AngleDegrees:G4} deg, scale {p.Scale:P0}. " : "";
        if (result.Status != GraphRunStatus.Completed)
        {
            var error = result.Nodes.FirstOrDefault(n => n.Value.Status is NodeRunStatus.Faulted or NodeRunStatus.Cancelled);
            Report.Text = $"{position}{result.Status} | Undetermined | {error.Key} {error.Value?.Diagnostic}";
            return;
        }
        var outputs = result.Nodes["measure"].Outputs;
        static OpenCvSharp.Point2d PointValue(object? value) => value switch
        {
            OpenCvSharp.Point p => new(p.X,p.Y),
            OpenCvSharp.Point2d p => p,
            _ => throw new InvalidDataException("Caliper returned an invalid edge point.")
        };
        var first = PointValue(outputs["edge0"]);
        var last = PointValue(outputs["edge1"]);
        EdgePair.X1 = first.X + 0.5;
        EdgePair.Y1 = first.Y + 0.5;
        EdgePair.X2 = last.X + 0.5;
        EdgePair.Y2 = last.Y + 0.5;
        EdgePair.Visibility = Visibility.Visible;
        GuideDrawing();
        var distance = (Distance)outputs[LimitSpace.SelectedIndex == 1 ? "partDistance" : "distance"]!;
        var unit = distance.Space == CoordinateSpace.Part ? "taught px" : "px";
        var verdict = (Verdict)result.Nodes["judge"].Outputs["verdict"]!;
        MeasurementResult.Text = $"{verdict}    {distance.Value:G5} {unit}";
        MeasurementResult.Background = verdict == Verdict.OK ? System.Windows.Media.Brushes.SeaGreen : System.Windows.Media.Brushes.Firebrick;
        MeasurementResult.Visibility = Visibility.Visible;
        Report.Text = $"{position}{result.Status} | {distance.Value} {unit} | {verdict} | " +
            $"{(verdict == Verdict.OK ? "inside" : "outside")} [{Minimum.Text}, {Maximum.Text}] {unit}";
    }

    private static string FormatOutput(object? value) => value switch
    {
        Frame frame => $"{frame.Width} x {frame.Height} px",
        Pose2D point => $"({point.X}, {point.Y}) px, {point.AngleDegrees:G4} deg, {point.Scale:P0}",
        Distance distance => $"{distance.Value} {distance.Unit}",
        _ => value?.ToString() ?? ""
    };
}
