using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using Rect = OpenCvSharp.Rect;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private bool teachingObject;
    private ObjectSample? objectSample;
    private RecipeNode? newCounter;

    internal bool WaitingForObject => FocusedInspection && newCounter != null && ReferenceEquals(Steps.SelectedItem, newCounter) &&
        objectSample == null && Preview.Source != null && beforeObjectPick == null;

    private void ManualCountClick(object sender, RoutedEventArgs e)
    {
        newCounter = null;
        RefreshBoxGuide();
        UpdateInspectionReport();
        SetupScroll.ScrollToTop();
    }

    private void BuildObjectSampleFields(JsonObject data)
    {
        bool taught = data.ContainsKey("ObjectSample");
        AutoTuneButton.Visibility = taught ? Visibility.Collapsed : Visibility.Visible;
        SettingsHeading.Text = taught ? "SAMPLE MATCHING" : FocusedInspection ? "MANUAL THRESHOLD" : "PARAMETERS";
        if (!taught) return;
        try
        {
            var sample = data["ObjectSample"]?.Deserialize<ObjectSample>() ?? throw new InvalidDataException();
            sample.Validate();
            objectSample = sample;
            SamplePreview.Source = BitmapSource.Create(sample.PreviewWidth, sample.PreviewHeight, 96, 96,
                PixelFormats.Bgr24, null, sample.PreviewBgr, sample.PreviewWidth * 3);
            SampleDetails.Text = $"{sample.Area:N0} px²";
            SampleAllColors.IsChecked = !sample.MatchColor;
            SampleSameColor.IsChecked = sample.MatchColor;
            StrictSample.IsChecked = sample.Strict;
            StrictSample.Visibility = Visibility.Visible;
            SamplePanel.Visibility = FocusedInspection ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            Fields.Children.Add(new System.Windows.Controls.TextBlock
                { Text = "Invalid object sample. Teach one object again.", TextWrapping = TextWrapping.Wrap });
        }
    }

    private void StartObjectTeach(object sender, RoutedEventArgs e)
    {
        if (!FocusedInspection || Steps.SelectedItem is not RecipeNode { TypeId: "dbi.blob" }) return;
        StartRegion(sender, e);
        if (!drawingRegion) return;
        ArmObjectTeach();
    }

    private void ArmObjectTeach()
    {
        teachingObject = true;
        SetupScroll.ScrollToTop();
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
        RunGraphics.Visibility = Visibility.Collapsed;
        Status.Text = "Drag around one whole object on a plain background. Press Esc to cancel.";
    }

    private async Task TeachObjectSample(Rect box, CancellationToken token)
    {
        if (Steps.SelectedItem is not RecipeNode { TypeId: "dbi.blob" } node)
            throw new InvalidOperationException("Select Count objects first.");
        var previous = Settings.Text;
        var data = ReadObject(previous);
        if (data.ContainsKey("AreaRule") || data.ContainsKey("Teaching"))
            throw new InvalidDataException("This step uses Auto Tune. Create a new Count objects step to keep that setup.");
        var image = TeachingInputImage(node);
        Status.Text = "Learning the sample and finding matches…";
        using var pixels = ImageViewport.ToPixelMat(image);
        var sample = await Task.Run(() =>
        {
            using var frame = Frame.CopyOf(pixels, "teach");
            return ObjectSample.Teach(frame, box, token);
        }, token);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(Steps.SelectedItem, node) || image != TeachingInputImage(node) || Settings.Text != previous)
            throw new InvalidOperationException("The image or setup changed. Teach the object again.");
        data["ObjectSample"] = JsonSerializer.SerializeToNode(sample with
        {
            MatchColor = objectSample?.MatchColor ?? false, Strict = objectSample?.Strict ?? false
        });
        newCounter = null;
        Settings.Text = data.ToJsonString(indented);
        SetupScroll.ScrollToTop();
    }

    private async void SampleOptionClick(object sender, RoutedEventArgs e)
    {
        if (objectSample == null || !EditorDock.IsEnabled) return;
        var next = objectSample with { MatchColor = SampleSameColor.IsChecked == true, Strict = StrictSample.IsChecked == true };
        if (next == objectSample) return;
        var data = ReadObject(Settings.Text);
        data["ObjectSample"] = JsonSerializer.SerializeToNode(next);
        Settings.Text = data.ToJsonString(indented);
        if (Preview.Source == null) return;
        RestoreBoxes();
        await StartPlayback(Playback.Once, useCurrentFrame:true);
    }

    private void ClearSampleClick(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (FocusedInspection) RestoreBoxes();
        var data = ReadObject(Settings.Text);
        data.Remove("ObjectSample");
        Settings.Text = data.ToJsonString(indented);
        Status.Text = "Sample removed. Manual threshold settings restored.";
    });
}
