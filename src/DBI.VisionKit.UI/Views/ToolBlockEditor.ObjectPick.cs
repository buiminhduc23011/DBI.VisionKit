using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private bool pickingObject;
    private string? beforeObjectPick;

    private void StartObjectPick(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode { TypeId: "dbi.blob" } || !FocusedInspection || objectSample != null) return;
        StartRegion(sender,e);
        if (!drawingRegion) return;
        pickingObject = true;
        // Keep the blue inspection boundary visible until a point is picked.
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
        RunGraphics.Visibility = Visibility.Collapsed;
        Status.Text = "Click one object. Press Esc to cancel.";
    }

    private async Task SuggestBlobSettings(Point pick,CancellationToken token)
    {
        if (Steps.SelectedItem is not RecipeNode { TypeId: "dbi.blob" } || Preview.Source is not BitmapSource image)
            throw new InvalidOperationException("Open an image and select Count objects first.");
        var previous = Settings.Text;
        var data = ReadObject(previous);
        var settings = data.Deserialize<VisionParameters>() ?? throw new InvalidDataException("Check the object settings.");
        if (data["AreaRule"] != null || data["Teaching"] != null || settings.UseAdaptiveThreshold ||
            settings.UseSoftBlobThreshold || settings.UseDynamicBlobThreshold || settings.UseRelativeBlobThreshold ||
            settings.BlobUnitWeightLevel != 0 || settings.BlobMorphologySteps.Length != 0)
            throw new InvalidDataException("Picking needs a fixed threshold with no tuning or morphology. Start a new Count objects check to keep this setup.");
        var point = new OpenCvSharp.Point((int)Math.Floor(pick.X),(int)Math.Floor(pick.Y));
        Status.Text = "Finding similar objects…";
        using var pixels = ImageViewport.ToPixelMat(image);
        var suggestion = await Task.Run(() => BlobObjectPicker.Find(pixels,settings,point,token),token);
        token.ThrowIfCancellationRequested();
        if (Preview.Source != image || Settings.Text != previous)
            throw new InvalidOperationException("The image or settings changed. Pick the object again.");
        data["ThresholdValue"] = suggestion.Threshold;
        data["ThresholdType"] = (int)suggestion.Polarity;
        data["MinArea"] = suggestion.Minimum;
        data["MaxArea"] = suggestion.Maximum;
        newCounter = null;
        Settings.Text = data.ToJsonString(indented);
        if (previous != Settings.Text) beforeObjectPick = previous;
    }

    private async void UndoPick(object sender,RoutedEventArgs e)
    {
        if (beforeObjectPick is not {} previous) return;
        Settings.Text = previous;
        await StartPlayback(Playback.Once,useCurrentFrame:true);
    }
}
