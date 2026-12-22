using System.IO;
using System.Text.Json;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;

namespace DBI.VisionKit.UI.Views;

internal sealed record BlockImageLink(int BlockIndex, string Node, bool Unfiltered, bool Fixture = false, string? ToolType = null)
{
    public string Label => $"ToolBlock {BlockIndex + 1}.{Node}." +
        (Fixture ? "OutputImage" : Unfiltered ? "BlobImageUnfiltered" : "BlobImage");
}
internal sealed record BlockNumberLink(int BlockIndex,string Output,string Input);
internal sealed record BlockTextLink(int BlockIndex,string Output,string Input);
internal sealed record BlockPoseLink(int BlockIndex,string Output,string Input);
internal sealed record BlockSession(Recipe Recipe, Dictionary<string,string> Drafts, int SourceIndex, int FrameIndex, string? SelectedStep, BlockImageLink? ImageLink = null,BlockNumberLink[]? NumberLinks = null,BlockTextLink[]? TextLinks = null,BlockPoseLink[]? PoseLinks = null);
internal sealed class WorkspaceImageSequence
{
    private readonly Dictionary<ImageSet,int> indices = new();
    internal int GetIndex(ImageSet source,int selected)
    {
        if (!indices.TryGetValue(source,out var index)) indices.Add(source,index = selected);
        return index;
    }
    internal void Advance()
    {
        foreach (var source in indices.Keys.ToArray()) indices[source] = (indices[source] + 1) % source.Files.Count;
    }
}
internal sealed class WorkspaceFrameCache(Func<CameraSource,CancellationToken,Task<System.Windows.Media.Imaging.BitmapSource>> acquire)
{
    private readonly Dictionary<ImageSet,System.Windows.Media.Imaging.BitmapSource> frames = new();
    private readonly Dictionary<string,System.Windows.Media.Imaging.BitmapSource> files = new(StringComparer.OrdinalIgnoreCase);
    internal static WorkspaceFrameCache Create() => new((camera,token) => Task.Run(() => GigECapture.Acquire(camera,token),token));
    internal async Task<System.Windows.Media.Imaging.BitmapSource> Get(ImageSet source,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (frames.TryGetValue(source,out var frame)) return frame;
        var captured = await acquire(source.Camera ?? throw new InvalidDataException("Camera source is unavailable."),token);
        token.ThrowIfCancellationRequested();
        frames.Add(source,captured);
        return captured;
    }
    internal async Task<System.Windows.Media.Imaging.BitmapSource> GetFile(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        if (files.TryGetValue(fullPath,out var frame)) return frame;
        var captured = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var pixels = Cv2.ImRead(fullPath,ImreadModes.AnyColor | ImreadModes.AnyDepth);
            if (pixels.Empty()) throw new InvalidDataException($"Cannot read image: {fullPath}");
            var bitmap = pixels.ToBitmapSource();
            bitmap.Freeze();
            return bitmap;
        },token);
        token.ThrowIfCancellationRequested();
        files.Add(fullPath,captured);
        return captured;
    }
}
internal sealed record StudioWorkspace(int Version, string[][] ImageSets, BlockSession[] Blocks, int ActiveTab,string?[]? DatabaseNames = null,string?[]? DatabasePaths = null)
{
    public GigECamera[]? Cameras { get; init; }
    public CameraSource?[]? CameraSources { get; init; }
    public string? ActiveCamera { get; init; }
    public bool CycleImageSets { get; init; } = true;
    internal static async Task RunOnce(IReadOnlyList<ToolBlockEditor> blocks, Action<int> starting, CancellationToken token,bool refreshSource = false,WorkspaceFrameCache? frameCache = null,WorkspaceImageSequence? sequence = null,Action<int,GraphRunStatus,string>? finished = null)
    {
        token.ThrowIfCancellationRequested();
        foreach (var block in blocks) block.PrepareWorkspaceCycle();
        frameCache ??= WorkspaceFrameCache.Create();
        try
        {
            for (int index = 0; index < blocks.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                starting(index);
                var block = blocks[index];
                GraphRunStatus result;
                try { result = await block.RunWorkspaceFrame(token,refreshSource,frameCache,sequence); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    finished?.Invoke(index,GraphRunStatus.Cancelled,"Cancelled");
                    throw;
                }
                catch (Exception ex)
                {
                    block.FinishWorkspaceFrame(discard:true);
                    block.InspectionError(ex.Message);
                    finished?.Invoke(index,GraphRunStatus.Faulted,ex.Message);
                    throw;
                }
                block.FinishWorkspaceFrame();
                finished?.Invoke(index,result,block.Status.Text);
                if (result == GraphRunStatus.Cancelled) throw new OperationCanceledException(token);
                if (result == GraphRunStatus.Faulted) throw new InvalidOperationException(block.Status.Text);
            }
        }
        finally
        {
            // Keep a stopped viewer on the last complete frame. A failed cycle must
            // invalidate blocks that could not run, including their published values.
            foreach (var block in blocks) block.FinishWorkspaceFrame(discard:!token.IsCancellationRequested);
        }
    }
    internal static async Task RunContinuous(IReadOnlyList<ToolBlockEditor> blocks,Action<long,int> starting,
        Action<long> completed,CancellationToken token,bool cycleImages = true,Action<long,int,GraphRunStatus,string>? finished = null)
    {
        if (blocks.Count == 0) throw new InvalidOperationException("Add a ToolBlock before running the workspace.");
        long cycle = 0;
        var sequence = cycleImages ? new WorkspaceImageSequence() : null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            long current = ++cycle;
            await RunOnce(blocks,index => starting(current,index),token,true,sequence: sequence,
                finished: (index,status,detail) => finished?.Invoke(current,index,status,detail));
            completed(current);
            sequence?.Advance();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        }
    }
    public static StudioWorkspace Capture(string path,IEnumerable<ImageSet> sources,IEnumerable<ToolBlockEditor> editors,int activeTab)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var sourceList = sources.ToArray();
        var sets = sourceList.Select(set => set.Files.Select(file => Path.GetRelativePath(directory,file)).ToArray()).ToArray();
        return new(1,sets,editors.Select(editor => editor.CaptureSession()).ToArray(),activeTab,sourceList.Select(set => set.DatabaseName).ToArray(),
            sourceList.Select(set => set.DatabasePath is {} db ? Path.GetRelativePath(directory,db) : null).ToArray())
            { CameraSources = sourceList.Select(set => set.Camera).ToArray() };
    }

    public IEnumerable<ImageSet> ResolveSources(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return ImageSets.Select((files,i) => CameraSources?[i] is {} camera ? new ImageSet(camera) : new ImageSet(files.Select(file => Path.GetFullPath(file,directory)),DatabaseNames?[i],
            DatabasePaths?[i] is {} db ? Path.GetFullPath(db,directory) : null));
    }

    public static async Task<StudioWorkspace> Read(string path)
    {
        await using var file = File.OpenRead(path);
        var value = await JsonSerializer.DeserializeAsync<StudioWorkspace>(file);
        if (value is not { Version: 1, ImageSets: not null, Blocks: not null } ||
            value.Cameras?.Any(camera => camera is not { Name: not null, Model: not null, Mac.Length: 12 } ||
                !camera.Mac.All(Uri.IsHexDigit) || !System.Net.IPAddress.TryParse(camera.Address,out _)) == true ||
            value.DatabaseNames != null && value.DatabaseNames.Length != value.ImageSets.Length ||
            value.DatabasePaths != null && (value.DatabasePaths.Length != value.ImageSets.Length ||
                value.DatabasePaths.Any(db => db != null && string.IsNullOrWhiteSpace(db))) ||
            value.CameraSources != null && value.CameraSources.Length != value.ImageSets.Length ||
            value.ImageSets.Where((set,i) => value.CameraSources?[i] is {} live ?
                set is not { Length: 0 } || value.DatabasePaths?[i] != null || live.Device is not { Name: not null, Model: not null } ||
                !System.Net.IPAddress.TryParse(live.Device.Address,out _) || string.IsNullOrWhiteSpace(live.Format) :
                set is not { Length: > 0 } || set.Any(string.IsNullOrWhiteSpace)).Any() ||
            value.Blocks.Any(b => b is not { Recipe: not null, Drafts: not null } || b.SourceIndex < -1 ||
                b.SourceIndex >= value.ImageSets.Length || b.FrameIndex < 0 ||
                b.SourceIndex >= 0 && b.FrameIndex >= Math.Max(1,value.ImageSets[b.SourceIndex].Length)))
            throw new InvalidDataException("Invalid or unsupported VisionKit workspace.");
        for (int index = 0; index < value.Blocks.Length; index++)
        {
            var block = value.Blocks[index];
            if (block.NumberLinks is {} numbers && (numbers.Any(n => n == null || n.BlockIndex < 0 || n.BlockIndex >= index ||
                string.IsNullOrWhiteSpace(n.Output) || string.IsNullOrWhiteSpace(n.Input)) ||
                numbers.Select(n => n.Input).Distinct().Count() != numbers.Length))
                throw new InvalidDataException("Invalid ToolBlock number link.");
            if (block.TextLinks is {} texts && (texts.Any(n => n == null || n.BlockIndex < 0 || n.BlockIndex >= index ||
                string.IsNullOrWhiteSpace(n.Output) || string.IsNullOrWhiteSpace(n.Input)) ||
                texts.Select(n => n.Input).Distinct().Count() != texts.Length))
                throw new InvalidDataException("Invalid ToolBlock text link.");
            if (block.PoseLinks is {} poses && (poses.Any(n => n == null || n.BlockIndex < 0 || n.BlockIndex >= index ||
                string.IsNullOrWhiteSpace(n.Output) || string.IsNullOrWhiteSpace(n.Input)) ||
                poses.Select(n => n.Input).Distinct().Count() != poses.Length))
                throw new InvalidDataException("Invalid ToolBlock pose link.");
            if (block.ImageLink is {} link && (link.BlockIndex < 0 || link.BlockIndex >= index ||
                string.IsNullOrWhiteSpace(link.Node) || block.SourceIndex != -1 || block.FrameIndex != 0 ||
                link.ToolType != null && (!link.Fixture || link.ToolType is not ("dbi.image.threshold" or "dbi.image.smooth" or "dbi.image.morphology" or "dbi.image.channel" or "dbi.image.colorrange"))))
                throw new InvalidDataException("Invalid ToolBlock image link.");
        }
        if (value.DatabasePaths == null) return value;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        for (int index = 0; index < value.DatabasePaths.Length; index++)
        {
            if (value.DatabasePaths[index] is not {} reference) continue;
            var dbPath = Path.GetFullPath(reference,directory);
            ImageSet database;
            try { database = await ImageSet.OpenDatabase(dbPath); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                throw new InvalidDataException($"Cannot open image database '{dbPath}': {ex.Message}",ex);
            }
            var files = database.Files.Select(file => Path.GetRelativePath(directory,file)).ToArray();
            var saved = value.ImageSets[index];
            for (int b = 0; b < value.Blocks.Length; b++)
            {
                var block = value.Blocks[b];
                if (block.SourceIndex != index) continue;
                var frame = Math.Min(block.FrameIndex,files.Length - 1);
                if (!StringComparer.OrdinalIgnoreCase.Equals(files[frame],saved[block.FrameIndex]))
                {
                    var match = Array.FindIndex(files,file => StringComparer.OrdinalIgnoreCase.Equals(file,saved[block.FrameIndex]));
                    if (match >= 0) frame = match;
                }
                value.Blocks[b] = block with { FrameIndex = frame };
            }
            value.ImageSets[index] = files;
        }
        return value;
    }

    public Task Write(string path) => RecipeStore.WriteJsonAsync(path,this);
}
