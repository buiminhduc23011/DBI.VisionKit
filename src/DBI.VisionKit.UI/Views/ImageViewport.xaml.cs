using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using System.IO;
using Microsoft.Win32;
using OpenCvSharp.WpfExtensions;

namespace DBI.VisionKit.UI.Views;

public partial class ImageViewport : DockPanel
{
    private readonly MatrixTransform transform = new();
    private bool fit = true;
    private Point? drag;
    private MouseButton? panButton;
    private int viewWidth;
    private int viewHeight;
    private readonly byte[] pixel = new byte[8];
    private BitmapSource? sampleImage;
    private Int32Rect sampleBounds;
    private int imageWidth;
    private int imageHeight;
    private Pose2D? fixture;
    private PlanarCalibration? calibration;

    internal void SetSampleImage(BitmapSource? image, Int32Rect bounds = default, int width = 0, int height = 0,
        Pose2D? fixture = null, PlanarCalibration? calibration = null)
    {
        sampleImage = image;
        sampleBounds = bounds;
        this.fixture = fixture;
        this.calibration = calibration;
        int nextWidth = width == 0 ? image?.PixelWidth ?? 0 : width;
        int nextHeight = height == 0 ? image?.PixelHeight ?? 0 : height;
        bool resetView = image != null && (viewWidth != nextWidth || viewHeight != nextHeight || viewWidth <= 0 || viewHeight <= 0);
        if (image != null)
        {
            viewWidth = nextWidth;
            viewHeight = nextHeight;
        }
        imageWidth = nextWidth;
        imageHeight = nextHeight;
        Dimensions.Text = image == null ? "" : $"{imageWidth} \u00d7 {imageHeight}";
        ScaleLabel.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
        SavePixelsButton.IsEnabled = image != null;
        if (image == null)
        {
            RefreshPointer();
            return;
        }
        // Keep the user's zoom and pan while the same-size frame is refreshed, redrawn,
        // or re-previewed. Reset to Fit only when a new image geometry arrives.
        if (resetView) FitImage();
        else
        {
            UpdateScaleLabel();
            RefreshPointer();
        }
    }

    internal double Scale => transform.Matrix.M11;
    internal event Action? ScaleChanged;
    internal event Action? GraphicsCaptureStarting;
    internal event Action? GraphicsCaptureCompleted;

    private void SavePixelsClick(object sender,RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "PNG image|*.png|TIFF image|*.tif;*.tiff",AddExtension = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { SavePixels(dialog.FileName,sender == SaveGraphicsButton); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this),ex.Message,"Save image"); }
    }

    internal void SavePixels(string path,bool includeGraphics = false)
    {
        var image = sampleImage ?? throw new InvalidOperationException("Select an image to save.");
        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".png" or ".tif" or ".tiff")) throw new InvalidDataException("Choose PNG or TIFF.");
        if (includeGraphics) image = RenderGraphics();
        using var pixels = ToPixelMat(image);
        using var full = includeGraphics || sampleBounds.IsEmpty ? null : new OpenCvSharp.Mat(imageHeight,imageWidth,pixels.Type(),OpenCvSharp.Scalar.Black);
        if (full != null)
        {
            using var roi = new OpenCvSharp.Mat(full,new OpenCvSharp.Rect(sampleBounds.X,sampleBounds.Y,pixels.Width,pixels.Height));
            pixels.CopyTo(roi);
        }
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!,$".{Guid.NewGuid():N}{extension}");
        try
        {
            if (!OpenCvSharp.Cv2.ImWrite(temp,full ?? pixels)) throw new IOException("Could not save the image.");
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }

    internal static OpenCvSharp.Mat ToPixelMat(BitmapSource image)
    {
        var pixels = image.ToMat();
        if (image.Format != PixelFormats.Rgb48) return pixels;
        try { return pixels.CvtColor(OpenCvSharp.ColorConversionCodes.RGB2BGR); }
        finally { pixels.Dispose(); }
    }

    private BitmapSource RenderGraphics()
    {
        var surface = ImageSurface ?? throw new InvalidOperationException("Select an image to save.");
        surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap(imageWidth,imageHeight,96,96,PixelFormats.Pbgra32);
        var view = surface.RenderTransform;
        GraphicsCaptureStarting?.Invoke();
        try
        {
            surface.RenderTransform = Transform.Identity;
            surface.UpdateLayout();
            bitmap.Render(surface);
        }
        finally
        {
            surface.RenderTransform = view;
            GraphicsCaptureCompleted?.Invoke();
        }
        return new FormatConvertedBitmap(bitmap,PixelFormats.Bgr24,null,0);
    }

    private void RefreshPointer()
    {
        if (Viewport.IsMouseOver && ImageSurface is {} surface) ShowPixel(Mouse.GetPosition(surface));
        else PositionLabel.Text = "";
    }

    internal void ShowPixel(Point p)
    {
        var image = sampleImage;
        if (image == null || !(p.X >= 0 && p.Y >= 0 && p.X < imageWidth && p.Y < imageHeight))
        {
            PositionLabel.Text = "";
            return;
        }
        int x = (int)p.X, y = (int)p.Y;
        int localX = x - sampleBounds.X, localY = y - sampleBounds.Y;
        string value = "Gray 0";
        if (localX >= 0 && localY >= 0 && localX < image.PixelWidth && localY < image.PixelHeight)
        {
            int size = (image.Format.BitsPerPixel + 7) / 8;
            if (size <= pixel.Length)
                image.CopyPixels(new Int32Rect(localX,localY,1,1),pixel,size,0);
            var format = image.Format;
            if (format == PixelFormats.Gray16) value = $"Gray {BitConverter.ToUInt16(pixel)}";
            else if (format == PixelFormats.Gray8) value = $"Gray {pixel[0]}";
            else if (format == PixelFormats.Bgr24 || format == PixelFormats.Bgra32 || format == PixelFormats.Bgr32)
                value = $"R {pixel[2]}   G {pixel[1]}   B {pixel[0]}";
            else if (format == PixelFormats.Rgb48 || format == PixelFormats.Rgba64)
                value = $"R {BitConverter.ToUInt16(pixel,0)}   G {BitConverter.ToUInt16(pixel,2)}   B {BitConverter.ToUInt16(pixel,4)}";
            else value = "";
        }
        PositionLabel.Text = $"X {x}   Y {y}   {value}".TrimEnd();
        if (fixture is {} pose)
        {
            var part = pose.ToPart(new(x,y));
            PositionLabel.Text += $"   Fixture ({part.X:0.###}, {part.Y:0.###}) px";
        }
        if (calibration != null)
        {
            try
            {
                var world = calibration.Map(x,y);
                PositionLabel.Text += $"   Calibrated ({world.X:0.###}, {world.Y:0.###}) mm";
            }
            catch (System.IO.InvalidDataException) { PositionLabel.Text += "   Outside calibration domain"; }
        }
    }

    public ImageViewport() => InitializeComponent();

    public FrameworkElement? ImageSurface
    {
        get => Viewport.Children.Count == 0 ? null : (FrameworkElement)Viewport.Children[0];
        set
        {
            if (ImageSurface is {} previous) previous.SizeChanged -= ImageResized;
            Viewport.Children.Clear();
            if (value == null) return;
            value.RenderTransform = transform;
            value.SizeChanged += ImageResized;
            Viewport.Children.Add(value);
            FitImage();
        }
    }

    private void ImageResized(object sender, SizeChangedEventArgs e) => FitImage();
    private void ViewportResized(object sender, SizeChangedEventArgs e)
    {
        if (fit) FitImage();
    }

    private Point Center => new(Viewport.ActualWidth / 2,Viewport.ActualHeight / 2);
    private void FitImage()
    {
        fit = true;
        if (ImageSurface is not { ActualWidth: > 0, ActualHeight: > 0 } image ||
            Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
        var scale = Math.Min(Viewport.ActualWidth / image.ActualWidth,Viewport.ActualHeight / image.ActualHeight);
        Apply(scale,Center.X - image.ActualWidth * scale / 2,Center.Y - image.ActualHeight * scale / 2);
    }

    private void Apply(double scale, double x, double y)
    {
        double previousScale = transform.Matrix.M11;
        transform.Matrix = new Matrix(scale,0,0,scale,x,y);
        UpdateScaleLabel();
        RefreshPointer();
        if (Math.Abs(previousScale - scale) > 1e-12) ScaleChanged?.Invoke();
    }

    private void UpdateScaleLabel() => ScaleLabel.Text = $"{transform.Matrix.M11 * VisualTreeHelper.GetDpi(this).DpiScaleX:P0}";

    internal void ZoomAt(Point anchor, double scale)
    {
        if (ImageSurface == null) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        scale = Math.Clamp(scale,0.001 / dpi,128 / dpi);
        var old = transform.Matrix;
        var ratio = scale / old.M11;
        fit = false;
        Apply(scale,anchor.X - (anchor.X - old.OffsetX) * ratio,anchor.Y - (anchor.Y - old.OffsetY) * ratio);
    }

    private void FitClick(object sender, RoutedEventArgs e) => FitImage();
    private void ActualClick(object sender, RoutedEventArgs e) => ZoomAt(Center,1 / VisualTreeHelper.GetDpi(this).DpiScaleX);
    private void ZoomIn(object sender, RoutedEventArgs e) => ZoomAt(Center,transform.Matrix.M11 * 1.25);
    private void ZoomOut(object sender, RoutedEventArgs e) => ZoomAt(Center,transform.Matrix.M11 / 1.25);
    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(Viewport),transform.Matrix.M11 * Math.Pow(1.25,e.Delta / 120d));
        e.Handled = true;
    }

    private void StartPan(object sender, MouseButtonEventArgs e)
    {
        Viewport.Focus();
        bool spacePan = e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space);
        if ((e.ChangedButton != MouseButton.Middle && !spacePan) || Mouse.Captured != null || !Viewport.CaptureMouse()) return;
        drag = e.GetPosition(Viewport);
        panButton = e.ChangedButton;
        Viewport.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void MovePointer(object sender, MouseEventArgs e)
    {
        if (drag is Point start)
        {
            var current = e.GetPosition(Viewport);
            var offset = current - start;
            var matrix = transform.Matrix;
            fit = false;
            Apply(matrix.M11,matrix.OffsetX + offset.X,matrix.OffsetY + offset.Y);
            drag = current;
            e.Handled = true;
        }
        else if (Viewport.IsMouseOver)
        {
            if (Keyboard.IsKeyDown(Key.Space)) Viewport.Cursor = Cursors.Hand;
            else if (Viewport.Cursor == Cursors.Hand) Viewport.Cursor = null;
        }
        if (ImageSurface is not {} surface) return;
        ShowPixel(e.GetPosition(surface));
    }

    private void EndPan(object sender, MouseButtonEventArgs e)
    {
        if (drag == null || e.ChangedButton != panButton) return;
        panButton = null;
        Viewport.ReleaseMouseCapture();
        e.Handled = true;
    }
    private void CaptureLost(object sender, MouseEventArgs e)
    {
        drag = null;
        panButton = null;
        Viewport.Cursor = Keyboard.IsKeyDown(Key.Space) ? Cursors.Hand : null;
    }
    private void PointerLeft(object sender, MouseEventArgs e)
    {
        PositionLabel.Text = "";
        if (drag == null && Viewport.Cursor == Cursors.Hand) Viewport.Cursor = null;
    }

    private void ViewportKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None) { FitImage(); e.Handled = true; return; }
        if (e.Key is Key.D0 or Key.NumPad0 && Keyboard.Modifiers == ModifierKeys.Control) { FitImage(); e.Handled = true; return; }
        if (e.Key is Key.D1 or Key.NumPad1 && Keyboard.Modifiers == ModifierKeys.Control) { ActualClick(sender,e); e.Handled = true; return; }
        if (e.Key is Key.OemPlus or Key.Add) { ZoomIn(sender,e); e.Handled = true; return; }
        if (e.Key is Key.OemMinus or Key.Subtract) { ZoomOut(sender,e); e.Handled = true; return; }
        if (e.Key == Key.Space)
        {
            if (drag == null) Viewport.Cursor = Cursors.Hand;
            e.Handled = true;
        }
    }

    private void ViewportKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        if (drag == null) Viewport.Cursor = null;
        e.Handled = true;
    }
}
