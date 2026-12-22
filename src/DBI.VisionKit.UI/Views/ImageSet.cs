using System.IO;
using Microsoft.Win32;
using System.Text.Json;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

internal sealed record CameraRegion(int X,int Y,int Width,int Height);
internal sealed record CameraSource(GigECamera Device,string Format,double? ExposureMs = null,int TimeoutMs = 3000,int? PacketSize = null,CameraRegion? Region = null,bool SoftwareTrigger = false,string? TriggerSource = null,double? BlackLevel = null,double? Gain = null,bool TimeoutDisabled = false);

internal sealed class ImageSet : System.ComponentModel.INotifyPropertyChanged
{
    private CameraSource? camera;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public ImageSet(CameraSource camera)
    {
        Camera = camera;
        Files = [];
    }
    public CameraSource? Camera
    {
        get => camera;
        internal set
        {
            camera = value;
            PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Name)));
        }
    }
    public System.Windows.Media.Imaging.BitmapSource? CameraPreview { get; set; }
    public ImageSet(IEnumerable<string> paths,string? databaseName = null,string? databasePath = null)
    {
        var files = paths.Select(Path.GetFullPath).ToArray();
        if (files.Length == 0) throw new ArgumentException("Select at least one image.");
        Files = Array.AsReadOnly(files);
        DatabaseName = databaseName;
        DatabasePath = databasePath;
        fileName = databaseName ?? (files.Length == 1 ? Path.GetFileName(files[0]) : $"{Path.GetFileName(files[0])} (+{files.Length - 1})");
    }

    private string? fileName;
    public string Name => Camera is {} live ? $"{live.Device.Label} · {live.Format}" : fileName ?? "";
    public string? DatabaseName { get; private set; }
    public string? DatabasePath { get; private set; }
    public IReadOnlyList<string> Files { get; }

    private sealed record Database(int Version,string[] Files);
    internal async Task SaveDatabase(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        await RecipeStore.WriteJsonAsync(fullPath,new Database(1,Files.Select(file => Path.GetRelativePath(directory,file)).ToArray()));
        DatabasePath = fullPath;
        DatabaseName = fileName = Path.GetFileName(fullPath);
        PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Name)));
    }

    internal static async Task<ImageSet> OpenDatabase(string path)
    {
        using var stream = File.OpenRead(path);
        var database = await JsonSerializer.DeserializeAsync<Database>(stream);
        if (database is not { Version: 1, Files.Length: > 0 } || database.Files.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Invalid VisionKit image database.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return new ImageSet(database.Files.Select(file => Path.GetFullPath(file,directory)),Path.GetFileName(path),Path.GetFullPath(path));
    }

    public static ImageSet FromDirectory(string path)
    {
        var files = Directory.EnumerateFiles(path).Where(IsSupported)
            .OrderBy(file => file,StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) throw new InvalidDataException("No supported image files in this directory.");
        return new ImageSet(files);
    }

    private static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff";

    internal static ImageSet FromDrop(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1 && Directory.Exists(paths[0])) return FromDirectory(paths[0]);
        if (paths.Count == 0 || paths.Any(path => !IsSupported(path) || !File.Exists(path)))
            throw new InvalidDataException("Drop one folder or a selection of PNG, JPG, BMP or TIFF files.");
        return new ImageSet(paths);
    }

    public static ImageSet? Choose(System.Windows.Window? owner)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "Images|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff" };
        return dialog.ShowDialog(owner) == true ? new ImageSet(dialog.FileNames) : null;
    }
}
