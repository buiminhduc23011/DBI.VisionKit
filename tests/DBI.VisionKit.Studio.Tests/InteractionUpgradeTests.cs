using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.UI.Views;
using OpenCvSharp;
using Xunit;
using Point = System.Windows.Point;
using Rect = OpenCvSharp.Rect;
using Window = System.Windows.Window;
using Frame = DBI.VisionKit.Core.Frame;

namespace DBI.VisionKit.Studio.Tests;

[Collection("WPF desktop")]
public class InteractionUpgradeTests
{
    private static string ImagePath(string name) => Path.Combine(AppContext.BaseDirectory,"images",name+".png");

    [Fact]
    public Task ViewportKeepsViewWhenFramesAndParametersRefresh() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        var host = new Window { Content = editor, Width = 1050, Height = 700, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            editor.LoadImage(ImagePath("reference"));
            host.UpdateLayout();
            var viewer = editor.ImageViewer;
            double fitScale = editor.Surface.RenderTransform.Value.M11;
            viewer.ZoomAt(new Point(30,30),fitScale * 2);
            var zoomed = editor.Surface.RenderTransform.Value;
            Assert.NotEqual(fitScale,zoomed.M11);

            // Re-loading, selecting another tool and editing parameters must not throw the view back to Fit.
            editor.LoadImage(ImagePath("reference"));
            host.UpdateLayout();
            Assert.Equal(zoomed.M11,editor.Surface.RenderTransform.Value.M11,6);
            Assert.Equal(zoomed.OffsetX,editor.Surface.RenderTransform.Value.OffsetX,6);
            Assert.Equal(zoomed.OffsetY,editor.Surface.RenderTransform.Value.OffsetY,6);

            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("TypeId = dbi.blob }"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(zoomed.M11,editor.Surface.RenderTransform.Value.M11,6);

            editor.Settings.Text = """{"ThresholdValue":127,"MinArea":100,"MaxArea":100000,"BlurKernelSize":1}""";
            host.UpdateLayout();
            Assert.Equal(zoomed.M11,editor.Surface.RenderTransform.Value.M11,6);
            Assert.Equal(zoomed.OffsetX,editor.Surface.RenderTransform.Value.OffsetX,6);

            editor.GrayMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(zoomed.M11,editor.Surface.RenderTransform.Value.M11,6);
            Assert.Equal(zoomed.OffsetX,editor.Surface.RenderTransform.Value.OffsetX,6);

            viewer.FitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(fitScale,editor.Surface.RenderTransform.Value.M11,6);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ViewportKeyboardNavigatesZoomAndFit() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        var host = new Window { Content = editor, Width = 1050, Height = 700, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            editor.LoadImage(ImagePath("reference"));
            host.UpdateLayout();
            var viewer = editor.ImageViewer;
            double fitScale = editor.Surface.RenderTransform.Value.M11;
            viewer.ZoomAt(new Point(30,30),fitScale * 2);

            var fitKey = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(host)!,0,Key.F)
                { RoutedEvent = Keyboard.KeyDownEvent };
            viewer.Viewport.RaiseEvent(fitKey);
            Assert.True(fitKey.Handled);
            Assert.Equal(fitScale,editor.Surface.RenderTransform.Value.M11,6);

            var plusKey = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(host)!,0,Key.OemPlus)
                { RoutedEvent = Keyboard.KeyDownEvent };
            viewer.Viewport.RaiseEvent(plusKey);
            Assert.True(plusKey.Handled);
            Assert.Equal(fitScale * 1.25,editor.Surface.RenderTransform.Value.M11,6);

            var minusKey = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(host)!,0,Key.OemMinus)
                { RoutedEvent = Keyboard.KeyDownEvent };
            viewer.Viewport.RaiseEvent(minusKey);
            Assert.Equal(fitScale,editor.Surface.RenderTransform.Value.M11,6);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BlobRoiCanBeDraggedResizedAndNudgedWithoutRedrawing() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        var host = new Window { Content = editor, Width = 1050, Height = 700, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            editor.LoadImage(ImagePath("reference"));
            host.UpdateLayout();
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("TypeId = dbi.blob }"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.TeachRegion(new Rect(20,30,40,50));

            Assert.Equal(new System.Windows.Rect(20,30,40,50),editor.EditableRoi);
            Assert.Equal(Visibility.Visible,editor.RoiEditFrame.Visibility);
            Assert.Equal(ToolBlockEditor.RoiHandle.Move,editor.HitTestEditableRoi(new Point(40,55)));
            Assert.Equal(ToolBlockEditor.RoiHandle.BottomRight,editor.HitTestEditableRoi(new Point(60,80)));
            Assert.Equal(ToolBlockEditor.RoiHandle.None,editor.HitTestEditableRoi(new Point(130,10)));

            Assert.True(editor.BeginRoiDrag(new Point(40,55)));
            editor.UpdateRoiDrag(new Point(45,60));
            Assert.Contains("X 25",editor.Status.Text);
            editor.FinishRoiDrag(new Point(45,60));
            Assert.Equal(new System.Windows.Rect(25,35,40,50),editor.EditableRoi);
            var moved = JsonNode.Parse(editor.Settings.Text)!;
            Assert.Equal(25,moved["RoiX"]!.GetValue<int>());
            Assert.Equal(35,moved["RoiY"]!.GetValue<int>());
            Assert.Equal(40,moved["RoiWidth"]!.GetValue<int>());
            Assert.Equal(50,moved["RoiHeight"]!.GetValue<int>());

            Assert.Equal(ToolBlockEditor.RoiHandle.BottomRight,editor.HitTestEditableRoi(new Point(65,85)));
            Assert.True(editor.BeginRoiDrag(new Point(65,85)));
            editor.FinishRoiDrag(new Point(75,90));
            Assert.Equal(new System.Windows.Rect(25,35,50,55),editor.EditableRoi);
            var resized = JsonNode.Parse(editor.Settings.Text)!;
            Assert.Equal(50,resized["RoiWidth"]!.GetValue<int>());
            Assert.Equal(55,resized["RoiHeight"]!.GetValue<int>());

            Assert.True(editor.TryNudgeEditableRoi(-5,3));
            Assert.Equal(new System.Windows.Rect(20,37,50,55),editor.EditableRoi);
            Assert.True(editor.TryNudgeEditableRoi(-1000,0));
            Assert.Equal(new System.Windows.Rect(0,37,50,55),editor.EditableRoi);
            Assert.False(editor.TryNudgeEditableRoi(-1,0));
            Assert.False(editor.BeginRoiDrag(new Point(145,5)));
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EscapeCancelsAnInProgressRoiDrag() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        var host = new Window { Content = editor, Width = 1050, Height = 700, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            editor.LoadImage(ImagePath("reference"));
            host.UpdateLayout();
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("TypeId = dbi.blob }"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.InputControls.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
            editor.TeachRegion(new Rect(20,30,40,50));
            Assert.True(editor.BeginRoiDrag(new Point(40,55)));
            editor.UpdateRoiDrag(new Point(50,65));
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(host)!,0,Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            editor.Surface.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Equal(new System.Windows.Rect(20,30,40,50),editor.EditableRoi);
            var data = JsonNode.Parse(editor.Settings.Text)!;
            Assert.Equal(20,data["RoiX"]!.GetValue<int>());
            Assert.Equal(30,data["RoiY"]!.GetValue<int>());
            Assert.Equal("ROI edit cancelled.",editor.Status.Text);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LocatorSearchRegionIsDirectlyEditable() => OnDesktop(() =>
    {
        var editor = new ToolBlockEditor();
        var host = new Window { Content = editor, Width = 1050, Height = 700, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            editor.LoadImage(ImagePath("reference"));
            host.UpdateLayout();
            editor.Palette.SelectedItem = editor.Palette.Items.Cast<object>().Single(item => item.ToString()!.Contains("TypeId = dbi.locate }"));
            editor.AddTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editor.TeachSearchRegion(new Rect(10,12,30,20));
            Assert.Equal(new System.Windows.Rect(10,12,30,20),editor.EditableRoi);
            Assert.True(editor.BeginRoiDrag(new Point(25,22)));
            editor.FinishRoiDrag(new Point(30,26));
            Assert.Equal(new System.Windows.Rect(15,16,30,20),editor.EditableRoi);
            var data = JsonNode.Parse(editor.Settings.Text)!;
            Assert.Equal(15,data["SearchX"]!.GetValue<int>());
            Assert.Equal(16,data["SearchY"]!.GetValue<int>());
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public async Task ColorRangeReportsMatchedRegionMetrics()
    {
        using var pixels = new Mat(10,20,MatType.CV_8UC3,Scalar.Black);
        Cv2.Rectangle(pixels,new Rect(5,2,4,3),new Scalar(0,0,255),-1);
        using var frame = Frame.CopyOf(pixels,"test");
        var node = new RecipeNode("color","dbi.image.colorrange")
        {
            Parameters = JsonSerializer.SerializeToElement(new ColorRangeSettings(
                RedMin: 200,RedMax: 255,GreenMin: 0,GreenMax: 60,BlueMin: 0,BlueMax: 60))
        };
        var outputs = await new ColorRangeTool().ExecuteAsync(node,
            new Dictionary<string,object?> { ["frame"] = frame },CancellationToken.None);
        Assert.Equal(12d,outputs["matchedPixels"]);
        Assert.Equal(6d,outputs["coverage"]);
        Assert.Equal(5d,outputs["bboxX"]);
        Assert.Equal(2d,outputs["bboxY"]);
        Assert.Equal(4d,outputs["bboxWidth"]);
        Assert.Equal(3d,outputs["bboxHeight"]);
        Assert.Equal(6.5d,(double)outputs["centerX"]!,6);
        Assert.Equal(3d,(double)outputs["centerY"]!,6);
        Assert.IsAssignableFrom<Frame>(outputs["outputImage"]);
    }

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
        if (!done.Task.Wait(TimeSpan.FromMinutes(2))) throw new TimeoutException("Desktop interaction test timed out.");
        return done.Task;
    }
}
