using System.IO;
using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

// Example presets are only applied by an explicit example command. Opening the
// same files as an image source starts a normal, unconfigured inspection.
internal static class InspectionExamples
{
    internal static readonly string[] FlangeFrames = ["nominal","shifted","oversize"];
    private static readonly string[] Flanges = Paths("Flange",FlangeFrames);
    private static readonly string[] Labels = Paths("Labels",["label-01","label-02","label-03"]);

    private static string[] Paths(string folder,string[] frames) => frames.Select(name =>
        Path.Combine(AppContext.BaseDirectory,"Samples",folder,"images",name + ".png")).ToArray();

    internal static bool UsesLabels(string? type) =>
        type is "dbi.ocr" or "dbi.barcode" or "dbi.image.colorrange" or "dbi.appearance";

    internal static string[] Files(string? type) => UsesLabels(type) ? Labels : Flanges;

    internal static async Task Prepare(ToolBlockEditor editor, ToolBlockEditor.InspectionTask task, int index)
    {
        if (task.TypeId == "dbi.blob")
        {
            await editor.LoadBlock(Path.Combine(AppContext.BaseDirectory,"Samples","Flange","holes.vision.json"));
            editor.SelectInspectionTool();
        }
        else editor.ConfigureInspection(task);
        var files = Files(task.TypeId);
        editor.LoadImages(files);
        void Limits(double low,double high) => editor.ApplyInspectionRule(JsonSerializer.SerializeToElement(new Limits(low,high)));
        void Text(string expected) => editor.ApplyInspectionRule(JsonSerializer.SerializeToElement(new TextCompareSettings(expected)));
        switch (task.TypeId)
        {
            case "dbi.caliper.center":
                editor.Settings.Text = JsonSerializer.Serialize(new ScanSettings(
                    Region.Rectangle("scan",278,230,164,20) with { Space = CoordinateSpace.Part },
                    SearchDirection.LeftToRight,42,137)
                {
                    UseProjection = true, MinimumContrast = 50, PairSelection = EdgePairSelection.Strongest,
                    FirstPolarity = EdgePolarity.LightToDark, SecondPolarity = EdgePolarity.DarkToLight
                });
                Limits(109,115);
                break;
            case "dbi.locate":
                editor.TeachRegion(new(194,150,71,70));
                editor.TeachSearchRegion(new(150,115,165,150));
                break;
            case "dbi.histogram":
                editor.TeachRegion(new(290,170,140,140));
                Limits(85,105);
                break;
            case "dbi.barcode":
                editor.TeachRegion(new(396,150,238,210));
                Text("KIT-2048");
                break;
            case "dbi.ocr":
                editor.TeachRegion(new(89,196,232,103));
                Text("2048");
                break;
            case "dbi.image.colorrange":
                editor.Settings.Text = JsonSerializer.Serialize(new ColorRangeSettings(SampleTolerance: 15));
                editor.TeachRegion(new(207,337,119,26));
                Limits(6100,7500);
                break;
            case "dbi.appearance":
                editor.TeachRegion(new(91,198,248,104));
                var tuner = editor.CreateTuner();
                var examples = files.Select((path,i) => new TeachingFile(path,
                    new(TeachingFile.HashOf(path),Path.GetFileNameWithoutExtension(path),i < 2 ? "OK" : "NG",i == 2,null))).ToArray();
                var result = await tuner.Tune(examples,null,CancellationToken.None);
                editor.Settings.Text = result.Settings.ToJsonString();
                break;
        }
        if (index > 0) editor.FramePicker.SelectedIndex = index;
        editor.ElectricMode.IsChecked = true;
        if (task.TypeId == "dbi.blob") editor.GuideExampleResize();
    }
}
