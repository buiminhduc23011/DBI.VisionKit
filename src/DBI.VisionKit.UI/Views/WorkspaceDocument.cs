namespace DBI.VisionKit.UI.Views;

internal sealed class WorkspaceDocument
{
    public string? Path { get; private set; }

    public async Task<StudioWorkspace> Open(string path)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        var workspace = await StudioWorkspace.Read(fullPath);
        Path = fullPath;
        return workspace;
    }

    public async Task Save(StudioWorkspace workspace, string path)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var fullPath = System.IO.Path.GetFullPath(path);
        await workspace.Write(fullPath);
        Path = fullPath;
    }
}
