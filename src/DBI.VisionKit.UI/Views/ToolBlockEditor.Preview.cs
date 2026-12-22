using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    // Keep the requested view across a run, but never show a previous frame's result.
    private RadioButton? requestedMode;
    private bool graphicsEnabled = true;
    private BitmapSource? grayInput, grayPreview;

    private void PreviewModeClick(object sender, RoutedEventArgs e)
    {
        CancelRegion();
        requestedMode = (RadioButton)sender;
        graphicsEnabled = requestedMode != BinaryMode && requestedMode != MaskMode;
        if (!ReferenceEquals(ImageRecords.SelectedItem,SelectedStep)) ImageRecords.SelectedItem = SelectedStep;
        else DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }

    private void ShowGraphicsClick(object sender, RoutedEventArgs e)
    {
        graphicsEnabled = ShowGraphics.IsChecked == true;
        GraphicsLayer.Visibility = graphicsEnabled ? Visibility.Visible : Visibility.Collapsed;
        RefreshBoxGuide();
        UpdateInspectionReport();
    }

    private void ResetPreviewMode()
    {
        requestedMode = null;
        graphicsEnabled = true;
        ShowGraphics.IsChecked = true;
        GraphicsLayer.Visibility = Visibility.Visible;
    }

    private void ClearPreviewPixels()
    {
        referenceBox = null;
        measuredColor = null;
        Preview.Source = null;
        grayInput = grayPreview = null;
        RecordImageLayer.Tag = RecordImageLayer.Source = null;
        MaskOverlay.Tag = MaskOverlay.Source = null;
        RecordBackground.Visibility = Visibility.Collapsed;
        RefreshBoxGuide();
    }

    private ImageRecord? ResolvePreview(ImageRecord? record, RecipeNode? node)
    {
        var selected = Steps.SelectedItem as RecipeNode;
        var blob = selected?.TypeId == "dbi.blob";
        var hasMasks = selected != null && blobImages.ContainsKey(selected.Id);
        BinaryMode.Visibility = MaskMode.Visibility = OverlayMode.Visibility = blob ? Visibility.Visible : Visibility.Collapsed;
        BinaryMode.IsEnabled = MaskMode.IsEnabled = OverlayMode.IsEnabled = hasMasks;
        var hasOutput = selected != null && fixtureImages.ContainsKey(selected.Id);
        OutputMode.IsEnabled = hasOutput;
        OutputMode.Visibility = hasOutput || selected?.TypeId == "dbi.fixture" ||
            selected?.TypeId.StartsWith("dbi.image.",StringComparison.Ordinal) == true ? Visibility.Visible : Visibility.Collapsed;

        // The editor itself is disabled during playback. Check the actual data, not inherited IsEnabled.
        bool available = requestedMode == GrayMode || requestedMode == InputMode ||
            (requestedMode == OutputMode ? hasOutput : blob && hasMasks && requestedMode != null);
        var mode = record != SelectedStep ? null : available ? requestedMode : InputMode;
        foreach (var button in PreviewModes.Children.OfType<RadioButton>()) button.IsChecked = button == mode;
        ShowGraphics.IsChecked = graphicsEnabled || mode != requestedMode && requestedMode != null;
        GraphicsLayer.Visibility = ShowGraphics.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var overlay = mode == OverlayMode && node != null ? blobImages[node.Id].Filtered : null;
        if (!ReferenceEquals(MaskOverlay.Tag,overlay))
        {
            MaskOverlay.Tag = overlay;
            MaskOverlay.Source = null;
            if (overlay != null)
            {
                var bounds = overlay.Bounds;
                Canvas.SetLeft(MaskOverlay,bounds.X);
                Canvas.SetTop(MaskOverlay,bounds.Y);
                MaskOverlay.Width = bounds.Width;
                MaskOverlay.Height = bounds.Height;
                var pixels = new uint[overlay.Pixels.Length];
                for (int i = 0; i < pixels.Length; i++)
                    if (overlay.Pixels[i] != 0) pixels[i] = 0x9900E6A4;
                MaskOverlay.Source = BitmapSource.Create(bounds.Width,bounds.Height,96,96,
                    PixelFormats.Bgra32,null,pixels,bounds.Width * 4);
            }
        }
        if (mode != GrayMode) grayInput = grayPreview = null;
        if (node == null) return record;
        if (mode == OutputMode) return new($"LastRun.{node.Id}.OutputImage",node);
        if (mode == BinaryMode || mode == MaskMode)
        {
            var masks = blobImages[node.Id];
            return new($"LastRun.{node.Id}.BlobImage",node,mode == BinaryMode ? masks.Unfiltered : masks.Filtered);
        }
        return record;
    }

    private BitmapSource? Grayscale(BitmapSource? input)
    {
        if (input == null || input.Format == PixelFormats.Gray8 || input.Format == PixelFormats.Gray16) return input;
        if (!ReferenceEquals(grayInput,input))
        {
            using var color = ImageViewport.ToPixelMat(input);
            using var gray = color.CvtColor(ColorConversionCodes.BGR2GRAY);
            grayPreview = gray.ToBitmapSource();
            grayInput = input;
        }
        return grayPreview;
    }
}
