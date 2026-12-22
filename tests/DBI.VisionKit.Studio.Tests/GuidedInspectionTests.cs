using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.UI.Views;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using Xunit;
using Rect = OpenCvSharp.Rect;
using Window = System.Windows.Window;
using WpfRect = System.Windows.Rect;

namespace DBI.VisionKit.Studio.Tests;

public partial class StudioAcceptance
{
    private static readonly string ExampleFolder = Path.Combine(AppContext.BaseDirectory,"Samples","Flange");

    private static ToolBlockEditor Guided(string type)
    {
        var editor = new ToolBlockEditor();
        editor.ConfigureInspection(ToolBlockEditor.InspectionTasks.Single(t => t.TypeId == type));
        editor.FocusInspection();
        return editor;
    }

    private static async Task<ToolBlockEditor> HoleExample()
    {
        var editor = new ToolBlockEditor();
        await editor.LoadBlock(Path.Combine(ExampleFolder,"holes.vision.json"));
        editor.LoadImages(new[] { "nominal","shifted","oversize" }.Select(name =>
            Path.Combine(ExampleFolder,"images",name + ".png")).ToArray());
        editor.Steps.SelectedIndex = 1;
        editor.FocusInspection();
        return editor;
    }

    private static void ClickControl(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public Task VideoPublishesMatchingBoxesWithoutBlankFramesAndKeepsThemOnStop() => OnDesktop(async () =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.avi");
        try
        {
            var vm = new DBI.VisionKit.UI.ViewModels.MainViewModel(
                [new DBI.VisionKit.Tools.Blob.BlobTool()], new DBI.VisionKit.Core.VisionParameters())
                { IsRealTimeEnabled = false };
            using (var frame = new Mat(200, 400, MatType.CV_8UC3))
            using (var writer = new VideoWriter(path, FourCC.MJPG, 10, frame.Size()))
            {
                for (int x = 20; x <= 260; x += 80)
                {
                    frame.SetTo(Scalar.Black);
                    Cv2.Rectangle(frame, new Rect(x, 60, 60, 60), Scalar.White, -1);
                    writer.Write(frame);
                }
            }

            await vm.ImportVideoAsync(path);
            var published = new List<(BitmapSource? source, BitmapSource? output, WpfRect? bounds)>();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.ProcessedImage))
                    published.Add((vm.OriginalImage, vm.ProcessedImage, vm.OverlayShapes.FirstOrDefault()?.Bounds));
                if (e.PropertyName == nameof(vm.VideoProgress) && vm.VideoProgress.StartsWith("Frame 3/4"))
                    vm.RunVideoCommand.Cancel();
            };
            await vm.RunVideoCommand.ExecuteAsync(null);
            Assert.StartsWith("Stopped", vm.StatusText);
            Assert.Equal(3, published.Count);
            for (int i = 0; i < published.Count; i++)
            {
                var (source, output, bounds) = published[i];
                Assert.NotNull(source);
                Assert.NotNull(output);
                Assert.NotNull(bounds);
                int x = 20 + 80 * i;
                Assert.InRange(bounds.Value.Left, x - 1, x + 1);
                var pixel = new byte[4];
                source.CopyPixels(new Int32Rect(x + 30, 90, 1, 1), pixel, pixel.Length, 0);
                Assert.True(pixel[0] > 230);
            }
            Assert.Same(published[^1].output, vm.ProcessedImage);
            AssertGreenOverlay(vm);
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public Task GuidedCaliperJobSwitchesFromTemplateToScanAndExplainsTestMode() => OnDesktop(async () =>
    {
        var job = new InspectionWindow();
        try
        {
            Assert.False(job.RunButton.IsEnabled);
            job.LoadImage(ImagePath("reference"),true);
            Assert.Contains("distinctive",job.DrawGuide.Text);
            Assert.True(job.PickTemplate.IsChecked);
            Assert.False(job.PickScan.IsEnabled);
            job.Teach(new Rect(12,14,16,16),true);
            Assert.True(job.PickScan.IsChecked);
            Assert.Contains("both edges",job.DrawGuide.Text);
            job.Teach(new Rect(36,28,46,10),false);
            Assert.True(job.RunButton.IsEnabled);
            Assert.Contains("Run once",job.DrawGuide.Text);
            job.LoadImage(ImagePath("reference"),false);
            Assert.False(job.PickScan.IsEnabled);
            Assert.Contains("Test image",job.DrawGuide.Text);
            await job.RunInspection();
            Assert.Equal(Visibility.Visible,job.Measurement.Visibility);
            Assert.Equal(Visibility.Visible,job.EdgePair.Visibility);
            Assert.Contains("yellow",job.DrawGuide.Text);
            Assert.Contains("20 px",job.MeasurementResult.Text);
            Assert.Equal(Visibility.Visible,job.MeasurementResult.Visibility);
            job.LoadImage(ImagePath("wide"),false);
            Assert.Equal(Visibility.Collapsed,job.MeasurementResult.Visibility);
            Assert.Equal(Visibility.Collapsed,job.EdgePair.Visibility);
        }
        finally { job.Close(); }
    });

    [Fact]
    public Task GuidedHomeUsesTheSameRecipeAndMarksAllEightHoles() => OnDesktop(async () =>
    {
        foreach (string image in InspectionExamples.Files("dbi.blob"))
        {
            var preview = await MainWindow.CountSampleHoles(ExampleFolder,image);
            Assert.Equal("OK",preview.Result.ToString());
            Assert.Contains("8 holes found",preview.Caption);
            Assert.True(preview.Image.IsFrozen);
            using var pixels = preview.Image.ToMat();
            using var green = new Mat();
            Cv2.InRange(pixels,new Scalar(140,250,65),new Scalar(155,255,80),green);
            Cv2.FindContours(green,out OpenCvSharp.Point[][] boxes,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple);
            Assert.Equal(8,boxes.Length);
        }
    });

    [Fact]
    public Task GuidedExampleMarksTheHandleOnlyWhenEditableAndRerunsOnRelease() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        await InspectionExamples.Prepare(editor,ToolBlockEditor.InspectionTasks.Single(t => t.TypeId == "dbi.blob"),0);
        editor.FocusInspection();
        var host = new Window { Content = editor, Width = 860, Height = 580, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            await editor.RunBlock();
            ExpectHoles(editor,8,"OK");
            Assert.Equal(Visibility.Visible,editor.ResizeHint.Visibility);
            Assert.Contains("circled",editor.BoxHint.Text);
            editor.EditorDock.IsEnabled = false;
            Assert.Equal(Visibility.Collapsed,editor.ResizeHint.Visibility);
            Assert.Equal(Visibility.Collapsed,editor.RoiEditHandles.Visibility);
            Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
            Assert.False(editor.BeginRegionAt(new(560,243)));
            editor.EditorDock.IsEnabled = true;
            Assert.Equal(Visibility.Visible,editor.ResizeHint.Visibility);
            Assert.True(editor.BeginRegionAt(new(560,243)));
            Assert.Equal(Visibility.Collapsed,editor.ResizeHint.Visibility);
            editor.EndRegionAt(new(360,243));
            await ExpectUi(() => editor.InspectionState.Text == "NG");
            ExpectHoles(editor,4,"NG");
            Assert.Equal(Visibility.Collapsed,editor.ResizeHint.Visibility);
            ClickControl(editor.MaskMode);
            Assert.Equal(Visibility.Collapsed,editor.GraphicsLayer.Visibility);
            ClickControl(editor.RunImages);
            await ExpectUi(() => !editor.IsPlaying);
            ExpectHoles(editor,4,"NG");
            Assert.Equal(Visibility.Visible,editor.RoiEditHandles.Visibility);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task GuidedHelpUsesTheTaskDiagramAndSwitchesLanguages() => OnDesktop(() =>
    {
        foreach (var task in ToolBlockEditor.InspectionTasks)
        {
            var guide = new QuickStartWindow(task);
            try
            {
                Assert.Equal(task.Title,guide.TitleText.Text);
                Assert.Contains("Chọn",guide.ThirdTitle.Text);
                Assert.Equal(task.TypeId == "dbi.appearance",guide.ChangeExample.Visibility == Visibility.Visible);
                Assert.Equal(task.TypeId == "dbi.caliper.center",guide.MeasureLine.Visibility == Visibility.Visible);
                Assert.Equal(task.TypeId == "dbi.blob",guide.HandleHint.Visibility == Visibility.Visible);
                guide.LanguagePicker.SelectedIndex = 1;
                Assert.Equal(task.Hint,guide.SecondBody.Text);
                Assert.Equal("Try this example",guide.Practice.Content);
            }
            finally { guide.Close(); }
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("dbi.blob", "OK", "OK")]
    [InlineData("dbi.caliper.center", "OK", "NG")]
    [InlineData("dbi.barcode", "OK", "NG")]
    [InlineData("dbi.ocr", "OK", "NG")]
    [InlineData("dbi.locate", "Result", "Result")]
    [InlineData("dbi.histogram", "OK", "NG")]
    [InlineData("dbi.image.colorrange", "OK", "NG")]
    [InlineData("dbi.appearance", "OK", "NG")]
    public Task GuidedExamplesDisplayRealResultsOnAllFrames(string type, string good, string last) => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        await InspectionExamples.Prepare(editor,ToolBlockEditor.InspectionTasks.Single(t => t.TypeId == type),0);
        editor.FocusInspection();
        Assert.True(editor.ElectricMode.IsChecked);
        Assert.True(editor.FocusedInspection);
        await StudioWorkspace.RunOnce([editor],_ => {},CancellationToken.None);
        Assert.Equal(good,editor.InspectionState.Text);
        switch (type)
        {
            case "dbi.blob": ExpectHoles(editor,8,"OK"); break;
            case "dbi.barcode":
                Assert.Equal("KIT-2048",editor.InspectionValue.Text);
                Assert.True(editor.EditableRoi!.Value.Contains(editor.DetectionBoxes.Data.Bounds));
                Assert.True(editor.DetectionBoxes.Data.Bounds.Contains(512,256));
                break;
            case "dbi.ocr":
                Assert.Equal("2048",editor.InspectionValue.Text);
                Assert.True(editor.EditableRoi!.Value.Contains(editor.DetectionBoxes.Data.Bounds));
                Assert.True(editor.DetectionBoxes.Data.Bounds.Contains(196,242));
                break;
            case "dbi.caliper.center": Assert.Equal("112 px",editor.InspectionValue.Text); break;
            case "dbi.appearance": Assert.Null(editor.ChangedCells.Data); break;
            case "dbi.image.colorrange":
                Assert.True(editor.DetectionBoxes.Data.Bounds.Contains(220,345));
                Assert.DoesNotContain("%%",editor.InspectionValue.Text);
                break;
            case "dbi.locate": Assert.Equal(Visibility.Visible,editor.SearchRegionOutline.Visibility); break;
        }
        ClickControl(editor.RunImages);
        await ExpectUi(() => !editor.IsPlaying);
        Assert.Equal(last,editor.InspectionState.Text);
        Assert.Equal(3,editor.SetResults.Items.Count);
        var rows = editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().ToArray();
        Assert.All(rows,row => Assert.Equal("Completed",row.Status));
        if (good == "OK") Assert.Equal("OK",rows[1].Outcome);
        switch (type)
        {
            case "dbi.ocr": Assert.Equal("2058",editor.InspectionValue.Text); break;
            case "dbi.barcode": Assert.Equal("KIT-2058",editor.InspectionValue.Text); break;
            case "dbi.appearance":
                Assert.NotNull(editor.ChangedCells.Data);
                Assert.True(editor.ChangedCells.Data.Bounds.IntersectsWith(new WpfRect(200,210,51,70)));
                Assert.True(editor.EditableRoi!.Value.Contains(editor.ChangedCells.Data.Bounds));
                Assert.Contains("Red",editor.InspectionAdvice.Text);
                break;
            case "dbi.image.colorrange": Assert.Null(editor.DetectionBoxes.Data); break;
        }
    });

    [Fact]
    public void GuidedAppearanceProjectsCellsThroughFixtureAndClipsOuterEdges()
    {
        const int side = AppearanceModel.Side;
        var map = new BlobImage(new Rect(0,0,side,side),Enumerable.Repeat((byte)255,side*side).ToArray());
        var roi = new Rect(5,10,127,64);
        var identity = ToolBlockEditor.ChangedAreas(map,roi,default);
        Assert.Equal(new WpfRect(5,10,127,64),identity.Bounds);
        var rotated = ToolBlockEditor.ChangedAreas(map,roi,new DBI.VisionKit.Core.Pose2D(150,10,90));
        Assert.Equal(77,rotated.Bounds.Left,4);
        Assert.Equal(15,rotated.Bounds.Top,4);
        Assert.Equal(64,rotated.Bounds.Width,4);
        Assert.Equal(127,rotated.Bounds.Height,4);
    }

    [Fact]
    public Task GuidedPickCountsOneExampleOnAUserImageAndCanBeUndone() => OnDesktop(async () =>
    {
        var editor = Guided("dbi.blob");
        editor.LoadImages(InspectionExamples.Files("dbi.blob"));
        Assert.Null(editor.EditableRoi);
        Assert.Equal("Add OK / NG rule",editor.RuleButton.Content);
        string original = editor.Settings.Text;
        ClickControl(editor.PickObject);
        Assert.True(editor.EditingRegion);
        Assert.False(editor.RunInspection.IsEnabled);
        Assert.True(editor.BeginRegionAt(new(229,185)));
        await ExpectUi(() => !editor.IsPlaying);
        Assert.Equal("8 objects",editor.InspectionValue.Text);
        Assert.Equal(8,Assert.IsType<GeometryGroup>(editor.BlobBoxes.Data).Children.Count);
        var threshold = editor.Fields.Children.OfType<TextBox>().Single(t => Equals(t.Tag,"ThresholdValue"));
        Assert.Equal(Visibility.Visible,threshold.Visibility);
        Assert.True(editor.Fields.Children.OfType<ComboBox>().Single(t => Equals(t.Tag,"BlobPolarity")).IsEnabled);
        Assert.Equal(Visibility.Visible,editor.UndoObjectPick.Visibility);
        ClickControl(editor.UndoObjectPick);
        await ExpectUi(() => !editor.IsPlaying);
        Assert.Equal(original,editor.Settings.Text);
        Assert.Equal("0 objects",editor.InspectionValue.Text);
        Assert.Equal(Visibility.Collapsed,editor.UndoObjectPick.Visibility);
        editor.TeachRegion(new(160,56,400,374));
        var region = editor.Settings.Text;
        ClickControl(editor.PickObject);
        Assert.True(editor.BeginRegionAt(new(0,0)));
        await ExpectUi(() => !editor.IsPlaying);
        Assert.Equal(region,editor.Settings.Text);
        Assert.Contains("inside the blue",editor.InspectionAdvice.Text);
        ClickControl(editor.PickObject);
        Assert.True(editor.BeginRegionAt(new(229,185)));
        await ExpectUi(() => !editor.IsPlaying);
        ExpectHoles(editor,8,"Result");
        ClickControl(editor.MaskMode);
        editor.SetOperatorView(true);
        Assert.Equal(Visibility.Visible,editor.GraphicsLayer.Visibility);
        Assert.Equal(Visibility.Collapsed,editor.RoiEditHandles.Visibility);
        Assert.Equal(8,Assert.IsType<GeometryGroup>(editor.BlobBoxes.Data).Children.Count);
        editor.SetOperatorView(false);
        ExpectHoles(editor,8,"Result");
    });

    [Fact]
    public Task GuidedColorRejectsMonochromeAndRecoversOnAColorFrame() => OnDesktop(async () =>
    {
        var editor = Guided("dbi.image.colorrange");
        editor.LoadImages([ImagePath("reference"),InspectionExamples.Files("dbi.ocr")[0]]);
        Assert.False(editor.DrawRegion.IsEnabled);
        Assert.False(editor.RunInspection.IsEnabled);
        Assert.Contains("color image",editor.InspectionState.Text);
        await editor.RunBlock();
        Assert.Null(editor.DetectionBoxes.Data);
        Assert.Contains(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),row => row.Status == NodeRunStatus.Faulted);
        ClickControl(editor.NextFrame);
        Assert.True(editor.RunInspection.IsEnabled);
        Assert.True(editor.DrawRegion.IsEnabled);
        editor.TeachRegion(new(215,337,80,22));
        await editor.RunBlock();
        Assert.NotNull(editor.DetectionBoxes.Data);
        Assert.True(editor.DetectionBoxes.Data.Bounds.Contains(252,341));
    });

    [Fact]
    public Task GuidedInitialScanIsVisibleAndDoesNotOverwriteEditedSettings() => OnDesktop(() =>
    {
        var editor = Guided("dbi.caliper.center");
        editor.LoadImages(InspectionExamples.Files("dbi.caliper.center"));
        Assert.True(editor.EditableRoi!.Value.Contains(360,240));
        editor.TeachRegion(new Rect(241,247,115,32));
        ClickControl(editor.NextFrame);
        Assert.Equal(new WpfRect(241,247,115,32),editor.EditableRoi);
        return Task.CompletedTask;
    });

    private static async Task ExpectUi(Func<bool> condition)
    {
        for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    private static void ExpectHoles(ToolBlockEditor editor, int count, string outcome)
    {
        Assert.True(editor.FocusedInspection);
        Assert.Equal(outcome,editor.InspectionState.Text);
        Assert.Equal($"{count} objects",editor.InspectionValue.Text);
        Assert.Equal(Visibility.Visible,editor.GraphicsLayer.Visibility);
        Assert.True(editor.ShowBlobBox.IsChecked);
        var boxes = Assert.IsType<GeometryGroup>(editor.BlobBoxes.Data);
        Assert.Equal(count,boxes.Children.Count);
        Assert.All(boxes.Children,box => Assert.True(editor.EditableRoi!.Value.Contains(box.Bounds)));
    }

    [Fact]
    public Task GuidedDirectDragResizeEscapeAndFullImageTrackTheActualCount() => OnDesktop(async () =>
    {
        var editor = await HoleExample();
        var host = new Window { Content = editor, Width = 1190, Height = 740, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            Assert.Equal(Visibility.Visible,editor.BoxGuide.Visibility);
            Assert.Equal(Visibility.Visible,editor.OverlayLegend.Visibility);
            Assert.Contains("Object count = 8",editor.RuleDescription.Text);
            await editor.RunBlock();
            ExpectHoles(editor,8,"OK");
            Assert.Equal(new WpfRect(160,56,400,374),editor.EditableRoi);
            Assert.True(editor.BeginRegionAt(new(560,240)));
            editor.EndRegionAt(new(360,240));
            Assert.Null(editor.BlobBoxes.Data);
            Assert.Equal(new WpfRect(160,56,200,374),editor.EditableRoi);
            await editor.RunBlock();
            ExpectHoles(editor,4,"NG");
            Assert.Contains("Object count = 8",editor.InspectionAdvice.Text);

            // Starting outside the region draws a replacement without a separate command.
            Assert.True(editor.BeginRegionAt(new(560,430)));
            Assert.Equal(Visibility.Visible,editor.CancelBox.Visibility);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(host)!,0,Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            editor.Surface.RaiseEvent(escape);
            Assert.True(escape.Handled);
            ExpectHoles(editor,4,"NG");
            Assert.True(editor.BeginRegionAt(new(560,430)));
            editor.EndRegionAt(new(560,430));
            Assert.Equal(new WpfRect(160,56,200,374),editor.EditableRoi);
            Assert.True(editor.BeginRegionAt(new(560,430)));
            editor.EndRegionAt(new(160,56));
            await editor.RunBlock();
            ExpectHoles(editor,8,"OK");
            ClickControl(editor.ClearBox);
            Assert.Null(editor.EditableRoi);
            Assert.Null(editor.BlobBoxes.Data);
            Assert.Equal(Visibility.Collapsed,editor.Outline.Visibility);
            Assert.Equal("Full image",editor.AreaLabel.Text);
            Assert.Equal(Visibility.Collapsed,editor.AreaSwatch.Visibility);
            Assert.False(JsonDocument.Parse(editor.Settings.Text).RootElement.GetProperty("UseRoi").GetBoolean());
            Assert.Contains("Drag a box",editor.BoxHint.Text);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task GuidedSetReviewShowsBoxesForSelectedImageAndClearsStaleResults() => OnDesktop(async () =>
    {
        var editor = await HoleExample();
        ClickControl(editor.RunImages);
        await ExpectUi(() => !editor.IsPlaying);
        Assert.Equal(3,editor.SetResults.Items.Count);
        Assert.All(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>(),row => Assert.Equal("OK",row.Outcome));
        var last = ((GeometryGroup)editor.BlobBoxes.Data).Bounds;
        editor.ImageStrip.Frames.SelectedIndex = 1;
        await ExpectUi(() => !editor.IsPlaying);
        Assert.Equal(1,editor.FramePicker.SelectedIndex);
        Assert.Contains("shifted.png",editor.FrameLabel.Text);
        ExpectHoles(editor,8,"OK");
        Assert.NotEqual(last,((GeometryGroup)editor.BlobBoxes.Data).Bounds);
        Assert.Equal(3,editor.SetResults.Items.Count);
        ClickControl(editor.MaskMode);
        Assert.Equal(Visibility.Collapsed,editor.GraphicsLayer.Visibility);
        Assert.Equal(Visibility.Visible,editor.RestoreOverlays.Visibility);
        Assert.Contains("Show boxes",editor.InspectionAdvice.Text);
        ClickControl(editor.RestoreOverlays);
        ExpectHoles(editor,8,"OK");
        editor.ShowBlobBox.IsChecked = false;
        ClickControl(editor.ShowBlobBox);
        Assert.Null(editor.BlobBoxes.Data);
        Assert.Equal(Visibility.Visible,editor.RestoreOverlays.Visibility);
        ClickControl(editor.RestoreOverlays);
        ExpectHoles(editor,8,"OK");
        editor.Settings.Text = editor.Settings.Text.Replace("600","700");
        Assert.Empty(editor.SetResults.Items);
        ClickControl(editor.NextFrame);
        Assert.Equal(2,editor.FramePicker.SelectedIndex);
        Assert.Null(editor.BlobBoxes.Data);
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        Assert.Empty(editor.Records.Items);
    });

    [Fact]
    public Task GuidedRuleChangesAreWiredSavedAndIncludedInAutomaticRuns() => OnDesktop(async () =>
    {
        var editor = await HoleExample();
        editor.ApplyInspectionRule(null);
        Assert.Equal(2,editor.Steps.Items.Count);
        await editor.RunBlock();
        ExpectHoles(editor,8,"Result");
        editor.TeachRegion(new Rect(160,56,200,374));
        var rule = InspectionRule.For("dbi.blob")!;
        editor.ApplyInspectionRule(rule.Parse("4","4","",false));
        await editor.RunBlock();
        ExpectHoles(editor,4,"OK");
        editor.ElectricMode.IsChecked = true;
        editor.ApplyInspectionRule(rule.Parse("7","9","",false));
        await ExpectUi(() => editor.InspectionState.Text == "NG");
        ExpectHoles(editor,4,"NG");
        var session = editor.CaptureSession();
        Assert.Contains(new RecipeLink("holes","count","accept","value"),session.Recipe.Links);
        var restored = new ToolBlockEditor(new ObservableCollection<ImageSet>(editor.SourceSet.Items.Cast<ImageSet>()));
        restored.RestoreSession(session);
        restored.FocusInspection();
        await restored.RunBlock();
        ExpectHoles(restored,4,"NG");
        ClickControl(restored.AdvancedSetup);
        restored.Steps.SelectedIndex = 2;
        Assert.False(restored.FocusedInspection);
        Assert.Equal(4,Assert.IsType<GeometryGroup>(restored.BlobBoxes.Data).Children.Count);
        ClickControl(restored.GuidedSetup);
        Assert.Equal(1,restored.Steps.SelectedIndex);
        ExpectHoles(restored,4,"NG");
    });

    [Fact]
    public Task GuidedRuleDialogValidatesLimitsAndTextBeforeChangingTheGraph() => OnDesktop(() =>
    {
        var count = InspectionRule.For("dbi.blob")!;
        Assert.Throws<InvalidDataException>(() => count.Parse("8","7","",false));
        Assert.Throws<InvalidDataException>(() => count.Parse("1.5","7","",false));
        Assert.Throws<InvalidDataException>(() => count.Parse("0","NaN","",false));
        var number = new InspectionRuleWindow(count,count.Parse("3","5","",false));
        var text = InspectionRule.For("dbi.ocr")!;
        Assert.Throws<InvalidDataException>(() => text.Parse("","","   ",true));
        var expected = new InspectionRuleWindow(text,text.Parse("","","AB-27",true));
        try
        {
            Assert.Equal("3",number.Minimum.Text);
            Assert.Equal("5",number.Maximum.Text);
            Assert.Equal(Visibility.Collapsed,number.TextPanel.Visibility);
            Assert.Equal("AB-27",expected.Expected.Text);
            Assert.True(expected.IgnoreCase.IsChecked);
            Assert.Equal(Visibility.Collapsed,expected.LimitsPanel.Visibility);
        }
        finally { number.Close(); expected.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task GuidedCameraPublishesMatchingFrameAndBoxesTogetherAndKeepsThemOnStop() => OnDesktop(async () =>
    {
        using var pixels = new Mat(80,100,MatType.CV_8UC3,Scalar.Black);
        Cv2.Rectangle(pixels,new Rect(25,30,20,20),Scalar.White,-1);
        var image = pixels.ToBitmapSource();
        image.Freeze();
        var profile = new CameraSource(new GigECamera("USB","Test","","Test","0","test",0),"BGR");
        ImageSet? selected = null;
        CameraSource? requested = null;
        var setup = new CameraSetupEditor(profile.Device,set => selected = set);
        setup.InspectionRequested += camera => requested = camera;
        setup.PresentCapture(profile,image);
        ClickControl(setup.InspectFrame);
        Assert.Equal(profile,requested);
        Assert.Same(image,selected!.CameraPreview);
        var editor = new ToolBlockEditor(new ObservableCollection<ImageSet> { selected });
        editor.ConfigureInspection(ToolBlockEditor.InspectionTasks.Single(t => t.TypeId == "dbi.blob"));
        editor.SourceSet.SelectedItem = selected;
        editor.FocusInspection();
        editor.TeachRegion(new(10,10,80,60));
        var first = new WorkspaceFrameCache((_,_) => Task.FromResult(image));
        await StudioWorkspace.RunOnce([editor],_ => {},CancellationToken.None,frameCache:first);
        var firstBoxes = Assert.IsType<GeometryGroup>(editor.BlobBoxes.Data);
        Assert.Single(firstBoxes.Children);
        var preview = editor.Preview.Source;
        using var stop = new CancellationTokenSource();
        var pending = new TaskCompletionSource<BitmapSource>();
        var next = new WorkspaceFrameCache((_,token) => pending.Task.WaitAsync(token));
        var cycle = StudioWorkspace.RunOnce([editor],_ => {},stop.Token,frameCache:next);
        Assert.False(cycle.IsCompleted);
        Assert.Same(preview,editor.Preview.Source);
        Assert.Same(firstBoxes,editor.BlobBoxes.Data);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cycle);
        Assert.Same(firstBoxes,editor.BlobBoxes.Data);
        Assert.Same(preview,editor.Preview.Source);
        var failure = new WorkspaceFrameCache((_,_) => throw new IOException("Camera lost"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StudioWorkspace.RunOnce([editor],_ => {},CancellationToken.None,frameCache:failure));
        Assert.Null(editor.Preview.Source);
        Assert.Null(editor.BlobBoxes.Data);
        Assert.Contains("Camera lost",editor.InspectionAdvice.Text);
    });

    [Fact]
    public Task GuidedColorReportsExtentAndRemovesItWhenNothingMatches() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var pixels = new Mat(80,100,MatType.CV_8UC3,Scalar.Black);
            var blank = Path.Combine(directory.FullName,"blank.png");
            var red = Path.Combine(directory.FullName,"red.png");
            Assert.True(Cv2.ImWrite(blank,pixels));
            Cv2.Rectangle(pixels,new Rect(9,20,40,20),Scalar.Red,-1);
            Assert.True(Cv2.ImWrite(red,pixels));
            var editor = Guided("dbi.image.colorrange");
            var set = ImageSet.FromDrop([red,blank]);
            Assert.Equal(2,ImageSet.FromDrop([directory.FullName]).Files.Count);
            Assert.Throws<InvalidDataException>(() => ImageSet.FromDrop([blank,directory.FullName]));
            editor.LoadImages(set.Files.ToArray());
            editor.TeachRegion(new Rect(10,21,4,4));
            editor.ApplyInspectionRule(InspectionRule.For("dbi.image.colorrange")!.Parse("800","800","",false));
            await editor.RunBlock();
            Assert.Equal("OK",editor.InspectionState.Text);
            Assert.Equal(new WpfRect(9,20,40,20),editor.DetectionBoxes.Data.Bounds);
            Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
            ClickControl(editor.NextFrame);
            Assert.Null(editor.DetectionBoxes.Data);
            Assert.Equal(Visibility.Collapsed,editor.Outline.Visibility);
            await editor.RunBlock();
            Assert.Equal("NG",editor.InspectionState.Text);
            Assert.Null(editor.DetectionBoxes.Data);
            Assert.Equal("No matching pixels",editor.InspectionValue.Text);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task GuidedMeasurementShowsScanBoxAndDetectedEdges() => OnDesktop(async () =>
    {
        var editor = Guided("dbi.caliper.center");
        editor.LoadImage(ImagePath("reference"));
        editor.TeachRegion(new Rect(36,28,46,10));
        editor.ApplyInspectionRule(InspectionRule.For("dbi.caliper.center")!.Parse("18","22","",false));
        await editor.RunBlock();
        Assert.Equal("OK",editor.InspectionState.Text);
        Assert.Equal(new WpfRect(36,28,46,10),editor.EditableRoi);
        Assert.Equal(Visibility.Visible,editor.EdgePair.Visibility);
        Assert.Equal(2,Assert.IsType<GeometryGroup>(editor.EdgeMarkers.Data).Children.Count);
        Assert.Contains("px",editor.InspectionValue.Text);
        Assert.True(editor.TryNudgeEditableRoi(1,0));
        Assert.Equal(new WpfRect(37,28,46,10),editor.EditableRoi);
        Assert.Null(editor.EdgeMarkers.Data);
    });
}
