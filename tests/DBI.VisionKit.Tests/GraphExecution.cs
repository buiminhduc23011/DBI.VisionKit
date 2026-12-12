using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using Xunit;

namespace DBI.VisionKit.Tests;

public class GraphExecution
{
    [Fact]
    public async Task InvalidNumericOutputsFaultBeforeDownstreamToolsRun()
    {
        var cases = new (PortType Type,string? Unit,object Invalid,object Valid)[]
        {
            (PortType.Number,null,double.NaN,1.5),
            (PortType.Number,null,float.PositiveInfinity,1.5f),
            (PortType.Distance,"mm",new Distance(double.NegativeInfinity,"mm",CoordinateSpace.Calibrated),new Distance(2,"mm",CoordinateSpace.Calibrated)),
            (PortType.Distance,"mm",new Distance(2,"mm",(CoordinateSpace)99),new Distance(2,"mm",CoordinateSpace.Calibrated)),
            (PortType.Pose2D,null,new Pose2D(double.NaN,0,0),new Pose2D(1,2,30)),
            (PortType.Pose2D,null,new Pose2D(0,0,double.PositiveInfinity),new Pose2D(1,2,30)),
            (PortType.Point,"mm",new OpenCvSharp.Point2d(1,double.NaN),new OpenCvSharp.Point2d(1,2)),
            (PortType.Verdict,null,(Verdict)42,Verdict.OK)
        };
        foreach (var (type,unit,invalid,valid) in cases)
        foreach (var (value,expectedStatus) in new[] { (invalid,GraphRunStatus.Faulted),(valid,GraphRunStatus.Completed) })
        {
            int calls = 0;
            var registry = new ToolRegistry();
            registry.Register(new("source","1",[],[new("out",type,Unit:unit)]),() => new ValueTool(value));
            registry.Register(new("consumer","1",[new("in",type,Unit:unit)],[]),() => new ConsumerTool(() => calls++));
            var recipe = new Recipe { Nodes = { new("source","source"),new("consumer","consumer") },
                Links = { new("source","out","consumer","in") }, Outputs = { new("result","source","out") } };
            using var result = await new VisionRuntime(registry).RunAsync(recipe);
            Assert.Equal(expectedStatus,result.Status);
            Assert.Equal(expectedStatus == GraphRunStatus.Completed ? 1 : 0,calls);
            if (expectedStatus == GraphRunStatus.Faulted)
            {
                Assert.Contains("Invalid value for output out",result.Nodes["source"].Diagnostic);
                Assert.Empty(result.Outputs);
            }
        }
    }

    private sealed class ValueTool(object value) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> { ["out"] = value });
    }

    private sealed class ConsumerTool(Action called) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            called();
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?>());
        }
    }

    [Fact]
    public void RejectsCycleAndMismatchedUnitWithNodeDiagnostics()
    {
        var catalog = new ToolRegistry();
        catalog.Register(new ToolDescriptor("source","1",Array.Empty<PortDescriptor>(),new[] {new PortDescriptor("out",PortType.Distance,true,"px")}), () => throw new InvalidOperationException());
        catalog.Register(new ToolDescriptor("measure","1",new[] {new PortDescriptor("in",PortType.Distance,true,"mm")},new[] {new PortDescriptor("out",PortType.Distance,true,"mm")}), () => throw new InvalidOperationException());
        var recipe = new Recipe { Nodes = { new("a","source"),new("b","measure"),new("c","measure") }, Links = { new("a","out","b","in"),new("b","out","c","in"),new("c","out","b","in") } };
        var errors = new GraphValidator(catalog).Validate(recipe);
        Assert.Contains(errors,e => e.Code == "UnitMismatch" && e.StepId == "b");
        Assert.Contains(errors,e => e.Code == "Cycle");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecutesDiamondOnceAndOnlySelectedBranch(bool selected)
    {
        var calls = new Dictionary<string, int>();
        var catalog = new ToolRegistry();
        var output = new[] { new PortDescriptor("out", PortType.Boolean) };
        var input = new[] { new PortDescriptor("in", PortType.Boolean) };
        catalog.Register(new ToolDescriptor("source", "1", Array.Empty<PortDescriptor>(), output), () => new CountingTool(calls, "source", selected));
        catalog.Register(new ToolDescriptor("branch", "1", input, output), () => new CountingTool(calls, "branch", selected));
        VisionRuntime.RegisterControlTools(catalog);
        var recipe = new Recipe { Nodes = { new("s", "source"), new("if", "dbi.if"), new("yes", "branch"), new("no", "branch"), new("merge", "dbi.merge") }, Links = {
            new("s", "out", "if", "condition"), new("if", "true", "yes", "in"), new("if", "false", "no", "in"),
            new("yes", "out", "merge", "true"), new("no", "out", "merge", "false") } };
        var result = await new VisionRuntime(catalog).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed, result.Status);
        Assert.Equal(1, calls["source"]);
        Assert.Equal(1, calls["branch"]);
        Assert.Equal(selected ? NodeRunStatus.Skipped : NodeRunStatus.Completed, result.Nodes["no"].Status);
        Assert.Equal(selected ? NodeRunStatus.Completed : NodeRunStatus.Skipped, result.Nodes["yes"].Status);
        Assert.Equal(selected, result.Nodes["merge"].Outputs["out"]);
    }

    private sealed class CountingTool(Dictionary<string, int> calls, string key, bool value) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
        {
            calls[key] = calls.GetValueOrDefault(key) + 1;
            return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["out"] = value });
        }
    }

    [Fact]
    public async Task FaultStopsDownstreamAndCancellationDoesNotBecomeCompleted()
    {
        var calls = new Dictionary<string, int>();
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("fail", "1", Array.Empty<PortDescriptor>(), new[] { new PortDescriptor("out", PortType.Boolean) }), () => new ThrowingTool());
        registry.Register(new ToolDescriptor("consumer", "1", new[] { new PortDescriptor("in", PortType.Boolean) }, Array.Empty<PortDescriptor>()), () => new CountingTool(calls, "consumer", true));
        var recipe = new Recipe { Nodes = { new("first", "fail"), new("second", "consumer") }, Links = { new("first", "out", "second", "in") } };
        var runtime = new VisionRuntime(registry);
        var failed = await runtime.RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Faulted, failed.Status);
        Assert.Equal(NodeRunStatus.Faulted, failed.Nodes["first"].Status);
        Assert.Equal(NodeRunStatus.Skipped, failed.Nodes["second"].Status);
        Assert.Empty(calls);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var stopped = await runtime.RunAsync(recipe, cancelled.Token);
        Assert.Equal(GraphRunStatus.Cancelled, stopped.Status);
        Assert.All(stopped.Nodes.Values, n => Assert.Equal(NodeRunStatus.Skipped, n.Status));
    }

    private sealed class ThrowingTool : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken) => throw new InvalidOperationException("camera fault");
    }

    [Fact]
    public async Task CancellationDuringLastNativeCallWaitsForCompletionAndReturnsCancelled()
    {
        using var cts = new CancellationTokenSource();
        var called = false;
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("slow", "1", Array.Empty<PortDescriptor>(), Array.Empty<PortDescriptor>()), () => new CancellingTool(cts, () => called = true));
        var result = await new VisionRuntime(registry).RunAsync(new Recipe { Nodes = { new("last", "slow") } }, cts.Token);
        Assert.True(called);
        Assert.Equal(GraphRunStatus.Cancelled, result.Status);
        Assert.Equal(NodeRunStatus.Cancelled, result.Nodes["last"].Status);
    }

    private sealed class CancellingTool(CancellationTokenSource cts, Action finished) : IGraphTool
    {
        public async Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
        {
            cts.Cancel();
            await Task.Delay(10);
            finished();
            return new Dictionary<string, object?>();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergePreservesSelectedDistanceAndUnit(bool selected)
    {
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("condition", "1", Array.Empty<PortDescriptor>(), new[] { new PortDescriptor("out", PortType.Boolean) }), () => new CountingTool(new(), "condition", selected));
        VisionRuntime.RegisterControlTools(registry);
        VisionRuntime.RegisterMerge(registry, "dbi.merge.distance.mm", PortType.Distance, "mm");
        registry.Register(new ToolDescriptor("distance", "1", new[] { new PortDescriptor("active", PortType.Boolean) }, new[] { new PortDescriptor("out", PortType.Distance, true, "mm") }), () => new DistanceTool());
        var recipe = new Recipe { Nodes = { new("c", "condition"), new("if", "dbi.if"), new("a", "distance"), new("b", "distance"), new("m", "dbi.merge.distance.mm") }, Links = {
            new("c", "out", "if", "condition"), new("if", "true", "a", "active"), new("if", "false", "b", "active"), new("a", "out", "m", "true"), new("b", "out", "m", "false") } };
        var result = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed, result.Status);
        Assert.Equal(new Distance(selected ? 3 : 4, "mm", CoordinateSpace.Frame), result.Nodes["m"].Outputs["out"]);
    }
    private sealed class DistanceTool : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["out"] = new Distance((bool)inputs["active"]! ? 3 : 4, "mm", CoordinateSpace.Frame) });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrWrongTypedRequiredOutputFaultsRun(bool wrongType)
    {
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("broken", "1", Array.Empty<PortDescriptor>(), new[] { new PortDescriptor("out", PortType.Boolean) }), () => new InvalidOutputTool(wrongType));
        var result = await new VisionRuntime(registry).RunAsync(new Recipe { Nodes = { new("bad", "broken") } });
        Assert.Equal(GraphRunStatus.Faulted, result.Status);
        Assert.Equal(NodeRunStatus.Faulted, result.Nodes["bad"].Status);
    }
    private sealed class InvalidOutputTool(bool wrongType) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, object?>>(wrongType ? new Dictionary<string, object?> { ["out"] = "true" } : new Dictionary<string, object?>());
    }

    [Fact]
    public async Task RunSnapshotsFrameAndRecipeBeforeAwaitAndResultOwnsFrame()
    {
        using var image = new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.Black);
        image.Set(2, 3, (byte)17);
        using var frame = Frame.CopyOf(image, "frame-A");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = new ToolRegistry();
        VisionRuntime.RegisterFrameSource(registry);
        registry.Register(new ToolDescriptor("observe", "1", new[] { new PortDescriptor("frame", PortType.Frame) }, new[] { new PortDescriptor("out", PortType.Number) }), () => new DelayedFrameTool(entered, proceed));
        var recipe = new Recipe { RecipeId = "recipe-A", Revision = 3, Nodes = { new("source", "dbi.frame"), new("observe", "observe") }, Links = { new("source", "frame", "observe", "frame") } };
        var task = new VisionRuntime(registry).RunAsync(recipe, frame);
        await entered.Task;
        frame.Pixels.Set(2, 3, (byte)99);
        recipe.Revision = 4;
        proceed.SetResult();
        using var result = await task;
        Assert.Equal(GraphRunStatus.Completed, result.Status);
        Assert.Equal("frame-A", result.FrameId);
        Assert.Equal("recipe-A", result.RecipeId);
        Assert.Equal(3, result.RecipeRevision);
        Assert.False(string.IsNullOrWhiteSpace(result.RunId));
        Assert.Equal(17, result.Nodes["observe"].Outputs["out"]);
        Assert.Equal(99, frame.Pixels.At<byte>(2, 3));
    }
    private sealed class DelayedFrameTool(TaskCompletionSource entered, TaskCompletionSource proceed) : IGraphTool
    {
        public async Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
        {
            entered.SetResult();
            await proceed.Task;
            var frame = (Frame)inputs["frame"]!;
            return new Dictionary<string, object?> { ["out"] = (int)frame.Pixels.At<byte>(2, 3) };
        }
    }

    [Fact]
    public async Task FaultIsNotOverwrittenByLaterCancellation()
    {
        using var cts = new CancellationTokenSource();
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("fault", "1", Array.Empty<PortDescriptor>(), Array.Empty<PortDescriptor>()), () => new FaultAndCancelTool(cts));
        registry.Register(new ToolDescriptor("later", "1", Array.Empty<PortDescriptor>(), Array.Empty<PortDescriptor>()), () => new ThrowingTool());
        var result = await new VisionRuntime(registry).RunAsync(new Recipe { Nodes = { new("first", "fault"), new("second", "later") } }, cts.Token);
        Assert.Equal(GraphRunStatus.Faulted, result.Status);
        Assert.Equal(NodeRunStatus.Faulted, result.Nodes["first"].Status);
        Assert.Equal(NodeRunStatus.Skipped, result.Nodes["second"].Status);
    }
    private sealed class FaultAndCancelTool(CancellationTokenSource cts) : IGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
        {
            cts.Cancel();
            throw new InvalidOperationException("device fault");
        }
    }

    [Fact]
    public async Task AssetConsumerReadsRunSnapshotAfterRecipeChanges()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("asset", "1", Array.Empty<PortDescriptor>(), new[] { new PortDescriptor("out", PortType.Number) }), () => new AssetTool(entered, proceed));
        var recipe = new Recipe { Assets = { ["model"] = new byte[] { 17, 42 } }, Nodes = { new("asset-node", "asset") } };
        var task = new VisionRuntime(registry).RunAsync(recipe);
        await entered.Task;
        recipe.Assets["model"][0] = 99;
        proceed.SetResult();
        using var result = await task;
        Assert.Equal(GraphRunStatus.Completed, result.Status);
        Assert.Equal(17, result.Nodes["asset-node"].Outputs["out"]);
    }
    private sealed class AssetTool(TaskCompletionSource entered, TaskCompletionSource proceed) : IAssetGraphTool
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken) => throw new InvalidOperationException("Missing run context");
        public async Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, GraphToolContext context, CancellationToken cancellationToken)
        {
            entered.SetResult();
            await proceed.Task;
            var asset = context.GetAsset("model");
            var value = asset[0];
            asset[0] = 0;
            Assert.Equal(value, context.GetAsset("model")[0]);
            return new Dictionary<string, object?> { ["out"] = (int)value };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalFailureProducesFaultResult(bool toolFails)
    {
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("disposable", "1", Array.Empty<PortDescriptor>(), Array.Empty<PortDescriptor>()), () => new BrokenDisposeTool(toolFails));
        var result = await new VisionRuntime(registry).RunAsync(new Recipe { Nodes = { new("node", "disposable") } });
        Assert.Equal(GraphRunStatus.Faulted, result.Status);
        Assert.Equal(NodeRunStatus.Faulted, result.Nodes["node"].Status);
        Assert.Contains("dispose failure", result.Nodes["node"].Diagnostic);
        if (toolFails) Assert.Contains("execution failure", result.Nodes["node"].Diagnostic);
    }
    private sealed class BrokenDisposeTool(bool fail) : IGraphTool, IDisposable
    {
        public Task<IReadOnlyDictionary<string, object?>> ExecuteAsync(RecipeNode node, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
        {
            if (fail) throw new InvalidOperationException("execution failure");
            return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());
        }
        public void Dispose() => throw new InvalidOperationException("dispose failure");
    }

    [Fact]
    public async Task FanOutSharesProducerResultAndExecutesEachConsumerOnce()
    {
        var counts = new Dictionary<string, int>();
        var registry = new ToolRegistry();
        registry.Register(new ToolDescriptor("source", "1", Array.Empty<PortDescriptor>(), new[] { new PortDescriptor("out", PortType.Boolean) }), () => new CountingTool(counts, "source", true));
        registry.Register(new ToolDescriptor("consumer", "1", new[] { new PortDescriptor("in", PortType.Boolean) }, new[] { new PortDescriptor("out", PortType.Boolean) }), () => new CountingTool(counts, "consumer", true));
        var recipe = new Recipe { Nodes = { new("producer", "source"), new("left", "consumer"), new("right", "consumer") }, Links = { new("producer", "out", "left", "in"), new("producer", "out", "right", "in") } };
        var result = await new VisionRuntime(registry).RunAsync(recipe);
        Assert.Equal(GraphRunStatus.Completed, result.Status);
        Assert.Equal(1, counts["source"]);
        Assert.Equal(2, counts["consumer"]);
        Assert.True((bool)result.Nodes["left"].Outputs["out"]!);
        Assert.True((bool)result.Nodes["right"].Outputs["out"]!);
    }

    [Fact]
    public async Task UnsupportedSchemaCannotRunEvenWhenGraphIsValid()
    {
        var registry = new ToolRegistry();
        var recipe = new Recipe { SchemaVersion = 99 };
        await Assert.ThrowsAsync<InvalidDataException>(() => new VisionRuntime(registry).RunAsync(recipe));
    }

    [Fact]
    public async Task CancelledEmptyRunIsNotCompleted()
    {
        using var token = new CancellationTokenSource();
        token.Cancel();
        var result = await new VisionRuntime(new ToolRegistry()).RunAsync(new Recipe(), token.Token);
        Assert.Equal(GraphRunStatus.Cancelled, result.Status);
    }
}
