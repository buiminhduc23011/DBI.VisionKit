using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;

namespace DBI.VisionKit.Tests;

public class CaliperScoringTests
{
    [Fact]
    public void ScoringFunctionsMapBothDirectionsAndApplyCutoff()
    {
        var rising = new CaliperScoreRule(CaliperScoreType.Contrast,0.1,0.2,0.8,0.25,1);
        rising.Validate(false,20);
        Assert.Equal(0,rising.Map(0.05));
        Assert.Equal(0.25,rising.Map(0.15));
        Assert.Equal(0.625,rising.Map(0.5),8);
        Assert.Equal(1,rising.Map(0.9));
        var falling = new CaliperScoreRule(CaliperScoreType.Size,30,10,0,0.2,1);
        falling.Validate(false,20);
        Assert.Equal(0,falling.Map(31));
        Assert.Equal(0.2,falling.Map(20));
        Assert.Equal(0.6,falling.Map(5),8);
        Assert.Equal(1,falling.Map(-1));
        Assert.Throws<InvalidDataException>(() => falling.Validate(true,20));
    }

    [Theory]
    [InlineData(SearchDirection.LeftToRight)]
    [InlineData(SearchDirection.RightToLeft)]
    public async Task RanksAndLimitsEdgePairsBySizeAndContrast(SearchDirection direction)
    {
        using var pixels = new Mat(20,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(pixels,new Rect(10,0,10,20),Scalar.White,-1);
        Cv2.Rectangle(pixels,new Rect(40,0,20,20),Scalar.White,-1);
        using var frame = Frame.CopyOf(pixels,"scoring");
        var scoring = new CaliperScoringSettings([
            new(CaliperScoreType.Size,40,10,0,0,1),
            new(CaliperScoreType.Contrast,0,0,1,0,1)],MaximumResults:2,MinimumScore:0.2);
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,100,20) with { Space = CoordinateSpace.Part },direction,20,60)
            { FirstPolarity = EdgePolarity.DarkToLight,SecondPolarity = EdgePolarity.LightToDark,ExpectedWidth = 20, Scoring = scoring };
        Recipe Build(ScanSettings settings) => new()
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("measure","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(settings) } },
            Links = { new("image","frame","measure","frame"),new("pose","value","measure","pose") },
            Outputs = { new("distance","measure","distance"),new("profile","measure","profile") }
        };
        var runtime = new VisionRuntime(ToolBlockCatalog.CreateRegistry());
        using var result = await runtime.RunAsync(Build(scan),frame);
        Assert.True(result.Status == GraphRunStatus.Completed,string.Join("; ",result.Nodes.Values.Select(n => n.Diagnostic)));
        Assert.Equal(20,Assert.IsType<Distance>(result.Outputs["distance"]).Value);
        var profile = Assert.IsType<CaliperProfile>(result.Outputs["profile"]);
        var selected = Assert.Single(profile.Patterns!);
        Assert.Equal((profile.FirstEdge,profile.SecondEdge),(selected.FirstEdge,selected.SecondEdge));
        Assert.Equal(20,selected.Width);
        Assert.Equal(1,selected.ContributingScores[0]);
        Assert.Equal(255d/256,selected.ContributingScores[1],8);
        Assert.Equal(Math.Sqrt(255d/256),selected.Score,8);
        using var more = await runtime.RunAsync(Build(scan with { Scoring = scoring with { MinimumScore = 0, MaximumResults = 2 } }),frame);
        var patterns = Assert.IsType<CaliperProfile>(more.Outputs["profile"]).Patterns!;
        Assert.Equal(2,patterns.Length);
        Assert.True(patterns[0].Score >= patterns[1].Score);
        using var rejected = await runtime.RunAsync(Build(scan with { Scoring = scoring with { MinimumScore = 1 } }),frame);
        Assert.Equal(GraphRunStatus.Faulted,rejected.Status);
        Assert.Contains("scoring",rejected.Nodes["measure"].Diagnostic);
        Assert.Empty(Assert.IsType<CaliperProfile>(rejected.Nodes["measure"].DiagnosticProfile).Patterns!);
    }
    [Theory]
    [InlineData(SearchDirection.LeftToRight)]
    [InlineData(SearchDirection.RightToLeft)]
    public async Task RelativeAndStraddleScoresUseModelWidthAndScanCenter(SearchDirection direction)
    {
        using var pixels = new Mat(20,100,MatType.CV_8UC1,Scalar.Black);
        Cv2.Rectangle(pixels,new Rect(10,0,10,20),Scalar.White,-1);
        Cv2.Rectangle(pixels,new Rect(40,0,20,20),Scalar.White,-1);
        using var frame = Frame.CopyOf(pixels,"relative");
        var scoring = new CaliperScoringSettings([
            new(CaliperScoreType.PositionRelative,0,0,5,0,1),
            new(CaliperScoreType.SizeRelative,0,0,5,0,1),
            new(CaliperScoreType.Straddle,0,0,1,0,1)],MaximumResults:20);
        var scan = new ScanSettings(Region.Rectangle("scan",0,0,100,20) with { Space = CoordinateSpace.Part },direction,20,60)
            { ExpectedWidth = 20, Scoring = scoring };
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"),new RecipeNode("pose","dbi.input.pose") { Parameters = JsonSerializer.SerializeToElement(new PoseInputSettings()) },
                new RecipeNode("measure","dbi.caliper.center") { Parameters = JsonSerializer.SerializeToElement(scan) } },
            Links = { new("image","frame","measure","frame"),new("pose","value","measure","pose") },
            Outputs = { new("profile","measure","profile") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.True(result.Status == GraphRunStatus.Completed,string.Join("; ",result.Nodes.Values.Select(n => n.Diagnostic)));
        var profile = Assert.IsType<CaliperProfile>(result.Outputs["profile"]);
        var patterns = profile.Patterns!;
        Assert.Equal(6,patterns.Length);
        Assert.Contains(patterns,p => p.ContributingScores[2] == 1);
        Assert.Contains(patterns,p => p.ContributingScores[2] == 0);
        foreach (var candidate in patterns)
        {
            Assert.Equal(scoring.Rules[0].Map(Math.Abs(candidate.Position)/20),candidate.ContributingScores[0],8);
            Assert.Equal(scoring.Rules[1].Map(Math.Abs(candidate.Width-20)/20),candidate.ContributingScores[1],8);
            double rawStraddle = candidate.FirstEdge < 49.5 && candidate.SecondEdge > 49.5 ? 1 : 0;
            Assert.Equal(rawStraddle,candidate.ContributingScores[2]);
        }
        Assert.Throws<InvalidDataException>(() => scoring.Rules[0].Validate(true,20));
        Assert.Throws<InvalidDataException>(() => scoring.Rules[1].Validate(false,0));
        Assert.Throws<InvalidDataException>(() => scoring.Rules[2].Validate(true,20));
    }
}
