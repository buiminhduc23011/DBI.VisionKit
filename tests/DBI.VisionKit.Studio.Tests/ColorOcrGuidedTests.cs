using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.Tools.Ocr;
using DBI.VisionKit.UI.Views;
using OpenCvSharp;
using Xunit;
using Window = System.Windows.Window;
using WpfRect = System.Windows.Rect;

namespace DBI.VisionKit.Studio.Tests;

public partial class StudioAcceptance
{
    [Fact]
    public Task GuidedColorShowsTheMeasuredPatchAndKeepsItAfterReload() => OnDesktop(async () =>
    {
        var directory = Directory.CreateTempSubdirectory();
        var editor = Guided("dbi.image.colorrange");
        var host = new Window { Content = editor, Width = 980, Height = 610, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            string first = Path.Combine(directory.FullName,"first.png"), second = Path.Combine(directory.FullName,"second.png");
            using var pixels = new Mat(100,200,MatType.CV_8UC3,Scalar.White);
            Cv2.Rectangle(pixels,new OpenCvSharp.Rect(50,30,40,50),Scalar.Red,-1);
            Assert.True(Cv2.ImWrite(first,pixels));
            pixels.SetTo(Scalar.Blue);
            Assert.True(Cv2.ImWrite(second,pixels));
            editor.LoadImages([first,second]);
            host.Show();
            host.UpdateLayout();
            Assert.Equal("Sample color",editor.RunInspection.Content);
            ClickControl(editor.RunInspection);
            Assert.True(editor.BeginRegionAt(new(54.2,41.2)));
            editor.EndRegionAt(new(54.2,41.2));
            Assert.Equal(new WpfRect(54,41,1,1),editor.EditableRoi);
            Assert.Equal("Đỏ",editor.DominantName.Text);
            Assert.Contains("#FF0000",editor.DominantCode.Text);
            Assert.Equal(Visibility.Visible,editor.ColorReadout.Visibility);
            Assert.Null(editor.Outline.Fill);
            Assert.Equal("Run inspection",editor.RunInspection.Content);
            editor.TeachRegion(new(50,30,50,50));
            await editor.RunBlock();
            Assert.Contains("#FF3333",editor.MeanCode.Text);
            Assert.Contains("80%",editor.ColorSampleCoverage.Text);
            Assert.Contains("10%",editor.InspectionValue.Text);
            var main = editor.Fields.Children.OfType<CheckBox>().Single(c => c.Tag is "MainColorOnly");
            Assert.True(main.IsChecked);
            main.IsChecked = false;
            ClickControl(main);
            await editor.RunBlock();
            Assert.Contains("100%",editor.InspectionValue.Text);
            main.IsChecked = true;
            ClickControl(main);
            var tolerance = editor.Fields.Children.OfType<TextBox>().Single(c => c.Tag is "SampleTolerance");
            tolerance.Text = "8";
            Assert.Equal(8,JsonSerializer.Deserialize<ColorRangeSettings>(editor.Settings.Text)!.GreenMax);
            var restored = new ToolBlockEditor(new ObservableCollection<ImageSet> { new([first,second]) });
            restored.RestoreSession(editor.CaptureSession());
            restored.FocusInspection();
            Assert.Equal(new WpfRect(50,30,50,50),restored.EditableRoi);
            Assert.Equal("Đỏ",restored.DominantName.Text);
            ClickControl(restored.NextFrame);
            Assert.Null(restored.EditableRoi);
            await restored.RunBlock();
            Assert.Equal("Xanh dương",restored.DominantName.Text);
            Assert.Contains("#0000FF",restored.DominantCode.Text);
            Assert.Contains("#FF0000",restored.ColorSampleCoverage.Text);
            Assert.Contains("0%",restored.ColorSampleCoverage.Text);
            Assert.Equal("No matching pixels",restored.InspectionValue.Text);
        }
        finally { host.Close(); directory.Delete(true); }
    });

    private static string RenderSmallText(string caption)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.png");
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White,null,new WpfRect(0,0,590,138));
            var text = new FormattedText(caption, CultureInfo.GetCultureInfo("vi-VN"), FlowDirection.LeftToRight,
                new Typeface("Arial"),20,Brushes.Black,1);
            drawing.DrawText(text,new System.Windows.Point(100,54));
        }
        var bitmap = new RenderTargetBitmap(590,138,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    [Fact]
    public Task GuidedOcrReadsSmallVietnameseShowsOriginalAndPreservesTheLayoutChoice() => OnDesktop(async () =>
    {
        const string line = "Trước khi sử dụng capcut.com,";
        string path = RenderSmallText(line);
        try
        {
            var editor = Guided("dbi.ocr");
            editor.LoadImage(path);
            editor.TeachRegion(new(84,43,332,45));
            var crop = Assert.IsType<CroppedBitmap>(editor.OcrCrop.Source);
            Assert.Equal(new Int32Rect(84,43,332,45),crop.SourceRect);
            Assert.Null(editor.Outline.Fill);
            var parameters = JsonSerializer.Deserialize<ReaderSettings>(editor.Settings.Text)!;
            Assert.Equal("vie+eng",parameters.Language);
            Assert.True(parameters.EnhanceText);
            Assert.Equal(OcrLayout.Auto,parameters.TextLayout);
            await editor.RunBlock();
            Assert.Equal(line,editor.InspectionValue.Text);
            Assert.Equal(Visibility.Visible,editor.CopyOcrText.Visibility);
            Assert.NotNull(editor.DetectionBoxes.Data);
            Assert.True(new WpfRect(84,43,333,46).Contains(editor.DetectionBoxes.Data.Bounds));
            var language = editor.Fields.Children.OfType<ComboBox>().Single(c => c.Tag is "OcrLanguage");
            var layout = editor.Fields.Children.OfType<ComboBox>().Single(c => c.Tag is "TextLayout");
            var enhance = editor.Fields.Children.OfType<CheckBox>().Single(c => c.Tag is "EnhanceText");
            var threshold = editor.ExtraFields.Children.OfType<TextBox>().Single(c => c.Tag is "ThresholdValue");
            Assert.Equal(Visibility.Collapsed,threshold.Visibility);
            enhance.IsChecked = false;
            ClickControl(enhance);
            Assert.Equal(Visibility.Visible,threshold.Visibility);
            language.SelectedIndex = 2;
            layout.SelectedIndex = 1;
            parameters = JsonSerializer.Deserialize<ReaderSettings>(editor.Settings.Text)!;
            Assert.Equal("eng",parameters.Language);
            Assert.Equal(OcrLayout.Line,parameters.TextLayout);
            Assert.False(parameters.EnhanceText);
            Assert.Equal(Visibility.Collapsed,editor.CopyOcrText.Visibility);
            editor.Settings.Text = """{"Language":"eng","UseRoi":false}""";
            Assert.Null(editor.OcrCrop.Source);
            Assert.Equal(2,editor.Fields.Children.OfType<ComboBox>().Single(c => c.Tag is "OcrLanguage").SelectedIndex);
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public void OcrExplainsAMissingLanguageAndMapsEnhancedWordBoxesToInputPixels()
    {
        using var ocr = new OcrTool();
        using var image = new Mat(140,590,MatType.CV_8UC3,Scalar.Black);
        Cv2.PutText(image,"LOT 2048",new(125,77),HersheyFonts.HersheySimplex,.75,Scalar.White,1,LineTypes.AntiAlias);
        var parameters = new VisionParameters { Language = "vie+missing_data", EnhanceText = true, TextLayout = OcrLayout.Line };
        var roi = new OpenCvSharp.Rect(117,54,146,31);
        parameters.SetRoi(roi);
        var failed = ocr.Execute(image,parameters);
        Assert.False(failed.Success);
        Assert.Contains("missing_data.traineddata",failed.ErrorMessage);
        parameters.Language = "vie+eng";
        var result = ocr.Execute(image,parameters);
        using var overlay = result.ProcessedImage;
        Assert.True(result.Success,result.ErrorMessage);
        Assert.Equal("LOT 2048",result.Text);
        Assert.Equal(2,result.WordBounds.Count());
        Assert.All(result.WordBounds,box => Assert.Equal(box,box.Intersect(roi)));
    }
}
