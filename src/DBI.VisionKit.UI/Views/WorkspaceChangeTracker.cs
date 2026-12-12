using System.Text.Json;

namespace DBI.VisionKit.UI.Views;

internal sealed class WorkspaceChangeTracker
{
    private string? baseline;

    private static string Fingerprint(StudioWorkspace state) => JsonSerializer.Serialize(state with
    {
        ActiveTab = 0,
        ActiveCamera = null,
        Blocks = state.Blocks.Select(block => block with { FrameIndex = 0, SelectedStep = null }).ToArray()
    });

    public void MarkSaved(StudioWorkspace state) => baseline = Fingerprint(state);
    public bool HasChanges(StudioWorkspace state) => baseline == null || baseline != Fingerprint(state);
}
