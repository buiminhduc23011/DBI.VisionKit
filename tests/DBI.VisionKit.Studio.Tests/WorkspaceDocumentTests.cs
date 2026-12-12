using System.IO;
using DBI.VisionKit.UI.Views;
using DBI.VisionKit.Runtime;
using Xunit;

namespace DBI.VisionKit.Studio.Tests;

public class WorkspaceDocumentTests
{
    [Fact]
    public void ChangeTrackingIgnoresNavigationButDetectsRecipeEdits()
    {
        var recipe = new Recipe { Nodes = { new("input","dbi.input.text") } };
        var block = new BlockSession(recipe,new(),-1,0,"input");
        var workspace = new StudioWorkspace(1,[],[block],0);
        var tracker = new WorkspaceChangeTracker();
        tracker.MarkSaved(workspace);
        Assert.False(tracker.HasChanges(workspace with { ActiveTab = 2, Blocks = [block with { FrameIndex = 4, SelectedStep = null }] }));
        Assert.True(tracker.HasChanges(workspace with { CycleImageSets = false }));
        recipe.Nodes.Add(new("compare","dbi.compare.text"));
        Assert.True(tracker.HasChanges(workspace));
        tracker.MarkSaved(workspace);
        Assert.False(tracker.HasChanges(workspace));
    }

    [Fact]
    public async Task SaveAndOpenRememberOnlySuccessfulPaths()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(directory.FullName,"first.workspace.json");
            var second = Path.Combine(directory.FullName,"second.workspace.json");
            var document = new WorkspaceDocument();
            var workspace = new StudioWorkspace(1,[],[],0);
            await document.Save(workspace,first);
            Assert.Equal(first,document.Path);
            await document.Save(workspace with { ActiveTab = 1 },document.Path!);
            Assert.Equal(1,(await StudioWorkspace.Read(first)).ActiveTab);
            await document.Save(workspace with { CycleImageSets = false },second);
            Assert.Equal(second,document.Path);
            Assert.False((await StudioWorkspace.Read(second)).CycleImageSets);
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => document.Save(workspace,Path.Combine(directory.FullName,"missing","bad.json")));
            Assert.Equal(second,document.Path);
            await Assert.ThrowsAsync<FileNotFoundException>(() => document.Open(Path.Combine(directory.FullName,"absent.json")));
            Assert.Equal(second,document.Path);
            Assert.Equal(1,(await document.Open(first)).ActiveTab);
            Assert.Equal(first,document.Path);
            var legacy = Path.Combine(directory.FullName,"legacy.json");
            await File.WriteAllTextAsync(legacy,"""{"Version":1,"ImageSets":[],"Blocks":[],"ActiveTab":0}""");
            Assert.True((await StudioWorkspace.Read(legacy)).CycleImageSets);
        }
        finally { directory.Delete(true); }
    }
}
