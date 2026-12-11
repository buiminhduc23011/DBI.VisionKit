using System.Text.Json;
using DBI.VisionKit.Core;
using Xunit;

namespace DBI.VisionKit.Tests;

public class RoiContract
{
    [Fact]
    public void CloneAndSerializationPreserveIndependentRegionsAndIds()
    {
        var parameters = new VisionParameters();
        parameters.AddRoi(20, 14, 30, 34, "A").Color = "red";
        parameters.AddRoi(60, 15, 30, 34, "B");
        var copy = parameters.Clone();
        Assert.Equal(2, copy.RoiRegions.Count);
        Assert.Equal("red", copy.RoiRegions[0].Color);
        copy.RoiRegions[0].X = 99;
        Assert.Equal(20, parameters.RoiRegions[0].X);
        var loaded = JsonSerializer.Deserialize<VisionParameters>(JsonSerializer.Serialize(parameters))!;
        Assert.Equal(2, loaded.RoiRegions.Count);
        Assert.Equal(60, loaded.RoiRegions[1].X);
        loaded.RemoveRoi(1);
        Assert.NotEqual(loaded.RoiRegions[0].Id, loaded.AddRoi(1, 2, 3, 4).Id);
    }
}

public class RoiContractIdentity
{
    [Fact]
    public void DeletedHighIdsAreNotReusedAfterCloneOrJson()
    {
        var p=new VisionParameters(); p.AddRoi(0,0,1,1); p.AddRoi(1,1,1,1); p.RemoveRoi(2);
        Assert.Equal(3,p.Clone().AddRoi(0,0,1,1).Id);
        var loaded=System.Text.Json.JsonSerializer.Deserialize<VisionParameters>(System.Text.Json.JsonSerializer.Serialize(p))!;
        loaded.RemoveRoi(1);
        Assert.Equal(3,loaded.Clone().AddRoi(0,0,1,1).Id);
    }
    [Fact]
    public void CopyRoiStateReplacesExistingAndPreservesLegacyAndIndependentValues()
    {
        var from=new VisionParameters(); from.AddRoi(20,14,30,34); from.AddRoi(60,15,30,34);
        var target=new VisionParameters(); target.AddRoi(1,1,2,2);
        target.CopyRoiStateFrom(from);
        Assert.Equal(2,target.RoiRegions.Count); Assert.Equal(60,target.RoiRegions[1].X);
        target.RoiRegions[0].X=99; Assert.Equal(20,from.RoiRegions[0].X);
        var legacy=new VisionParameters { UseRoi=true,RoiX=8,RoiY=7,RoiWidth=6,RoiHeight=5 };
        target.CopyRoiStateFrom(legacy);
        Assert.Empty(target.RoiRegions); Assert.True(target.UseRoi); Assert.Equal(8,target.RoiX);
    }
}
