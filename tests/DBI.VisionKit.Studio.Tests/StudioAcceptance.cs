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

public class StudioAcceptance
{
    private static string ImagePath(string name) => Path.Combine(AppContext.BaseDirectory,"images",name+".png");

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
                recipe.Assets.Clear();
                Assert.Contains("locate",Assert.Throws<InvalidDataException>(() => sdk.Validate(recipe)).Message);
            }
            finally { studio.Close(); }
        }
        finally { directory.Delete(true); }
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
        vm.SelectedTool = pattern;
        await vm.ExecuteToolCommand.ExecuteAsync(null);
        Assert.Equal(new Rect(12,14,16,16),vm.LastResult!.MatchLocation);
        vm.SelectedTool = caliper;
        caliper.SetSearchRegion(new Rect(36,28,46,10));
        await vm.ExecuteToolCommand.ExecuteAsync(null);
        Assert.Equal(20,vm.LastResult!.MeasuredDistance);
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
            var qr = new MultiFormatWriter().encode("VISION-123",BarcodeFormat.QR_CODE,240,240);
            using var pixels = new Mat(qr.Height,qr.Width,MatType.CV_8UC1);
            for (int y=0;y<qr.Height;y++)
                for (int x=0;x<qr.Width;x++) pixels.Set(y,x,qr[x,y] ? (byte)0 : (byte)255);
            pixels.SaveImage(path);
            await vm.LoadImageFileAsync(path);
            vm.SelectedTool = barcode;
            await vm.ExecuteToolCommand.ExecuteAsync(null);
            Assert.Equal("VISION-123",vm.LastResult!.BarcodeValue);
        }
        finally { directory.Delete(true); }
    });
}
