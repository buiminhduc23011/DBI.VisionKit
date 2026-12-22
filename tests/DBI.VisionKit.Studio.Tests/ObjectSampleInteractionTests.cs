using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.UI.Views;
using OpenCvSharp;
using Xunit;
using Window = System.Windows.Window;
using WpfRect = System.Windows.Rect;

namespace DBI.VisionKit.Studio.Tests;

public partial class StudioAcceptance
{
    private static string SampleObjectsImage()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.png");
        using var parts = new Mat(180, 340, MatType.CV_8UC3, Scalar.White);
        Cv2.Circle(parts, new(45, 75), 22, Scalar.Red, -1);
        Cv2.Circle(parts, new(138, 75), 22, Scalar.Blue, -1);
        Cv2.Circle(parts, new(180, 75), 22, Scalar.Red, -1);
        Cv2.Circle(parts, new(285, 75), 22, Scalar.Blue, -1);
        Cv2.ImWrite(path, parts);
        return path;
    }

    [Fact]
    public Task GuidedFirstDragTeachesOneObjectAndPersistsTheSampleAcrossRuns() => OnDesktop(async () =>
    {
        var file = SampleObjectsImage();
        var workspace = Path.ChangeExtension(file, "workspace.json");
        var editor = Guided("dbi.blob");
        var host = new Window { Content = editor, Width = 960, Height = 580, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            editor.LoadImages([file]);
            host.Show();
            host.UpdateLayout();
            Assert.True(editor.WaitingForObject);
            Assert.Equal(Visibility.Visible, editor.TeachFirst.Visibility);
            Assert.Equal(Visibility.Collapsed, editor.InspectionActions.Visibility);
            Assert.Equal(Visibility.Collapsed, editor.SettingsPanel.Visibility);
            Assert.True(editor.BeginRegionAt(new(16, 46)));
            Assert.Equal("Teach one object", editor.InspectionState.Text);
            editor.EndRegionAt(new(74, 104));
            await ExpectUi(() => !editor.IsPlaying);
            Assert.False(editor.WaitingForObject);
            Assert.Equal(Visibility.Visible, editor.SamplePanel.Visibility);
            Assert.NotNull(editor.SamplePreview.Source);
            Assert.Null(editor.EditableRoi);
            Assert.Equal("4 objects", editor.InspectionValue.Text);
            Assert.Equal(4, Assert.IsType<GeometryGroup>(editor.BlobBoxes.Data).Children.Count);
            Assert.Equal(Visibility.Collapsed, editor.PickObject.Visibility);
            Assert.Equal(Visibility.Collapsed, editor.AutoTuneButton.Visibility);
            Assert.Throws<InvalidDataException>(() => editor.CreateTuner());
            editor.SampleSameColor.IsChecked = true;
            ClickControl(editor.SampleSameColor);
            await ExpectUi(() => !editor.IsPlaying);
            Assert.Equal("2 objects", editor.InspectionValue.Text);
            Assert.Equal(2, Assert.IsType<GeometryGroup>(editor.BlobBoxes.Data).Children.Count);
            editor.ApplyInspectionRule(InspectionRule.For("dbi.blob")!.Parse("2", "2", "", false));
            var sources = editor.SourceSet.Items.Cast<ImageSet>().ToArray();
            await StudioWorkspace.Capture(workspace, sources, [editor], 1).Write(workspace);
            var saved = await StudioWorkspace.Read(workspace);
            var restored = new ToolBlockEditor(new ObservableCollection<ImageSet>(saved.ResolveSources(workspace)));
            restored.RestoreSession(saved.Blocks.Single());
            restored.FocusInspection();
            Assert.True(restored.SampleSameColor.IsChecked);
            Assert.NotNull(restored.SamplePreview.Source);
            await StudioWorkspace.RunOnce([restored], _ => { }, CancellationToken.None);
            Assert.Equal("OK", restored.InspectionState.Text);
            Assert.Equal("2 objects", restored.InspectionValue.Text);
            Assert.Equal(2, Assert.IsType<GeometryGroup>(restored.BlobBoxes.Data).Children.Count);
            restored.SampleAllColors.IsChecked = true;
            ClickControl(restored.SampleAllColors);
            await ExpectUi(() => !restored.IsPlaying);
            Assert.Equal("NG", restored.InspectionState.Text);
            Assert.Equal("4 objects", restored.InspectionValue.Text);
        }
        finally
        {
            host.Close();
            File.Delete(workspace);
            File.Delete(file);
        }
    });

    [Fact]
    public Task GuidedSampleAndAreaAreIndependentAndFailedTeachingKeepsTheLastSample() => OnDesktop(async () =>
    {
        var file = SampleObjectsImage();
        var editor = Guided("dbi.blob");
        var host = new Window { Content = editor, Width = 1050, Height = 660, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            editor.LoadImages([file]);
            host.Show();
            host.UpdateLayout();
            ClickControl(editor.DrawRegion);
            Assert.True(editor.BeginRegionAt(new(12, 20)));
            editor.EndRegionAt(new(240, 140));
            var area = new WpfRect(12, 20, 228, 120);
            Assert.Equal(area, editor.EditableRoi);
            Assert.True(editor.WaitingForObject);
            Assert.Null(editor.SamplePreview.Source);
            ClickControl(editor.TeachObject);
            Assert.True(editor.EditingRegion);
            Assert.False(editor.RunInspection.IsEnabled);
            Assert.True(editor.BeginRegionAt(new(72, 104)));
            editor.EndRegionAt(new(18, 46));
            await ExpectUi(() => !editor.IsPlaying);
            Assert.Equal(area, editor.EditableRoi);
            Assert.Equal("3 objects", editor.InspectionValue.Text);
            string setup = editor.Settings.Text;
            ClickControl(editor.TeachObject);
            ClickControl(editor.CancelBox);
            Assert.Equal(setup, editor.Settings.Text);
            Assert.Equal(Visibility.Visible, editor.RunGraphics.Visibility);
            Assert.Equal(3, Assert.IsType<GeometryGroup>(editor.BlobBoxes.Data).Children.Count);
            ClickControl(editor.TeachObject);
            Assert.True(editor.BeginRegionAt(new(12, 116)));
            editor.EndRegionAt(new(55, 156));
            await ExpectUi(() => !editor.IsPlaying);
            Assert.Equal("Check setup", editor.InspectionState.Text);
            Assert.Equal(setup, editor.Settings.Text);
            Assert.False(editor.EditingRegion);
            ClickControl(editor.RunInspection);
            await ExpectUi(() => !editor.IsPlaying);
            Assert.Equal("3 objects", editor.InspectionValue.Text);
            ClickControl(editor.ClearBox);
            Assert.Null(editor.EditableRoi);
            Assert.NotNull(editor.SamplePreview.Source);
            await editor.RunBlock();
            Assert.Equal("4 objects", editor.InspectionValue.Text);
            ClickControl(editor.ClearObjectSample);
            Assert.Equal(Visibility.Collapsed, editor.SamplePanel.Visibility);
            Assert.Equal(Visibility.Visible, editor.PickObject.Visibility);
            Assert.Null(editor.BlobBoxes.Data);
            using var json = JsonDocument.Parse(editor.Settings.Text);
            Assert.False(json.RootElement.TryGetProperty("ObjectSample", out _));
            Assert.Equal(127, json.RootElement.GetProperty("ThresholdValue").GetInt32());
        }
        finally { host.Close(); File.Delete(file); }
    });

    [Fact]
    public Task GuidedManualCountingIsAvailableWithoutAnObjectSample() => OnDesktop(async () =>
    {
        var editor = Guided("dbi.blob");
        editor.LoadImages(InspectionExamples.Files("dbi.blob"));
        ClickControl(editor.UseManualCount);
        Assert.False(editor.WaitingForObject);
        Assert.Equal(Visibility.Visible, editor.SettingsPanel.Visibility);
        Assert.Equal(Visibility.Visible, editor.InspectionActions.Visibility);
        ClickControl(editor.PickObject);
        Assert.True(editor.BeginRegionAt(new(229, 185)));
        await ExpectUi(() => !editor.IsPlaying);
        Assert.Equal("8 objects", editor.InspectionValue.Text);
        Assert.Null(editor.SamplePreview.Source);
    });
}
