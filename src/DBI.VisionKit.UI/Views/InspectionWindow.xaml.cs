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
    private const string ImageFilter = "Images|*.png;*.bmp;*.jpg;*.jpeg;*.tif";
    private const string RecipeFilter = "VisionKit inspection|*.vision.json|JSON|*.json";

    public InspectionWindow()
    {
        InitializeComponent();
        Direction.ItemsSource = Enum.GetValues<SearchDirection>();
        Direction.SelectedIndex = 0;
        Closed += (_, _) => { lifetime.Cancel(); image?.Dispose(); lifetime.Dispose(); };
    }

    private void ReferenceClick(object sender, RoutedEventArgs e) => PickImage(true);
    private void ImageClick(object sender, RoutedEventArgs e) => PickImage(false);
    private void PickImage(bool referenceImage)
    {
        var dialog = new OpenFileDialog { Filter = ImageFilter };
        if (dialog.ShowDialog(this) == true) LoadImage(dialog.FileName, referenceImage);
    }

    internal void LoadImage(string path, bool referenceImage)
    {
        image?.Dispose();
        image = null;
        Pixels.Source = null;
        teaching = false;
        InvalidateRun();
        try
        {
            image = Cv2.ImRead(path);
            if (image.Empty()) throw new InvalidDataException("image: unreadable " + path);
            Pixels.Source = image.ToBitmapSource();
            Surface.Width = Pixels.Width = image.Width;
            Surface.Height = Pixels.Height = image.Height;
            teaching = referenceImage;
            Draw();
            Report.Text = System.IO.Path.GetFileName(path);
        }
        catch (Exception ex) { Report.Text = ex.Message; }
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (!teaching || image is null) return;
        start = e.GetPosition(Surface);
        Surface.CaptureMouse();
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
        start = null;
        Surface.ReleaseMouseCapture();
        Selection.Visibility = Visibility.Collapsed;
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
        Marker.Visibility = Measurement.Visibility = Visibility.Collapsed;
        var origin = pose ?? (teaching ? new Pose2D(reference.X,reference.Y,0) : null);
        if (template is null || origin is not {} p) return;
        Place(Marker,new Rect((int)p.X,(int)p.Y,reference.Width,reference.Height));
        try { Place(Measurement,CaliperInspection.FrameRoi(ReadRoi(),p)); }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { }
    }

    private static double Number(TextBox field,string name) =>
        double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture,out var value) && double.IsFinite(value)
        ? value : throw new InvalidDataException(name + ": enter a number using a decimal point.");

    private Recipe BuildRecipe()
    {
        var recipe = inspection.Create(template ?? throw new InvalidDataException("locate: select a template."),
            new(reference.X,reference.Y,Number(Threshold,"locate threshold")),
            new(ReadRoi(),(SearchDirection)Direction.SelectedItem,Number(Low,"measure low"),Number(High,"measure high")),
            new(Number(Minimum,"judge minimum"),Number(Maximum,"judge maximum")));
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
        Direction.SelectedItem = scan.Direction;
        Box.Text = FormattableString.Invariant($"{scan.Roi.X}, {scan.Roi.Y}, {scan.Roi.Width}, {scan.Roi.Height}");
        Low.Text = Invariant(scan.Low);
        High.Text = Invariant(scan.High);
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
        InvalidateRun();
        try { await action(); }
        catch (Exception ex) { Report.Text = ex.Message; }
        finally { Editor.IsEnabled = true; }
    }

    internal async Task RunInspection()
    {
        InvalidateRun();
        var recipe = BuildRecipe();
        using var frame = Frame.CopyOf(image ?? throw new InvalidDataException("image: load a frame."),"studio");
        Report.Text = "Running…";
        using var result = await inspection.RunAsync(recipe,frame,lifetime.Token);
        if (result.Nodes["locate"].Outputs.TryGetValue("pose",out var found)) pose = (Pose2D)found!;
        Draw();
        var position = pose is {} p ? $"Locator ({p.X}, {p.Y}) px. " : "";
        if (result.Status != GraphRunStatus.Completed)
        {
            var error = result.Nodes.FirstOrDefault(n => n.Value.Status is NodeRunStatus.Faulted or NodeRunStatus.Cancelled);
            Report.Text = $"{position}{result.Status} · Undetermined · {error.Key} {error.Value?.Diagnostic}";
            return;
        }
        var distance = (Distance)result.Nodes["measure"].Outputs["distance"]!;
        var verdict = (Verdict)result.Nodes["judge"].Outputs["verdict"]!;
        Report.Text = $"{position}{result.Status} · {distance.Value} {distance.Unit} · {verdict} · " +
            $"{(verdict == Verdict.OK ? "inside" : "outside")} [{Minimum.Text}, {Maximum.Text}] px";
    }
}
