using System.IO;
using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.UI.Views;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Studio.Tests;

public class TeachingTests
{
    private static TeachingFile Example(string name,string label,bool validation = false,double? width = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory,"images",name+".png");
        return new(path,new(TeachingFile.HashOf(path),name,label,validation,width));
    }

    private static Recipe Blob() => new()
    {
        Nodes = [new("image","dbi.frame"),new("blob","dbi.blob")
            { Parameters = JsonSerializer.SerializeToElement(new { MinArea = 200,MaxArea = 10000,BlurKernelSize = 1 }) }],
        Links = [new("image","frame","blob","frame")]
    };

    [Fact]
    public async Task BlobLearnsAreaAndReplaysOnIndependentFrameWithoutMutatingOriginal()
    {
        var block = Blob();
        var tuner = new InspectionTuner(block,"blob");
        var train = new[] { Example("reference","OK"),Example("wide","NG") };
        var held = Example("shifted","OK",true);
        var result = await tuner.Tune([..train,held],null,default);
        Assert.Equal(new[] { "OK","NG","OK" },result.After.Select(r => r.Decision));
        Assert.All(result.Before,r => Assert.Equal("Unjudged",r.Decision));
        Assert.DoesNotContain("AreaRule",block.Nodes[1].Parameters.ToString());
        var changed = await tuner.Tune([..train,held with { Tag = held.Tag with { Label = "NG" } }],null,default);
        Assert.Equal(result.Settings["AreaRule"]!.ToJsonString(),changed.Settings["AreaRule"]!.ToJsonString());
        Assert.Equal("OK",changed.After[2].Decision);
        block.Nodes[1] = block.Nodes[1] with { Parameters = JsonSerializer.SerializeToElement(result.Settings) };
        var restored = new InspectionTuner(JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(block))!,"blob");
        Assert.Equal(3,restored.Manifest!.Labels.Length);
        Assert.NotNull((await restored.Read(held,result.Settings,default,true)).Mask);
        var modified = result.Settings.DeepClone().AsObject();
        modified["BlurKernelSize"] = 3;
        Assert.Equal("Review",(await restored.Read(held,modified,default)).Decision);
        Assert.Equal("Unjudged",(await restored.Read(held,restored.Manifest.Previous,default)).Decision);
    }

    [Fact]
    public async Task InvalidSplitsOverlapAndChangedFilesAreRejected()
    {
        var tuner = new InspectionTuner(Blob(),"blob");
        var ok = Example("reference","OK");
        var ng = Example("wide","NG");
        var check = Example("shifted","NG",true);
        Assert.Throws<InvalidDataException>(() => InspectionTuner.CheckLabels([ok,ng,ok],false));
        Assert.Throws<InvalidDataException>(() => InspectionTuner.CheckLabels([ok,ng,check with { Tag = check.Tag with { Group = ok.Tag.Group } }],false));
        await Assert.ThrowsAsync<InvalidDataException>(() => tuner.Tune([ok,check with { Tag = check.Tag with { Validation = false } }],null,default));
        await Assert.ThrowsAsync<InvalidDataException>(() => tuner.Tune([ok,ng with { Path = check.Path }],null,default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tuner.Tune([ok,ng],null,new CancellationToken(true)));
    }

    [Fact]
    public async Task KnownGoodAppearanceFlagsChangesAndProducesHeatmap()
    {
        var block = Blob();
        block.Nodes[1] = new("blob","dbi.appearance") { Parameters = JsonSerializer.SerializeToElement(new { }) };
        var tuner = new InspectionTuner(block,"blob");
        var result = await tuner.Tune([Example("lower","OK"),Example("shifted","OK"),Example("wide","NG",true)],null,default);
        Assert.Equal(new[] { "OK","OK","NG" },result.After.Select(r => r.Decision));
        Assert.Contains(result.After[2].Mask!.Pixels,p => p > 0);
        Assert.Equal(4096,result.After[0].Aligned!.Pixels.Length);
        Assert.Throws<InvalidDataException>(() => InspectionTuner.CheckLabels([Example("lower","OK"),Example("wide","NG")],false,true));
    }

    [Fact]
    public void ImagingQualityPrefersContrastOverClipping()
    {
        using var part = Cv2.ImRead(Example("reference","OK").Path,ImreadModes.Grayscale);
        using var white = new Mat(part.Size(),MatType.CV_8UC1,Scalar.White);
        Assert.True(GigECapture.ImageQuality(part) > GigECapture.ImageQuality(white));
    }

    [Fact]
    public void ReviewCannotPassWorkspace()
    {
        var rule = new BlobAreaRule(100,false,30,160,150,92,false);
        Assert.Equal(Verdict.NG,rule.Decide(new(110,100,false)));
        foreach (var sample in new AreaSample[] { new(80,170,false),new(80,90,true),new(0,90,false),new(100,90,false) })
            Assert.Equal("Undetermined",WorkspaceRunHistory.Result(GraphRunStatus.Completed,[Verdict.OK,rule.Decide(sample)]));
    }

    [Fact]
    public async Task PatternAndCaliperUseExistingLocatorAndKeepLimits()
    {
        using var source = Cv2.ImRead(Example("reference","OK").Path,ImreadModes.Grayscale);
        using var template = new Mat(source,new Rect(12,14,16,16));
        var scan = JsonSerializer.Deserialize<ScanSettings>("""
            {"Roi":{"Id":"scan","Kind":0,"X":24,"Y":14,"Width":46,"Height":10,"Space":1},"Direction":1,"Low":42,"High":137}
            """)!;
        var block = new CaliperInspection().Create(template.ImEncode(".png"),new(12,14,0.9),scan,new(18,22));
        var limits = block.Nodes[^1];
        var pattern = new InspectionTuner(block,"locate");
        var result = await pattern.Tune([Example("reference","OK"),Example("missing","NG"),Example("shifted","OK",true)],null,default);
        Assert.Equal(new[] { "OK","NG","OK" },result.After.Select(r => r.Decision));
        var caliper = new InspectionTuner(block,"measure");
        var widths = await caliper.Tune([Example("reference","OK",false,20),Example("wide","NG",false,26)],null,default);
        Assert.All(widths.After,r => Assert.Equal("Measured",r.Decision));
        Assert.Equal(limits,block.Nodes[^1]);
    }
}
