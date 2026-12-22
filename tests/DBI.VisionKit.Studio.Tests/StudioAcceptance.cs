using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.Tools.Barcode;
using DBI.VisionKit.Tools.Blob;
using DBI.VisionKit.Tools.Caliper;
using DBI.VisionKit.Tools.Ocr;
using DBI.VisionKit.Tools.Pattern;
using DBI.VisionKit.UI.ViewModels;
using DBI.VisionKit.UI.Views;
using OpenCvSharp;
using Xunit;
using ZXing;
using Frame = DBI.VisionKit.Core.Frame;
using Rect = OpenCvSharp.Rect;

namespace DBI.VisionKit.Studio.Tests;

// WPF shares the XAML package cache across STA threads in this process.
[Collection("WPF desktop")]
public partial class StudioAcceptance
{
    private static string ImagePath(string name) => Path.Combine(AppContext.BaseDirectory,"images",name+".png");

    [Fact]
    public Task InspectionTasksOpenConnectedAndKeepTheirSetupAfterRestore() => OnDesktop(async () =>
    {
        foreach (var task in ToolBlockEditor.InspectionTasks)
        {
            var editor = new ToolBlockEditor();
            editor.ConfigureInspection(task);
            editor.FocusInspection();
            Assert.True(editor.FocusedInspection);
            Assert.Equal(Visibility.Collapsed,editor.SequencePanel.Visibility);
            var session = editor.CaptureSession();
            var tool = session.Recipe.Nodes.Single(n => n.TypeId == task.TypeId);
            Assert.Equal(tool.Id,session.SelectedStep);
            Assert.Contains(new RecipeLink("image","frame",tool.Id,"frame"),session.Recipe.Links);
            if (task.TypeId == "dbi.caliper.center")
                Assert.Contains(new RecipeLink("origin","value",tool.Id,"pose"),session.Recipe.Links);

            var restored = new ToolBlockEditor();
            restored.RestoreSession(session);
            restored.FocusInspection();
            Assert.True(restored.FocusedInspection);
            restored.LoadImage(ImagePath("reference"));
            if (task.TypeId is "dbi.blob" or "dbi.histogram")
            {
                await restored.RunBlock();
                Assert.Equal(NodeRunStatus.Completed,restored.Records.Items.Cast<ToolBlockEditor.RunRecord>()
                    .Single(record => record.Step == tool.Id).Status);
            }
            restored.AdvancedSetup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Visible,restored.SequencePanel.Visibility);
            Assert.Equal(session.Recipe.Links,restored.CaptureSession().Recipe.Links);
        }
    });

    [Fact]
    public Task CompactBlockKeepsImageAndStepSelectionAndRestoresPanels() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LocalPalettePanel.Visibility = Visibility.Collapsed;
        editor.PaletteColumn.Width = new GridLength(0);
        editor.LoadImage(ImagePath("reference"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Layout(int width,int height)
        {
            editor.Measure(new System.Windows.Size(width,height));
            editor.Arrange(new System.Windows.Rect(0,0,width,height));
            editor.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        await Layout(825,400);
        Assert.Equal(Visibility.Visible,editor.QuickSteps.Visibility);
        Assert.Equal(Visibility.Collapsed,editor.Diagnostics.Visibility);
        Assert.True(editor.ImageViewer.Viewport.ActualHeight >= 200);
        editor.QuickList.SelectedIndex = 0;
        Assert.Equal(0,editor.Steps.SelectedIndex);
        editor.Steps.SelectedIndex = 1;
        Assert.Equal(1,editor.QuickList.SelectedIndex);
        editor.PanelToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Visibility.Visible,editor.Diagnostics.Visibility);
        Assert.Equal(Visibility.Visible,editor.SequencePanel.Visibility);
        Assert.Equal(Visibility.Collapsed,editor.QuickSteps.Visibility);
        editor.PanelToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Layout(1200,680);
        Assert.Equal(Visibility.Visible,editor.Diagnostics.Visibility);
        Assert.Equal(Visibility.Visible,editor.SequencePanel.Visibility);
        Assert.Equal(1,editor.Steps.SelectedIndex);
    });

    [Fact]
    public Task FlangeExampleLocatesAndJudgesTheBore() => OnDesktop(async () =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory,"Samples","Flange");
        var editor = new ToolBlockEditor();
        await editor.LoadBlock(Path.Combine(folder,"part.vision.json"));
        editor.LoadImages(new[] { "nominal", "shifted", "oversize" }
            .Select(name => Path.Combine(folder,"images",name + ".png")).ToArray());
        editor.Steps.SelectedIndex = 2;
        foreach (var (index,expected) in new[] { (0,Verdict.OK), (1,Verdict.OK), (2,Verdict.NG) })
        {
            editor.FramePicker.SelectedIndex = index;
            await editor.RunBlock();
            var rows = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().ToArray();
            Assert.All(rows, row => Assert.True(row.Status == NodeRunStatus.Completed, row.Detail));
            Assert.True(expected == Assert.Single(rows.SelectMany(row => row.Verdicts!)),
                string.Join(Environment.NewLine,rows.Select(row => row.Detail)));
            Assert.Equal(Visibility.Visible,editor.EdgePair.Visibility);
        }
    });

    [Fact]
    public Task GrayscalePreviewLeavesColorInputIntact() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"red.png");
            using var pixels = new Mat(24,32,MatType.CV_8UC3,new Scalar(0,0,255));
            Cv2.ImWrite(path,pixels);
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            var original = editor.Preview.Source;
            editor.GrayMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.ImageViewer.ShowPixel(new(1,1));
            Assert.Equal("X 1   Y 1   Gray 76",editor.ImageViewer.PositionLabel.Text);
            await editor.RunBlock();
            Assert.True(editor.GrayMode.IsChecked);
            editor.InputMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(editor.RecordImageLayer.Source);
            Assert.Same(original,editor.Preview.Source);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ImageSetReviewFiltersByVerdictAndKeepsSourceIndex() => OnDesktop(async () =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory,"Samples","Flange");
        var editor = new ToolBlockEditor();
        await editor.LoadBlock(Path.Combine(folder,"part.vision.json"));
        editor.LoadImages(new[] { "nominal", "oversize", "shifted" }
            .Select(name => Path.Combine(folder,"images",name + ".png")).ToArray());
        editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        Assert.True(editor.ImageSetTab.IsSelected);
        Assert.Equal(new[] { "OK","NG","OK" },editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().Select(row => row.Outcome));
        Assert.Equal("OK  2",editor.FilterOk.Content);
        Assert.Equal("NG  1",editor.FilterNg.Content);
        editor.FilterFault.IsChecked = true;
        Assert.Empty(editor.SetResults.Items);
        Assert.Equal(Visibility.Visible,editor.EmptyResults.Visibility);
        editor.FilterNg.IsChecked = true;
        Assert.Equal("Completed",Assert.Single(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>()).Status);
        editor.SetResults.SelectedIndex = 0;
        editor.SetResults.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        Assert.Contains("oversize.png",editor.FrameLabel.Text);
        await editor.RunBlock();
        Assert.Equal("NG  1",editor.FilterNg.Content);
        editor.LoadImages([ImagePath("reference")]);
        Assert.True(editor.FilterAll.IsChecked);
        Assert.Equal("NG  0",editor.FilterNg.Content);
    });

    [Fact]
    public Task ToolSelectionAndNumericRoiStayInSyncWithTheViewer() => OnDesktop(async () =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory,"Samples","Flange");
        var editor = new ToolBlockEditor();
        await editor.LoadBlock(Path.Combine(folder,"part.vision.json"));
        editor.LoadImage(Path.Combine(folder,"images","nominal.png"));
        await editor.RunBlock();
        editor.Records.SelectedItem = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "measure");
        Assert.Equal("measure",editor.StepName.Text);
        Assert.True(editor.ImageTab.IsSelected && editor.SetupTab.IsSelected);
        Assert.Equal(Visibility.Visible,editor.CaliperProfileTab.Visibility);
        editor.CaliperProfileTab.IsSelected = true;
        var width = editor.Fields.Children.OfType<TextBox>().Single(field => Equals(field.Tag,"Width"));
        width.Text = "140";
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        Assert.Equal(140,editor.Outline.Width);
        Assert.Empty(editor.Records.Items);
        Assert.True(editor.LastRunTab.IsSelected);
        Assert.Equal(Visibility.Collapsed,editor.EdgePair.Visibility);
        width.Text = "-1";
        Assert.Equal(Visibility.Collapsed,editor.Outline.Visibility);
    });

    [Fact]
    public Task PaletteSearchIncludesGroupAndKeepsTheToolCatalogIntact() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        var palette = editor.Palette.Items.Cast<ToolBlockEditor.PaletteEntry>().ToArray();
        var tools = palette.Where(tool => tool.Matches("CALIPER")).ToArray();
        Assert.Equal(2, tools.Length);
        Assert.All(tools, tool => Assert.True(tool.Matches("measurement")));
        editor.AddPaletteTool(tools[1]);
        Assert.Equal(tools[1].TypeId, Assert.IsType<RecipeNode>(editor.Steps.SelectedItem).TypeId);
        Assert.Equal(palette.Length, editor.Palette.Items.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task PresetRestoresCaliperPairSelectionAndOlderPresetUsesDefault() => OnDesktop(() =>
    {
        var vm = new MainViewModel([new CaliperTool()],new VisionParameters()) { IsRealTimeEnabled = false };
        var saved = new VisionParameters { PairSelection = EdgePairSelection.Strongest, ExpectedWidth = 17 };
        var json = System.Text.Json.JsonSerializer.Serialize(saved);
        vm.CopyParameters(System.Text.Json.JsonSerializer.Deserialize<VisionParameters>(json)!);
        Assert.Equal(EdgePairSelection.Strongest,vm.Parameters.PairSelection);
        Assert.Equal(17,vm.Parameters.ExpectedWidth);
        vm.CopyParameters(System.Text.Json.JsonSerializer.Deserialize<VisionParameters>("{}")!);
        Assert.Equal(EdgePairSelection.WidestOrExpected,vm.Parameters.PairSelection);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(0x01080008u,"GRBG")]
    [InlineData(0x01080009u,"RGGB")]
    [InlineData(0x0108000au,"GBRG")]
    [InlineData(0x0108000bu,"BGGR")]
    public void BayerFormatsProduceCorrectColorChannels(uint format,string pattern)
    {
        using var raw = new Mat(8,8,MatType.CV_8UC1);
        for (int y = 0; y < raw.Rows; y++)
            for (int x = 0; x < raw.Cols; x++)
            {
                var channel = pattern[(y % 2) * 2 + x % 2];
                raw.Set(y,x,(byte)(channel == 'R' ? 220 : channel == 'G' ? 100 : 30));
            }
        using var image = GigECapture.DecodeBayer(raw,format);
        Assert.Equal(new Vec3b(30,100,220),image.At<Vec3b>(4,4));
    }

    [Theory]
    [InlineData(0x0110002eu,"GRBG")]
    [InlineData(0x0110002fu,"RGGB")]
    [InlineData(0x01100030u,"GBRG")]
    [InlineData(0x01100031u,"BGGR")]
    public void Bayer16PreservesColorDepth(uint format,string pattern)
    {
        using var raw = new Mat(8,8,MatType.CV_16UC1);
        for (int y = 0; y < raw.Rows; y++)
            for (int x = 0; x < raw.Cols; x++)
            {
                var channel = pattern[(y % 2) * 2 + x % 2];
                raw.Set(y,x,(ushort)(channel == 'R' ? 56000 : channel == 'G' ? 25000 : 7000));
            }
        using var image = GigECapture.DecodeBayer(raw,format);
        using var frame = Frame.CopyOf(image,"test");
        Assert.Equal(new Vec3w(7000,25000,56000),frame.Pixels.At<Vec3w>(4,4));
        Assert.Equal(MatType.CV_8UC3,frame.Pixels8.Type());
        var bitmap = OpenCvSharp.WpfExtensions.BitmapSourceConverter.ToBitmapSource(image);
        Assert.Equal(48,bitmap.Format.BitsPerPixel);
    }

    [Fact]
    public Task ViewportShowsSixteenBitColorChannels() => OnDesktop(() =>
    {
        using var pixels = new Mat(2,2,MatType.CV_16UC3,new Scalar(7000,25000,56000));
        var bitmap = OpenCvSharp.WpfExtensions.BitmapSourceConverter.ToBitmapSource(pixels);
        var viewer = new ImageViewport();
        viewer.SetSampleImage(bitmap);
        viewer.ShowPixel(new System.Windows.Point(1,1));
        Assert.Contains("R 56000   G 25000   B 7000",viewer.PositionLabel.Text);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(".png")]
    [InlineData(".tiff")]
    public Task ToolBlockRoundTripsSixteenBitColor(string extension) => OnDesktop(() =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(directory.FullName,"input" + extension);
            var output = Path.Combine(directory.FullName,"saved" + extension);
            using var pixels = new Mat(8,8,MatType.CV_16UC3,new Scalar(7000,25000,56000));
            Assert.True(Cv2.ImWrite(input,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(input);
            editor.ImageViewer.ShowPixel(new System.Windows.Point(4,4));
            Assert.Contains("R 56000   G 25000   B 7000",editor.ImageViewer.PositionLabel.Text);
            editor.ImageViewer.SavePixels(output);
            using var reopened = Cv2.ImRead(output,ImreadModes.Unchanged);
            Assert.Equal(MatType.CV_16UC3,reopened.Type());
            Assert.Equal(new Vec3w(7000,25000,56000),reopened.At<Vec3w>(4,4));
        }
        finally { directory.Delete(true); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task FixtureLinkPreservesSixteenBitColor() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName,"color.png");
            using var pixels = new Mat(12,12,MatType.CV_16UC3,new Scalar(7000,25000,56000));
            Assert.True(Cv2.ImWrite(path,pixels));
            var producer = new ToolBlockEditor();
            producer.LoadImage(path);
            producer.Palette.SelectedIndex = producer.Palette.Items.Count - 1;
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var picker in producer.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
            await producer.RunBlock();
            producer.ImageRecords.SelectedItem = producer.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
                .Single(record => record.Label == "LastRun.fixture.OutputImage");
            producer.ImageViewer.ShowPixel(new System.Windows.Point(4,4));
            Assert.Contains("R 56000   G 25000   B 7000",producer.ImageViewer.PositionLabel.Text);
            var saved = Path.Combine(directory.FullName,"fixture.tiff");
            producer.ImageViewer.SavePixels(saved);
            using var savedPixels = Cv2.ImRead(saved,ImreadModes.Unchanged);
            Assert.Equal(new Vec3w(7000,25000,56000),savedPixels.At<Vec3w>(4,4));
            var consumer = new ToolBlockEditor();
            consumer.LoadImage(ImagePath("reference"));
            consumer.LinkImage(producer,Assert.Single(producer.ImageOutputs(0)));
            consumer.ImageViewer.ShowPixel(new System.Windows.Point(4,4));
            Assert.Contains("R 56000   G 25000   B 7000",consumer.ImageViewer.PositionLabel.Text);
            consumer.SourceSet.SelectedIndex = 0;
            Assert.Contains("reference.png",consumer.FrameLabel.Text);
            await consumer.RunBlock();
            Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
            producer.LoadImage(ImagePath("shifted"));
            Assert.NotNull(consumer.Preview.Source);
            Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task FixtureLinkRecoversAfterProducerRuns() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.Palette.SelectedIndex = producer.Palette.Items.Count - 1;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in producer.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        var consumer = new ToolBlockEditor();
        consumer.LoadImage(ImagePath("wide"));
        consumer.LinkImage(producer,Assert.Single(producer.ImageOutputs(0)));
        Assert.Null(consumer.Preview.Source);
        Assert.Contains("before using",consumer.Status.Text);
        await producer.RunBlock();
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        Assert.NotNull(consumer.Preview.Source);
        producer.LoadImage(ImagePath("shifted"));
        Assert.Null(consumer.Preview.Source);
        Assert.Null(consumer.Records.ItemsSource);
        Assert.Contains("before using",consumer.Status.Text);
        await consumer.RunBlock();
        Assert.Null(consumer.Preview.Source);
        Assert.Contains("before using",consumer.Status.Text);
        await producer.RunBlock();
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        producer.RemoveTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(consumer.Preview.Source);
        Assert.Contains("source tool",consumer.Status.Text);
        await consumer.RunBlock();
        Assert.Null(consumer.Preview.Source);
        Assert.Contains("source tool",consumer.Status.Text);
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in producer.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        await producer.RunBlock();
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        Assert.NotNull(consumer.Preview.Source);
    });

    [Theory]
    [InlineData("dbi.ocr")]
    [InlineData("dbi.barcode")]
    public Task ReaderPreprocessingControlsUpdateParameters(string type) => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("TypeId = " + type + " }"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var threshold = editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"ThresholdValue"));
        var adaptive = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Adaptive threshold"));
        adaptive.IsChecked = true;
        adaptive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(threshold.IsEnabled);
        editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"ReaderPolarity")).SelectedIndex = 1;
        if (type == "dbi.ocr") editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"TessdataPath")).Text = "custom-data";
        using var json = System.Text.Json.JsonDocument.Parse(editor.Settings.Text);
        Assert.True(json.RootElement.GetProperty("UseAdaptiveThreshold").GetBoolean());
        Assert.Equal(1,json.RootElement.GetProperty("ThresholdType").GetInt32());
        if (type == "dbi.ocr") Assert.Equal("custom-data",json.RootElement.GetProperty("TessdataPath").GetString());
        return Task.CompletedTask;
    });

    [Fact]
    public Task CompareTextWithoutImage() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        void Add(string type)
        {
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains(type));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Add("dbi.input.text");
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Value")).Text = "part-42";
        Add("dbi.compare.text");
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Expected")).Text = "PART-42";
        await editor.RunBlock();
        Assert.Contains("verdict = NG",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        Assert.Equal(Verdict.NG,Assert.Single(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Verdicts!));
        var ignore = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Ignore case"));
        ignore.IsChecked = true;
        ignore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await editor.RunBlock();
        Assert.Contains("verdict = OK",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        Assert.Equal(Verdict.OK,Assert.Single(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Verdicts!));
    });

    [Fact]
    public Task LinkTextBetweenBlocksAndRestoreWorkspace() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        var consumer = new ToolBlockEditor();
        static void Add(ToolBlockEditor editor,string type)
        {
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains(type));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Add(producer,"dbi.input.text");
        producer.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Value")).Text = "part-42";
        producer.OutputSource.SelectedItem = producer.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "input.value");
        producer.OutputName.Text = "Code";
        producer.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Add(consumer,"dbi.input.text");
        Add(consumer,"dbi.compare.text");
        consumer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        consumer.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Expected")).Text = "part-42";
        consumer.LinkText(producer,new BlockTextLink(0,"Code","input"));
        producer.StepName.Text = "source";
        producer.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
        Assert.Contains("verdict = OK",consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        producer.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Value")).Text = "changed";
        Assert.Null(consumer.Records.ItemsSource);
        await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
        Assert.Contains("verdict = NG",consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(path,[],[producer,consumer],1).Write(path);
            var state = await StudioWorkspace.Read(path);
            var link = Assert.Single(state.Blocks[1].TextLinks!);
            Assert.Equal(new BlockTextLink(0,"Code","input"),link);
            var first = new ToolBlockEditor();
            var second = new ToolBlockEditor();
            first.RestoreSession(state.Blocks[0]);
            second.RestoreSession(state.Blocks[1]);
            second.LinkText(first,link);
            await StudioWorkspace.RunOnce([first,second],_ => {},CancellationToken.None);
            Assert.Contains("verdict = NG",second.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            second.Steps.SelectedItem = second.Steps.Items.Cast<RecipeNode>().Single(n => n.TypeId == "dbi.input.text");
            Assert.Equal(Visibility.Visible,second.BlockInputBinding.Visibility);
            Assert.Contains("ToolBlock 1.Code",second.BlockInputSource.Text);
            second.DisconnectInput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Collapsed,second.BlockInputBinding.Visibility);
            await second.RunBlock();
            Assert.Contains("verdict = NG",second.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task LinkPoseAcrossBlocksAndRestoreFixture() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>();
            var producer = new ToolBlockEditor(sources);
            producer.Palette.SelectedItem = producer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var (key,value) in new[] { ("X","12"),("Y","14"),("AngleDegrees","30"),("Scale","1.2") })
                producer.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,key)).Text = value;
            producer.OutputSource.SelectedItem = producer.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "input.value");
            producer.OutputName.Text = "PartPose";
            producer.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var fixture = new ToolBlockEditor(sources);
            fixture.LoadImage(ImagePath("reference"));
            fixture.Palette.SelectedItem = fixture.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            fixture.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            fixture.LinkPose(producer,new BlockPoseLink(0,"PartPose","input"));
            fixture.Palette.SelectedIndex = fixture.Palette.Items.Count - 1;
            fixture.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var pickers = fixture.InputControls.Children.OfType<ComboBox>().ToArray();
            pickers[0].SelectedItem = pickers[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
            pickers[1].SelectedItem = pickers[1].Items.Cast<object>().Single(item => item.ToString() == "input.value");
            await StudioWorkspace.RunOnce([producer,fixture],_ => {},CancellationToken.None);
            var expected = new Pose2D(12,14,30) { Scale = 1.2 };
            Assert.Contains(expected.ToString(),fixture.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "input").Detail);
            var third = new ToolBlockEditor(sources);
            third.LinkImage(fixture,Assert.Single(fixture.ImageOutputs(1)));
            await third.RunBlock();
            Assert.Contains(expected.ToString(),third.Records.Items.Cast<ToolBlockEditor.RunRecord>().First().Detail);
            var workspace = Path.Combine(folder.FullName,"pose.workspace.json");
            await StudioWorkspace.Capture(workspace,sources,[producer,fixture,third],1).Write(workspace);
            var saved = await StudioWorkspace.Read(workspace);
            var poseLink = Assert.Single(saved.Blocks[1].PoseLinks!);
            Assert.Equal(new BlockPoseLink(0,"PartPose","input"),poseLink);
            var restoredSources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>(saved.ResolveSources(workspace));
            var first = new ToolBlockEditor(restoredSources);
            var second = new ToolBlockEditor(restoredSources);
            first.RestoreSession(saved.Blocks[0]);
            second.RestoreSession(saved.Blocks[1]);
            second.LinkPose(first,poseLink);
            await StudioWorkspace.RunOnce([first,second],_ => {},CancellationToken.None);
            Assert.Contains(expected.ToString(),second.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "input").Detail);
            first.Steps.SelectedItem = first.Steps.Items.Cast<RecipeNode>().Single(node => node.TypeId == "dbi.input.pose");
            first.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"X")).Text = "20";
            Assert.Null(second.Records.ItemsSource);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task LocatorPoseCanFeedAnotherBlock() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.Palette.SelectedIndex = 2;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        producer.TeachRegion(new Rect(12,14,16,16));
        producer.OutputSource.SelectedItem = producer.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "locate.pose");
        producer.OutputName.Text = "FoundPose";
        producer.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var consumer = new ToolBlockEditor();
        consumer.Palette.SelectedItem = consumer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
        consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        consumer.LinkPose(producer,new BlockPoseLink(0,"FoundPose","input"));
        await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
        Assert.Contains(new Pose2D(12,14,0).ToString(),consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "input").Detail);
    });

    [Theory]
    [InlineData("dbi.histogram")]
    [InlineData("dbi.blob")]
    [InlineData("dbi.ocr")]
    [InlineData("dbi.barcode")]
    public Task RegionDrawingShowsConnectedProcessedImage(string type) => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.smooth"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var smooth = (RecipeNode)editor.Steps.SelectedItem;
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"KernelSize")).Text = "5";
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("TypeId = " + type + " }"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var tool = (RecipeNode)editor.Steps.SelectedItem;
        var input = editor.InputControls.Children.OfType<ComboBox>().Single();
        input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "image2.outputImage");
        editor.DrawRegion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("Run the connected image tool",editor.Status.Text);
        editor.Steps.SelectedItem = smooth;
        await editor.RunSelectedTool();
        editor.Steps.SelectedItem = tool;
        using var original = Cv2.ImRead(ImagePath("reference"),ImreadModes.Color);
        using var expected = new Mat();
        Cv2.GaussianBlur(original,expected,new OpenCvSharp.Size(5,5),0);
        void CheckDrawing(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var image = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.RecordImageLayer.Source);
            using var actual = ImageViewport.ToPixelMat(image);
            Assert.Equal(0,Cv2.Norm(actual,expected,NormTypes.L1));
        }
        CheckDrawing(editor.DrawRegion);
        editor.TeachRegion(new Rect(12,14,16,16));
        CheckDrawing(editor.DrawRegion);
        if (type == "dbi.histogram")
        {
            CheckDrawing(editor.DrawPolygon);
            editor.TeachPolygon([new(12,14),new(27,14),new(12,29)]);
            CheckDrawing(editor.DrawPolygon);
        }
        editor.Steps.SelectedItem = smooth;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"KernelSize")).Text = "3";
        editor.Steps.SelectedItem = tool;
        editor.DrawRegion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("Run the connected image tool",editor.Status.Text);
    });

    [Fact]
    public Task LocatorTeachesFromConnectedProcessedImage() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.smooth"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var smooth = (RecipeNode)editor.Steps.SelectedItem;
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"KernelSize")).Text = "5";
        editor.Palette.SelectedIndex = 2;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var locator = (RecipeNode)editor.Steps.SelectedItem;
        var input = editor.InputControls.Children.OfType<ComboBox>().Single();
        input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "image2.outputImage");
        var region = new Rect(12,14,16,16);
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(region));
        editor.Steps.SelectedItem = smooth;
        await editor.RunSelectedTool();
        editor.Steps.SelectedItem = locator;
        editor.DrawRegion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(editor.RecordImageLayer.Source);
        editor.TeachRegion(region);
        using var taught = Cv2.ImDecode(editor.CaptureSession().Recipe.Assets["locate/template.png"],ImreadModes.Grayscale);
        using var original = Cv2.ImRead(ImagePath("reference"),ImreadModes.Color);
        using var blurred = new Mat();
        using var expected = new Mat();
        Cv2.GaussianBlur(original,blurred,new OpenCvSharp.Size(5,5),0);
        using var expectedCrop = new Mat(blurred,region);
        Cv2.CvtColor(expectedCrop,expected,ColorConversionCodes.BGR2GRAY);
        Assert.Equal(0,Cv2.Norm(taught,expected,NormTypes.L1));
        editor.TeachRegion(region);
        await editor.RunSelectedTool();
        Assert.Contains(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),row => row.Step == "locate" && row.Status == NodeRunStatus.Completed);
        editor.ImageRecords.SelectedItem = editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
            .Single(record => record.Label == "LastRun.locate.InputImage");
        var shown = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.RecordImageLayer.Source);
        using (var shownPixels = ImageViewport.ToPixelMat(shown))
            Assert.Equal(0,Cv2.Norm(shownPixels,blurred,NormTypes.L1));
        editor.ImageRecords.SelectedItem = editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
            .Single(record => record.Label == "Current.InputImage");
        Assert.Null(editor.RecordImageLayer.Source);
        editor.Steps.SelectedItem = smooth;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"KernelSize")).Text = "3";
        editor.Steps.SelectedItem = locator;
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(region));
    });

    [Fact]
    public Task LocatorSearchRegionCanBeDrawnAndPersisted() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedIndex = 2;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.TeachRegion(new Rect(12,14,16,16));
        Assert.Equal(Visibility.Visible,editor.DrawSearchRegion.Visibility);
        editor.TeachSearchRegion(new Rect(8,10,32,30));
        var settings = System.Text.Json.JsonSerializer.Deserialize<LocatorSettings>(editor.Settings.Text)!;
        Assert.True(settings.UseSearchRegion);
        Assert.Equal((8,10,32,30),(settings.SearchX,settings.SearchY,settings.SearchWidth,settings.SearchHeight));
        Assert.Equal(Visibility.Visible,editor.SearchRegionOutline.Visibility);
        Assert.Equal((8d,10d,32d,30d),(Canvas.GetLeft(editor.SearchRegionOutline),Canvas.GetTop(editor.SearchRegionOutline),editor.SearchRegionOutline.Width,editor.SearchRegionOutline.Height));
        await editor.RunSelectedTool();
        Assert.Contains(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),row => row.Step == "locate" && row.Status == NodeRunStatus.Completed);
        Assert.Equal(Visibility.Visible,editor.SearchRegionOutline.Visibility);
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        editor.Steps.SelectedIndex = 0;
        Assert.Equal(Visibility.Collapsed,editor.SearchRegionOutline.Visibility);
        editor.Steps.SelectedIndex = 1;
        Assert.Equal(Visibility.Visible,editor.SearchRegionOutline.Visibility);
        var session = editor.CaptureSession();
        var restored = new ToolBlockEditor();
        restored.LoadImage(ImagePath("reference"));
        restored.RestoreSession(session);
        restored.Steps.SelectedIndex = 1;
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<LocatorSettings>(restored.Settings.Text)!.UseSearchRegion);
        Assert.Equal(Visibility.Visible,restored.SearchRegionOutline.Visibility);
        var toggle = restored.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Limit search region"));
        toggle.IsChecked = false;
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Visibility.Collapsed,restored.SearchRegionOutline.Visibility);
    });

    [Fact]
    public Task BlobCentersCanFeedPointDistance() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName,"blobs.png");
            using var image = new Mat(60,90,MatType.CV_8UC1,Scalar.Black);
            Cv2.Rectangle(image,new Rect(10,20,10,10),Scalar.White,-1);
            Cv2.Rectangle(image,new Rect(45,20,10,10),Scalar.White,-1);
            Assert.True(Cv2.ImWrite(path,image));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.smooth"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Palette.SelectedIndex = 1;
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var blobInput = editor.InputControls.Children.OfType<ComboBox>().Single();
            blobInput.SelectedItem = blobInput.Items.Cast<object>().Single(item => item.ToString() == "image2.outputImage");
            editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var (key,value) in new[] { ("X","80"),("Y","20"),("AngleDegrees","90"),("Scale","1.5") })
                editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,key)).Text = value;
            void AddCenter(int index)
            {
                editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.blob.point"));
                editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
                inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "blob.measurements");
                inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "input.value");
                var selection = editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Mode"));
                selection.SelectedItem = index == 0 ? BlobSelectionMode.Topmost : BlobSelectionMode.Bottommost;
                editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Space")).SelectedItem = BlobSelectionSpace.Fixture;
                Assert.False(editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Index")).IsEnabled);
            }
            AddCenter(0);
            AddCenter(1);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.distance.pixel"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
            inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "blob2.center");
            inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "blob3.center");
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.distance.fixture"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var fixtureInputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
            fixtureInputs[0].SelectedItem = fixtureInputs[0].Items.Cast<object>().Single(item => item.ToString() == "blob2.fixtureCenter");
            fixtureInputs[1].SelectedItem = fixtureInputs[1].Items.Cast<object>().Single(item => item.ToString() == "blob3.fixtureCenter");
            fixtureInputs[2].SelectedItem = fixtureInputs[2].Items.Cast<object>().Single(item => item.ToString() == "input.value");
            Assert.Equal(Visibility.Visible,editor.FixtureDistanceHint.Visibility);
            await editor.RunBlock();
            var result = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "distance");
            Assert.Equal(NodeRunStatus.Completed,result.Status);
            Assert.Contains("distance = 35 px",result.Detail);
            Assert.Contains("distance = 23.3333 part-px",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "distance2").Detail);
            Assert.Equal(Visibility.Visible,editor.EdgePair.Visibility);
            Assert.Equal(35,Math.Abs(editor.EdgePair.X2-editor.EdgePair.X1));
            Assert.Equal(Visibility.Visible,editor.FixtureAxes.Visibility);
            Assert.Equal(1.5,editor.FixtureAxes.RenderTransform.Value.M12,8);
            var session = editor.CaptureSession();
            var restored = new ToolBlockEditor();
            restored.LoadImage(path);
            restored.RestoreSession(session);
            await restored.RunBlock();
            Assert.Contains("distance = 23.3333 part-px",restored.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "distance2").Detail);
            editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(node => node.Id == "blob2");
            Assert.Equal(Visibility.Visible,editor.SelectedPoint.Visibility);
            Assert.Equal(Visibility.Collapsed,editor.EdgePair.Visibility);
            Assert.Equal(Visibility.Visible,editor.FixtureAxes.Visibility);
            var matrix = editor.FixtureAxes.RenderTransform.Value;
            Assert.Equal(0,matrix.M11,8);
            Assert.Equal(1.5,matrix.M12,8);
            Assert.Equal(80.5,matrix.OffsetX,8);
            Assert.Equal(20.5,matrix.OffsetY,8);
            var displayed = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.RecordImageLayer.Source);
            using var shown = ImageViewport.ToPixelMat(displayed);
            using var expected = new Mat();
            using var color = new Mat();
            Cv2.CvtColor(image,color,ColorConversionCodes.GRAY2BGR);
            Cv2.GaussianBlur(color,expected,new OpenCvSharp.Size(3,3),0);
            Assert.Equal(0,Cv2.Norm(expected,shown,NormTypes.L1));
            Assert.Equal(25,Canvas.GetTop(editor.SelectedPoint));
            editor.Steps.SelectedIndex = 0;
            Assert.Equal(Visibility.Collapsed,editor.SelectedPoint.Visibility);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task PosePointPickCompletesAndCancelsWithoutChangingOtherSettings() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        var host = new System.Windows.Window { Content = editor, ShowInTaskbar = false };
        try
        {
            host.Show();
            editor.LoadImage(ImagePath("reference"));
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var (key,value) in new[] { ("X","80"),("Y","20"),("AngleDegrees","90"),("Scale","1.5") })
                editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,key)).Text = value;
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.pose.point"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var input = editor.InputControls.Children.OfType<ComboBox>().Single();
            input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "input.value");
            editor.PickPosePoint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.CompletePointPick(new System.Windows.Point(74.9,25.9)));
            var settings = System.Text.Json.JsonSerializer.Deserialize<PosePointSettings>(editor.Settings.Text)!;
            Assert.Equal(3.333333,settings.X,6);
            Assert.Equal(4,settings.Y,6);
            Assert.False(editor.CompletePointPick(new System.Windows.Point(1,1)));
            string before = editor.Settings.Text;
            editor.PickPosePoint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(host),0,System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            editor.Surface.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Equal(before,editor.Settings.Text);
            Assert.False(editor.CompletePointPick(new System.Windows.Point(1,1)));
            editor.PickPosePoint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.LoadImage(ImagePath("shifted"));
            Assert.False(editor.CompletePointPick(new System.Windows.Point(1,1)));
            Assert.Equal(before,editor.Settings.Text);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PosePointCanBeTaughtFromLocatorAndRetaughtUntilLocatorChanges() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedIndex = 2;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var locator = (RecipeNode)editor.Steps.SelectedItem;
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.TeachRegion(new Rect(12,14,16,16));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.pose.point"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var point = (RecipeNode)editor.Steps.SelectedItem;
        var input = editor.InputControls.Children.OfType<ComboBox>().Single();
        input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "locate.pose");
        Assert.Equal(Visibility.Visible,editor.PickPosePoint.Visibility);
        Assert.Throws<InvalidDataException>(() => editor.TeachPosePointAt(new(36,28)));
        editor.Steps.SelectedItem = locator;
        await editor.RunSelectedTool();
        editor.Steps.SelectedItem = point;
        editor.PickPosePoint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("Click the point",editor.Status.Text);
        editor.TeachPosePointAt(new(36,28));
        var settings = System.Text.Json.JsonSerializer.Deserialize<PosePointSettings>(editor.Settings.Text)!;
        Assert.Equal((24d,14d),(settings.X,settings.Y));
        Assert.Equal(Visibility.Visible,editor.SelectedPoint.Visibility);
        Assert.Equal(36.5,Canvas.GetLeft(editor.SelectedPoint));
        editor.TeachPosePointAt(new(38,30));
        settings = System.Text.Json.JsonSerializer.Deserialize<PosePointSettings>(editor.Settings.Text)!;
        Assert.Equal((26d,16d),(settings.X,settings.Y));
        var before = editor.Settings.Text;
        Assert.Throws<InvalidDataException>(() => editor.TeachPosePointAt(new(-1,0)));
        Assert.Equal(before,editor.Settings.Text);
        editor.Steps.SelectedItem = locator;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Threshold")).Text = "0.81";
        editor.Steps.SelectedItem = point;
        Assert.Throws<InvalidDataException>(() => editor.TeachPosePointAt(new(36,28)));
    });

    [Fact]
    public Task PosePointsCanBeMeasuredAndDisplayed() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var (key,value) in new[] { ("X","80"),("Y","20"),("AngleDegrees","90"),("Scale","1.5") })
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,key)).Text = value;
        void AddPoint(string x,string y)
        {
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.pose.point"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var input = editor.InputControls.Children.OfType<ComboBox>().Single();
            input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "input.value");
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"X")).Text = x;
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Y")).Text = y;
            var pose = new Pose2D(80,20,90) { Scale = 1.5 };
            editor.TeachPosePointAt(pose.ToFrame(new(double.Parse(x),double.Parse(y))));
        }
        AddPoint("3","4");
        AddPoint("6","8");
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.distance.pixel"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
        inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "pose.point");
        inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "pose2.point");
        await editor.RunBlock();
        var result = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "distance");
        Assert.Equal(NodeRunStatus.Completed,result.Status);
        Assert.Contains("distance = 7.5 px",result.Detail);
        editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(node => node.Id == "pose");
        Assert.Equal(Visibility.Visible,editor.SelectedPoint.Visibility);
        Assert.Equal(74.5,Canvas.GetLeft(editor.SelectedPoint),8);
        Assert.Equal(25,Canvas.GetTop(editor.SelectedPoint),8);
        Assert.Equal(Visibility.Visible,editor.FixtureAxes.Visibility);
        Assert.Equal(1.5,editor.FixtureAxes.RenderTransform.Value.M12,8);
    });

    [Fact]
    public Task PointDistanceConnectsCaliperEdgesToPixelLimits() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.Palette.SelectedIndex = 3;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var caliperInputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
        caliperInputs[0].SelectedItem = caliperInputs[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
        caliperInputs[1].SelectedItem = caliperInputs[1].Items.Cast<object>().Single(item => item.ToString() == "input.value");
        editor.TeachRegion(new Rect(36,28,46,10));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.distance.pixel"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var distance = (RecipeNode)editor.Steps.SelectedItem;
        var pointInputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
        pointInputs[0].SelectedItem = pointInputs[0].Items.Cast<object>().Single(item => item.ToString() == "caliper.edge0");
        pointInputs[1].SelectedItem = pointInputs[1].Items.Cast<object>().Single(item => item.ToString() == "caliper.edge1");
        Assert.Equal(Visibility.Collapsed,editor.SettingsPanel.Visibility);
        editor.Palette.SelectedIndex = 4;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var input = editor.InputControls.Children.OfType<ComboBox>().Single();
        input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "distance.distance");
        await editor.RunBlock();
        var rows = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().ToArray();
        Assert.Contains("distance = 20 px",rows.Single(row => row.Step == "distance").Detail);
        Assert.Contains("verdict = OK",rows.Last().Detail);
        editor.Steps.SelectedItem = distance;
        Assert.Equal(Visibility.Visible,editor.EdgePair.Visibility);
        Assert.Equal(20,Math.Abs(editor.EdgePair.X2-editor.EdgePair.X1));
    });

    [Fact]
    public Task RelativeAndStraddleScoringSurvivesStudioSaveAndRun() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.LoadImage(ImagePath("reference"));
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.caliper.center"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
            inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
            inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "input.value");
            editor.TeachRegion(new Rect(36,28,46,10));
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"ExpectedWidth")).Text = "20";
            var enabled = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Score edge patterns"));
            enabled.IsChecked = true;
            enabled.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Type")).SelectedItem = CaliperScoreType.PositionRelative;
            editor.Fields.Children.OfType<Button>().Single(button => Equals(button.Content,"Add scoring method")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var methods = editor.Fields.Children.OfType<ComboBox>().Where(box => Equals(box.Tag,"Type")).ToArray();
            methods[1].SelectedItem = CaliperScoreType.Straddle;
            string path = Path.Combine(folder.FullName,"score.vision.json");
            await editor.SaveTo(path);
            var reopened = new ToolBlockEditor();
            await reopened.LoadBlock(path);
            reopened.LoadImage(ImagePath("reference"));
            reopened.Steps.SelectedIndex = 2;
            var settings = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(reopened.Settings.Text)!;
            Assert.Equal(new[] { CaliperScoreType.PositionRelative, CaliperScoreType.Straddle },settings.Scoring!.Rules.Select(rule => rule.Type));
            await reopened.RunBlock();
            Assert.Equal(NodeRunStatus.Completed,reopened.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "caliper").Status);
            var pattern = Assert.Single(reopened.CaliperPatternTable.Items.Cast<CaliperPatternCandidate>());
            Assert.Equal(2,pattern.ContributingScores.Length);
            Assert.Equal(1,pattern.ContributingScores[1]);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task SingleEdgeCanBeTaughtSavedAndRun() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.LoadImage(ImagePath("reference"));
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.caliper.edge"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
            inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
            inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "input.value");
            editor.TeachRegion(new Rect(36,28,46,10));
            Assert.DoesNotContain(editor.Fields.Children.OfType<ComboBox>(),box => Equals(box.Tag,"PairSelection"));
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"FilterHalfSize")).Text = "8";
            Assert.False(editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Low")).IsEnabled);
            var scoring = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Score edge patterns"));
            scoring.IsChecked = true;
            scoring.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Fields.Children.OfType<Button>().Single(button => Equals(button.Content,"Add scoring method")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2,editor.Fields.Children.OfType<ComboBox>().Count(box => Equals(box.Tag,"Type")));
            editor.Fields.Children.OfType<Button>().First(button => Equals(button.Content,"Remove scoring method")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(editor.Fields.Children.OfType<ComboBox>(),box => Equals(box.Tag,"Type"));
            string path = Path.Combine(folder.FullName,"edge.vision.json");
            await editor.SaveTo(path);
            var reopened = new ToolBlockEditor();
            await reopened.LoadBlock(path);
            reopened.LoadImage(ImagePath("reference"));
            reopened.Steps.SelectedIndex = 2;
            await reopened.RunBlock();
            var record = reopened.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "caliper");
            Assert.Equal(NodeRunStatus.Completed,record.Status);
            Assert.Equal(Visibility.Visible,reopened.SelectedPoint.Visibility);
            Assert.Equal(Visibility.Visible,reopened.CaliperProfileTab.Visibility);
            Assert.Equal(46,reopened.CaliperResponseCurve.Points.Count);
            Assert.Equal("8",reopened.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"FilterHalfSize")).Text);
            Assert.Contains("Selected edge",reopened.CaliperProfileSummary.Text);
            var peaks = reopened.CaliperPeakTable.Items.Cast<CaliperPeak>().ToArray();
            Assert.NotEmpty(peaks);
            var patterns = reopened.CaliperPatternTable.Items.Cast<CaliperPatternCandidate>().ToArray();
            Assert.NotEmpty(patterns);
            Assert.All(patterns,pattern => Assert.InRange(pattern.Score,0,1));
            Assert.Contains(peaks,peak => peak.Polarity == EdgePolarity.DarkToLight);
            var window = reopened.OpenResults("caliper");
            try
            {
                Assert.Equal(peaks,window.CaliperPeakTable.Items.Cast<CaliperPeak>().ToArray());
                Assert.Equal(patterns,window.CaliperPatternTable.Items.Cast<CaliperPatternCandidate>().ToArray());
                reopened.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"MinimumContrast")).Text = "5";
                Assert.Empty(window.CaliperPeakTable.Items);
                Assert.Empty(window.CaliperPatternTable.Items);
            }
            finally { window.Close(); }
            Assert.Equal(Visibility.Collapsed,reopened.CaliperSecondMarker.Visibility);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task PoseOffsetCanTeachAndRunCaliper() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"X")).Text = "12";
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Y")).Text = "14";
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.pose.offset"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var poseInput = editor.InputControls.Children.OfType<ComboBox>().Single();
        poseInput.SelectedItem = poseInput.Items.Cast<object>().Single(item => item.ToString() == "input.value");
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"X")).Text = "4";
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Y")).Text = "2";
        editor.Palette.SelectedIndex = 3;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
        inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
        inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "pose.pose");
        editor.TeachRegion(new Rect(36,28,46,10));
        var settings = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!;
        Assert.Equal((20d,12d),(settings.Roi.X,settings.Roi.Y));
        var pairSelection = editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"PairSelection"));
        var expectedWidth = editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"ExpectedWidth"));
        Assert.True(expectedWidth.IsEnabled);
        pairSelection.SelectedItem = EdgePairSelection.Strongest;
        Assert.False(expectedWidth.IsEnabled);
        Assert.Equal(EdgePairSelection.Strongest,System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!.PairSelection);
        pairSelection.SelectedItem = EdgePairSelection.WidestOrExpected;
        Assert.True(expectedWidth.IsEnabled);
        pairSelection.SelectedItem = EdgePairSelection.Strongest;
        var projection = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Average across scan width"));
        projection.IsChecked = true;
        projection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!.UseProjection);
        var subpixel = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Refine edges to subpixel"));
        subpixel.IsChecked = true;
        subpixel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!.UseSubpixel);
        await editor.RunBlock();
        var result = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "caliper");
        Assert.Equal(NodeRunStatus.Completed,result.Status);
        Assert.Contains("distance = 20",result.Detail);
        Assert.Equal(Visibility.Visible,editor.CaliperProfileTab.Visibility);
        Assert.Equal(46,editor.CaliperProfileCurve.Points.Count);
        Assert.True(editor.CaliperFirstMarker.X1 < editor.CaliperSecondMarker.X1);
        var window = editor.OpenResults("caliper");
        try
        {
            Assert.Equal(Visibility.Visible,window.CaliperProfileTab.Visibility);
            Assert.Equal(editor.CaliperProfileCurve.Points.ToArray(),window.CaliperProfileCurve.Points.ToArray());
            Assert.Equal(editor.CaliperFirstMarker.X1,window.CaliperFirstMarker.X1);
            Assert.Equal(editor.CaliperSecondMarker.X1,window.CaliperSecondMarker.X1);
            Assert.Contains("2 candidates",window.CaliperProfileSummary.Text);
            Assert.Equal(editor.CaliperCandidates.Data.Bounds,window.CaliperCandidates.Data.Bounds);
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Low")).Text = "55";
            Assert.Equal(Visibility.Collapsed,window.CaliperProfileTab.Visibility);
            Assert.Empty(window.CaliperProfileCurve.Points);
            Assert.Null(window.CaliperCandidates.Data);
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"High")).Text = "1200";
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Low")).Text = "1000";
            await editor.RunSelectedTool();
            Assert.Contains(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),row => row.Step == "caliper" && row.Status == NodeRunStatus.Faulted);
            Assert.Equal(Visibility.Visible,window.CaliperProfileTab.Visibility);
            Assert.Equal(Visibility.Visible,editor.CaliperProfileTab.Visibility);
            Assert.Equal(Visibility.Collapsed,editor.CaliperFirstMarker.Visibility);
            Assert.Equal(Visibility.Collapsed,window.CaliperFirstMarker.Visibility);
            Assert.Equal(Visibility.Collapsed,window.CaliperSecondMarker.Visibility);
            Assert.Contains("No edge pair selected",window.CaliperProfileSummary.Text);
            Assert.Contains("0 candidates",window.CaliperProfileSummary.Text);
            Assert.Empty(window.Outputs.Items);
        }
        finally { window.Close(); }
        editor.Steps.SelectedIndex = 0;
        Assert.Equal(Visibility.Collapsed,editor.CaliperProfileTab.Visibility);
    });

    [Fact]
    public Task RotatedCaliperDragUsesFixtureAxes() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var (key,value) in new[] { ("X","80"),("Y","20"),("AngleDegrees","90"),("Scale","1.5") })
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,key)).Text = value;
        editor.Palette.SelectedIndex = 3;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
        inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
        inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "input.value");
        var pose = new Pose2D(80,20,90) { Scale = 1.5 };
        var first = pose.ToFrame(new(4,5));
        var last = pose.ToFrame(new(24,15));
        editor.TeachFixtureDrag(first,last,pose);
        var settings = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!;
        Assert.Equal((4d,5d,20d,10d),(settings.Roi.X,settings.Roi.Y,settings.Roi.Width,settings.Roi.Height));
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        editor.TeachFixtureDrag(last,first,pose);
        var reversed = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!;
        Assert.Equal((4d,5d,20d,10d),(reversed.Roi.X,reversed.Roi.Y,reversed.Roi.Width,reversed.Roi.Height));
        var before = editor.Settings.Text;
        Assert.Throws<InvalidDataException>(() => editor.TeachFixtureDrag(pose.ToFrame(new(0,0)),pose.ToFrame(new(100,100)),pose));
        Assert.Equal(before,editor.Settings.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task CaliperUsesLatestDirectLocatorPoseWhenTeaching() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.LoadImage(ImagePath("reference"));
            editor.Palette.SelectedIndex = 2;
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var locator = (RecipeNode)editor.Steps.SelectedItem;
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.TeachRegion(new Rect(12,14,16,16));
            editor.Settings.Text = System.Text.Json.JsonSerializer.Serialize(new LocatorSettings(12,14,0.8)
                { AngleLimit = 90, AngleStep = 30, MaxScalePercent = 150, ScaleStepPercent = 25 });
            editor.Palette.SelectedIndex = 3;
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var caliper = (RecipeNode)editor.Steps.SelectedItem;
            foreach (var picker in editor.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
            editor.TeachRegion(new Rect(36,28,46,10));
            using var reference = Cv2.ImRead(ImagePath("reference"));
            using var rotated = new Mat();
            Cv2.Rotate(reference,rotated,RotateFlags.Rotate90Clockwise);
            using var matrix = Mat.FromArray(new double[,] { {1.5,0,0},{0,1.5,0} });
            using var enlarged = new Mat();
            Cv2.WarpAffine(rotated,enlarged,matrix,new OpenCvSharp.Size(rotated.Width*2,rotated.Height*2));
            var path = Path.Combine(directory.FullName,"transformed.png");
            Assert.True(Cv2.ImWrite(path,enlarged));
            editor.LoadImage(path);
            editor.Steps.SelectedItem = caliper;
            var message = Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(36,28,46,10)));
            Assert.Contains("Run locate",message.Message);
            editor.Steps.SelectedItem = locator;
            await editor.RunSelectedTool();
            Assert.Contains(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),row => row.Step == "locate" && row.Status == NodeRunStatus.Completed);
            editor.Steps.SelectedItem = caliper;
            var teachX = (int)Math.Round((reference.Height - 1 - 28) * 1.5);
            editor.TeachRegion(new Rect(teachX,54,69,15));
            var settings = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!;
            Assert.InRange(settings.Roi.X,23,25);
            Assert.InRange(settings.Roi.Y,13,15);
            Assert.Equal((46d,10d),(settings.Roi.Width,settings.Roi.Height));
            editor.Steps.SelectedItem = locator;
            editor.Steps.SelectedItem = caliper;
            Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
            editor.TeachRegion(new Rect(teachX,54,69,15));
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task RepeatedCaliperTeachingUsesLocatorPoseUntilLocatorChanges() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedIndex = 2;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.TeachRegion(new Rect(12,14,16,16));
        var locator = (RecipeNode)editor.Steps.SelectedItem;
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.pose.offset"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var poseInput = editor.InputControls.Children.OfType<ComboBox>().Single();
        poseInput.SelectedItem = poseInput.Items.Cast<object>().Single(item => item.ToString() == "locate.pose");
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"X")).Text = "4";
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Y")).Text = "2";
        editor.Palette.SelectedIndex = 3;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var caliper = (RecipeNode)editor.Steps.SelectedItem;
        var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
        inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
        inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "pose.pose");
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(36,28,46,10)));
        editor.Steps.SelectedItem = locator;
        await editor.RunSelectedTool();
        editor.Steps.SelectedItem = caliper;
        editor.TeachRegion(new Rect(36,28,46,10));
        editor.TeachRegion(new Rect(38,30,46,10));
        var settings = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(editor.Settings.Text)!;
        Assert.Equal((22d,14d),(settings.Roi.X,settings.Roi.Y));
        editor.Steps.SelectedItem = locator;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Threshold")).Text = "0.81";
        editor.Steps.SelectedItem = caliper;
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(36,28,46,10)));
    });

    [Fact]
    public Task TeachCaliperUsingLinkedLocatorPose() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.Palette.SelectedIndex = 2;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        producer.TeachRegion(new Rect(12,14,16,16));
        producer.OutputSource.SelectedItem = producer.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "locate.pose");
        producer.OutputName.Text = "FoundPose";
        producer.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var consumer = new ToolBlockEditor();
        consumer.LoadImage(ImagePath("reference"));
        consumer.Palette.SelectedItem = consumer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
        consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        consumer.LinkPose(producer,new BlockPoseLink(0,"FoundPose","input"));
        consumer.Palette.SelectedIndex = 3;
        consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var inputs = consumer.InputControls.Children.OfType<ComboBox>().ToArray();
        inputs[0].SelectedItem = inputs[0].Items.Cast<object>().Single(item => item.ToString() == "image.frame");
        inputs[1].SelectedItem = inputs[1].Items.Cast<object>().Single(item => item.ToString() == "input.value");
        Assert.Throws<InvalidDataException>(() => consumer.TeachRegion(new Rect(36,28,46,10)));
        await producer.RunBlock();
        consumer.TeachRegion(new Rect(36,28,46,10));
        var settings = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(consumer.Settings.Text)!;
        Assert.Equal((24d,14d,46d,10d),(settings.Roi.X,settings.Roi.Y,settings.Roi.Width,settings.Roi.Height));
        consumer.Steps.SelectedIndex = 0;
        consumer.Steps.SelectedItem = consumer.Steps.Items.Cast<RecipeNode>().Single(node => node.TypeId == "dbi.caliper.center");
        Assert.Equal(Visibility.Visible,consumer.Outline.Visibility);
        await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
        var result = consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "caliper");
        Assert.Equal(NodeRunStatus.Completed,result.Status);
        Assert.Contains("distance = 20",result.Detail);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            producer.Settings.Text = System.Text.Json.JsonSerializer.Serialize(new LocatorSettings(12,14,0.8)
                { AngleLimit = 90, AngleStep = 30, MaxScalePercent = 150, ScaleStepPercent = 25 });
            using var reference = Cv2.ImRead(ImagePath("reference"));
            using var rotated = new Mat();
            Cv2.Rotate(reference,rotated,RotateFlags.Rotate90Clockwise);
            using var transform = Mat.FromArray(new double[,] { {1.5,0,0},{0,1.5,0} });
            using var enlarged = new Mat();
            Cv2.WarpAffine(rotated,enlarged,transform,new OpenCvSharp.Size(rotated.Width*2,rotated.Height*2));
            var path = Path.Combine(folder.FullName,"transformed.png");
            Assert.True(Cv2.ImWrite(path,enlarged));
            producer.LoadImage(path);
            consumer.LoadImage(path);
            await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
            result = consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(row => row.Step == "caliper");
            Assert.Equal(NodeRunStatus.Completed,result.Status);
            Assert.Contains("distance = 30 px",result.Detail);
            Assert.Contains("partDistance = 20 part-px",result.Detail);
            var teachX = (int)Math.Round((reference.Height - 1 - 28) * 1.5);
            consumer.TeachRegion(new Rect(teachX,54,69,15));
            var transformedSettings = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(consumer.Settings.Text)!;
            Assert.InRange(transformedSettings.Roi.X,23,25);
            Assert.InRange(transformedSettings.Roi.Y,13,15);
            Assert.Equal((46d,10d),(transformedSettings.Roi.Width,transformedSettings.Roi.Height));
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MissingLinkedBlockResultReportsFaultAndRecovers(bool text) => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        var consumer = new ToolBlockEditor();
        var type = text ? "dbi.input.text" : "dbi.input.number";
        foreach (var editor in new[] { producer,consumer })
        {
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains(type));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        producer.OutputSource.SelectedItem = producer.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "input.value");
        producer.OutputName.Text = "Published";
        producer.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (text) consumer.LinkText(producer,new BlockTextLink(0,"Published","input"));
        else consumer.LinkNumber(producer,new BlockNumberLink(0,"Published","input"));
        Assert.Equal(GraphRunStatus.Faulted,await consumer.RunWorkspaceFrame(CancellationToken.None));
        Assert.Contains("has no",consumer.Status.Text);
        await producer.RunBlock();
        Assert.Equal(GraphRunStatus.Completed,await consumer.RunWorkspaceFrame(CancellationToken.None));
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Status);
    });

    [Fact]
    public Task RemoveWorkspaceBlockUpdatesDependentLinks() => OnDesktop(async () =>
    {
            var image = new ToolBlockEditor();
            var source = new ToolBlockEditor();
            var target = new ToolBlockEditor();
            image.LoadImage(ImagePath("reference"));
            image.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            image.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            await image.RunBlock();
            target.LinkImage(image,image.ImageOutputs(0).First());
            source.Palette.SelectedItem = source.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.text"));
            source.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            source.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Value")).Text = "part-42";
            source.OutputSource.SelectedItem = source.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "input.value");
            source.OutputName.Text = "Code";
            source.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            source.Palette.SelectedItem = source.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.number"));
            source.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            source.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Value")).Text = "7";
            source.OutputSource.SelectedItem = source.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "input2.value");
            source.OutputName.Text = "Quantity";
            source.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            source.Palette.SelectedItem = source.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            source.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            source.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"X")).Text = "42";
            source.OutputSource.SelectedItem = source.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "input3.value");
            source.OutputName.Text = "Position";
            source.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            target.Palette.SelectedItem = target.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.text"));
            target.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            target.LinkText(source,new BlockTextLink(1,"Code","input"));
            target.Palette.SelectedItem = target.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.number"));
            target.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            target.LinkNumber(source,new BlockNumberLink(1,"Quantity","input2"));
            target.Palette.SelectedItem = target.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
            target.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            target.LinkPose(source,new BlockPoseLink(1,"Position","input3"));
            target.RemoveBlockReference(0);
            Assert.Null(target.CaptureSession().ImageLink);
            Assert.Null(target.Preview.Source);
            Assert.Equal(new BlockTextLink(0,"Code","input"),Assert.Single(target.CaptureSession().TextLinks!));
            Assert.Equal(new BlockNumberLink(0,"Quantity","input2"),Assert.Single(target.CaptureSession().NumberLinks!));
            Assert.Equal(new BlockPoseLink(0,"Position","input3"),Assert.Single(target.CaptureSession().PoseLinks!));
            var folder = Directory.CreateTempSubdirectory();
            try
            {
                var path = Path.Combine(folder.FullName,"workspace.json");
                await StudioWorkspace.Capture(path,[],[source,target],1).Write(path);
                var saved = await StudioWorkspace.Read(path);
                var reopenedSource = new ToolBlockEditor();
                var reopenedTarget = new ToolBlockEditor();
                reopenedSource.RestoreSession(saved.Blocks[0]);
                reopenedTarget.RestoreSession(saved.Blocks[1]);
                reopenedTarget.LinkText(reopenedSource,Assert.Single(saved.Blocks[1].TextLinks!));
                reopenedTarget.LinkNumber(reopenedSource,Assert.Single(saved.Blocks[1].NumberLinks!));
                reopenedTarget.LinkPose(reopenedSource,Assert.Single(saved.Blocks[1].PoseLinks!));
                await StudioWorkspace.RunOnce([reopenedSource,reopenedTarget],_ => {},CancellationToken.None);
                var records = reopenedTarget.Records.Items.Cast<ToolBlockEditor.RunRecord>().ToArray();
                Assert.Contains("value = part-42",records.Single(r => r.Step == "input").Detail);
                Assert.Contains("value = 7",records.Single(r => r.Step == "input2").Detail);
                Assert.Contains(new Pose2D(42,0,0).ToString(),records.Single(r => r.Step == "input3").Detail);
            }
            finally { folder.Delete(true); }
            target.RemoveBlockReference(0);
            Assert.Empty(target.CaptureSession().TextLinks!);
            Assert.Empty(target.CaptureSession().NumberLinks!);
            Assert.Empty(target.CaptureSession().PoseLinks!);
            Assert.False(target.HasTextLink("input"));
    });

    [Fact]
    public Task BlobImageLinkReportsRemovedSource() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        await producer.RunBlock();
        var output = producer.ImageOutputs(0).Single(link => !link.Fixture && !link.Unfiltered);
        var consumer = new ToolBlockEditor();
        consumer.LinkImage(producer,output);
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        producer.RemoveTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await consumer.RunBlock();
        Assert.Null(consumer.Preview.Source);
        Assert.Contains("source tool",consumer.Status.Text);
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        await producer.RunBlock();
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
    });

    [Fact]
    public Task RenamedBlobOutputKeepsLink() => OnDesktop(async () =>
    {
        var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>();
        var producer = new ToolBlockEditor(sources);
        producer.LoadImage(ImagePath("reference"));
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        await producer.RunBlock();
        var consumer = new ToolBlockEditor(sources);
        consumer.LinkImage(producer,producer.ImageOutputs(0).Single(link => !link.Unfiltered));
        producer.StepName.Text = "Inspection";
        producer.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await consumer.RunBlock();
        Assert.Contains("Inspection",consumer.Status.Text);
        Assert.Equal("Inspection",consumer.CaptureSession().ImageLink!.Node);
        await producer.RunBlock();
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(path,sources,[producer,consumer],1).Write(path);
            var state = await StudioWorkspace.Read(path);
            var reopenedSources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>(state.ResolveSources(path));
            var reopenedProducer = new ToolBlockEditor(reopenedSources);
            reopenedProducer.RestoreSession(state.Blocks[0]);
            var reopenedConsumer = new ToolBlockEditor(reopenedSources);
            reopenedConsumer.RestoreSession(state.Blocks[1]);
            var link = Assert.IsType<BlockImageLink>(state.Blocks[1].ImageLink);
            Assert.Equal("Inspection",link.Node);
            reopenedConsumer.LinkImage(reopenedProducer,link);
            await StudioWorkspace.RunOnce([reopenedProducer,reopenedConsumer],_ => {},CancellationToken.None);
            Assert.Equal(NodeRunStatus.Completed,reopenedConsumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task RenamingOldProducerDoesNotChangeNewImageLink() => OnDesktop(async () =>
    {
        ToolBlockEditor Producer()
        {
            var editor = new ToolBlockEditor();
            editor.LoadImage(ImagePath("reference"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            return editor;
        }
        var first = Producer();
        var second = Producer();
        await first.RunBlock();
        await second.RunBlock();
        var consumer = new ToolBlockEditor();
        consumer.LinkImage(first,first.ImageOutputs(0).Single(link => !link.Unfiltered));
        consumer.LinkImage(second,second.ImageOutputs(1).Single(link => !link.Unfiltered));
        first.StepName.Text = "OldProducer";
        first.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("blob",consumer.CaptureSession().ImageLink!.Node);
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
    });

    [Fact]
    public Task RenamingFixtureUpdatesAllLinkedBlocks() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.Palette.SelectedIndex = producer.Palette.Items.Count - 1;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in producer.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        await producer.RunBlock();
        var first = new ToolBlockEditor();
        var second = new ToolBlockEditor();
        var link = Assert.Single(producer.ImageOutputs(0));
        first.LinkImage(producer,link);
        second.LinkImage(producer,link);
        producer.StepName.Text = "Alignment";
        producer.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Alignment",first.CaptureSession().ImageLink!.Node);
        Assert.Equal("Alignment",second.CaptureSession().ImageLink!.Node);
        await producer.RunBlock();
        await first.RunBlock();
        await second.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,first.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        Assert.Equal(NodeRunStatus.Completed,second.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
    });

    [Fact]
    public Task RenamingOtherToolLeavesImageLinkUnchanged() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        await producer.RunBlock();
        var consumer = new ToolBlockEditor();
        consumer.LinkImage(producer,producer.ImageOutputs(0).Single(link => !link.Unfiltered));
        producer.Steps.SelectedIndex = 0;
        producer.StepName.Text = "New image";
        producer.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("blob",consumer.CaptureSession().ImageLink!.Node);
        await producer.RunBlock();
        await consumer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
    });

    [Fact]
    public Task RenamingBlobPreservesBothImageOutputKinds() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        await producer.RunBlock();
        var outputs = producer.ImageOutputs(0).ToArray();
        var filtered = new ToolBlockEditor();
        var unfiltered = new ToolBlockEditor();
        filtered.LinkImage(producer,outputs.Single(link => !link.Unfiltered));
        unfiltered.LinkImage(producer,outputs.Single(link => link.Unfiltered));
        producer.StepName.Text = "image";
        producer.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("blob",filtered.CaptureSession().ImageLink!.Node);
        Assert.Equal("blob",unfiltered.CaptureSession().ImageLink!.Node);
        Assert.Contains("unique",producer.Status.Text);
        producer.StepName.Text = "Inspection";
        producer.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.StepName.Text = "Final inspection";
        producer.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Final inspection",filtered.CaptureSession().ImageLink!.Node);
        Assert.False(filtered.CaptureSession().ImageLink!.Unfiltered);
        Assert.Equal("Final inspection",unfiltered.CaptureSession().ImageLink!.Node);
        Assert.True(unfiltered.CaptureSession().ImageLink!.Unfiltered);
        Assert.Null(filtered.Preview.Source);
        Assert.Null(unfiltered.Preview.Source);
        Assert.Contains("before using",filtered.Status.Text);
        Assert.Contains("before using",unfiltered.Status.Text);
        await producer.RunBlock();
        await filtered.RunBlock();
        await unfiltered.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,filtered.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
        Assert.Equal(NodeRunStatus.Completed,unfiltered.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single().Status);
    });

    [Fact]
    public async Task HistogramReadsSixteenBitColorIntensity()
    {
        using var pixels = new Mat(4,4,MatType.CV_16UC3,new Scalar(12000,12000,12000));
        using var frame = Frame.CopyOf(pixels,"color");
        var tool = new HistogramTool();
        var result = await tool.ExecuteAsync(new RecipeNode("histogram","dbi.histogram"),
            new Dictionary<string,object?> { ["frame"] = frame },CancellationToken.None);
        Assert.Equal(12000d,(double)result["mean"]!);
        Assert.Equal(12000d,(double)(int)result["minimum"]!);
    }

    [Fact]
    public async Task RelativeBlobUsesSixteenBitColorLevels()
    {
        using var pixels = new Mat(10,10,MatType.CV_16UC3,new Scalar(1000,1000,1000));
        Cv2.Rectangle(pixels,new Rect(2,2,6,6),new Scalar(5000,5000,5000),-1);
        using var frame = Frame.CopyOf(pixels,"color");
        var settings = new VisionParameters { UseRelativeBlobThreshold = true, BlobThresholdPercent = 50,
            BlurKernelSize = 1, MinArea = 0 };
        var node = new RecipeNode("blob","dbi.blob") { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(settings) };
        var result = await new LegacyBlobGraphTool(() => new BlobTool()).ExecuteAsync(node,
            new Dictionary<string,object?> { ["frame"] = frame },CancellationToken.None);
        Assert.Equal(3000d,(double)result["threshold"]!);
        Assert.Equal(36,Assert.Single((BlobMeasurement[])result["measurements"]!).Area);
    }

    [Theory]
    [InlineData(true,null,false)]
    [InlineData(false,"Line0",false)]
    [InlineData(false,"Line0",true)]
    public Task RestoreCameraSourceWithoutOpeningCamera(bool softwareTrigger,string? triggerSource,bool timeoutDisabled) => OnDesktop(async () =>
    {
        var path = Path.Combine(Path.GetTempPath(),Guid.NewGuid() + ".workspace.json");
        var camera = new CameraSource(new GigECamera("Vendor","Model","42","Inspection","192.0.2.1","001122334455"),"Mono8",5.25,7000,1500,new(16,24,128,96),softwareTrigger,triggerSource,BlackLevel:1.5,Gain:2,TimeoutDisabled:timeoutDisabled);
        try
        {
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>
                { new ImageSet([ImagePath("reference")]),new ImageSet(camera) };
            var editor = new ToolBlockEditor(sources);
            editor.SourceSet.SelectedIndex = 1;
            await StudioWorkspace.Capture(path,sources,[editor],0).Write(path);
            var state = await StudioWorkspace.Read(path);
            var reopened = new ToolBlockEditor(new(state.ResolveSources(path)));
            reopened.RestoreSession(state.Blocks.Single());
            Assert.Equal(camera,((ImageSet)reopened.SourceSet.SelectedItem).Camera);
            Assert.Null(reopened.Preview.Source);
            reopened.SourceSet.SelectedIndex = 0;
            Assert.NotNull(reopened.Preview.Source);
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public async Task GigEVisionDiscoveryReadsCameraIdentityFromUdpAcknowledgement()
    {
        var local = System.Net.IPAddress.Loopback;
        using var camera = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(local,0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var scan = GigEVisionDiscovery.Probe(local,(System.Net.IPEndPoint)camera.Client.LocalEndPoint!,timeout.Token);
        var command = await camera.ReceiveAsync(timeout.Token);
        Assert.Equal(new byte[] { 0x42,1,0,2,0,0,0xff,0xff },command.Buffer);
        await camera.SendAsync(new byte[4],command.RemoteEndPoint,timeout.Token);
        var ack = new byte[256];
        new byte[] { 0,0,0,3,0,248,255,255 }.CopyTo(ack,0);
        Convert.FromHexString("000102030405").CopyTo(ack,18);
        local.GetAddressBytes().CopyTo(ack,44);
        "Manufacturer"u8.CopyTo(ack.AsSpan(80));
        "Model"u8.CopyTo(ack.AsSpan(112));
        "123"u8.CopyTo(ack.AsSpan(224));
        "Inspection"u8.CopyTo(ack.AsSpan(240));
        await camera.SendAsync(ack,command.RemoteEndPoint,timeout.Token);
        Assert.Equal(new GigECamera("Manufacturer","Model","123","Inspection","127.0.0.1","000102030405"),Assert.Single(await scan));
    }

    [Fact]
    public void RecentWorkspacesPersistAcrossSessionsAndIgnoreMissingFiles()
    {
        var folder = Directory.CreateTempSubdirectory();
        var key = @"Software\DBI\VisionKit.Tests\" + Guid.NewGuid();
        try
        {
            var paths = Enumerable.Range(0,12).Select(i => Path.Combine(folder.FullName,$"{i}.workspace.json")).ToArray();
            var first = new RecentWorkspaces(key);
            foreach (var path in paths)
            {
                File.WriteAllText(path,"{}");
                first.Remember(path);
            }
            var reopened = new RecentWorkspaces(key);
            Assert.Equal(paths.Reverse().Take(10),reopened.Read().Select(entry => entry.FilePath));
            reopened.Remember(paths[4]);
            File.Delete(paths[6]);
            var recent = first.Read();
            Assert.Equal(paths[4],recent[0].FilePath);
            Assert.Equal(9,recent.Length);
            Assert.DoesNotContain(recent,entry => entry.FilePath == paths[6]);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key,false);
            folder.Delete(true);
        }
    }

    [Fact]
    public Task ReopenAndRunBlocksLinkedByBlobOutput() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>();
            var producer = new ToolBlockEditor(sources);
            var consumer = new ToolBlockEditor(sources);
            var file = Path.Combine(folder.FullName,"source.png");
            using var pixels = new Mat(24,32,MatType.CV_8UC1,Scalar.Black);
            Cv2.Rectangle(pixels,new Rect(12,8,5,6),Scalar.White,-1);
            Cv2.Rectangle(pixels,new Rect(1,1,3,3),Scalar.White,-1);
            Cv2.ImWrite(file,pixels);
            producer.LoadImage(file);
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            producer.Settings.Text = """{"MinArea":1,"ThresholdValue":127,"BlurKernelSize":1,"UseRoi":true,"RoiX":10,"RoiY":5,"RoiWidth":15,"RoiHeight":15}""";
            var link = new BlockImageLink(0,"blob",false);
            consumer.LinkImage(producer,link);
            var workspace = Path.Combine(folder.FullName,"linked.workspace.json");
            await StudioWorkspace.Capture(workspace,sources,[producer,consumer],3).Write(workspace);
            var state = await StudioWorkspace.Read(workspace);
            Assert.Equal(link,state.Blocks[1].ImageLink);
            producer = new ToolBlockEditor(sources);
            consumer = new ToolBlockEditor(sources);
            producer.RestoreSession(state.Blocks[0]);
            consumer.RestoreSession(state.Blocks[1]);
            consumer.LinkImage(producer,state.Blocks[1].ImageLink!);
            await consumer.RunBlock();
            Assert.Contains("before using its output",consumer.Status.Text);
            var started = new List<int>();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                StudioWorkspace.RunOnce([consumer,producer],started.Add,CancellationToken.None));
            Assert.Equal(new[] { 0 },started);
            started.Clear();
            await StudioWorkspace.RunOnce([producer,consumer],started.Add,CancellationToken.None);
            Assert.Equal(new[] { 0,1 },started);
            var preview = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(consumer.Preview.Source);
            Assert.Equal((32,24),(preview.PixelWidth,preview.PixelHeight));
            var gray = new System.Windows.Media.Imaging.FormatConvertedBitmap(preview,System.Windows.Media.PixelFormats.Gray8,null,0);
            var values = new byte[32*24];
            gray.CopyPixels(values,32,0);
            Assert.Equal(30,values.Count(value => value == 255));
            Assert.Equal(255,values[8*32+12]);
            Assert.Equal(0,values[1*32+1]);
            Assert.NotEmpty(consumer.Records.Items);
            consumer.SourceSet.SelectedIndex = 0;
            Assert.Null(consumer.CaptureSession().ImageLink);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task MeasureShiftedPartInLinkedFixtureCoordinates() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.Palette.SelectedIndex = 2;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        producer.TeachRegion(new Rect(12,14,16,16));
        producer.Palette.SelectedIndex = producer.Palette.Items.Count - 1;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in producer.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        var consumer = new ToolBlockEditor();
        consumer.Palette.SelectedIndex = 3;
        consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in consumer.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        var output = Assert.Single(producer.ImageOutputs(0));
        Assert.Equal("ToolBlock 1.fixture.OutputImage",output.Label);
        await producer.RunBlock();
        consumer.LinkImage(producer,output);
        consumer.TeachRegion(new Rect(36,28,46,10));
        producer.LoadImage(ImagePath("shifted"));
        await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
        var run = consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(r => r.Step == "caliper");
        Assert.Equal(NodeRunStatus.Completed,run.Status);
        Assert.Contains("distance = 20",run.Detail);
        var location = producer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(r => r.Step == "locate");
        var pose = location.Detail.Split("pose = ")[1].Split(", score = ")[0];
        Assert.DoesNotContain(default(Pose2D).ToString(),pose);
        Assert.Contains($"fixturePose = {pose}",consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().First().Detail);

        var folder = Directory.CreateTempSubdirectory();
        try
        {
            producer.Steps.SelectedIndex = 1;
            producer.Settings.Text = System.Text.Json.JsonSerializer.Serialize(new LocatorSettings(12,14,0.8)
                { AngleLimit = 90, AngleStep = 30, MaxScalePercent = 150, ScaleStepPercent = 25 });
            using var reference = Cv2.ImRead(ImagePath("reference"));
            using var rotated = new Mat();
            Cv2.Rotate(reference,rotated,RotateFlags.Rotate90Clockwise);
            using var scale = Mat.FromArray(new double[,] {{1.5,0,0},{0,1.5,0}});
            using var enlarged = new Mat();
            Cv2.WarpAffine(rotated,enlarged,scale,new OpenCvSharp.Size(rotated.Width*2,rotated.Height*2));
            var path = Path.Combine(folder.FullName,"turned.png");
            enlarged.SaveImage(path);
            producer.LoadImage(path);
            await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
            producer.ImageRecords.SelectedItem = producer.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
                .Single(record => record.Label == "LastRun.fixture.OutputImage");
            consumer.ImageRecords.SelectedItem = consumer.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
                .Single(record => record.Label == "Current.InputImage");
            Assert.Equal(Visibility.Visible,producer.FixtureAxes.Visibility);
            Assert.Equal(Visibility.Visible,consumer.FixtureAxes.Visibility);
            var matrix = producer.FixtureAxes.RenderTransform.Value;
            Assert.Equal(matrix,consumer.FixtureAxes.RenderTransform.Value);
            Assert.Equal(0,matrix.M11,8);
            Assert.Equal(1.5,matrix.M12,8);
            Assert.Equal(-1.5,matrix.M21,8);
            Assert.Equal(0,matrix.M22,8);
            var sample = matrix.Transform(new System.Windows.Point(8,-4));
            producer.ImageViewer.ShowPixel(sample);
            consumer.ImageViewer.ShowPixel(sample);
            var inverse = matrix;
            inverse.Invert();
            var partPixel = inverse.Transform(new System.Windows.Point(Math.Floor(sample.X) + 0.5,Math.Floor(sample.Y) + 0.5));
            Assert.Contains($"Fixture ({partPixel.X:0.###}, {partPixel.Y:0.###}) px",producer.ImageViewer.PositionLabel.Text);
            Assert.Equal(producer.ImageViewer.PositionLabel.Text,consumer.ImageViewer.PositionLabel.Text);
            var measured = consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(r => r.Step == "caliper");
            Assert.Contains("distance = 30 px",measured.Detail);
            Assert.Contains("partDistance = 20 part-px",measured.Detail);
            producer.LoadImage(ImagePath("reference"));
            Assert.Equal(Visibility.Collapsed,producer.FixtureAxes.Visibility);
            Assert.DoesNotContain(producer.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>(),r => r.Label == "LastRun.fixture.OutputImage");
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData("dbi.ocr")]
    [InlineData("dbi.barcode")]
    public Task RotatedReaderDragUsesFixtureAxes(string type) => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.input.pose"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var (key,value) in new[] { ("X","80"),("Y","20"),("AngleDegrees","90"),("Scale","1.5") })
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,key)).Text = value;
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.fixture"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var fixture = (RecipeNode)editor.Steps.SelectedItem;
        foreach (var picker in editor.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains(type));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var reader = (RecipeNode)editor.Steps.SelectedItem;
        var input = editor.InputControls.Children.OfType<ComboBox>().Single();
        input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "fixture.outputImage");
        var flag = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Region uses fixture coordinates"));
        flag.IsChecked = true;
        flag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.Steps.SelectedItem = fixture;
        await editor.RunSelectedTool();
        editor.Steps.SelectedItem = reader;
        var pose = new Pose2D(80,20,90) { Scale = 1.5 };
        Assert.Equal(pose,editor.RotatedRegionTeachingPose());
        var first = pose.ToFrame(new(4,5));
        var last = pose.ToFrame(new(24,15));
        editor.TeachFixtureDrag(first,last,pose);
        var settings = System.Text.Json.JsonSerializer.Deserialize<ReaderSettings>(editor.Settings.Text)!;
        Assert.True(settings.UseRoi);
        Assert.Equal(new Rect(4,5,20,10),settings.GetRoiRect());
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        editor.TeachFixtureDrag(last,first,pose);
        Assert.Equal(new Rect(4,5,20,10),System.Text.Json.JsonSerializer.Deserialize<ReaderSettings>(editor.Settings.Text)!.GetRoiRect());
        var before = editor.Settings.Text;
        Assert.Throws<InvalidDataException>(() => editor.TeachFixtureDrag(pose.ToFrame(new(0,0)),pose.ToFrame(new(100,100)),pose));
        Assert.Equal(before,editor.Settings.Text);
    });

    [Theory]
    [InlineData("dbi.ocr")]
    [InlineData("dbi.barcode")]
    public Task TeachReaderRegionOnLinkedFixture(string type) => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.Palette.SelectedIndex = 2;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        producer.TeachRegion(new Rect(12,14,16,16));
        producer.Palette.SelectedIndex = producer.Palette.Items.Count - 1;
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in producer.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        await producer.RunBlock();

        var consumer = new ToolBlockEditor();
        consumer.LinkImage(producer,Assert.Single(producer.ImageOutputs(0)));
        consumer.Palette.SelectedItem = consumer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains(type));
        consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        consumer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        var fixture = consumer.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Region uses fixture coordinates"));
        fixture.IsChecked = true;
        fixture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        consumer.TeachRegion(new Rect(36,28,46,10));
        using var settings = System.Text.Json.JsonDocument.Parse(consumer.Settings.Text);
        Assert.Equal(24,settings.RootElement.GetProperty("RoiX").GetInt32());
        Assert.Equal(14,settings.RootElement.GetProperty("RoiY").GetInt32());
        Assert.Equal(46,settings.RootElement.GetProperty("RoiWidth").GetInt32());
        Assert.Equal(Visibility.Visible,consumer.Outline.Visibility);
        consumer.Steps.SelectedIndex = 0;
        consumer.Steps.SelectedIndex = 1;
        Assert.Equal(Visibility.Visible,consumer.Outline.Visibility);
    });

    [Theory]
    [InlineData("dbi.ocr")]
    [InlineData("dbi.barcode")]
    public Task TeachReaderRegionOnLocalFixture(string type) => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedIndex = 2;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.TeachRegion(new Rect(12,14,16,16));
        editor.Palette.SelectedIndex = editor.Palette.Items.Count - 1;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in editor.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains(type));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedItem = editor.InputControls.Children.OfType<ComboBox>().Single()
            .Items.Cast<object>().Single(item => item.ToString() == "fixture.outputImage");
        var flag = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Region uses fixture coordinates"));
        flag.IsChecked = true;
        flag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(36,28,46,10)));
        editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(n => n.TypeId == "dbi.fixture");
        await editor.RunSelectedTool();
        editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(n => n.TypeId == type);
        editor.TeachRegion(new Rect(36,28,46,10));
        using var settings = System.Text.Json.JsonDocument.Parse(editor.Settings.Text);
        Assert.Equal(24,settings.RootElement.GetProperty("RoiX").GetInt32());
        Assert.Equal(14,settings.RootElement.GetProperty("RoiY").GetInt32());
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        editor.Steps.SelectedIndex = 0;
        editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(n => n.TypeId == type);
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        editor.TeachRegion(new Rect(38,30,44,10));
        using var revised = System.Text.Json.JsonDocument.Parse(editor.Settings.Text);
        Assert.Equal(26,revised.RootElement.GetProperty("RoiX").GetInt32());
        editor.LoadImage(ImagePath("shifted"));
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(38,30,44,10)));
    });

    [Theory]
    [InlineData("dbi.ocr")]
    [InlineData("dbi.barcode")]
    public Task TeachReaderRegionAfterFixtureAndImageProcessing(string type) => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedIndex = 2;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.TeachRegion(new Rect(12,14,16,16));
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.fixture"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var picker in editor.InputControls.Children.OfType<ComboBox>()) picker.SelectedIndex = 1;
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.smooth"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var smooth = (RecipeNode)editor.Steps.SelectedItem;
        var smoothInput = editor.InputControls.Children.OfType<ComboBox>().Single();
        smoothInput.SelectedItem = smoothInput.Items.Cast<object>().Single(item => item.ToString() == "fixture.outputImage");
        editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains(type));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var reader = (RecipeNode)editor.Steps.SelectedItem;
        var readerInput = editor.InputControls.Children.OfType<ComboBox>().Single();
        readerInput.SelectedItem = readerInput.Items.Cast<object>().Single(item => item.ToString() == "image2.outputImage");
        var flag = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Region uses fixture coordinates"));
        flag.IsChecked = true;
        flag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(36,28,46,10)));
        editor.Steps.SelectedItem = smooth;
        await editor.RunSelectedTool();
        editor.Steps.SelectedItem = reader;
        editor.TeachRegion(new Rect(36,28,46,10));
        using (var settings = System.Text.Json.JsonDocument.Parse(editor.Settings.Text))
        {
            Assert.Equal(24,settings.RootElement.GetProperty("RoiX").GetInt32());
            Assert.Equal(14,settings.RootElement.GetProperty("RoiY").GetInt32());
        }
        Assert.Equal(Visibility.Visible,editor.Outline.Visibility);
        editor.TeachRegion(new Rect(38,30,44,10));
        editor.Steps.SelectedItem = smooth;
        editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"KernelSize")).Text = "5";
        editor.Steps.SelectedItem = reader;
        Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(38,30,44,10)));
    });

    [Fact]
    public Task TeachingDialogLabelsImagesAndRestoresSettings() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.ConfigureInspection(ToolBlockEditor.InspectionTasks.Single(t => t.TypeId == "dbi.blob"));
        var recipe = editor.CaptureSession().Recipe;
        var dialog = new TeachingWindow(new InspectionTuner(recipe,"blob"),
            [ImagePath("reference"),ImagePath("wide"),ImagePath("shifted")]) { ShowInTaskbar = false, ShowActivated = false };
        static async Task WaitFor(Func<bool> ready)
        {
            for (int i = 0; i < 500 && !ready(); i++) await Task.Delay(20);
            Assert.True(ready());
        }
        try
        {
            dialog.Show();
            await WaitFor(() => dialog.Table.Items.Count == 3);
            var rows = dialog.Table.Items.Cast<TeachingRow>().ToArray();
            rows[0].Label = rows[2].Label = "OK";
            rows[1].Label = "NG";
            rows[2].Validation = true;
            dialog.TuneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => dialog.Table.IsEnabled);
            Assert.True(dialog.ApplyButton.IsEnabled,dialog.Message.Text);
            Assert.Contains("OK",rows[2].After);
            editor.Settings.Text = dialog.Result!.Settings.ToJsonString();
            var restored = new ToolBlockEditor();
            restored.RestoreSession(editor.CaptureSession());
            Assert.Equal(Visibility.Visible,restored.RestoreTuneButton.Visibility);
            restored.RestoreTuneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.DoesNotContain("AreaRule",restored.Settings.Text);
            rows[2].Label = "NG";
            Assert.False(dialog.ApplyButton.IsEnabled);
            Assert.Null(dialog.Result);
        }
        finally { dialog.Close(); }
    });

    private static Task OnDesktop(Func<Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await test(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
            });
            Dispatcher.Run();
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromMinutes(2));
    }

    [Fact]
    public Task CaliperJobRoundTripsPairSelectionAndRefinement() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        var editor = new InspectionWindow();
        var reopened = new InspectionWindow();
        try
        {
            editor.LoadImage(ImagePath("reference"),true);
            editor.Teach(new Rect(12,14,16,16),true);
            editor.Teach(new Rect(36,28,46,10),false);
            Assert.True(editor.ExpectedWidth.IsEnabled);
            editor.PairSelection.SelectedItem = EdgePairSelection.Strongest;
            Assert.False(editor.ExpectedWidth.IsEnabled);
            editor.UseProjection.IsChecked = true;
            editor.UseSubpixel.IsChecked = true;
            editor.FilterHalfSize.Text = "8";
            string path = Path.Combine(directory.FullName,"job.vision.json");
            await editor.SaveRecipe(path);
            var store = new RecipeStore();
            var original = await store.LoadAsync(path);
            int measureIndex = original.Nodes.FindIndex(node => node.Id == "measure");
            var measure = original.Nodes[measureIndex];
            var savedScan = CaliperInspection.Settings<ScanSettings>(measure) with
            {
                Scoring = new CaliperScoringSettings([new(CaliperScoreType.Position,50,10,0,0,1)])
            };
            original.Nodes[measureIndex] = measure with { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(savedScan) };
            await store.SaveAsync(path,original);
            await reopened.OpenRecipe(path);
            Assert.Equal(EdgePairSelection.Strongest,reopened.PairSelection.SelectedItem);
            Assert.False(reopened.ExpectedWidth.IsEnabled);
            Assert.True(reopened.UseProjection.IsChecked);
            Assert.True(reopened.UseSubpixel.IsChecked);
            Assert.Equal("8",reopened.FilterHalfSize.Text);
            reopened.LoadImage(ImagePath("reference"),false);
            await reopened.RunInspection();
            Assert.Contains("Completed",reopened.Report.Text);
            Assert.Equal(Visibility.Visible,reopened.EdgePair.Visibility);
            string savedAgain = Path.Combine(directory.FullName,"saved-again.vision.json");
            await reopened.SaveRecipe(savedAgain);
            var recipe = await new RecipeStore().LoadAsync(savedAgain);
            var scan = CaliperInspection.Settings<ScanSettings>(recipe.Nodes.Single(n => n.Id == "measure"));
            Assert.Equal(EdgePairSelection.Strongest,scan.PairSelection);
            Assert.True(scan.UseProjection);
            Assert.True(scan.UseSubpixel);
            Assert.Equal(8,scan.FilterHalfSize);
            Assert.Equal(CaliperScoreType.Position,Assert.Single(scan.Scoring!.Rules).Type);
            reopened.PairSelection.SelectedItem = EdgePairSelection.WidestOrExpected;
            Assert.True(reopened.ExpectedWidth.IsEnabled);
        }
        finally { editor.Close(); reopened.Close(); directory.Delete(true); }
    });

    [Fact]
    public Task TeachRelocateReopenAndCompareRunButtonWithSdk() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new InspectionWindow();
            editor.Show();
            editor.LoadImage(ImagePath("reference"),true);
            editor.Teach(new Rect(12,14,16,16),true);
            editor.Teach(new Rect(36,28,46,10),false);
            editor.Direction.SelectedItem = SearchDirection.RightToLeft;
            editor.ExpectedWidth.Text = "20";
            editor.MinimumContrast.Text = "1";
            editor.Low.Text = "42";
            editor.High.Text = "137";
            string path = Path.Combine(directory.FullName,"example.vision.json");
            await editor.SaveRecipe(path);
            editor.Close();
            var moved = directory.CreateSubdirectory("moved");
            string relocated = Path.Combine(moved.FullName,"example.vision.json");
            File.Move(path,relocated);
            var studio = new InspectionWindow();
            studio.Show();
            try
            {
                await studio.OpenRecipe(relocated);
                Assert.Equal("24, 14, 46, 10",studio.Box.Text);
                Assert.Equal(SearchDirection.RightToLeft,studio.Direction.SelectedItem);
                Assert.Equal(("20","1"),(studio.ExpectedWidth.Text,studio.MinimumContrast.Text));
                Assert.Equal(("42","137","18","22"),(studio.Low.Text,studio.High.Text,studio.Minimum.Text,studio.Maximum.Text));
                var recipe = await new RecipeStore().LoadAsync(relocated);
                var sdk = new CaliperInspection();
                foreach (var (name,width,expected,step) in new (string,int?,string,string?)[] {
                    ("shifted",20,"OK",null),("missing",null,"Undetermined","locate"),
                    ("lower",18,"OK",null),("upper",22,"OK",null),("wide",26,"NG",null),
                    ("single-edge",null,"Undetermined","measure"),("outside",null,"Undetermined","measure") })
                {
                    studio.LoadImage(ImagePath(name),false);
                    Assert.DoesNotContain("OK",studio.Report.Text);
                    var button = (Button)LogicalTreeHelper.FindLogicalNode(studio,"RunButton");
                    var invoke = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
                    invoke.Invoke();
                    await studio.Dispatcher.InvokeAsync(() => {},DispatcherPriority.ApplicationIdle);
                    while (!studio.Editor.IsEnabled) await Task.Delay(5);

                    using var pixels = Cv2.ImRead(ImagePath(name));
                    using var frame = Frame.CopyOf(pixels,name);
                    using var result = await sdk.RunAsync(recipe,frame);
                    Assert.Contains(result.Status.ToString(),studio.Report.Text);
                    Assert.Contains(expected,studio.Report.Text);
                    if (name != "missing")
                    {
                        var pose = Assert.IsType<Pose2D>(result.Nodes["locate"].Outputs["pose"]);
                        Assert.Equal(new Pose2D(name == "outside" ? 102 : 42,37,0),pose);
                        Assert.Contains($"({pose.X}, {pose.Y}) px",studio.Report.Text);
                        Assert.Equal(pose.X + 24,Canvas.GetLeft(studio.Measurement));
                        Assert.Equal(pose.Y + 14,Canvas.GetTop(studio.Measurement));
                    }
                    if (step != null)
                    {
                        Assert.Equal(NodeRunStatus.Faulted,result.Nodes[step].Status);
                        Assert.Contains(result.Nodes[step].Diagnostic!,studio.Report.Text);
                        Assert.Empty(result.Nodes["judge"].Outputs);
                        Assert.DoesNotContain("inside",studio.Report.Text);
                        Assert.DoesNotContain("20 px",studio.Report.Text);
                        continue;
                    }
                    var distance = Assert.IsType<Distance>(result.Nodes["measure"].Outputs["distance"]);
                    Assert.Equal((double)width!.Value,distance.Value);
                    Assert.Equal("px",distance.Unit);
                    Assert.Equal(expected,result.Nodes["judge"].Outputs["verdict"]!.ToString());
                    Assert.Contains($"{distance.Value} px",studio.Report.Text);
                    Assert.Contains("[18, 22] px",studio.Report.Text);
                }
                Assert.Equal(4, studio.RunRecords.Items.Count);
                studio.LoadSequence([ImagePath("shifted"), ImagePath("wide")]);
                Assert.Empty(studio.RunRecords.Items);
                Assert.False(studio.PreviousImage.IsEnabled);
                Assert.True(studio.NextImage.IsEnabled);
                await studio.RunInspection();
                Assert.Contains("OK", studio.Report.Text);
                studio.NextImage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(studio.RunRecords.Items);
                Assert.False(studio.NextImage.IsEnabled);
                Assert.Contains("2 / 2", studio.FrameLabel.Text);
                await studio.RunInspection();
                Assert.Contains("NG", studio.Report.Text);
                recipe.Assets.Clear();
                Assert.Contains("locate",Assert.Throws<InvalidDataException>(() => sdk.Validate(recipe)).Message);
            }
            finally { studio.Close(); }
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task ConnectSpecificTerminalsInExpandedToolList() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        var host = new System.Windows.Window { Content = editor, Width = 1050, Height = 700, ShowInTaskbar = false };
        try
        {
            host.Show();
            editor.Palette.SelectedIndex = 3;
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            host.UpdateLayout();
            var source = (RecipeNode)editor.Steps.Items[0];
            var target = (RecipeNode)editor.Steps.Items[1];
            var row = (ListBoxItem)editor.Steps.ItemContainerGenerator.ContainerFromIndex(1);
            var expander = FindExpander(row)!;
            expander.IsExpanded = true;
            var sourceExpander = FindExpander((ListBoxItem)editor.Steps.ItemContainerGenerator.ContainerFromIndex(0))!;
            sourceExpander.IsExpanded = true;
            var inputs = (StackPanel)expander.Content;
            var otherBlock = new ToolBlockEditor();
            var otherImage = (RecipeNode)otherBlock.Steps.Items[0];
            Assert.Equal(source, otherImage);
            Assert.False(editor.ConnectTerminals(otherImage,"fixturePose",target,"pose"));
            Assert.True(editor.ConnectTerminals(source,null,target,null));
            Assert.Contains(inputs.Children.OfType<TextBlock>(),text => text.Text.EndsWith("image.frame"));
            editor.InputControls.Children.OfType<ComboBox>().First().SelectedIndex = 0;
            Assert.True(editor.ConnectTerminals(source,"fixturePose",target,"pose"));
            Assert.False(editor.ConnectTerminals(source,"frame",target,"pose"));
            Assert.Contains(inputs.Children.OfType<TextBlock>(),text => text.Text.Contains("pose   ← image.fixturePose"));
            host.UpdateLayout();
            var wires = (System.Windows.Shapes.Path)editor.Steps.Template.FindName("ConnectionLines",editor.Steps);
            await host.Dispatcher.InvokeAsync(() => {},DispatcherPriority.ApplicationIdle);
            var sourceLabel = ((StackPanel)sourceExpander.Content).Children.OfType<TextBlock>().Single(t => t.Text.EndsWith("fixturePose"));
            var start = System.Windows.Media.PathGeometry.CreateFromGeometry(wires.Data).Figures[0].StartPoint;
            Assert.Equal(sourceLabel.TranslatePoint(new(sourceLabel.ActualWidth + 2,sourceLabel.ActualHeight / 2),wires),start);
            editor.Steps.Height = 65;
            host.UpdateLayout();
            var scroll = (ScrollViewer)editor.Steps.Template.FindName("PortScroll",editor.Steps);
            var before = wires.TranslatePoint(start,scroll);
            scroll.ScrollToVerticalOffset(30);
            host.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
            Assert.Equal(before.Y - scroll.VerticalOffset,wires.TranslatePoint(start,scroll).Y,5);
            sourceExpander.IsExpanded = false;
            host.UpdateLayout();
            Assert.Null(wires.Data);
            sourceExpander.IsExpanded = true;
            host.UpdateLayout();
            Assert.NotNull(wires.Data);
            editor.InputControls.Children.OfType<ComboBox>().Last().SelectedIndex = 0;
            host.UpdateLayout();
            Assert.Null(wires.Data);
            Assert.DoesNotContain(inputs.Children.OfType<TextBlock>(),text => text.Text.Contains("image.fixturePose"));
            Assert.True(editor.ConnectTerminals(source,"fixturePose",target,"pose"));
            Assert.True(editor.ConnectTerminals(source,"frame",target,"frame"));
            editor.Settings.Text = System.Text.Json.JsonSerializer.Serialize(new ScanSettings(
                Region.Rectangle("scan",-100,-100,30,8) with { Space = CoordinateSpace.Part },SearchDirection.LeftToRight,50,150));
            editor.LoadImage(ImagePath("reference"));
            await editor.RunBlock();
            var outcome = (TextBlock)((StackPanel)expander.Header).Children[1];
            Assert.Equal("Faulted",outcome.Text);
            Assert.Contains("outside",((StackPanel)expander.Header).ToolTip.ToString());
            Assert.Equal("Completed",((TextBlock)((StackPanel)sourceExpander.Header).Children[1]).Text);
            var outputTip = ((StackPanel)sourceExpander.Content).Children.OfType<TextBlock>()
                .Single(t => t.Text.EndsWith("fixturePose")).ToolTip.ToString();
            Assert.Contains($"Last value: {default(Pose2D)}",outputTip);
            Assert.Contains(inputs.Children.OfType<TextBlock>(),t => t.ToolTip.ToString()!.Contains($"Source value: {default(Pose2D)}"));
            editor.LoadImage(ImagePath("shifted"));
            Assert.Equal("",outcome.Text);
            Assert.DoesNotContain(inputs.Children.OfType<TextBlock>(),t => t.ToolTip.ToString()!.Contains("Source value"));
        }
        finally { host.Close(); }
        static Expander? FindExpander(DependencyObject parent)
        {
            if (parent is Expander expander) return expander;
            for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
                if (FindExpander(System.Windows.Media.VisualTreeHelper.GetChild(parent,index)) is {} found) return found;
            return null;
        }
    });

    [Fact]
    public Task AuthorConnectSaveAndRunToolBlock() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "count.vision.json");
            var editor = new ToolBlockEditor();
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var source = Assert.Single(editor.InputControls.Children.OfType<ComboBox>());
            source.SelectedIndex = 1;
            editor.Settings.Text = """{"MinArea":10,"ThresholdValue":127}""";
            editor.OutputSource.SelectedItem = editor.OutputSource.Items.Cast<object>().Single(o => o.ToString() == "blob.count");
            editor.OutputName.Text = "PartCount";
            editor.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await editor.SaveTo(path);
            var recipe = await new RecipeStore().LoadAsync(path);
            Assert.Equal(new RecipeOutput("PartCount","blob","count"),Assert.Single(recipe.Outputs));
            Assert.Equal(new RecipeLink("image","frame","blob","frame"), Assert.Single(recipe.Links));
            Assert.Equal(10, recipe.Nodes[1].Parameters!.Value.GetProperty("MinArea").GetInt32());
            var reopened = new ToolBlockEditor();
            await reopened.LoadBlock(path);
            reopened.LoadImage(ImagePath("reference"));
            await reopened.RunBlock();
            var blob = reopened.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(r => r.Step == "blob");
            Assert.Equal(NodeRunStatus.Completed,blob.Status);
            Assert.Matches(@"count = [1-9]",blob.Detail);
            using var pixels = Cv2.ImRead(ImagePath("reference"));
            using var frame = Frame.CopyOf(pixels,"reference");
            using var sdk = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
            Assert.Equal(sdk.Nodes["blob"].Outputs["count"],sdk.Outputs["PartCount"]);
            var published = Assert.Single(reopened.BlockOutputs.Items.Cast<ToolBlockEditor.BlockOutputRow>());
            Assert.Equal(("PartCount","blob.count",sdk.Outputs["PartCount"]!.ToString()),(published.Name,published.Source,published.Value));
            var judge = new ToolBlockEditor();
            judge.Palette.SelectedIndex = judge.Palette.Items.Count - 3;
            judge.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            judge.Palette.SelectedIndex = judge.Palette.Items.Count - 2;
            judge.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            judge.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            judge.Settings.Text = """{"Minimum":1,"Maximum":10000}""";
            await judge.RunBlock();
            Assert.Contains("verdict = NG",judge.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            judge.LinkNumber(reopened,new(0,"PartCount","input"));
            reopened.Steps.SelectedItem = reopened.Steps.Items.Cast<RecipeNode>().Single(n => n.Id == "blob");
            reopened.StepName.Text = "Inspection";
            reopened.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new RecipeOutput("PartCount","Inspection","count"),Assert.Single(reopened.CaptureSession().Recipe.Outputs));
            await StudioWorkspace.RunOnce([reopened,judge],_ => {},CancellationToken.None);
            Assert.Contains("verdict = OK",judge.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            reopened.Settings.Text = """{"MinArea":10,"ThresholdValue":126}""";
            Assert.Null(judge.Records.ItemsSource);
            await StudioWorkspace.RunOnce([reopened,judge],_ => {},CancellationToken.None);
            Assert.Contains("verdict = OK",judge.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            var workspacePath = Path.Combine(directory.FullName,"counts.workspace.json");
            await StudioWorkspace.Capture(workspacePath,[new ImageSet([ImagePath("reference")])],[reopened,judge],3).Write(workspacePath);
            var state = await StudioWorkspace.Read(workspacePath);
            Assert.Equal(new BlockNumberLink(0,"PartCount","input"),Assert.Single(state.Blocks[1].NumberLinks!));
            var judgePath = Path.Combine(directory.FullName,"limits.vision.json");
            await judge.SaveTo(judgePath);
            var numericRecipe = await new RecipeStore().LoadAsync(judgePath);
            using var external = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunWithNumberInputsAsync(
                numericRecipe,new Dictionary<string,double> { ["input"] = Convert.ToDouble(sdk.Outputs["PartCount"]) });
            Assert.Equal(Verdict.OK,external.Nodes["tolerance"].Outputs["verdict"]);
            judge.UnlinkNumber("input");
            await judge.RunBlock();
            Assert.Contains("verdict = NG",judge.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            reopened.Settings.Text = """{"MinArea":10,"ThresholdValue":127}""";
            Assert.Contains("verdict = NG",judge.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            reopened.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && !reopened.Status.Text.StartsWith("Run 2"); i++) await Task.Delay(5);
            Assert.False(reopened.EditorDock.IsEnabled);
            reopened.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && !reopened.EditorDock.IsEnabled; i++) await Task.Delay(5);
            Assert.True(reopened.EditorDock.IsEnabled);
            Assert.Contains("Stopped",reopened.Status.Text);
            source.SelectedIndex = 0;
            await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveTo(path));
            Assert.Single((await new RecipeStore().LoadAsync(path)).Links);
        }
        finally { directory.Delete(true); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task InspectBlobImageRecordWithoutChangingEditedStep(bool darkForeground) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"blob.png");
            using var pixels = new Mat(24,32,MatType.CV_8UC1,Scalar.Black);
            Cv2.Rectangle(pixels,new Rect(12,8,5,6),Scalar.White,-1);
            Cv2.Rectangle(pixels,new Rect(13,9,1,2),Scalar.Black,-1);
            Cv2.Rectangle(pixels,new Rect(21,15,2,2),Scalar.White,-1);
            Cv2.Rectangle(pixels,new Rect(20,7,1,3),Scalar.White,-1);
            if (darkForeground) Cv2.BitwiseNot(pixels,pixels);
            Cv2.ImWrite(path,pixels);
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = $$"""{"MinArea":1,"ThresholdType":{{(darkForeground ? 1 : 0)}},"ThresholdValue":127,"BlurKernelSize":1,"UseRoi":true,"RoiX":10,"RoiY":5,"RoiWidth":15,"RoiHeight":15}""";
            editor.Steps.SelectedIndex = 0;
            await editor.RunBlock();
            ToolBlockEditor.ImageRecord Record(string label) =>
                editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>().Single(r => r.Label == label);
            byte[] MaskPixels(string label)
            {
                editor.ImageRecords.SelectedItem = Record(label);
                Assert.Equal(Visibility.Visible,editor.RecordBackground.Visibility);
                Assert.Equal(10,Canvas.GetLeft(editor.RecordImageLayer));
                Assert.Equal(5,Canvas.GetTop(editor.RecordImageLayer));
                var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.RecordImageLayer.Source);
                Assert.Equal((15,15),(bitmap.PixelWidth,bitmap.PixelHeight));
                var values = new byte[225];
                bitmap.CopyPixels(values,15,0);
                var saved = Path.Combine(folder.FullName,"mask.png");
                editor.ImageViewer.SavePixels(saved);
                using var restored = Cv2.ImRead(saved,ImreadModes.Unchanged);
                Assert.Equal(pixels.Size(),restored.Size());
                using var roi = new Mat(restored,new Rect(10,5,15,15));
                Assert.Equal(Cv2.CountNonZero(roi),Cv2.CountNonZero(restored));
                for (int y = 0; y < 15; y++)
                    for (int x = 0; x < 15; x++) Assert.Equal(values[y*15+x],roi.At<byte>(y,x));
                return values;
            }
            var sourceImage = editor.Preview.Source;
            void Toggle(CheckBox box,bool value)
            {
                box.IsChecked = value;
                box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void VerifyBlobGraphics()
            {
                var boxes = Assert.IsType<System.Windows.Media.GeometryGroup>(editor.BlobBoxes.Data);
                Assert.Equal(2,boxes.Children.Count);
                Assert.Equal(new System.Windows.Rect(12,8,5,6),boxes.Children[0].Bounds);
                var marks = Assert.IsType<System.Windows.Media.GeometryGroup>(editor.BlobCenters.Data);
                Assert.Equal(4,marks.Children.Count);
                var horizontal = Assert.IsType<System.Windows.Media.LineGeometry>(marks.Children[0]);
                Assert.Equal(394d / 28 + 0.5,(horizontal.StartPoint.X + horizontal.EndPoint.X)/2,6);
                Assert.Equal(296d / 28 + 0.5,horizontal.StartPoint.Y,6);
            }
            var filteredPixels = MaskPixels("LastRun.blob.BlobImage");
            editor.ImageViewer.ShowPixel(new(20.5,7.5));
            Assert.Equal("X 20   Y 7   Gray 0",editor.ImageViewer.PositionLabel.Text);
            Toggle(editor.ShowBlobBox,true);
            Toggle(editor.ShowBlobCenter,true);
            Toggle(editor.ShowBlobBoundary,false);
            Assert.Equal(Visibility.Collapsed,editor.BlobContours.Visibility);
            VerifyBlobGraphics();
            var allPixels = MaskPixels("LastRun.blob.BlobImageUnfiltered");
            editor.ImageViewer.ShowPixel(new(20.5,7.5));
            Assert.Equal("X 20   Y 7   Gray 255",editor.ImageViewer.PositionLabel.Text);
            editor.ImageViewer.ShowPixel(new(1,1));
            Assert.Equal("X 1   Y 1   Gray 0",editor.ImageViewer.PositionLabel.Text);
            Assert.Equal(32,filteredPixels.Count(p => p == 255));
            Assert.Equal(35,allPixels.Count(p => p == 255));
            editor.Steps.SelectedIndex = 1;
            editor.BinaryMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.BinaryMode.IsChecked);
            Assert.Equal(Visibility.Collapsed,editor.GraphicsLayer.Visibility);
            editor.ImageViewer.ShowPixel(new(20.5,7.5));
            Assert.Equal("X 20   Y 7   Gray 255",editor.ImageViewer.PositionLabel.Text);
            editor.MaskMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.ImageViewer.ShowPixel(new(20.5,7.5));
            Assert.Equal("X 20   Y 7   Gray 0",editor.ImageViewer.PositionLabel.Text);
            editor.OverlayMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Visible,editor.GraphicsLayer.Visibility);
            Assert.Equal(10,Canvas.GetLeft(editor.MaskOverlay));
            Assert.Equal(5,Canvas.GetTop(editor.MaskOverlay));
            var overlay = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.MaskOverlay.Source);
            var rgba = new byte[225*4];
            overlay.CopyPixels(rgba,15*4,0);
            Assert.Equal(filteredPixels.Select(p => p != 0),Enumerable.Range(0,225).Select(i => rgba[i*4+3] != 0));
            Assert.Same(sourceImage,editor.Preview.Source);
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            Assert.True(editor.OverlayMode.IsChecked);
            Assert.NotNull(editor.MaskOverlay.Source);
            Assert.NotSame(overlay,editor.MaskOverlay.Source);
            editor.Steps.SelectedIndex = 0;
            Assert.Null(editor.MaskOverlay.Source);
            editor.ImageRecords.SelectedItem = Record("LastRun.blob.BlobImageUnfiltered");
            Assert.Equal(0,filteredPixels[2 * 15 + 10]);
            Assert.Equal(255,allPixels[2 * 15 + 10]);
            Assert.Equal(0,allPixels[4 * 15 + 3]);
            await editor.RunBlock();
            Assert.Equal(allPixels,MaskPixels("LastRun.blob.BlobImageUnfiltered"));
            editor.ImageRecords.SelectedItem = Record("LastRun.blob.InputImage");
            Assert.Equal(0,editor.Steps.SelectedIndex);
            VerifyBlobGraphics();
            Assert.Equal(Visibility.Visible,editor.BlobTab.Visibility);
            var rows = editor.BlobResults.Items.Cast<BlobMeasurement>().ToArray();
            Assert.Equal(2,rows.Length);
            Assert.Equal(28,rows[0].Area);
            Assert.Equal(394d / 28,rows[0].CenterX,6);
            Assert.Equal(296d / 28,rows[0].CenterY,6);
            Assert.Equal(4,rows[1].Area);
            Assert.NotEqual(rows[0].Id,rows[1].Id);
            void IncludeExcluded(bool enabled)
            {
                editor.IncludeExcludedBlobs.IsChecked = enabled;
                editor.IncludeExcludedBlobs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            var run = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last();
            Assert.Contains("count = 2",run.Detail);
            IncludeExcluded(true);
            var allRows = editor.BlobResults.Items.Cast<BlobMeasurement>().ToArray();
            Assert.Equal(3,allRows.Length);
            var excluded = Assert.Single(allRows,row => !row.Included);
            Assert.Equal((3,20d,8d),(excluded.Area,excluded.CenterX,excluded.CenterY));
            Assert.Equal(3,allRows.Select(row => row.Id).Distinct().Count());
            editor.IncludeHoles.IsChecked = true;
            editor.IncludeHoles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var withHoles = editor.BlobResults.Items.Cast<BlobMeasurement>().ToArray();
            Assert.Equal(4,withHoles.Length);
            Assert.Equal(4,withHoles.Select(row => row.Id).Distinct().Count());
            var hole = Assert.Single(withHoles,row => row.ConnectivityLabel == BlobConnectivityLabel.Hole);
            Assert.Equal((2,13d,9.5d),(hole.Area,hole.CenterX,hole.CenterY));
            editor.BlobResults.SelectedItem = hole;
            Assert.Equal(new System.Windows.Rect(13.5,9.5,0,1),Assert.IsType<System.Windows.Media.StreamGeometry>(editor.SelectedContour.Data).Bounds);
            editor.IncludeHoles.IsChecked = false;
            editor.IncludeHoles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.BlobResults.SelectedItem = excluded;
            Assert.Equal(new System.Windows.Rect(20.5,7.5,0,2),Assert.IsType<System.Windows.Media.StreamGeometry>(editor.SelectedContour.Data).Bounds);
            IncludeExcluded(false);
            Assert.Null(editor.SelectedContour.Data);
            Assert.Equal(rows,editor.BlobResults.Items.Cast<BlobMeasurement>().ToArray());
            Assert.Same(run,editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last());
            editor.BlobResults.SelectedIndex = 0;
            Assert.Equal(new System.Windows.Rect(12.5,8.5,4,5),Assert.IsType<System.Windows.Media.StreamGeometry>(editor.SelectedContour.Data).Bounds);
            editor.BlobResults.SelectedIndex = 1;
            editor.ShowBlob.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.ImageTab.IsSelected);
            Assert.Equal(new System.Windows.Rect(21.5,15.5,1,1),Assert.IsType<System.Windows.Media.StreamGeometry>(editor.SelectedContour.Data).Bounds);
            editor.ImageRecords.SelectedItem = Record("Current.InputImage");
            Assert.Null(editor.BlobContours.Data);
            Assert.Null(editor.BlobCenters.Data);
            Assert.Null(editor.BlobBoxes.Data);
            Assert.Null(editor.SelectedContour.Data);
            Assert.Equal(Visibility.Collapsed,editor.BlobTab.Visibility);
            editor.ImageRecords.SelectedItem = Record("LastRun.blob.InputImage");
            await editor.RunBlock();
            Assert.Equal("LastRun.blob.InputImage",((ToolBlockEditor.ImageRecord)editor.ImageRecords.SelectedItem).Label);
            editor.LoadImage(ImagePath("reference"));
            Assert.DoesNotContain(editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>(),r => r.Node != null);
            Assert.Null(editor.BlobContours.Data);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task RelativeBlobThresholdFollowsBrightnessWithinRegion() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"MinArea":0,"BlurKernelSize":1,"UseRoi":true,"RoiX":2,"RoiY":1,"RoiWidth":10,"RoiHeight":10}""";
            editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"BlobSegmentation")).SelectedIndex = 1;
            TextBox Field(string tag) => editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,tag));
            Field("BlobThresholdPercent").Text = "25";
            var recipe = Path.Combine(folder.FullName,"relative.vision.json");
            await editor.SaveTo(recipe);
            Field("BlobLeftTailPercent").Text = "95";
            await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveTo(recipe));
            await editor.LoadBlock(recipe);
            editor.Steps.SelectedIndex = 1;
            Assert.False(Field("ThresholdValue").IsEnabled);
            foreach (int shift in new[] { 0,80 })
            {
                using var pixels = new Mat(15,20,MatType.CV_8UC1,Scalar.White);
                using var roi = new Mat(pixels,new Rect(2,1,10,10));
                roi.SetTo(Scalar.All(20 + shift));
                Cv2.Rectangle(roi,new Rect(2,2,6,6),Scalar.All(100 + shift),-1);
                roi.Set<byte>(0,0,0);
                roi.Set<byte>(3,3,255);
                var image = Path.Combine(folder.FullName,$"levels-{shift}.png");
                Cv2.ImWrite(image,pixels);
                editor.LoadImage(image);
                await editor.RunBlock();
                var record = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last();
                Assert.Contains($"threshold = {40 + shift}",record.Detail);
                Assert.Equal(36,Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>()).Area);
            }
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PrincipalBlobBoxUsesPixelMass(bool weighted) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var pixels = new Mat(12,15,MatType.CV_8UC1,Scalar.Black);
            // Equal horizontal and vertical arms. Reducing the vertical arm's mass rotates the major axis.
            pixels.Set<byte>(6,7,200);
            for (int i = 1; i <= 3; i++)
            {
                pixels.Set<byte>(6,7+i,200);
                pixels.Set<byte>(6-i,7,weighted ? (byte)50 : (byte)200);
            }
            var path = Path.Combine(folder.FullName,"arms.png");
            Cv2.ImWrite(path,pixels);
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = $$"""{"MinArea":0,"BlurKernelSize":1,"UseRoi":true,"RoiX":5,"RoiY":2,"RoiWidth":7,"RoiHeight":6,"BlobUnitWeightLevel":{{(weighted ? 200 : 0)}}}""";
            await editor.RunBlock();
            var row = Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>());
            // Moments relative to the junction: sum(x*y)=0, sum(x)=6, sum(y)=-6*w.
            double w = weighted ? 0.25 : 1;
            double mass = 4 + 3*w;
            double xx = 14 - 36/mass, yy = 14*w - 36*w*w/mass, xy = 36*w/mass;
            double expected = 0.5 * Math.Atan2(2*xy,xx-yy)*180/Math.PI;
            Assert.Equal(expected,row.PrincipalAngle,6);
            editor.ShowPrincipalBox.IsChecked = true;
            editor.ShowPrincipalBox.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var boxes = Assert.IsType<System.Windows.Media.GeometryGroup>(editor.PrincipalBoxes.Data);
            var box = Assert.IsType<System.Windows.Media.RectangleGeometry>(Assert.Single(boxes.Children));
            Assert.Equal(expected,Assert.IsType<System.Windows.Media.RotateTransform>(box.Transform).Angle,6);
            foreach (var p in new[] { new System.Windows.Point(10.5,6.5),new System.Windows.Point(7.5,3.5) })
                Assert.True(box.FillContains(p));
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task DynamicBlobThresholdSeparatesIntensityClusters(bool wide,bool dark) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"MinArea":0,"BlurKernelSize":1,"UseRoi":true,"RoiX":2,"RoiY":1,"RoiWidth":5,"RoiHeight":2}""";
            ComboBox Picker(string tag) => editor.Fields.Children.OfType<ComboBox>().Single(c => Equals(c.Tag,tag));
            Picker("BlobSegmentation").SelectedItem = "Hard dynamic threshold";
            Picker("BlobPolarity").SelectedIndex = dark ? 1 : 0;
            var path = Path.Combine(folder.FullName,"dynamic.vision.json");
            await editor.SaveTo(path);
            await editor.LoadBlock(path);
            editor.Steps.SelectedIndex = 1;
            Assert.Equal("Hard dynamic threshold",Picker("BlobSegmentation").SelectedItem);
            foreach (int offset in new[] { 0,30 })
            {
                using var pixels = new Mat(8,12,wide ? MatType.CV_16UC1 : MatType.CV_8UC1,Scalar.White);
                int[] levels = [12,16,19,144,151];
                int origin = wide ? 32000 : 0;
                for (int i = 0; i < levels.Length; i++)
                {
                    using var column = new Mat(pixels,new Rect(2+i,1,1,2));
                    column.SetTo(Scalar.All(origin + levels[i] + offset));
                }
                var image = Path.Combine(folder.FullName,$"bimodal-{offset}.png");
                Cv2.ImWrite(image,pixels);
                editor.LoadImage(image);
                await editor.RunBlock();
                Assert.Contains($"threshold = {origin + 19 + offset}",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
                var blob = Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>());
                Assert.Equal(dark ? 6 : 4,blob.Area);
                Assert.Equal(dark ? 3 : 5.5,blob.CenterX,6);
            }
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task SoftFixedBlobThresholdInterpolatesEdgeWeights(bool wide,bool dark) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            int scale = wide ? 200 : 1;
            int low = 20 * scale, high = 120 * scale;
            using var pixels = new Mat(4,8,wide ? MatType.CV_16UC1 : MatType.CV_8UC1,Scalar.All(dark ? high : low));
            for (int i = 0; i < 3; i++)
            {
                using var column = new Mat(pixels,new Rect(i + 2,1,1,2));
                int numerator = new[] { 125,75,25 }[i] * scale;
                column.SetTo(Scalar.All(dark ? Math.Max(0,high - numerator) : low + numerator));
            }
            var image = Path.Combine(folder.FullName,"edges.png");
            Cv2.ImWrite(image,pixels);
            var editor = new ToolBlockEditor();
            editor.LoadImage(image);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"MinArea":3.9,"MaxArea":4.1,"BlurKernelSize":1}""";
            ComboBox Picker(string tag) => editor.Fields.Children.OfType<ComboBox>().Single(c => Equals(c.Tag,tag));
            TextBox Field(string tag) => editor.Fields.Children.OfType<TextBox>().Single(c => Equals(c.Tag,tag));
            Picker("BlobSegmentation").SelectedIndex = 2;
            Picker("BlobPolarity").SelectedIndex = dark ? 1 : 0;
            Field("BlobSoftLow").Text = low.ToString();
            Field("BlobSoftHigh").Text = high.ToString();
            var path = Path.Combine(folder.FullName,"soft.vision.json");
            await editor.SaveTo(path);
            Field("BlobSoftHigh").Text = low.ToString();
            await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveTo(path));
            await editor.LoadBlock(path);
            editor.Steps.SelectedIndex = 1;
            Assert.Equal(2,Picker("BlobSegmentation").SelectedIndex);
            await editor.RunBlock();
            var blob = Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>());
            Assert.Equal(6,blob.Area);
            Assert.Equal(4d,blob.MeasuredArea,6);
            Assert.Equal(2.625,blob.CenterX,6);
            Assert.Equal(1.5,blob.CenterY,6);
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task RelativeSoftBlobRetainsWeightedAreaAcrossBrightness(bool wide,bool dark) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"MinArea":2.49,"MaxArea":2.51,"BlurKernelSize":1,"UseRoi":true,"RoiX":1,"RoiY":1,"RoiWidth":5,"RoiHeight":1}""";
            ComboBox Picker(string tag) => editor.Fields.Children.OfType<ComboBox>().Single(c => Equals(c.Tag,tag));
            TextBox Field(string tag) => editor.Fields.Children.OfType<TextBox>().Single(c => Equals(c.Tag,tag));
            Picker("BlobSegmentation").SelectedIndex = 4;
            Picker("BlobPolarity").SelectedIndex = dark ? 1 : 0;
            Field("BlobSoftSteps").Text = "4";
            var path = Path.Combine(folder.FullName,"relative-soft.vision.json");
            await editor.SaveTo(path);
            Field("BlobSoftHighPercent").Text = "20";
            await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveTo(path));
            await editor.LoadBlock(path);
            editor.Steps.SelectedIndex = 1;
            Assert.Equal(4,Picker("BlobSegmentation").SelectedIndex);
            foreach (int offset in new[] { 0,40 })
            {
                using var pixels = new Mat(4,8,wide ? MatType.CV_16UC1 : MatType.CV_8UC1,Scalar.White);
                int[] levels = [0,20,52,88,100];
                for (int x = 0; x < levels.Length; x++)
                {
                    using var sample = new Mat(pixels,new Rect(1+x,1,1,1));
                    sample.SetTo(Scalar.All((offset + (dark ? 100-levels[x] : levels[x])) * (wide ? 311 : 1)));
                }
                var image = Path.Combine(folder.FullName,$"weighted-{offset}.png");
                Cv2.ImWrite(image,pixels);
                editor.LoadImage(image);
                await editor.RunBlock();
                var blob = Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>());
                Assert.Equal(2.5,blob.MeasuredArea,6);
                Assert.Equal(4.2,blob.CenterX,6);
                Assert.Equal(1,blob.CenterY,6);
            }
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PresegmentedBlobPreservesPixelWeights(bool wide) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            int unit = wide ? 40000 : 200;
            var image = Path.Combine(folder.FullName,"weights.png");
            using var pixels = new Mat(8,12,wide ? MatType.CV_16UC1 : MatType.CV_8UC1,Scalar.Black);
            using var full = new Mat(pixels,new Rect(4,3,1,2));
            using var half = new Mat(pixels,new Rect(5,3,1,2));
            full.SetTo(Scalar.All(unit));
            half.SetTo(Scalar.All(unit / 2));
            Cv2.ImWrite(image,pixels);
            var editor = new ToolBlockEditor();
            editor.LoadImage(image);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"MinArea":2.9,"MaxArea":3.1,"UseRoi":true,"RoiX":3,"RoiY":2,"RoiWidth":5,"RoiHeight":4}""";
            TextBox Field(string tag) => editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,tag));
            editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"BlobSegmentation")).SelectedIndex = 3;
            Field("BlobUnitWeightLevel").Text = unit.ToString();
            Assert.False(Field("ThresholdValue").IsEnabled);
            var path = Path.Combine(folder.FullName,"weights.vision.json");
            await editor.SaveTo(path);
            await editor.LoadBlock(path);
            editor.Steps.SelectedIndex = 1;
            await editor.RunBlock();
            var row = Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>());
            Assert.Equal(4,row.Area);
            Assert.Equal(3d,row.MeasuredArea);
            Assert.Equal(13d / 3,row.CenterX,6);
            Assert.Equal(3.5,row.CenterY);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task SaveAndRunDarkBlobMorphologySequence() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var image = Path.Combine(folder.FullName,"dark.png");
            using var pixels = new Mat(15,15,MatType.CV_8UC1,Scalar.White);
            pixels.Set<byte>(7,7,0);
            Cv2.ImWrite(image,pixels);
            var editor = new ToolBlockEditor();
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"MinArea":0,"BlurKernelSize":1}""";
            ComboBox Picker(string tag) => editor.Fields.Children.OfType<ComboBox>().Single(c => Equals(c.Tag,tag));
            void Click(string name) => editor.Fields.Children.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<Button>())
                .Single(b => Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Picker("BlobPolarity").SelectedIndex = 1;
            Picker("MorphologyOperation").SelectedItem = BlobMorphology.Erode;
            Click("Add operation");
            Picker("MorphologyOperation").SelectedItem = BlobMorphology.Dilate;
            Click("Add operation");
            editor.LoadImage(image);
            await editor.RunBlock();
            Assert.Empty(editor.BlobResults.Items);
            Click("Move up");
            var path = Path.Combine(folder.FullName,"dark.vision.json");
            await editor.SaveTo(path);
            await editor.LoadBlock(path);
            editor.Steps.SelectedIndex = 1;
            Assert.Equal(1,Picker("BlobPolarity").SelectedIndex);
            await editor.RunBlock();
            var blob = Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>());
            Assert.Equal((1,7d,7d),(blob.Area,blob.CenterX,blob.CenterY));
            editor.Fields.Children.OfType<ListBox>().Single().SelectedIndex = 1;
            Click("Remove operation");
            await editor.RunBlock();
            Assert.Equal(9,Assert.Single(editor.BlobResults.Items.Cast<BlobMeasurement>()).Area);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ImageViewerZoomPreservesRegionCoordinates() => OnDesktop(() =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var editor = new ToolBlockEditor();
        var host = new System.Windows.Window { Content = editor,Width = 1050,Height = 700,ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            Assert.True(editor.ImageTab.IsSelected);
            Assert.True(editor.ImageViewer.IsVisible);
            editor.LoadImage(ImagePath("reference"));
            host.UpdateLayout();
            var viewer = editor.ImageViewer;
            Assert.Same(editor.Surface,viewer.ImageSurface);
            var anchor = new System.Windows.Point(23,17);
            var position = editor.Surface.TranslatePoint(anchor,viewer.Viewport);
            double initial = editor.Surface.RenderTransform.Value.M11;
            viewer.ZoomAt(position,initial * 2);
            var after = editor.Surface.TranslatePoint(anchor,viewer.Viewport);
            Assert.Equal(position.X,after.X,6);
            Assert.Equal(position.Y,after.Y,6);
            viewer.ActualButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1,editor.Surface.RenderTransform.Value.M11 * System.Windows.Media.VisualTreeHelper.GetDpi(viewer).DpiScaleX,6);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(x => x.ToString()!.Contains("dbi.histogram"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.TeachRegion(new Rect(23,17,8,7));
            editor.ImageTab.IsSelected = true;
            host.UpdateLayout();
            var overlay = editor.Outline.TranslatePoint(new System.Windows.Point(0,0),viewer.Viewport);
            var expected = editor.Surface.TranslatePoint(anchor,viewer.Viewport);
            Assert.Equal(expected.X,overlay.X,6);
            Assert.Equal(expected.Y,overlay.Y,6);
            string path = Path.Combine(folder.FullName,"overlay.png");
            viewer.SavePixels(path,true);
            using var actual = Cv2.ImRead(path);
            using var source = Cv2.ImRead(ImagePath("reference"));
            Assert.Equal(source.Size(),actual.Size());
            Assert.Equal(source.At<Vec3b>(5,5),actual.At<Vec3b>(5,5));
            Assert.NotEqual(source.At<Vec3b>(17,23),actual.At<Vec3b>(17,23));
            viewer.FitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(initial,editor.Surface.RenderTransform.Value.M11,6);
            viewer.SavePixels(path,true);
            using var fitted = Cv2.ImRead(path);
            Assert.Equal(0,Cv2.Norm(actual,fitted,NormTypes.L1));
            editor.Outline.Visibility = Visibility.Collapsed;
            viewer.SavePixels(path,true);
            using var hidden = Cv2.ImRead(path);
            Assert.Equal(0,Cv2.Norm(source,hidden,NormTypes.L1));
        }
        finally { host.Close(); folder.Delete(true); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(HistogramBinMode.Auto, 256, 10, 50)]
    [InlineData(HistogramBinMode.Uniform, 16, 0, 3)]
    [InlineData(HistogramBinMode.Compatibility, 16, 10, 15)]
    [InlineData(HistogramBinMode.Auto, 65536, 32769, 65535, true)]
    [InlineData(HistogramBinMode.Uniform, 1024, 512, 1023, true)]
    [InlineData(HistogramBinMode.Compatibility, 40000, 32769, 39999, true)]
    public Task RunHistogramOnSavedRegion(HistogramBinMode mode, int length, int lowBin, int highBin, bool wide = false) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "levels.png");
            using var pixels = new Mat(2, 4, wide ? MatType.CV_16UC1 : MatType.CV_8UC3, Scalar.White);
            using var low = new Mat(pixels, new Rect(1,0,2,2));
            low.SetTo(Scalar.All(wide ? 32769 : 10));
            if (wide) pixels.Set(1,2,ushort.MaxValue);
            else pixels.Set(1,2,new Vec3b(50,50,50));
            Cv2.ImWrite(path, pixels);
            var editor = new ToolBlockEditor();
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(x => x.ToString()!.Contains("dbi.histogram"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"UseRoi":true,"RoiX":1,"RoiY":0,"RoiWidth":2,"RoiHeight":2}""";
            var modePicker = editor.Fields.Children.OfType<ComboBox>().Single();
            modePicker.SelectedItem = mode;
            var numBins = editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"NumBins"));
            Assert.Equal(mode != HistogramBinMode.Auto,numBins.IsEnabled);
            if (numBins.IsEnabled) numBins.Text = length.ToString();
            var recipePath = Path.Combine(folder.FullName, "levels.vision.json");
            await editor.SaveTo(recipePath);
            var reopened = new ToolBlockEditor();
            await reopened.LoadBlock(recipePath);
            reopened.LoadImage(path);
            reopened.Steps.SelectedIndex = 1;
            await reopened.RunBlock();
            var bins = reopened.HistogramData.Items.Cast<HistogramBin>().ToArray();
            Assert.Equal(Visibility.Visible,reopened.HistogramTab.Visibility);
            Assert.Equal(length,bins.Length);
            Assert.Equal(Math.Min(512,length) * 2,reopened.HistogramCurve.Points.Count);
            Assert.Equal(1,reopened.CumulativeCurve.Points.Last().Y,6);
            Assert.Equal(new HistogramBin(lowBin,3,75),bins[lowBin]);
            Assert.Equal(new HistogramBin(highBin,1,100),bins[highBin]);
            var record = reopened.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last();
            Assert.Equal(NodeRunStatus.Completed,record.Status);
            foreach (string value in new[] { $"minimum = {lowBin}", $"maximum = {highBin}", $"median = {lowBin}", $"mode = {lowBin}", wide ? "mean = 40960.5" : "mean = 20", "count = 4" })
                Assert.Contains(value,record.Detail);
            if (!wide) Assert.Contains("variance = 300",record.Detail);
            reopened.Steps.SelectedIndex = 0;
            Assert.Equal(Visibility.Collapsed,reopened.HistogramTab.Visibility);
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HistogramPolygonSurvivesReload(bool wide) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var image = Path.Combine(folder.FullName,"triangle.png");
            using var pixels = new Mat(4,4,wide ? MatType.CV_16UC1 : MatType.CV_8UC1,Scalar.All(wide ? 50000 : 50));
            using var excluded = new Mat(pixels,new Rect(2,2,2,2));
            excluded.SetTo(Scalar.All(0));
            Cv2.ImWrite(image,pixels);
            var editor = new ToolBlockEditor();
            editor.LoadImage(image);
            editor.ImageViewer.ShowPixel(new(1.75,0.25));
            Assert.Equal($"X 1   Y 0   Gray {(wide ? 50000 : 50)}",editor.ImageViewer.PositionLabel.Text);
            foreach (var extension in new[] { ".png",".tif" })
            {
                var saved = Path.Combine(folder.FullName,"export"+extension);
                editor.ImageViewer.SavePixels(saved);
                using var restored = Cv2.ImRead(saved,ImreadModes.Unchanged);
                Assert.Equal(pixels.Type(),restored.Type());
                Assert.Equal(0,Cv2.Norm(pixels,restored,NormTypes.L1));
            }
            editor.ImageViewer.ShowPixel(new(4,0));
            Assert.Empty(editor.ImageViewer.PositionLabel.Text);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(x => x.ToString()!.Contains("dbi.histogram"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            Assert.Throws<ArgumentException>(() => editor.TeachPolygon([new(0,0),new(3,3),new(3,0),new(0,3)]));
            editor.TeachPolygon([new(0,0),new(3,0),new(0,3)]);
            var recipe = Path.Combine(folder.FullName,"triangle.vision.json");
            await editor.SaveTo(recipe);
            var reopened = new ToolBlockEditor();
            await reopened.LoadBlock(recipe);
            reopened.LoadImage(image);
            reopened.Steps.SelectedIndex = 1;
            await reopened.RunBlock();
            Assert.Equal(3,reopened.PolygonOutline.Points.Count);
            Assert.Equal(Visibility.Visible,reopened.PolygonOutline.Visibility);
            var bins = reopened.HistogramData.Items.Cast<HistogramBin>().ToArray();
            Assert.Equal(10,bins[wide ? 50000 : 50].Count);
            Assert.Equal(0,bins[0].Count);
            reopened.TeachRegion(new Rect(0,0,4,4));
            await reopened.RunBlock();
            Assert.Equal(Visibility.Collapsed,reopened.PolygonOutline.Visibility);
            Assert.Equal(4,reopened.HistogramData.Items.Cast<HistogramBin>().First().Count);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ReorganizeTrainedToolsAndRunSavedBlock() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.LoadImage(ImagePath("reference"));
            editor.Palette.SelectedIndex = 2;
            Click(editor.AddTool);
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.TeachRegion(new Rect(12,14,16,16));
            editor.Palette.SelectedIndex = 3;
            Click(editor.AddTool);
            foreach (var input in editor.InputControls.Children.OfType<ComboBox>()) input.SelectedIndex = 1;
            editor.TeachRegion(new Rect(36,28,46,10));
            editor.Steps.SelectedIndex = 1;
            editor.StepName.Text = "image";
            Click(editor.RenameTool);
            Assert.Equal("locate",((RecipeNode)editor.Steps.SelectedItem).Id);
            editor.StepName.Text = "Reference locator";
            Click(editor.RenameTool);
            Click(editor.CopyTool);
            Click(editor.MoveToolUp);
            Click(editor.MoveToolUp);
            Assert.False(editor.MoveToolUp.IsEnabled);
            var path = Path.Combine(directory.FullName,"reordered.vision.json");
            await editor.SaveTo(path);
            var recipe = await new RecipeStore().LoadAsync(path);
            Assert.Equal(new[]{"Reference locator copy","image","Reference locator","caliper"},recipe.Nodes.Select(n => n.Id));
            Assert.Equal(recipe.Assets["Reference locator/template.png"],recipe.Assets["Reference locator copy/template.png"]);
            Assert.DoesNotContain("locate/template.png",recipe.Assets.Keys);
            Assert.Contains(new RecipeLink("Reference locator","pose","caliper","pose"),recipe.Links);
            Assert.Contains(new RecipeLink("image","frame","Reference locator copy","frame"),recipe.Links);
            await editor.LoadBlock(path);
            editor.LoadImage(ImagePath("shifted"));
            await editor.RunBlock();
            Assert.All(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),r => Assert.Equal(NodeRunStatus.Completed,r.Status));
            Assert.Contains("distance = 20",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(r => r.Step == "caliper").Detail);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task PasteTrainedLocatorAcrossToolBlocks() => OnDesktop(async () =>
    {
        var source = new ToolBlockEditor();
        source.LoadImage(ImagePath("reference"));
        source.Palette.SelectedIndex = 2;
        source.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        source.TeachRegion(new Rect(12,14,16,16));
        var payload = source.SerializeTool((RecipeNode)source.Steps.SelectedItem);

        var target = new ToolBlockEditor();
        target.PasteTool(payload);
        target.PasteTool(payload);
        Assert.Equal(new[] { "image", "locate", "locate2" }, target.Steps.Items.Cast<RecipeNode>().Select(n => n.Id));
        foreach (var input in target.InputControls.Children.OfType<ComboBox>()) input.SelectedIndex = 1;
        target.LoadImage(ImagePath("shifted"));
        await target.RunSelectedTool();
        Assert.Contains(target.Records.Items.Cast<ToolBlockEditor.RunRecord>(),
            row => row.Step == "locate2" && row.Status == NodeRunStatus.Completed);
    });

    [Fact]
    public Task SaveResetAndReloadTrainedToolInPlace() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.LoadImage(ImagePath("reference"));
            void Add(int index)
            {
                editor.Palette.SelectedIndex = index;
                editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach (var input in editor.InputControls.Children.OfType<ComboBox>()) input.SelectedIndex = 1;
            }
            Add(2);
            editor.TeachRegion(new Rect(12,14,16,16));
            var path = Path.Combine(directory.FullName,"locator.tool.json");
            await editor.SaveToolTo(path);
            Add(3);
            editor.TeachRegion(new Rect(36,28,46,10));
            string scanDraft = editor.Settings.Text;
            await Assert.ThrowsAsync<InvalidDataException>(() => editor.LoadToolFrom(path));
            Assert.Equal(scanDraft,editor.Settings.Text);
            editor.Steps.SelectedIndex = 1;
            editor.StepName.Text = "Alignment";
            editor.RenameTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Settings.Text = "{";
            editor.ResetTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Alignment",editor.StepName.Text);
            Assert.Equal("0",editor.Fields.Children.OfType<TextBox>().Single(b => Equals(b.Tag,"ReferenceX")).Text);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => editor.RunSelectedTool());
            Assert.Contains("template",error.Message);
            await editor.LoadToolFrom(path);
            Assert.Equal("12",editor.Fields.Children.OfType<TextBox>().Single(b => Equals(b.Tag,"ReferenceX")).Text);
            editor.LoadImage(ImagePath("shifted"));
            await editor.RunBlock();
            var rows = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().ToArray();
            Assert.All(rows,r => Assert.Equal(NodeRunStatus.Completed,r.Status));
            Assert.Contains("distance = 20",rows.Single(r => r.Step == "caliper").Detail);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task RunSelectedCaliperWithUnfinishedSibling() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        void Add(int index)
        {
            editor.Palette.SelectedIndex = index;
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Add(2);
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.TeachRegion(new Rect(12,14,16,16));
        Add(3);
        foreach (var input in editor.InputControls.Children.OfType<ComboBox>()) input.SelectedIndex = 1;
        editor.TeachRegion(new Rect(36,28,46,10));
        Add(4);
        editor.Settings.Text = "{";
        editor.LoadImage(ImagePath("shifted"));
        editor.Steps.SelectedIndex = 2;
        await editor.RunSelectedTool();
        var rows = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().ToArray();
        Assert.Equal(new[] { "image","locate","caliper" },rows.Select(r => r.Step));
        Assert.All(rows,r => Assert.Equal(NodeRunStatus.Completed,r.Status));
        Assert.Contains("distance = 20",rows.Last().Detail);
        Assert.Equal(Visibility.Visible,editor.EdgePair.Visibility);
        Assert.Empty(editor.SetResults.Items);
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.RunBlock());
        editor.Steps.SelectedIndex = 3;
        Assert.Equal("{",editor.Settings.Text);
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.RunSelectedTool());
    });

    [Fact]
    public Task ElectricModeRunsLatestToolParametersAndCancelsPendingEdits() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.ElectricMode.IsChecked = true;
        var threshold = editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"ThresholdValue"));
        threshold.Text = "bad";
        threshold.Text = "0";
        threshold.Text = "255";
        for (int i = 0; i < 200 && editor.Records.Items.Count == 0; i++) await Task.Delay(25);
        var last = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last();
        Assert.Equal(NodeRunStatus.Completed,last.Status);
        Assert.Contains("count = 0",last.Detail);
        Assert.Empty(editor.SetResults.Items);
        Assert.True(editor.EditorDock.IsEnabled);
        threshold.Text = "127";
        editor.ElectricMode.IsChecked = false;
        await Task.Delay(400);
        Assert.Empty(editor.Records.Items);
        editor.ElectricMode.IsChecked = true;
        threshold.Text = "126";
        editor.Steps.SelectedIndex = 0;
        await Task.Delay(400);
        Assert.Empty(editor.Records.Items);
        Assert.False(editor.ElectricMode.IsChecked);
    });

    [Fact]
    public Task ElectricModeRunsOnNewInputImage() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var dark = Path.Combine(folder.FullName,"dark.png");
            var bright = Path.Combine(folder.FullName,"bright.png");
            var broken = Path.Combine(folder.FullName,"broken.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
            Assert.True(Cv2.ImWrite(dark,pixels));
            pixels.SetTo(Scalar.White);
            Assert.True(Cv2.ImWrite(bright,pixels));
            await File.WriteAllTextAsync(broken,"invalid image");
            var editor = new ToolBlockEditor();
            editor.LoadImages([dark,bright,broken]);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
            editor.ElectricMode.IsChecked = true;
            editor.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && editor.Records.Items.Count == 0; i++) await Task.Delay(25);
            Assert.Contains("count = 1",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            Assert.Contains("bright.png",editor.FrameLabel.Text);
            editor.PreviousFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(600);
            Assert.Empty(editor.Records.Items);
            Assert.Null(editor.Preview.Source);
            Assert.Contains("broken.png",editor.Status.Text);
            editor.PreviousFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && editor.Records.Items.Count == 0; i++) await Task.Delay(25);
            Assert.Contains("count = 1",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ElectricModeUsesCurrentCameraFrame() => OnDesktop(async () =>
    {
        using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.White);
        var source = new ImageSet(new CameraSource(
            new GigECamera("Vendor","Model","42","Camera","192.0.2.1","001122334455"),"Mono8"))
        {
            CameraPreview = OpenCvSharp.WpfExtensions.BitmapSourceConverter.ToBitmapSource(pixels)
        };
        var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet> { source };
        var editor = new ToolBlockEditor(sources);
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
        editor.ElectricMode.IsChecked = true;
        editor.SourceSet.SelectedItem = source;
        for (int i = 0; i < 200 && editor.Records.Items.Count == 0; i++) await Task.Delay(25);
        Assert.Contains("count = 1",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
    });

    [Fact]
    public Task ClearingSourceCancelsPendingElectricRun() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.ElectricMode.IsChecked = true;
        var threshold = editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"ThresholdValue"));
        threshold.Text = "126";
        editor.SourceSet.SelectedIndex = -1;
        await Task.Delay(500);
        Assert.Null(editor.Preview.Source);
        Assert.Empty(editor.Records.Items);
        Assert.Empty(editor.SetResults.Items);
        editor.SourceSet.SelectedIndex = 0;
        for (int i = 0; i < 200 && editor.Records.Items.Count == 0; i++) await Task.Delay(25);
        Assert.Equal(NodeRunStatus.Completed,editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Status);
    });

    [Fact]
    public Task ContinuousCameraFailureClearsPreviousRunResults() => OnDesktop(async () =>
    {
        using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.White);
        var bitmap = OpenCvSharp.WpfExtensions.BitmapSourceConverter.ToBitmapSource(pixels);
        bitmap.Freeze();
        var source = new ImageSet(new CameraSource(
            new GigECamera("Vendor","Model","42","Camera","127.0.0.1","001122334455"),"Mono8"));
        var editor = new ToolBlockEditor(new System.Collections.ObjectModel.ObservableCollection<ImageSet> { source });
        var nextCapture = new TaskCompletionSource<System.Windows.Media.Imaging.BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        int captures = 0;
        editor.AcquireCamera = (_,_) => ++captures == 1 ? Task.FromResult(bitmap) : nextCapture.Task;
        editor.SourceSet.SelectedItem = source;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
        editor.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 200 && captures < 2; i++) await Task.Delay(10);
        Assert.Equal(2,captures);
        Assert.Contains(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),row => row.Step == "blob" && row.Status == NodeRunStatus.Completed);
        Assert.Contains(editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>(),row => row.Node?.Id == "blob");
        nextCapture.SetException(new IOException("Camera disconnected"));
        for (int i = 0; i < 200 && !editor.EditorDock.IsEnabled; i++) await Task.Delay(10);
        Assert.True(editor.EditorDock.IsEnabled);
        Assert.Empty(editor.Records.Items);
        Assert.DoesNotContain(editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>(),row => row.Node != null);
        Assert.Null(editor.Preview.Source);
        Assert.Null(source.CameraPreview);
        Assert.Contains("Camera disconnected",editor.Status.Text);
        Assert.Equal("Faulted",Assert.Single(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>()).Status);
    });

    [Fact]
    public Task FailedCameraAcquisitionClearsOldFrame() => OnDesktop(async () =>
    {
        using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.White);
        var source = new ImageSet(new CameraSource(
            new GigECamera("Vendor","Model","42","Camera","127.0.0.1","001122334455"),"Mono8",TimeoutMs:100))
        {
            CameraPreview = OpenCvSharp.WpfExtensions.BitmapSourceConverter.ToBitmapSource(pixels)
        };
        var editor = new ToolBlockEditor(new System.Collections.ObjectModel.ObservableCollection<ImageSet> { source });
        editor.SourceSet.SelectedItem = source;
        Assert.NotNull(editor.Preview.Source);
        editor.CalibratedPixels.Source = source.CameraPreview;
        editor.CalibratedTab.Visibility = Visibility.Visible;
        await editor.RunBlock();
        Assert.Null(editor.Preview.Source);
        Assert.Null(editor.CalibratedPixels.Source);
        Assert.Equal(Visibility.Collapsed,editor.CalibratedTab.Visibility);
        Assert.Null(source.CameraPreview);
        Assert.NotEmpty(editor.Status.Text);
    });

    [Fact]
    public Task FloatingResultsStayWithToolAndUpdateOnRun() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        var host = new System.Windows.Window { Content = editor, ShowInTaskbar = false };
        try
        {
            host.Show();
            editor.LoadImage(ImagePath("reference"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.OpenToolResults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var window = Assert.Single(host.OwnedWindows.Cast<ToolResultsWindow>());
            Assert.Same(window,editor.OpenResults("blob"));
            Assert.Empty(window.Outputs.Items);
            await editor.RunSelectedTool();
            var count = window.Outputs.Items.Cast<ToolOutputValue>().Single(p => p.Port == "count");
            Assert.True(int.Parse(count.Value) > 0);
            Assert.Equal(int.Parse(count.Value),window.Blobs.Items.Count);
            editor.Steps.SelectedIndex = 0;
            Assert.True(window.IsVisible);
            Assert.Contains("blob",window.Title);
            editor.Steps.SelectedIndex = 1;
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"ThresholdValue")).Text = "255";
            Assert.Empty(window.Outputs.Items);
            await editor.RunSelectedTool();
            Assert.Equal("0",window.Outputs.Items.Cast<ToolOutputValue>().Single(p => p.Port == "count").Value);
            Assert.Empty(window.Blobs.Items);
            Assert.Contains("reference.png",window.RunStatus.Text);
            window.Close();
            Assert.Empty(host.OwnedWindows.Cast<System.Windows.Window>());
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task TrainAndMeasureFromToolBlockSetup() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            void Add(int paletteIndex, params int[] sources)
            {
                editor.Palette.SelectedIndex = paletteIndex;
                editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var inputs = editor.InputControls.Children.OfType<ComboBox>().ToArray();
                Assert.Equal(sources.Length,inputs.Length);
                for (int i=0; i<inputs.Length; i++) inputs[i].SelectedIndex = sources[i];
            }
            void SetField(string key,string value) =>
                editor.Fields.Children.OfType<TextBox>().Single(b => Equals(b.Tag,key)).Text = value;

            editor.LoadImage(ImagePath("reference"));
            Add(2,1);
            editor.TeachRegion(new Rect(12,14,16,16));
            Add(3,1,1);
            editor.TeachRegion(new Rect(36,28,46,10));
            Add(4,1);
            SetField("Maximum","21");
            string path = Path.Combine(directory.FullName,"trained.vision.json");
            await editor.SaveTo(path);
            await editor.LoadBlock(path);
            editor.LoadImage(ImagePath("shifted"));
            await editor.RunBlock();
            var verdict = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last();
            Assert.Equal("verdict = OK",verdict.Detail);
            editor.Steps.SelectedIndex = 2;
            Assert.Equal(Visibility.Visible,editor.EdgePair.Visibility);
            Assert.Equal(20,Math.Abs(editor.EdgePair.X2-editor.EdgePair.X1));
            Assert.Equal(66,Canvas.GetLeft(editor.Outline));
            Assert.Equal(51,Canvas.GetTop(editor.Outline));
            editor.Steps.SelectedIndex = 3;
            SetField("Maximum","19");
            Assert.Empty(editor.Records.Items);
            await editor.RunBlock();
            Assert.Equal("verdict = NG",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            SetField("Maximum","bad");
            await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveTo(path));
            Assert.Equal(21,CaliperInspection.Settings<Limits>((await new RecipeStore().LoadAsync(path)).Nodes.Last()).Maximum);
            SetField("Maximum","21");
            Add(7);
            void AddPair()
            {
                editor.Fields.Children.OfType<Button>().Single(b => Equals(b.Content,"Add point pair"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            AddPair();
            AddPair();
            var coordinates = editor.Fields.Children.OfType<Grid>().Single().Children.OfType<TextBox>().ToArray();
            coordinates[4].Text = "0";
            coordinates[5].Text = "100";
            coordinates[6].Text = "10";
            coordinates[7].Text = "0";
            Add(8,1,1,2);
            Add(9,1);
            var mmInput = Assert.Single(editor.InputControls.Children.OfType<ComboBox>());
            Assert.Equal(2,mmInput.Items.Count);
            SetField("Maximum","2.01");
            SetField("Minimum","1.99");
            await editor.SaveTo(path);
            await editor.LoadBlock(path);
            await editor.RunBlock();
            var metricRows = editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().ToArray();
            Assert.Contains("distance = 2 mm",metricRows[^2].Detail);
            Assert.Equal("verdict = OK",metricRows[^1].Detail);
            editor.LoadImage(ImagePath("wide"));
            await editor.RunBlock();
            Assert.Equal("verdict = NG",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);

        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task PerspectiveSetupComputesResidualsAndRectifiesTheCurrentImage() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        editor.Palette.SelectedIndex = 7;
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.Settings.Text = System.Text.Json.JsonSerializer.Serialize(new CalibrationSettings(CalibrationModel.Perspective,[
            new(10,10,0,0),new(70,10,30,0),new(15,50,0,20),new(65,50,30,20)]));
        Button Action(string name) => editor.Fields.Children.OfType<Button>().Single(b => Equals(b.Content,name));
        Action("Compute calibration").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("Calibration RMS",editor.Status.Text);
        editor.Fields.Children.OfType<ComboBox>().Last().SelectedIndex = 1;
        editor.Fields.Children.OfType<TextBox>().Last().Text = "1";
        Action("Show calibrated image").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.CalibratedPixels.Source);
        Assert.Equal((31,21),(bitmap.PixelWidth,bitmap.PixelHeight));
        await editor.RunBlock();
        editor.ImageViewer.ShowPixel(new(65.5,50.5));
        Assert.Contains("Calibrated (30, 20) mm",editor.ImageViewer.PositionLabel.Text);
        editor.LoadImage(ImagePath("shifted"));
        editor.ImageViewer.ShowPixel(new(65.5,50.5));
        Assert.DoesNotContain("Calibrated",editor.ImageViewer.PositionLabel.Text);
        Assert.Null(editor.CalibratedPixels.Source);
    });

    [Fact]
    public Task RectificationPreservesSixteenBitColor() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"color.png");
            using var pixels = new Mat(32,32,MatType.CV_16UC3,new Scalar(7000,25000,56000));
            Assert.True(Cv2.ImWrite(path,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.Palette.SelectedIndex = 7;
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Settings.Text = System.Text.Json.JsonSerializer.Serialize(new CalibrationSettings(CalibrationModel.Perspective,[
                new(2,2,0,0),new(22,2,20,0),new(2,22,0,20),new(22,22,20,20)]));
            Button Action(string name) => editor.Fields.Children.OfType<Button>().Single(b => Equals(b.Content,name));
            Action("Compute calibration").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.Fields.Children.OfType<ComboBox>().Last().SelectedIndex = 1;
            editor.Fields.Children.OfType<TextBox>().Last().Text = "1";
            Action("Show calibrated image").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.CalibratedPixels.Source);
            using var restored = ImageViewport.ToPixelMat(bitmap);
            Assert.Equal(MatType.CV_16UC3,restored.Type());
            Assert.Equal(new Vec3w(7000,25000,56000),restored.At<Vec3w>(10,10));
            var saved = Path.Combine(folder.FullName,"calibrated.png");
            editor.SaveCalibratedImageTo(saved);
            using var readBack = Cv2.ImRead(saved,ImreadModes.Unchanged);
            Assert.Equal(MatType.CV_16UC3,readBack.Type());
            Assert.Equal(new Vec3w(7000,25000,56000),readBack.At<Vec3w>(10,10));
            editor.Settings.Text = "{}";
            Assert.Null(editor.CalibratedPixels.Source);
            Assert.Throws<InvalidOperationException>(() => editor.SaveCalibratedImageTo(saved));
            editor.Settings.Text = System.Text.Json.JsonSerializer.Serialize(new CalibrationSettings(CalibrationModel.Perspective,[
                new(2,2,0,0),new(22,2,20,0),new(2,22,0,20),new(22,22,20,20)]));
            editor.Fields.Children.OfType<ComboBox>().Last().SelectedIndex = 1;
            editor.Fields.Children.OfType<TextBox>().Last().Text = "1";
            Action("Show calibrated image").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            Assert.NotNull(editor.CalibratedPixels.Source);
            editor.ResetTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(editor.CalibratedPixels.Source);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ReplayRelocatedWorkspaceWithIndependentSourcesAndDrafts() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var original = directory.CreateSubdirectory("original");
            string first = Path.Combine(original.FullName,"first.png");
            string last = Path.Combine(original.FullName,"last.png");
            string unreadable = Path.Combine(original.FullName,"bad.png");
            Assert.Throws<InvalidDataException>(() => ImageSet.FromDirectory(original.FullName));
            File.Copy(ImagePath("reference"),first);
            File.Copy(ImagePath("wide"),last);
            await File.WriteAllTextAsync(unreadable,"invalid image");
            await File.WriteAllTextAsync(Path.Combine(original.FullName,"notes.txt"),"inspection");
            Assert.Equal(new[] { unreadable,first,last },ImageSet.FromDirectory(original.FullName).Files);
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>();
            var a = new ToolBlockEditor(sources);
            a.LoadImages([first,unreadable,last]);
            var databasePath = Path.Combine(original.FullName,"parts.images.json");
            await sources[0].SaveDatabase(databasePath);
            Assert.Equal(databasePath,sources[0].DatabasePath);
            Assert.Equal("parts.images.json",sources[0].Name);
            sources[0] = await ImageSet.OpenDatabase(databasePath);
            a.SourceSet.SelectedIndex = 0;
            Assert.Equal("parts.images.json",sources[0].Name);
            a.FramePicker.SelectedIndex = 2;
            Assert.Contains("last.png",a.FrameLabel.Text);
            a.FramePicker.SelectedIndex = 0;
            var b = new ToolBlockEditor(sources);
            b.LoadImage(last);
            b.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            b.Settings.Text = "{";
            a.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(a.Preview.Source);
            Assert.Contains("bad.png",a.Status.Text);
            Assert.Contains("last.png",b.FrameLabel.Text);
            a.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var path = Path.Combine(original.FullName,"line.workspace.json");
            await StudioWorkspace.Capture(path,sources,[a,b],2).Write(path);
            var moved = Path.Combine(directory.FullName,"moved");
            Directory.Move(original.FullName,moved);
            path = Path.Combine(moved,"line.workspace.json");
            var state = await StudioWorkspace.Read(path);
            var relocatedDatabase = await ImageSet.OpenDatabase(Path.Combine(moved,"parts.images.json"));
            Assert.Equal(new[] {"first.png","bad.png","last.png"},relocatedDatabase.Files.Select(Path.GetFileName));
            Assert.All(relocatedDatabase.Files,file => Assert.True(File.Exists(file)));
            Assert.Equal("first.png",state.ImageSets[0][0]);
            var restoredSources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>(state.ResolveSources(path));
            var restored = new ToolBlockEditor(restoredSources);
            restored.RestoreSession(state.Blocks[0]);
            Assert.Equal(relocatedDatabase.Name,restoredSources[0].Name);
            Assert.Equal(2,restored.FramePicker.SelectedIndex);
            Assert.Contains("3 / 3",restored.FrameLabel.Text);
            var draft = new ToolBlockEditor(restoredSources);
            draft.RestoreSession(state.Blocks[1]);
            Assert.Equal("{",draft.Settings.Text);
            Assert.Contains("1 / 1",draft.FrameLabel.Text);
            restored.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!restored.EditorDock.IsEnabled) await Task.Delay(5);
            var rows = restored.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().ToArray();
            Assert.Equal(new[]{"Completed","Faulted","Completed"},rows.Select(r => r.Status));
            Assert.Contains("bad.png",rows[1].Detail);
            Assert.Contains("3 / 3",restored.FrameLabel.Text);
            Assert.Equal("last.png",rows[2].FileName);
            var manifest = Path.Combine(moved,"parts.images.json");
            var updated = new ImageSet([Path.Combine(moved,"last.png"),Path.Combine(moved,"first.png")]);
            await updated.SaveDatabase(manifest);
            var refreshed = await StudioWorkspace.Read(path);
            Assert.Equal(updated.Files,refreshed.ResolveSources(path).First().Files);
            Assert.Equal(0,refreshed.Blocks[0].FrameIndex);
            Assert.Equal("parts.images.json",refreshed.DatabasePaths![0]);
            await File.WriteAllTextAsync(manifest,"{invalid");
            var invalid = await Assert.ThrowsAsync<InvalidDataException>(() => StudioWorkspace.Read(path));
            Assert.Contains(manifest,invalid.Message);
            File.Delete(manifest);
            var offline = await StudioWorkspace.Read(path);
            Assert.Equal(3,offline.ResolveSources(path).First().Files.Count);
            Assert.Equal(manifest,offline.ResolveSources(path).First().DatabasePath);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task SavedDatabaseRemainsSharedAcrossReopenedToolBlocks() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(folder.FullName,"first.png");
            var second = Path.Combine(folder.FullName,"second.png");
            File.Copy(ImagePath("reference"),first);
            File.Copy(ImagePath("wide"),second);
            var shared = new ImageSet([first,second]);
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet> { shared };
            var a = new ToolBlockEditor(sources);
            var b = new ToolBlockEditor(sources);
            a.SourceSet.SelectedItem = shared;
            b.SourceSet.SelectedItem = shared;
            b.FramePicker.SelectedIndex = 1;
            var manifest = Path.Combine(folder.FullName,"parts.images.json");
            await shared.SaveDatabase(manifest);
            var path = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(path,sources,[a,b],1).Write(path);
            await new ImageSet([second,first]).SaveDatabase(manifest);
            var state = await StudioWorkspace.Read(path);
            var restored = new System.Collections.ObjectModel.ObservableCollection<ImageSet>(state.ResolveSources(path));
            var firstBlock = new ToolBlockEditor(restored);
            var secondBlock = new ToolBlockEditor(restored);
            firstBlock.RestoreSession(state.Blocks[0]);
            secondBlock.RestoreSession(state.Blocks[1]);
            Assert.Same(firstBlock.SourceSet.SelectedItem,secondBlock.SourceSet.SelectedItem);
            Assert.Equal(1,firstBlock.FramePicker.SelectedIndex);
            Assert.Equal(0,secondBlock.FramePicker.SelectedIndex);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ImageSetRunStopsAfterUnreadableLastFrame() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var broken = Path.Combine(folder.FullName,"broken.png");
            await File.WriteAllTextAsync(broken,"invalid image");
            var editor = new ToolBlockEditor();
            editor.LoadImages([ImagePath("reference"),broken]);
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            var rows = editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().ToArray();
            Assert.Equal(new[] { "Completed","Faulted" },rows.Select(row => row.Status));
            Assert.Contains("broken.png",rows[1].Detail);
            Assert.Equal("Review",rows[0].Outcome);
            Assert.Equal("Faulted",rows[1].Outcome);
            Assert.Contains("Faulted: 1",editor.Status.Text);
            void Review(int index)
            {
                editor.SetResults.SelectedIndex = index;
                editor.SetResults.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = Control.MouseDoubleClickEvent });
            }
            Review(1);
            Assert.Null(editor.Preview.Source);
            Assert.Contains("broken.png",editor.Status.Text);
            Review(0);
            Assert.NotNull(editor.Preview.Source);
            Assert.Contains("reference.png",editor.FrameLabel.Text);
            Assert.Equal(2,editor.SetResults.Items.Count);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ImageSetRunReportsAllUnreadableFrames() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(folder.FullName,"first.png");
            var second = Path.Combine(folder.FullName,"second.png");
            await File.WriteAllTextAsync(first,"invalid");
            await File.WriteAllTextAsync(second,"invalid");
            var editor = new ToolBlockEditor();
            editor.LoadImages([first,second]);
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            var rows = editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().ToArray();
            Assert.Equal(new[] { "Faulted","Faulted" },rows.Select(row => row.Status));
            Assert.Contains("Inspected 2 images. Faulted: 2",editor.Status.Text);
            Assert.Null(editor.Preview.Source);
            File.Copy(ImagePath("reference"),first,true);
            File.Copy(ImagePath("wide"),second,true);
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            rows = editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().ToArray();
            Assert.Equal(new[] { "Completed","Completed" },rows.Select(row => row.Status));
            Assert.Contains("Inspected 2 images. Faulted: 0",editor.Status.Text);
            Assert.NotNull(editor.Preview.Source);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task CanRestartAsSoonAsEditorIsEnabled() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImage(ImagePath("reference"));
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runs = 0;
        editor.EditorDock.IsEnabledChanged += (_,_) =>
        {
            if (!editor.EditorDock.IsEnabled) return;
            if (++runs == 1) editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else completed.TrySetResult();
        };
        editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2,runs);
        Assert.Contains("Inspected 1 images",editor.Status.Text);
    });

    [Fact]
    public Task ImageSetRunReloadsFirstFrameFromDisk() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"frame.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
            Assert.True(Cv2.ImWrite(path,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
            pixels.SetTo(Scalar.White);
            Assert.True(Cv2.ImWrite(path,pixels));
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            Assert.Contains("count = 1",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ContinuousRunReloadsSingleImage() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"frame.png");
            var next = Path.Combine(folder.FullName,"next.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
            Assert.True(Cv2.ImWrite(path,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
            editor.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && editor.SetResults.Items.Count == 0; i++) await Task.Delay(25);
            Assert.Contains("count = 0",editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().Last().Detail);
            pixels.SetTo(Scalar.White);
            Assert.True(Cv2.ImWrite(next,pixels));
            File.Move(next,path,true);
            for (int i = 0; i < 200 && !editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().Any(row => row.Detail.Contains("count = 1")); i++)
                await Task.Delay(25);
            Assert.Contains("count = 1",editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().Last().Detail);
            File.Delete(path);
            for (int i = 0; i < 200 && !editor.EditorDock.IsEnabled; i++) await Task.Delay(25);
            Assert.True(editor.EditorDock.IsEnabled);
            Assert.Contains("Cannot read image",editor.Status.Text);
            Assert.Equal("Faulted",editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().Last().Status);
            Assert.True(Cv2.ImWrite(path,pixels));
            editor.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && !editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().Any(row => row.Status == "Completed"); i++)
                await Task.Delay(25);
            Assert.Contains(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>(),row => row.Status == "Completed");
            editor.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ContinuousWorkspaceReloadsAndPassesResultsAcrossBlocks() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"frame.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
            Assert.True(Cv2.ImWrite(path,pixels));
            var producer = new ToolBlockEditor();
            producer.LoadImage(path);
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            producer.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
            producer.OutputSource.SelectedItem = producer.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "blob.count");
            producer.OutputName.Text = "Count";
            producer.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var consumer = new ToolBlockEditor();
            consumer.Palette.SelectedIndex = consumer.Palette.Items.Count - 3;
            consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            consumer.LinkNumber(producer,new BlockNumberLink(0,"Count","input"));
            using var stop = new CancellationTokenSource();
            var starts = new List<(long,int)>();
            var counts = new List<string>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StudioWorkspace.RunContinuous([producer,consumer],
                (cycle,index) => starts.Add((cycle,index)),cycle =>
                {
                    counts.Add(consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Single(r => r.Step == "input").Detail);
                    if (cycle == 1) { pixels.SetTo(Scalar.White); Assert.True(Cv2.ImWrite(path,pixels)); }
                    if (cycle == 2) stop.Cancel();
                },stop.Token));
            Assert.Equal(new[] { (1L,0),(1L,1),(2L,0),(2L,1) },starts);
            Assert.Contains("value = 0",counts[0]);
            Assert.Contains("value = 1",counts[1]);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task WorkspaceSharesOneCameraFramePerCycle() => OnDesktop(async () =>
    {
        var source = new ImageSet(new CameraSource(new GigECamera("Vendor","Model","42","Camera","192.0.2.1","001122334455"),"Mono8"));
        var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet> { source };
        var editors = new[] { new ToolBlockEditor(sources),new ToolBlockEditor(sources) };
        foreach (var editor in editors)
        {
            editor.SourceSet.SelectedItem = source;
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
        }
        int acquisitions = 0;
        WorkspaceFrameCache Cache() => new((_,_) =>
        {
            acquisitions++;
            using var pixels = new Mat(20,20,MatType.CV_8UC1,acquisitions == 1 ? Scalar.Black : Scalar.White);
            return Task.FromResult(OpenCvSharp.WpfExtensions.BitmapSourceConverter.ToBitmapSource(pixels));
        });
        await StudioWorkspace.RunOnce(editors,_ => {},CancellationToken.None,frameCache: Cache());
        Assert.Equal(1,acquisitions);
        Assert.All(editors,editor => Assert.Contains("count = 0",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail));
        await StudioWorkspace.RunOnce(editors,_ => {},CancellationToken.None,frameCache: Cache());
        Assert.Equal(2,acquisitions);
        Assert.All(editors,editor => Assert.Contains("count = 1",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail));
    });

    [Fact]
    public Task WorkspaceSharesFileSnapshotAcrossBlocksWithinCycle() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"frame.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
            Assert.True(Cv2.ImWrite(path,pixels));
            var source = new ImageSet([path]);
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet> { source };
            var editors = new[] { new ToolBlockEditor(sources),new ToolBlockEditor(sources) };
            foreach (var editor in editors)
            {
                editor.SourceSet.SelectedItem = source;
                editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
                editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
            }
            await StudioWorkspace.RunOnce(editors,index =>
            {
                if (index == 1) { pixels.SetTo(Scalar.White); Assert.True(Cv2.ImWrite(path,pixels)); }
            },CancellationToken.None);
            Assert.All(editors,editor => Assert.Contains("count = 0",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail));
            await StudioWorkspace.RunOnce(editors,_ => {},CancellationToken.None);
            Assert.All(editors,editor => Assert.Contains("count = 1",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail));
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ContinuousWorkspaceCyclesSharedImageSetInLockstep() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var dark = Path.Combine(folder.FullName,"dark.png");
            var bright = Path.Combine(folder.FullName,"bright.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.Black);
            Assert.True(Cv2.ImWrite(dark,pixels));
            pixels.SetTo(Scalar.White);
            Assert.True(Cv2.ImWrite(bright,pixels));
            var source = new ImageSet([dark,bright]);
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet> { source };
            var editors = new[] { new ToolBlockEditor(sources),new ToolBlockEditor(sources) };
            foreach (var editor in editors)
            {
                editor.SourceSet.SelectedItem = source;
                editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
                editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":1000,"BlurKernelSize":1}""";
            }
            editors[1].NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var stop = new CancellationTokenSource();
            var counts = new List<string[]>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StudioWorkspace.RunContinuous(editors,(_,_) => {},cycle =>
            {
                counts.Add(editors.Select(editor => editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail).ToArray());
                if (cycle == 3) stop.Cancel();
            },stop.Token));
            Assert.Equal(3,counts.Count);
            Assert.All(counts[0],row => Assert.Contains("count = 0",row));
            Assert.All(counts[1],row => Assert.Contains("count = 1",row));
            Assert.All(counts[2],row => Assert.Contains("count = 0",row));
            editors[1].NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var fixedStop = new CancellationTokenSource();
            var fixedCounts = new List<string[]>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StudioWorkspace.RunContinuous(editors,(_,_) => {},cycle =>
            {
                fixedCounts.Add(editors.Select(editor => editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail).ToArray());
                if (cycle == 2) fixedStop.Cancel();
            },fixedStop.Token,cycleImages: false));
            Assert.All(fixedCounts,rows => { Assert.Contains("count = 0",rows[0]); Assert.Contains("count = 1",rows[1]); });
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ThresholdToolShowsOutputImage() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"gray.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,new Scalar(30));
            Cv2.Rectangle(pixels,new Rect(5,5,10,10),new Scalar(180),-1);
            Assert.True(Cv2.ImWrite(path,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.threshold"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Threshold")).Text = "100";
            await editor.RunBlock();
            editor.OutputMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.OutputMode.IsChecked);
            var previewOutput = editor.RecordImageLayer.Source;
            editor.ImageRecords.SelectedItem = editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
                .Single(record => record.Label == "LastRun.image2.OutputImage");
            Assert.Same(previewOutput,editor.RecordImageLayer.Source);
            var output = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.RecordImageLayer.Source);
            var data = new byte[400];
            output.CopyPixels(data,20,0);
            Assert.Equal(0,data[0]);
            Assert.Equal(255,data[6*20+6]);
            var automatic = editor.Fields.Children.OfType<CheckBox>().Single(box => Equals(box.Content,"Automatic threshold (Otsu)"));
            automatic.IsChecked = true;
            automatic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Threshold")).IsEnabled);
            await editor.RunBlock();
            Assert.Contains("appliedThreshold = 30",editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ThresholdOutputCanFeedAnotherBlockAfterReopen() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"gray.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,new Scalar(30));
            Cv2.Rectangle(pixels,new Rect(5,5,10,10),new Scalar(180),-1);
            Assert.True(Cv2.ImWrite(path,pixels));
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>();
            var producer = new ToolBlockEditor(sources);
            producer.LoadImage(path);
            producer.Palette.SelectedItem = producer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.threshold"));
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            producer.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Threshold")).Text = "100";
            await producer.RunBlock();
            var link = Assert.Single(producer.ImageOutputs(0));
            Assert.Equal("dbi.image.threshold",link.ToolType);
            var consumer = new ToolBlockEditor(sources);
            consumer.LinkImage(producer,link);
            consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            consumer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            consumer.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"BlurKernelSize":1}""";
            await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
            Assert.Contains("count = 1",consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            var workspacePath = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(workspacePath,sources,[producer,consumer],1).Write(workspacePath);
            var state = await StudioWorkspace.Read(workspacePath);
            var restoredSources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>(state.ResolveSources(workspacePath));
            var restoredProducer = new ToolBlockEditor(restoredSources);
            var restoredConsumer = new ToolBlockEditor(restoredSources);
            restoredProducer.RestoreSession(state.Blocks[0]);
            restoredConsumer.RestoreSession(state.Blocks[1]);
            restoredConsumer.LinkImage(restoredProducer,state.Blocks[1].ImageLink!);
            await StudioWorkspace.RunOnce([restoredProducer,restoredConsumer],_ => {},CancellationToken.None);
            Assert.Contains("count = 1",restoredConsumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ThresholdToolUsesOriginalSixteenBitImage() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"depth16.png");
            using var pixels = new Mat(10,10,MatType.CV_16UC1,new Scalar(1000));
            pixels.Set(2,2,(ushort)1001);
            Assert.True(Cv2.ImWrite(path,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.threshold"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Threshold")).Text = "1000";
            await editor.RunBlock();
            Assert.Equal(NodeRunStatus.Completed,editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Status);
            editor.ImageRecords.SelectedItem = editor.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
                .Single(record => record.Label == "LastRun.image2.OutputImage");
            var output = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.RecordImageLayer.Source);
            var data = new byte[100];
            output.CopyPixels(data,10,0);
            Assert.Equal(0,data[0]);
            Assert.Equal(255,data[22]);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task SmoothOutputLinksToThresholdAfterWorkspaceReopen() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var imagePath = Path.Combine(folder.FullName,"impulse.png");
            using var image = new Mat(7,7,MatType.CV_16UC1,Scalar.Black);
            image.Set(3,3,(ushort)4000);
            Assert.True(Cv2.ImWrite(imagePath,image));
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>();
            var producer = new ToolBlockEditor(sources);
            producer.LoadImage(imagePath);
            producer.Palette.SelectedItem = producer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.smooth"));
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            await producer.RunBlock();
            var link = Assert.Single(producer.ImageOutputs(0));
            var consumer = new ToolBlockEditor(sources);
            consumer.LinkImage(producer,link);
            consumer.Palette.SelectedItem = consumer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.threshold"));
            consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            consumer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            consumer.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Threshold")).Text = "750";
            var path = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(path,sources,[producer,consumer],1).Write(path);
            var saved = await StudioWorkspace.Read(path);
            Assert.Equal("dbi.image.smooth",saved.Blocks[1].ImageLink!.ToolType);
            var restoredSources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>(saved.ResolveSources(path));
            var first = new ToolBlockEditor(restoredSources);
            var second = new ToolBlockEditor(restoredSources);
            first.RestoreSession(saved.Blocks[0]);
            second.RestoreSession(saved.Blocks[1]);
            second.LinkImage(first,saved.Blocks[1].ImageLink!);
            await StudioWorkspace.RunOnce([first,second],_ => {},CancellationToken.None);
            Assert.Equal(NodeRunStatus.Completed,second.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Status);
            second.ImageRecords.SelectedItem = second.ImageRecords.Items.Cast<ToolBlockEditor.ImageRecord>()
                .Single(record => record.Label == "LastRun.image2.OutputImage");
            var output = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(second.RecordImageLayer.Source);
            var data = new byte[49];
            output.CopyPixels(data,7,0);
            Assert.Equal(255,data[3*7+3]);
            Assert.Equal(0,data[3*7+4]);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task SmoothModeCanBeEditedAndSaved() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var editor = new ToolBlockEditor();
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.smooth"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var mode = editor.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Mode"));
            var sigma = editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Sigma"));
            Assert.True(sigma.IsEnabled);
            mode.SelectedItem = SmoothImageMode.Median;
            Assert.False(sigma.IsEnabled);
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            var path = Path.Combine(folder.FullName,"smooth.vision.json");
            await editor.SaveTo(path);
            var reopened = new ToolBlockEditor();
            await reopened.LoadBlock(path);
            reopened.Steps.SelectedIndex = 1;
            Assert.Equal(SmoothImageMode.Median,reopened.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Mode")).SelectedItem);
            Assert.False(reopened.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"Sigma")).IsEnabled);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task MorphologyOutputCanBeConfiguredAndLinked() => OnDesktop(async () =>
    {
        var producer = new ToolBlockEditor();
        producer.LoadImage(ImagePath("reference"));
        producer.Palette.SelectedItem = producer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.morphology"));
        producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        producer.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Operation")).SelectedItem = ImageMorphology.Close;
        producer.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Shape")).SelectedItem = ImageKernelShape.Cross;
        await producer.RunBlock();
        Assert.Equal(NodeRunStatus.Completed,producer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Status);
        var link = Assert.Single(producer.ImageOutputs(0));
        Assert.Equal("dbi.image.morphology",link.ToolType);
        var consumer = new ToolBlockEditor();
        consumer.LinkImage(producer,link);
        Assert.NotNull(consumer.Preview.Source);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(path,[new ImageSet([ImagePath("reference")])],[producer,consumer],1).Write(path);
            var state = await StudioWorkspace.Read(path);
            Assert.Equal(link,state.Blocks[1].ImageLink);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ColorChannelOutputCanFeedAnotherBlock() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"color.png");
            using var pixels = new Mat(10,10,MatType.CV_16UC3,new Scalar(1000,2000,3000));
            Assert.True(Cv2.ImWrite(path,pixels));
            var producer = new ToolBlockEditor();
            producer.LoadImage(path);
            producer.Palette.SelectedItem = producer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.channel"));
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            producer.Fields.Children.OfType<ComboBox>().Single(box => Equals(box.Tag,"Channel")).SelectedItem = ImageChannel.Red;
            await producer.RunBlock();
            var link = Assert.Single(producer.ImageOutputs(0));
            Assert.Equal("dbi.image.channel",link.ToolType);
            var consumer = new ToolBlockEditor();
            consumer.LinkImage(producer,link);
            await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
            consumer.ImageViewer.ShowPixel(new System.Windows.Point(2,2));
            Assert.Contains("3000",consumer.ImageViewer.PositionLabel.Text);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ColorRangeMaskFeedsBlobAcrossBlocks() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"color.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC3,new Scalar(255,0,0));
            Cv2.Rectangle(pixels,new Rect(5,5,10,10),new Scalar(0,0,255),-1);
            Assert.True(Cv2.ImWrite(path,pixels));
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>();
            var producer = new ToolBlockEditor(sources);
            producer.LoadImage(path);
            producer.Palette.SelectedItem = producer.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.colorrange"));
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            foreach (var (name,value) in new[] { ("RedMin","200"), ("GreenMax","80"), ("BlueMax","80") })
                producer.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,name)).Text = value;
            await producer.RunBlock();
            var consumer = new ToolBlockEditor(sources);
            var link = Assert.Single(producer.ImageOutputs(0));
            consumer.LinkImage(producer,link);
            consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            consumer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            consumer.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"BlurKernelSize":1}""";
            await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None);
            Assert.Contains("count = 1",consumer.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Detail);
            var workspace = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(workspace,sources,[producer,consumer],1).Write(workspace);
            Assert.Equal(link,(await StudioWorkspace.Read(workspace)).Blocks[1].ImageLink);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task TeachColorRangeUsesNativeSixteenBitSamples() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"colors.png");
            using var pixels = new Mat(6,6,MatType.CV_16UC3,new Scalar(1000,2000,3000));
            pixels.Set(2,2,new Vec3w(1001,2002,3003));
            Assert.True(Cv2.ImWrite(path,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.colorrange"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            Assert.Equal(Visibility.Visible,editor.DrawRegion.Visibility);
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"SampleTolerance")).Text = "10";
            editor.TeachRegion(new Rect(1,1,2,2));
            using var settings = System.Text.Json.JsonDocument.Parse(editor.Settings.Text);
            Assert.Equal(2990,settings.RootElement.GetProperty("RedMin").GetInt32());
            Assert.Equal(3013,settings.RootElement.GetProperty("RedMax").GetInt32());
            Assert.Equal(1990,settings.RootElement.GetProperty("GreenMin").GetInt32());
            Assert.Equal(2012,settings.RootElement.GetProperty("GreenMax").GetInt32());
            Assert.Equal(990,settings.RootElement.GetProperty("BlueMin").GetInt32());
            Assert.Equal(1011,settings.RootElement.GetProperty("BlueMax").GetInt32());
            await editor.RunBlock();
            Assert.Equal(NodeRunStatus.Completed,editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Status);
            using var gray = new Mat(6,6,MatType.CV_8UC1,Scalar.White);
            var grayPath = Path.Combine(folder.FullName,"gray.png");
            Assert.True(Cv2.ImWrite(grayPath,gray));
            editor.LoadImage(grayPath);
            var before = editor.Settings.Text;
            Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(1,1,2,2)));
            Assert.Equal(before,editor.Settings.Text);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task TeachColorRangeFromProcessedImage() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"color.png");
            using var pixels = new Mat(7,7,MatType.CV_16UC3,Scalar.Black);
            pixels.Set(3,3,new Vec3w(0,0,4000));
            Assert.True(Cv2.ImWrite(path,pixels));
            var editor = new ToolBlockEditor();
            editor.LoadImage(path);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.smooth"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.colorrange"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var input = editor.InputControls.Children.OfType<ComboBox>().Single();
            input.SelectedItem = input.Items.Cast<object>().Single(item => item.ToString() == "image2.outputImage");
            Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(3,3,1,1)));
            editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(node => node.TypeId == "dbi.image.smooth");
            await editor.RunSelectedTool();
            editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(node => node.TypeId == "dbi.image.colorrange");
            editor.DrawRegion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(editor.RecordImageLayer.Source);
            editor.TeachRegion(new Rect(3,3,1,1));
            using (var settings = System.Text.Json.JsonDocument.Parse(editor.Settings.Text))
                Assert.Equal(1000,settings.RootElement.GetProperty("RedMin").GetInt32());
            editor.TeachRegion(new Rect(4,3,1,1));
            using (var settings = System.Text.Json.JsonDocument.Parse(editor.Settings.Text))
                Assert.Equal(500,settings.RootElement.GetProperty("RedMin").GetInt32());
            editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(node => node.TypeId == "dbi.image.smooth");
            editor.Fields.Children.OfType<TextBox>().Single(box => Equals(box.Tag,"KernelSize")).Text = "5";
            editor.Steps.SelectedItem = editor.Steps.Items.Cast<RecipeNode>().Single(node => node.TypeId == "dbi.image.colorrange");
            Assert.Throws<InvalidDataException>(() => editor.TeachRegion(new Rect(3,3,1,1)));
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task EscapeCancelsColorSamplingWithoutChangingSettings() => OnDesktop(() =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var editor = new ToolBlockEditor();
        var host = new System.Windows.Window { Content = editor, ShowInTaskbar = false };
        try
        {
            var path = Path.Combine(folder.FullName,"color.png");
            using var pixels = new Mat(10,10,MatType.CV_8UC3,new Scalar(5,10,20));
            Assert.True(Cv2.ImWrite(path,pixels));
            host.Show();
            editor.LoadImage(path);
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("dbi.image.colorrange"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            var before = editor.Settings.Text;
            editor.DrawRegion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(editor.RecordImageLayer.Source);
            var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(host),0,System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            editor.Surface.RaiseEvent(args);
            Assert.True(args.Handled);
            Assert.Equal(before,editor.Settings.Text);
            Assert.Null(editor.RecordImageLayer.Source);
            Assert.Contains("cancelled",editor.Status.Text);
        }
        finally { host.Close(); folder.Delete(true); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task FailedWorkspaceCycleClearsPreviousDownstreamResults() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"frame.png");
            using var pixels = new Mat(20,20,MatType.CV_8UC1,Scalar.White);
            Assert.True(Cv2.ImWrite(path,pixels));
            var producer = new ToolBlockEditor();
            producer.LoadImage(path);
            producer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            producer.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            producer.OutputSource.SelectedItem = producer.OutputSource.Items.Cast<object>().Single(item => item.ToString() == "blob.count");
            producer.OutputName.Text = "Count";
            producer.AddOutput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var consumer = new ToolBlockEditor();
            consumer.Palette.SelectedIndex = consumer.Palette.Items.Count - 3;
            consumer.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            consumer.LinkNumber(producer,new BlockNumberLink(0,"Count","input"));
            await StudioWorkspace.RunOnce([producer,consumer],_ => {},CancellationToken.None,true);
            Assert.NotEmpty(consumer.Records.Items);
            File.Delete(path);
            var started = new List<int>();
            var finished = new List<(int Index,GraphRunStatus Status,string Detail)>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => StudioWorkspace.RunOnce([producer,consumer],started.Add,CancellationToken.None,true,
                finished: (index,status,detail) => finished.Add((index,status,detail))));
            Assert.Equal(new[] { 0 },started);
            var failure = Assert.Single(finished);
            Assert.Equal((0,GraphRunStatus.Faulted),(failure.Index,failure.Status));
            Assert.Contains("Cannot read image",failure.Detail);
            Assert.Null(consumer.Records.ItemsSource);
            Assert.Empty(consumer.Records.Items);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ContinuousRunCyclesDifferentImageSizes() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        ToolBlockEditor? editor = null;
        try
        {
            var first = Path.Combine(folder.FullName,"first.png");
            var second = Path.Combine(folder.FullName,"second.png");
            using var small = new Mat(12,18,MatType.CV_8UC1,Scalar.Black);
            using var large = new Mat(20,30,MatType.CV_8UC1,Scalar.White);
            Assert.True(Cv2.ImWrite(first,small));
            Assert.True(Cv2.ImWrite(second,large));
            editor = new ToolBlockEditor();
            editor.LoadImages([first,second]);
            editor.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && editor.SetResults.Items.Count < 2; i++) await Task.Delay(25);
            Assert.Equal(new[] { "Completed","Completed" },
                editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().OrderBy(row => row.Index).Select(row => row.Status));
            editor.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(editor.Preview.Source);
            Assert.Contains((bitmap.PixelWidth,bitmap.PixelHeight),new[] { (18,12),(30,20) });
            Assert.Equal((double)bitmap.PixelWidth,editor.Surface.Width);
            Assert.Equal((double)bitmap.PixelHeight,editor.Surface.Height);
        }
        finally
        {
            if (editor is not null && !editor.EditorDock.IsEnabled)
            {
                editor.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            }
            folder.Delete(true);
        }
    });

    [Fact]
    public Task ContinuousRunCanRestartAfterToolFailure() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        try
        {
            editor.LoadImage(ImagePath("reference"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"UseRoi":true,"RoiX":10000,"RoiY":10000,"RoiWidth":10,"RoiHeight":10,"BlurKernelSize":1}""";
            editor.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && !editor.EditorDock.IsEnabled; i++) await Task.Delay(25);
            Assert.True(editor.EditorDock.IsEnabled);
            Assert.Equal("Faulted",Assert.Single(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>()).Status);
            editor.Settings.Text = """{"ThresholdValue":127,"MinArea":1,"MaxArea":100000,"BlurKernelSize":1}""";
            editor.RepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && !editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().Any(row => row.Status == "Completed"); i++)
                await Task.Delay(25);
            Assert.Contains(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>(),row => row.Status == "Completed");
        }
        finally
        {
            if (!editor.EditorDock.IsEnabled)
            {
                editor.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            }
        }
    });

    [Fact]
    public Task ImageSetReportsToolFailureForOnlyTheAffectedImage() => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var largePath = Path.Combine(folder.FullName,"large.png");
            var smallPath = Path.Combine(folder.FullName,"small.png");
            using var large = new Mat(40,40,MatType.CV_8UC1,Scalar.White);
            using var small = new Mat(10,10,MatType.CV_8UC1,Scalar.White);
            Assert.True(Cv2.ImWrite(largePath,large));
            Assert.True(Cv2.ImWrite(smallPath,small));
            var editor = new ToolBlockEditor();
            editor.LoadImages([largePath,smallPath,largePath]);
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.Settings.Text = """{"UseRoi":true,"RoiX":20,"RoiY":20,"RoiWidth":10,"RoiHeight":10,"BlurKernelSize":1,"MinArea":1}""";
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            var rows = editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().OrderBy(row => row.Index).ToArray();
            Assert.Equal(new[] { "Completed","Faulted","Completed" },rows.Select(row => row.Status));
            Assert.Contains("Faulted: 1",editor.Status.Text);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task StopImageSetKeepsCompletedResultsAndAllowsRestart() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImages([ImagePath("reference"),ImagePath("wide"),ImagePath("shifted")]);
        var rows = (System.Collections.Specialized.INotifyCollectionChanged)editor.SetResults.ItemsSource;
        System.Collections.Specialized.NotifyCollectionChangedEventHandler stop = (_,e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                editor.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        rows.CollectionChanged += stop;
        try
        {
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            Assert.Equal("Stopped",editor.Status.Text);
            Assert.Equal("Completed",Assert.Single(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>()).Status);
        }
        finally { rows.CollectionChanged -= stop; }
        editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        Assert.Equal(3,editor.SetResults.Items.Count);
        Assert.All(editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>(),row => Assert.Equal("Completed",row.Status));
    });

    [Fact]
    public Task ReviewImageSetResultShowsChosenFrame() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImages([ImagePath("reference"),ImagePath("wide")]);
        editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        Assert.Equal(2,editor.SetResults.Items.Count);
        editor.SetResults.SelectedIndex = 0;
        editor.SetResults.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        Assert.Contains("reference.png",editor.FrameLabel.Text);
        Assert.True(editor.ImageTab.IsSelected);
        Assert.Equal(2,editor.SetResults.Items.Count);
        editor.SetResults.SelectedIndex = 1;
        editor.SetResults.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        Assert.Contains("wide.png",editor.FrameLabel.Text);
        Assert.Equal(2,editor.SetResults.Items.Count);
    });

    [Fact]
    public Task ReviewImageSetResultWithEnter() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        var host = new System.Windows.Window { Content = editor,ShowInTaskbar = false };
        try
        {
            host.Show();
            editor.LoadImages([ImagePath("reference"),ImagePath("wide")]);
            editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
            editor.SetResults.SelectedIndex = 0;
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                System.Windows.PresentationSource.FromVisual(host),0,System.Windows.Input.Key.Enter)
                { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent };
            editor.SetResults.RaiseEvent(key);
            Assert.True(key.Handled);
            Assert.Contains("reference.png",editor.FrameLabel.Text);
            Assert.True(editor.ImageTab.IsSelected);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task ElectricReviewPreservesImageSetResults() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImages([ImagePath("reference"),ImagePath("wide")]);
        editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
        editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        var before = editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>().ToArray();
        Assert.Equal(2,before.Length);
        editor.ElectricMode.IsChecked = true;
        editor.SetResults.SelectedIndex = 0;
        editor.SetResults.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        for (int i = 0; i < 200 && editor.Records.Items.Count == 0; i++) await Task.Delay(25);
        Assert.Contains("reference.png",editor.FrameLabel.Text);
        Assert.Equal(NodeRunStatus.Completed,editor.Records.Items.Cast<ToolBlockEditor.RunRecord>().Last().Status);
        Assert.Equal(before,editor.SetResults.Items.Cast<ToolBlockEditor.ImageRun>());
    });

    [Fact]
    public Task ChangingImageSourceClearsPreviousSetResults() => OnDesktop(async () =>
    {
        var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>
        {
            new ImageSet([ImagePath("reference"),ImagePath("wide")]),
            new ImageSet([ImagePath("shifted")])
        };
        var editor = new ToolBlockEditor(sources);
        editor.SourceSet.SelectedIndex = 0;
        editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        Assert.Equal(2,editor.SetResults.Items.Count);
        editor.SourceSet.SelectedIndex = 1;
        Assert.Empty(editor.SetResults.Items);
        Assert.Contains("shifted.png",editor.FrameLabel.Text);
        Assert.NotNull(editor.Preview.Source);
    });

    [Fact]
    public Task ClearingImageSourceClearsFrameAndResults() => OnDesktop(async () =>
    {
        var editor = new ToolBlockEditor();
        editor.LoadImages([ImagePath("reference"),ImagePath("wide")]);
        editor.RunSetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!editor.EditorDock.IsEnabled) await Task.Delay(5);
        Assert.NotEmpty(editor.SetResults.Items);
        editor.SourceSet.SelectedIndex = -1;
        Assert.Null(editor.Preview.Source);
        Assert.Empty(editor.SetResults.Items);
        Assert.Empty(editor.Records.Items);
        Assert.Equal("",editor.FrameLabel.Text);
        Assert.False(editor.PreviousFrame.IsEnabled);
        Assert.False(editor.NextFrame.IsEnabled);
        Assert.Equal(Visibility.Collapsed,editor.FramePicker.Visibility);
        var missing = await Assert.ThrowsAsync<InvalidDataException>(() => editor.RunBlock());
        Assert.Contains("Choose an image source",missing.Message);
        Assert.Empty(editor.Records.Items);
        editor.SourceSet.SelectedIndex = 0;
        Assert.NotNull(editor.Preview.Source);
        Assert.True(editor.NextFrame.IsEnabled);
        await editor.RunBlock();
        Assert.All(editor.Records.Items.Cast<ToolBlockEditor.RunRecord>(),row => Assert.Equal(NodeRunStatus.Completed,row.Status));
    });

    [Fact]
    public Task SwitchingToCameraClearsImageSetNavigation() => OnDesktop(() =>
    {
        var camera = new ImageSet(new CameraSource(
            new GigECamera("Vendor","Model","42","Camera","192.0.2.1","001122334455"),"Mono8"));
        var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>
        {
            new ImageSet([ImagePath("reference"),ImagePath("wide")]),camera
        };
        var editor = new ToolBlockEditor(sources);
        editor.SourceSet.SelectedIndex = 0;
        editor.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(editor.PreviousFrame.IsEnabled);
        editor.SourceSet.SelectedItem = camera;
        Assert.False(editor.PreviousFrame.IsEnabled);
        Assert.False(editor.NextFrame.IsEnabled);
        Assert.Equal(Visibility.Collapsed,editor.FramePicker.Visibility);
        Assert.Null(editor.Preview.Source);
        Assert.Contains("Run to acquire",editor.Status.Text);
        editor.SourceSet.SelectedIndex = 0;
        Assert.Equal(Visibility.Visible,editor.FramePicker.Visibility);
        Assert.True(editor.NextFrame.IsEnabled);
        editor.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("wide.png",editor.FrameLabel.Text);
        Assert.True(editor.PreviousFrame.IsEnabled);
        Assert.False(editor.NextFrame.IsEnabled);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task WorkspaceRestoresSelectedCameraOrImageSet(bool selectCamera) => OnDesktop(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var sources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>
            {
                new ImageSet([ImagePath("reference"),ImagePath("wide")]),
                new ImageSet(new CameraSource(new GigECamera("Vendor","Model","42","Camera","192.0.2.1","001122334455"),"Mono8"))
            };
            var editor = new ToolBlockEditor(sources);
            editor.SourceSet.SelectedIndex = selectCamera ? 0 : 1;
            editor.SourceSet.SelectedIndex = selectCamera ? 1 : 0;
            if (!selectCamera) editor.FramePicker.SelectedIndex = 1;
            var path = Path.Combine(folder.FullName,"workspace.json");
            await StudioWorkspace.Capture(path,sources,[editor],0).Write(path);
            var state = await StudioWorkspace.Read(path);
            var restoredSources = new System.Collections.ObjectModel.ObservableCollection<ImageSet>(state.ResolveSources(path));
            var restored = new ToolBlockEditor(restoredSources);
            restored.RestoreSession(state.Blocks[0]);
            Assert.Equal(selectCamera ? 1 : 0,restored.SourceSet.SelectedIndex);
            if (selectCamera) Assert.Null(restored.Preview.Source);
            else Assert.Contains("wide.png",restored.FrameLabel.Text);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public async Task FailedDatabaseSaveKeepsPreviousReference()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var source = new ImageSet([ImagePath("reference")]);
            var validPath = Path.Combine(folder.FullName,"valid.images.json");
            await source.SaveDatabase(validPath);
            var failedPath = Path.Combine(folder.FullName,"missing","next.images.json");
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => source.SaveDatabase(failedPath));
            Assert.Equal(validPath,source.DatabasePath);
            Assert.Equal("valid.images.json",source.Name);
            Assert.Equal(source.Files,(await ImageSet.OpenDatabase(validPath)).Files);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public Task RotatedRecipeOverlaysAndStandaloneMatchFollowTheTaughtOrigin() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        var editor = new InspectionWindow();
        try
        {
            editor.LoadImage(ImagePath("reference"),true);
            editor.Teach(new Rect(12,14,16,16),true);
            editor.Teach(new Rect(36,28,46,10),false);
            editor.AngleLimit.Text = "90";
            editor.AngleStep.Text = "30";
            string recipePath = Path.Combine(directory.FullName,"rotation.vision.json");
            await editor.SaveRecipe(recipePath);
            await editor.OpenRecipe(recipePath);
            Assert.Equal(("90","30"),(editor.AngleLimit.Text,editor.AngleStep.Text));
            using var reference = Cv2.ImRead(ImagePath("reference"));
            using var rotated = new Mat();
            Cv2.Rotate(reference,rotated,RotateFlags.Rotate90Clockwise);
            string imagePath = Path.Combine(directory.FullName,"turned.png");
            rotated.SaveImage(imagePath);
            editor.LoadImage(imagePath,false);
            await editor.RunInspection();
            Assert.Contains("90 deg",editor.Report.Text);
            Assert.Contains("20 px",editor.Report.Text);
            Assert.Equal(90,Assert.IsType<System.Windows.Media.RotateTransform>(editor.Measurement.RenderTransform).Angle);
            Assert.Equal(editor.EdgePair.X1,editor.EdgePair.X2);
            Assert.Equal(20,Math.Abs(editor.EdgePair.Y2-editor.EdgePair.Y1));

            using var pattern = new PatternMatchTool();
            using var crop = new Mat(reference,new Rect(12,14,16,16));
            pattern.SetTemplate(crop);
            var result = pattern.Execute(rotated,new VisionParameters { AngleLimit=90, AngleStep=30 });
            using var overlay = result.ProcessedImage;
            Assert.Equal(new Pose2D(reference.Height-1-14,12,90),result.MatchPose);
            Assert.Equal(4,result.MatchCorners.Length);
            Assert.Equal(result.MatchLocation,Cv2.BoundingRect(result.MatchCorners));
            editor.MaxScalePercent.Text = "150";
            editor.ScaleStepPercent.Text = "25";
            editor.LimitSpace.SelectedIndex = 1;
            await editor.SaveRecipe(recipePath);
            await editor.OpenRecipe(recipePath);
            Assert.Equal(("150","25",1),(editor.MaxScalePercent.Text,editor.ScaleStepPercent.Text,editor.LimitSpace.SelectedIndex));
            using var enlarged = new Mat();
            using var scale = Mat.FromArray(new double[,] {{1.5,0,0},{0,1.5,0}});
            Cv2.WarpAffine(rotated,enlarged,scale,new OpenCvSharp.Size(rotated.Width*2,rotated.Height*2));
            enlarged.SaveImage(imagePath);
            editor.LoadImage(imagePath,false);
            await editor.RunInspection();
            Assert.Contains("20 taught px",editor.Report.Text);
            Assert.Contains("OK",editor.Report.Text);
            Assert.Equal(69,editor.Measurement.Width);
            Assert.Equal(30,Math.Abs(editor.EdgePair.Y2-editor.EdgePair.Y1));
            editor.LimitSpace.SelectedIndex = 0;
            await editor.RunInspection();
            Assert.Contains("30 px",editor.Report.Text);
            Assert.Contains("NG",editor.Report.Text);
        }
        finally { editor.Close(); directory.Delete(true); }
    });

    private static void AssertGreenOverlay(MainViewModel vm)
    {
        Assert.NotNull(vm.ProcessedImage);
        Assert.Equal(vm.OriginalImage!.PixelWidth, vm.ProcessedImage.PixelWidth);
        Assert.Equal(vm.OriginalImage.PixelHeight, vm.ProcessedImage.PixelHeight);
        var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(vm.ProcessedImage,
            System.Windows.Media.PixelFormats.Bgr24, null, 0);
        int stride = image.PixelWidth * 3;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        Assert.Contains(Enumerable.Range(0, pixels.Length / 3), i =>
            pixels[i*3+1] > pixels[i*3]+40 && pixels[i*3+1] > pixels[i*3+2]+40);
    }

    [Fact]
    public Task SingleToolVideoReplaysAfterSwitchingTools() => OnDesktop(async () =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.avi");
        try
        {
            using var pattern = new PatternMatchTool();
            using var ocr = new OcrTool();
            var vm = new MainViewModel([new BlobTool(), pattern, new BarcodeTool(), new CaliperTool(), ocr],
                new VisionParameters()) { IsRealTimeEnabled = false };
            using var frame = new Mat(240, 400, MatType.CV_8UC3, Scalar.Black);
            Cv2.Rectangle(frame, new Rect(80, 50, 120, 100), Scalar.White, -1);
            using var template = new Mat(frame, new Rect(64, 34, 48, 48));
            pattern.SetTemplate(template);
            using (var writer = new VideoWriter(path, FourCC.MJPG, 10, frame.Size()))
            {
                writer.Write(frame);
                writer.Write(frame);
            }
            await vm.ImportVideoAsync(path);
            Assert.Null(vm.LastResult);
            foreach (var tool in vm.Tools)
            {
                vm.SelectedTool = tool;
                Assert.True(vm.RunVideoCommand.CanExecute(null));
                await vm.RunVideoCommand.ExecuteAsync(null);
                Assert.StartsWith("Frame 2/2", vm.VideoProgress);
                Assert.NotNull(vm.LastResult);
                if (tool is BlobTool or PatternMatchTool) AssertGreenOverlay(vm);
            }
            await vm.LoadImageFileAsync(ImagePath("reference"));
            Assert.False(vm.RunVideoCommand.CanExecute(null));
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public Task FiveStudioCommandsProduceKnownOutputs() => OnDesktop(async () =>
    {
        using var pattern = new PatternMatchTool();
        using var ocr = new OcrTool();
        var blob = new BlobTool();
        var barcode = new BarcodeTool();
        var caliper = new CaliperTool();
        var vm = new MainViewModel([blob,pattern,caliper,ocr,barcode],new VisionParameters()) { IsRealTimeEnabled = false };
        using var reference = Cv2.ImRead(ImagePath("reference"));
        using var crop = new Mat(reference,new Rect(12,14,16,16));
        pattern.SetTemplate(crop);
        await vm.LoadImageFileAsync(ImagePath("reference"));
        await vm.ExecuteToolCommand.ExecuteAsync(null);
        Assert.NotEmpty(vm.LastResult!.Blobs!);
        AssertGreenOverlay(vm);
        vm.SelectedTool = pattern;
        await vm.ExecuteToolCommand.ExecuteAsync(null);
        Assert.Equal(new Rect(12,14,16,16),vm.LastResult!.MatchLocation);
        AssertGreenOverlay(vm);
        vm.SelectedTool = caliper;
        caliper.SetSearchRegion(new Rect(36,28,46,10));
        await vm.ExecuteToolCommand.ExecuteAsync(null);
        Assert.Equal(20,vm.LastResult!.MeasuredDistance);
        AssertGreenOverlay(vm);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName,"input.png");
            using var letters = new Mat(150,530,MatType.CV_8UC3,Scalar.White);
            Cv2.PutText(letters,"VISION 123",new(25,95),HersheyFonts.HersheySimplex,2,Scalar.Black,3);
            letters.SaveImage(path);
            await vm.LoadImageFileAsync(path);
            vm.SelectedTool = ocr;
            await vm.ExecuteToolCommand.ExecuteAsync(null);
            Assert.True(vm.LastResult!.Success,vm.LastResult.ErrorMessage);
            Assert.Contains("123",vm.LastResult.Text);
            Assert.NotEmpty(vm.OverlayShapes);
            Assert.Equal(vm.LastResult.WordBounds.Length,vm.OverlayShapes.Count);
            AssertGreenOverlay(vm);
            var qr = new MultiFormatWriter().encode("VISION-123",BarcodeFormat.QR_CODE,240,240);
            using var pixels = new Mat(qr.Height,qr.Width,MatType.CV_8UC1);
            for (int y=0;y<qr.Height;y++)
                for (int x=0;x<qr.Width;x++) pixels.Set(y,x,qr[x,y] ? (byte)0 : (byte)255);
            pixels.SaveImage(path);
            await vm.LoadImageFileAsync(path);
            vm.SelectedTool = barcode;
            await vm.ExecuteToolCommand.ExecuteAsync(null);
            Assert.Equal("VISION-123",vm.LastResult!.BarcodeValue);
            AssertGreenOverlay(vm);
        }
        finally { directory.Delete(true); }
    });
}
