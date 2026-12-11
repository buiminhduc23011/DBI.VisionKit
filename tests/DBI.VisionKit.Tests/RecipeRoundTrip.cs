using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using Xunit;

namespace DBI.VisionKit.Tests;

public class RecipeRoundTrip
{
    [Fact]
    public async Task PreservesNodesLinksAndAssetBytesAndRejectsUnknownSchema()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "recipe.vkr");
            var recipe = new Recipe { RecipeId = "r", Revision = 7,
                Nodes = { new("one", "source"), new("two", "consumer") },
                Links = { new("one", "out", "two", "in") },
                Assets = { ["model"] = new byte[] { 0, 17, 255 } } };
            var store = new RecipeStore();
            await store.SaveAsync(path, recipe);
            var loaded = await store.LoadAsync(path);
            Assert.Equal(recipe.Revision, loaded.Revision);
            Assert.Equal(recipe.Nodes, loaded.Nodes);
            Assert.Equal(recipe.Links, loaded.Links);
            Assert.Equal(recipe.Assets["model"], loaded.Assets["model"]);
            await File.WriteAllTextAsync(path, "{\"SchemaVersion\":999}");
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(path));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task RoundTripsIndependentNodeParameters()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vkr");
        try
        {
            var recipe = new Recipe { Nodes = {
                new("a", "threshold") { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(new { threshold = 12, enabled = true }) },
                new("b", "threshold") { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(new { threshold = 90, enabled = false }) }
            } };
            var store = new RecipeStore();
            await store.SaveAsync(path, recipe);
            var loaded = await store.LoadAsync(path);
            Assert.Equal(12, loaded.Nodes[0].Parameters!.Value.GetProperty("threshold").GetInt32());
            Assert.True(loaded.Nodes[0].Parameters!.Value.GetProperty("enabled").GetBoolean());
            Assert.Equal(90, loaded.Nodes[1].Parameters!.Value.GetProperty("threshold").GetInt32());
            Assert.False(loaded.Nodes[1].Parameters!.Value.GetProperty("enabled").GetBoolean());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ImportsLegacyPresetWithoutChangingSourceAndMapsDuplicateRoiIds()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "preset.json");
            var destination = Path.Combine(directory, "import.vkr");
            var parameters = new DBI.VisionKit.Core.VisionParameters();
            parameters.AddRoi(10, 20, 30, 40, "first");
            parameters.AddRoi(50, 60, 70, 80, "second");
            parameters.RoiRegions[1].Id = parameters.RoiRegions[0].Id;
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(parameters);
            await File.WriteAllBytesAsync(source, bytes);
            var result = await new LegacyPresetImporter().ImportAsync(source, destination, "dbi.blob");
            Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
            Assert.Equal("dbi.blob", result.Recipe.Nodes.Single().TypeId);
            var saved = await new RecipeStore().LoadAsync(destination);
            var imported = System.Text.Json.JsonSerializer.Deserialize<DBI.VisionKit.Core.VisionParameters>(saved.Nodes.Single().Parameters!.Value.GetRawText())!;
            Assert.Equal(new[] { 10, 50 }, imported.RoiRegions.Select(r => r.X));
            Assert.Equal(2, imported.RoiRegions.Select(r => r.Id).Distinct().Count());
            Assert.Single(result.RemappedIds);
            await Assert.ThrowsAsync<IOException>(() => new LegacyPresetImporter().ImportAsync(source, destination, "dbi.blob"));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task CancelledSavePreservesPreviousRecipeBytes()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "recipe.vkr");
            var store = new RecipeStore();
            await store.SaveAsync(path, new Recipe { RecipeId = "old" });
            var original = await File.ReadAllBytesAsync(path);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(path, new Recipe { RecipeId = "new" }, cts.Token));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Equal("old", (await store.LoadAsync(path)).RecipeId);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ImportsLegacySingleRoiOnlyWhenEnabled()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var enabled in new[] { true, false })
            {
                var source = Path.Combine(directory, enabled + ".json");
                var target = Path.Combine(directory, enabled + ".vkr");
                await File.WriteAllTextAsync(source, System.Text.Json.JsonSerializer.Serialize(new DBI.VisionKit.Core.VisionParameters { UseRoi = enabled, RoiX = 9, RoiY = 11, RoiWidth = 13, RoiHeight = 17 }));
                var result = await new LegacyPresetImporter().ImportAsync(source, target, "dbi.blob");
                var imported = System.Text.Json.JsonSerializer.Deserialize<DBI.VisionKit.Core.VisionParameters>(result.Recipe.Nodes[0].Parameters!.Value.GetRawText())!;
                Assert.Equal(enabled ? 1 : 0, imported.RoiRegions.Count);
                if (enabled) Assert.Equal((9, 11, 13, 17), (imported.RoiRegions[0].X, imported.RoiRegions[0].Y, imported.RoiRegions[0].Width, imported.RoiRegions[0].Height));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task RunsSavedRecipeThroughRealBlobToolWithIndependentParameters()
    {
        using var image = new OpenCvSharp.Mat(80, 100, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.Black);
        OpenCvSharp.Cv2.Rectangle(image, new OpenCvSharp.Rect(20, 20, 20, 20), OpenCvSharp.Scalar.White, -1);
        using var frame = Frame.CopyOf(image, "frame-1");
        var registry = new ToolRegistry();
        VisionRuntime.RegisterFrameSource(registry);
        LegacyBlobGraphTool.Register(registry, () => new DBI.VisionKit.Tools.Blob.BlobTool());
        var first = new VisionParameters { MinArea = 100, MaxArea = 1000, BlurKernelSize = 1 };
        var second = new VisionParameters { MinArea = 500, MaxArea = 1000, BlurKernelSize = 1 };
        var recipe = new Recipe { Nodes = { new("source", "dbi.frame"), new RecipeNode("a", "dbi.blob") { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(first) }, new RecipeNode("b", "dbi.blob") { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(second) } }, Links = { new("source", "frame", "a", "frame"), new("source", "frame", "b", "frame") }, Assets = { ["model"] = new byte[] { 1, 2, 3 } } };
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vkr");
        try
        {
            var store = new RecipeStore();
            await store.SaveAsync(path, recipe);
            var runtime = new VisionRuntime(registry);
            using var firstRun = await runtime.RunAsync(recipe, frame);
            using var reopenedRun = await runtime.RunAsync(await store.LoadAsync(path), frame);
            Assert.Equal(GraphRunStatus.Completed, firstRun.Status);
            Assert.Equal(GraphRunStatus.Completed, reopenedRun.Status);
            Assert.Equal(1, firstRun.Nodes["a"].Outputs["count"]);
            Assert.Equal(0, firstRun.Nodes["b"].Outputs["count"]);
            Assert.Equal(firstRun.Nodes["a"].Outputs["count"], reopenedRun.Nodes["a"].Outputs["count"]);
            Assert.Equal(firstRun.Nodes["b"].Outputs["count"], reopenedRun.Nodes["b"].Outputs["count"]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ReplaceFailurePreservesExistingRecipeAndCleansTemporaryFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "recipe.vkr");
            var store = new RecipeStore();
            await store.SaveAsync(path, new Recipe { RecipeId = "old" });
            var original = await File.ReadAllBytesAsync(path);
            await using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                await Assert.ThrowsAnyAsync<IOException>(() => store.SaveAsync(path, new Recipe { RecipeId = "new" }));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Equal("old", (await store.LoadAsync(path)).RecipeId);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, true); }
    }
}
