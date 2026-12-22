using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Interfaces;
using Microsoft.Win32;
using DBI.VisionKit.Tools.Pattern;
using DBI.VisionKit.Tools.Caliper;
using DBI.VisionKit.Tools.Blob;
using DBI.VisionKit.Tools.Barcode;
using DBI.VisionKit.Tools.Ocr;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;

namespace DBI.VisionKit.UI.ViewModels;

/// <summary>
/// Main ViewModel demonstrating CommunityToolkit.Mvvm Source Generators
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly IEnumerable<IVisionTool> _tools;
    private Mat? _sourceMat;
    private readonly SemaphoreSlim _executionGate = new(1);
    private long _revision;
    private CancellationTokenSource? _debounceTokenSource;

    #region Observable Properties (Source Generator)

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultPrompt))]
    private BitmapSource? _originalImage;

    [ObservableProperty]
    private BitmapSource? _processedImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPatternSelected), nameof(IsCaliperSelected), nameof(IsBlobSelected), nameof(IsOcrSelected), nameof(UsesThreshold))]
    private IVisionTool? _selectedTool;

    public bool IsCaliperSelected => SelectedTool is CaliperTool;
    public bool IsBlobSelected => SelectedTool is BlobTool;
    public bool DarkObjects
    {
        get => ((int)Parameters.ThresholdType & 7) == (int)ThresholdTypes.BinaryInv;
        set => Parameters.ThresholdType = (ThresholdTypes)(((int)Parameters.ThresholdType & ~7) |
            (value ? (int)ThresholdTypes.BinaryInv : (int)ThresholdTypes.Binary));
    }
    public bool IsOcrSelected => SelectedTool is OcrTool;
    public bool UsesThreshold => IsBlobSelected || IsOcrSelected || SelectedTool is BarcodeTool;
    public EdgePolarity[] EdgePolarities { get; } = Enum.GetValues<EdgePolarity>();
    public EdgePairSelection[] EdgePairSelections { get; } = Enum.GetValues<EdgePairSelection>();
    public SearchDirection[] SearchDirections { get; } = Enum.GetValues<SearchDirection>();
    public bool IsPatternSelected => SelectedTool is PatternMatchTool;

    [ObservableProperty]
    private VisionParameters _parameters;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultText),nameof(ResultPrompt))]
    private VisionResult? _lastResult;

    public string ResultPrompt => OriginalImage == null ? "Open an image or import a video."
        : IsProcessing ? "Inspecting…"
        : LastResult is { Success: false } ? ResultText
        : "Select Execute to inspect this frame.";

    public string ResultText => LastResult switch
    {
        null => "(No result)",
        { Success: false } result => result.ErrorMessage ?? "Failed",
        { Text: { } text } result => $"{text}  ({result.MatchScore:P1})",
        { BarcodeValue: { } value } result => $"{result.BarcodeFormat}  {value}",
        { Blobs.Count: 0 } => "0 objects. Check Dark objects, threshold and area limits.",
        { Blobs: { } blobs } => $"Blobs: {blobs.Count}",
        { MatchPose: {} pose } result when pose.AngleDegrees != 0 || pose.Scale != 1 => $"Match: {result.MatchScore:P1} at ({pose.X}, {pose.Y}), {pose.AngleDegrees} deg, scale {pose.Scale:P0} in search region",
        { MatchLocation: { } box } result => $"Match: {result.MatchScore:P1} at ({box.X}, {box.Y}) in search region",
        { EdgePoints: { Count: >= 2 } } result => $"Distance: {result.MeasuredDistance:F2} px",
        _ => "Completed"
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultPrompt))]
    private bool _isProcessing;

    [ObservableProperty]
    private bool _isRealTimeEnabled = true;

    [ObservableProperty]
    private double _executionTimeMs;

    [ObservableProperty]
    private ObservableCollection<OverlayShape> _overlayShapes = new();

    // ROI Drawing Properties
    [ObservableProperty]
    private bool _isDrawingRoi;

    [ObservableProperty]
    private System.Windows.Point _roiStartPoint;

    [ObservableProperty]
    private System.Windows.Rect _roiRect;

    [ObservableProperty]
    private bool _isRoiEnabled;

    // Image dimensions for ROI coordinate conversion
    [ObservableProperty]
    private int _imageWidth;

    [ObservableProperty]
    private int _imageHeight;

    // Selected ROI for editing/deletion
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRoi))]
    private int _selectedRoiId = -1;

    /// <summary>
    /// Whether a ROI is currently selected
    /// </summary>
    public bool HasSelectedRoi => SelectedRoiId > 0;

    #endregion

    #region Tool List

    public IEnumerable<IVisionTool> Tools => _tools;

    #endregion

    /// <summary>
    /// Constructor with dependency injection
    /// </summary>
    public MainViewModel(IEnumerable<IVisionTool> tools, VisionParameters parameters)
    {
        _tools = tools;
        _parameters = parameters;
        _selectedTool = _tools.FirstOrDefault();

        // Subscribe to parameter changes for real-time updates
        _parameters.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(Parameters.ThresholdType)) OnPropertyChanged(nameof(DarkObjects));
            if (e.PropertyName == nameof(Parameters.UseRoi)) IsRoiEnabled = Parameters.UseRoi;
            if (e.PropertyName == nameof(Parameters.PresetName)) return;
            ClearResult();
            if (!IsRealTimeEnabled && _sourceMat != null) StatusText = "Parameters changed - click Execute to run";
            if (IsRealTimeEnabled && _sourceMat != null)
            {
                _ = DebouncedExecuteAsync();
            }
        };
    }

    #region Commands (Source Generator)

    [RelayCommand]
    private async Task LoadImageAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Image files (*.png;*.jpg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*",
            Title = "Select Image"
        };

        if (dialog.ShowDialog() == true) await LoadImageFileAsync(dialog.FileName);
    }

    internal async Task LoadImageFileAsync(string path)
    {
        try
        {
            StatusText = "Loading image...";

            using var loaded = Cv2.ImRead(path);

            if (loaded.Empty())
            {
                StatusText = "Failed to load image";
                return;
            }

            ResetVideo();
            // Convert to WPF BitmapSource
            var bitmap = loaded.ToBitmapSource();
            var replacement = loaded.Clone();
            _sourceMat?.Dispose();
            _sourceMat = replacement;
            ClearResult();
            OriginalImage = bitmap;

            StatusText = $"Loaded: {Path.GetFileName(path)} ({_sourceMat.Width}x{_sourceMat.Height})";

            // Auto-execute if real-time is enabled
            if (IsRealTimeEnabled && SelectedTool != null)
            {
                await ExecuteToolAsync();
            }
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private Task ExecuteToolAsync() => RunVideoCommand.IsRunning ? Task.CompletedTask : ExecuteFrameAsync();

    private async Task ExecuteFrameAsync(Mat? nextFrame = null,CancellationToken token = default)
    {
        if (_sourceMat == null || SelectedTool == null)
        {
            StatusText = "No image or tool selected";
            return;
        }

        _debounceTokenSource?.Cancel();
        var revision = ++_revision;
        var tool = SelectedTool;
        await _executionGate.WaitAsync();
        try
        {
            if (revision != _revision || token.IsCancellationRequested) return;
            IsProcessing = true;
            StatusText = $"Executing {tool.Name}...";
            using var source = (nextFrame ?? _sourceMat).Clone();
            var settings = Parameters.Clone();
            var selectedRegion = settings.RoiRegions.FirstOrDefault(region => region.Id == SelectedRoiId);
            if (settings.UseRoi && selectedRegion != null) settings.SetRoi(selectedRegion.ToRect());
            var result = await tool.ExecuteAsync(source, settings);
            using var pixels = result.ProcessedImage;
            result.ProcessedImage = null;
            if (revision != _revision || token.IsCancellationRequested) return;
            // Publish a matching pair only after this frame has finished. This
            // also preserves the last complete overlay when Stop is pressed.
            if (nextFrame != null) ShowFrame(nextFrame,resetResults:false);
            UpdateOverlays(result, settings);
            ProcessedImage = !result.Success ? null
                : tool is BlobTool or BarcodeTool or CaliperTool ? RenderOverlay(source)
                : pixels?.ToBitmapSource();
            LastResult = result;
            ExecutionTimeMs = result.ExecutionTimeMs;
            StatusText = result.Success
                ? $"{tool.Name} completed in {result.ExecutionTimeMs:F1}ms"
                : $"Failed: {ResultText}";
        }
        catch (Exception ex)
        {
            if (revision == _revision && !token.IsCancellationRequested)
            {
                ClearResult();
                StatusText = $"Error: {ex.Message}";
            }
        }
        finally
        {
            IsProcessing = false;
            _executionGate.Release();
        }
    }

    private void ClearResult()
    {
        _revision++;
        _debounceTokenSource?.Cancel();
        LastResult = null;
        ProcessedImage = null;
        ExecutionTimeMs = 0;
        OverlayShapes.Clear();
    }

    [RelayCommand]
    private void SelectTemplate()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select pattern template",
            Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp|All files|*.*"
        };
        if (dialog.ShowDialog() == true) Parameters.TemplatePath = dialog.FileName;
    }

    [RelayCommand]
    private void ResetParameters()
    {
        Parameters.Reset();
        Parameters.Language = "vie+eng";
        Parameters.EnhanceText = true;
        SelectedRoiId = -1;
        IsRoiEnabled = Parameters.UseRoi;
        StatusText = "Parameters reset to defaults";
    }

    [RelayCommand]
    private async Task SavePresetAsync()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            Title = "Save Preset",
            FileName = $"{Parameters.PresetName}.json"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                Parameters.PresetName = Path.GetFileNameWithoutExtension(dialog.FileName);
                var json = JsonSerializer.Serialize(Parameters, new JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(dialog.FileName, json);
                StatusText = $"Preset saved: {Parameters.PresetName}";
            }
            catch (Exception ex)
            {
                StatusText = $"Save failed: {ex.Message}";
            }
        }
    }

    [RelayCommand]
    private async Task LoadPresetAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            Title = "Load Preset"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                var json = await File.ReadAllTextAsync(dialog.FileName);
                var loaded = JsonSerializer.Deserialize<VisionParameters>(json);
                if (loaded != null)
                {
                    SelectedRoiId = -1;
                    CopyParameters(loaded);
                    IsRoiEnabled = Parameters.UseRoi;
                    StatusText = $"Preset loaded: {Parameters.PresetName}";

                    if (IsRealTimeEnabled && _sourceMat != null)
                    {
                        await ExecuteToolAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                StatusText = $"Load failed: {ex.Message}";
            }
        }
    }

    [RelayCommand]
    private void ClearRoi()
    {
        Parameters.ClearAllRois();
        IsRoiEnabled = false;
        RoiRect = System.Windows.Rect.Empty;
        SelectedRoiId = -1;
        StatusText = "All ROIs cleared";
        OnPropertyChanged(nameof(RoiDisplayList));
        
        if (IsRealTimeEnabled && _sourceMat != null)
        {
            _ = ExecuteToolAsync();
        }
    }

    /// <summary>
    /// Select a ROI by ID
    /// </summary>
    public void SelectRoi(int roiId)
    {
        SelectedRoiId = roiId;
        var roi = Parameters.RoiRegions.FirstOrDefault(r => r.Id == roiId);
        if (roi != null)
        {
            ClearResult();
            StatusText = $"Search region: {roi.Name} ({roi.Width}x{roi.Height})";
            if (IsRealTimeEnabled && _sourceMat != null) _ = ExecuteToolAsync();
        }
    }

    [RelayCommand]
    private void DeleteSelectedRoi()
    {
        if (SelectedRoiId <= 0) return;
        
        Parameters.RemoveRoi(SelectedRoiId);
        StatusText = $"Deleted ROI {SelectedRoiId}";
        SelectedRoiId = -1;
        
        if (Parameters.RoiRegions.Count == 0)
        {
            IsRoiEnabled = false;
        }
        
        OnPropertyChanged(nameof(RoiDisplayList));
        
        if (IsRealTimeEnabled && _sourceMat != null)
        {
            _ = ExecuteToolAsync();
        }
    }

    /// <summary>
    /// Start ROI selection on mouse down
    /// </summary>
    public void StartRoiSelection(System.Windows.Point canvasPoint, double canvasWidth, double canvasHeight)
    {
        if (_sourceMat == null) return;

        IsDrawingRoi = true;
        
        // Convert canvas coordinates to image coordinates considering Uniform stretch
        var imagePoint = CanvasToImageCoordinates(canvasPoint, canvasWidth, canvasHeight);
        
        RoiStartPoint = imagePoint;
        RoiRect = new System.Windows.Rect(RoiStartPoint, RoiStartPoint);
    }

    internal void CancelRoiSelection()
    {
        IsDrawingRoi = false;
        RoiRect = System.Windows.Rect.Empty;
        StatusText = "Box cancelled.";
    }

    /// <summary>
    /// Update ROI selection on mouse move
    /// </summary>
    public void UpdateRoiSelection(System.Windows.Point canvasPoint, double canvasWidth, double canvasHeight)
    {
        if (!IsDrawingRoi || _sourceMat == null) return;

        var currentPoint = CanvasToImageCoordinates(canvasPoint, canvasWidth, canvasHeight);

        // Create rectangle from start to current point
        double x = Math.Min(RoiStartPoint.X, currentPoint.X);
        double y = Math.Min(RoiStartPoint.Y, currentPoint.Y);
        double width = Math.Abs(currentPoint.X - RoiStartPoint.X);
        double height = Math.Abs(currentPoint.Y - RoiStartPoint.Y);

        RoiRect = new System.Windows.Rect(x, y, width, height);
    }

    /// <summary>
    /// Convert canvas coordinates to image coordinates (accounts for Uniform stretch letterboxing)
    /// </summary>
    private System.Windows.Point CanvasToImageCoordinates(System.Windows.Point canvasPoint, double canvasWidth, double canvasHeight)
    {
        if (_sourceMat == null) return canvasPoint;

        double imageWidth = _sourceMat.Width;
        double imageHeight = _sourceMat.Height;

        // Calculate uniform scale (same as WPF Uniform stretch)
        double scale = Math.Min(canvasWidth / imageWidth, canvasHeight / imageHeight);

        // Calculate offset (letterboxing) 
        double offsetX = (canvasWidth - imageWidth * scale) / 2;
        double offsetY = (canvasHeight - imageHeight * scale) / 2;

        // Convert canvas point to image coordinates
        double imageX = (canvasPoint.X - offsetX) / scale;
        double imageY = (canvasPoint.Y - offsetY) / scale;

        // Clamp to image bounds
        imageX = Math.Max(0, Math.Min(imageX, imageWidth));
        imageY = Math.Max(0, Math.Min(imageY, imageHeight));

        return new System.Windows.Point(imageX, imageY);
    }

    /// <summary>
    /// End ROI selection on mouse up
    /// </summary>
    public void EndRoiSelection()
    {
        if (!IsDrawingRoi) return;
        
        IsDrawingRoi = false;

        if (RoiRect.Width > 5 && RoiRect.Height > 5)
        {
            // Add new ROI (supports multiple)
            var newRoi = Parameters.AddRoi(
                (int)RoiRect.X,
                (int)RoiRect.Y,
                (int)RoiRect.Width,
                (int)RoiRect.Height);
            
            SelectedRoiId = newRoi.Id;
            IsRoiEnabled = true;
            
            StatusText = $"Added {newRoi.Name}: {newRoi.Width}x{newRoi.Height} (Total: {Parameters.RoiRegions.Count} ROIs)";
            
            // Notify UI to update ROI display
            OnPropertyChanged(nameof(RoiDisplayList));
            
            if (IsRealTimeEnabled && _sourceMat != null)
            {
                _ = ExecuteToolAsync();
            }
        }
        else
        {
            RoiRect = System.Windows.Rect.Empty;
        }
    }

    /// <summary>
    /// Get ROI list for UI display
    /// </summary>
    public IReadOnlyList<DBI.VisionKit.Core.RoiRegion> RoiDisplayList => Parameters.RoiRegions;

    #endregion

    #region Partial Methods (Generated property change handlers)

    partial void OnSelectedToolChanged(IVisionTool? value)
    {
        CancelVideo();
        ClearResult();
        if (value != null && _sourceMat != null && IsRealTimeEnabled)
        {
            _ = ExecuteToolAsync();
        }
    }

    partial void OnIsRealTimeEnabledChanged(bool value)
    {
        _debounceTokenSource?.Cancel();
        StatusText = value ? "Real-time mode enabled" : "Manual mode - click Execute to run";
        if (value && _sourceMat != null) _ = ExecuteToolAsync();
    }

    #endregion

    #region Private Methods

    private async Task DebouncedExecuteAsync()
    {
        // Cancel previous pending execution
        _debounceTokenSource?.Cancel();
        using var delay = new CancellationTokenSource();
        _debounceTokenSource = delay;

        try
        {
            // Wait for 150ms debounce
            await Task.Delay(150, delay.Token);
            await ExecuteToolAsync();
        }
        catch (TaskCanceledException)
        {
            // Expected when new changes come in
        }
        finally
        {
            if (_debounceTokenSource == delay) _debounceTokenSource = null;
        }
    }

    private BitmapSource RenderOverlay(Mat source)
    {
        // The execution frame is a private copy. Keep the original and SDK masks intact.
        var green = new Scalar(147, 255, 72, 255);
        int thickness = Math.Clamp(Math.Min(source.Width, source.Height) / 240, 1, 5);
        foreach (var shape in OverlayShapes)
        {
            if (shape.Type == ShapeType.Rectangle)
            {
                var box = shape.Bounds;
                Cv2.Rectangle(source, new Rect((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height),
                    green, thickness, LineTypes.AntiAlias);
            }
            else if (shape.Type == ShapeType.Line)
            {
                var a = new Point(shape.StartPoint.X, shape.StartPoint.Y);
                var b = new Point(shape.EndPoint.X, shape.EndPoint.Y);
                Cv2.Line(source, a, b, Scalar.Yellow, thickness, LineTypes.AntiAlias);
                foreach (var point in new[] { a, b })
                    Cv2.Circle(source, point, 3 * thickness, green, thickness, LineTypes.AntiAlias);
            }
        }
        return source.ToBitmapSource();
    }

    private void UpdateOverlays(VisionResult result, VisionParameters settings)
    {
        OverlayShapes.Clear();

        if (!result.Success) return;
        // Blob and pattern locations are crop-relative. Barcode and caliper use frame coordinates.
        var roi = settings.UseRoi ? settings.GetRoiRect() : default;
        int x = Math.Max(0, roi.X), y = Math.Max(0, roi.Y);
        // Add blob overlays
        if (result.Blobs != null)
        {
            foreach (var blob in result.Blobs)
            {
                OverlayShapes.Add(new OverlayShape
                {
                    Type = ShapeType.Rectangle,
                    Bounds = new System.Windows.Rect(
                        blob.BoundingBox.X + x,
                        blob.BoundingBox.Y + y,
                        blob.BoundingBox.Width,
                        blob.BoundingBox.Height),
                    Label = $"#{blob.Id} Area: {blob.Area:F0}"
                });
            }
        }

        foreach (var word in result.WordBounds)
            OverlayShapes.Add(new OverlayShape
            {
                Type = ShapeType.Rectangle,
                Bounds = new System.Windows.Rect(word.X,word.Y,word.Width,word.Height)
            });

        // Add pattern match overlay
        if (result.MatchLocation.HasValue)
        {
            var loc = result.MatchLocation.Value;
            if (result.BarcodeValue != null)
            {
                // 1D readers usually report the ends of a single scan line.
                int padX = loc.Width == 0 ? Math.Max(5, loc.Height / 10) : 3;
                int padY = loc.Height == 0 ? Math.Max(5, loc.Width / 10) : 3;
                loc = new Rect(loc.X - padX, loc.Y - padY, loc.Width + padX * 2, loc.Height + padY * 2);
            }
            else loc = new Rect(loc.X + x, loc.Y + y, loc.Width, loc.Height);
            OverlayShapes.Add(new OverlayShape
            {
                Type = ShapeType.Rectangle,
                Bounds = new System.Windows.Rect(loc.X, loc.Y, loc.Width, loc.Height),
                Corners = result.MatchCorners.Select(p => new System.Windows.Point(p.X,p.Y)).ToArray(),
                Label = result.BarcodeValue ?? $"Match: {result.MatchScore:P1}",
                IsHighlighted = true
            });
        }

        // Add edge points for caliper
        if (result.EdgePoints != null && result.EdgePoints.Count >= 2)
        {
            OverlayShapes.Add(new OverlayShape
            {
                Type = ShapeType.Line,
                StartPoint = new System.Windows.Point(result.EdgePoints.First().X, result.EdgePoints.First().Y),
                EndPoint = new System.Windows.Point(result.EdgePoints.Last().X, result.EdgePoints.Last().Y),
                Label = $"Distance: {result.MeasuredDistance:F1}px"
            });
        }
    }

    internal void CopyParameters(VisionParameters source)
    {
        Parameters.CopyRoiStateFrom(source);
        Parameters.ThresholdValue = source.ThresholdValue;
        Parameters.ThresholdType = source.ThresholdType;
        Parameters.UseSoftBlobThreshold = source.UseSoftBlobThreshold;
        Parameters.UseDynamicBlobThreshold = source.UseDynamicBlobThreshold;
        Parameters.BlobSoftLow = source.BlobSoftLow;
        Parameters.BlobSoftHigh = source.BlobSoftHigh;
        Parameters.BlobSoftLowPercent = source.BlobSoftLowPercent;
        Parameters.BlobSoftHighPercent = source.BlobSoftHighPercent;
        Parameters.BlobSoftSteps = source.BlobSoftSteps;
        Parameters.BlobUnitWeightLevel = source.BlobUnitWeightLevel;
        Parameters.UseRelativeBlobThreshold = source.UseRelativeBlobThreshold;
        Parameters.BlobLeftTailPercent = source.BlobLeftTailPercent;
        Parameters.BlobRightTailPercent = source.BlobRightTailPercent;
        Parameters.BlobThresholdPercent = source.BlobThresholdPercent;
        Parameters.BlobMorphologySteps = source.BlobMorphologySteps.ToArray();
        Parameters.UseAdaptiveThreshold = source.UseAdaptiveThreshold;
        Parameters.BlurKernelSize = source.BlurKernelSize;
        Parameters.MinArea = source.MinArea;
        Parameters.MaxArea = source.MaxArea;
        Parameters.Language = source.Language;
        Parameters.TextLayout = source.TextLayout;
        Parameters.EnhanceText = source.EnhanceText;
        Parameters.TessdataPath = source.TessdataPath;
        Parameters.TemplatePath = source.TemplatePath;
        Parameters.MatchThreshold = source.MatchThreshold;
        Parameters.AngleLimit = source.AngleLimit;
        Parameters.AngleStep = source.AngleStep;
        Parameters.MinScalePercent = source.MinScalePercent;
        Parameters.MaxScalePercent = source.MaxScalePercent;
        Parameters.ScaleStepPercent = source.ScaleStepPercent;
        Parameters.MatchMethod = source.MatchMethod;
        Parameters.CannyLowThreshold = source.CannyLowThreshold;
        Parameters.CannyHighThreshold = source.CannyHighThreshold;
        Parameters.SearchDirection = source.SearchDirection;
        Parameters.FirstPolarity = source.FirstPolarity;
        Parameters.SecondPolarity = source.SecondPolarity;
        Parameters.PairSelection = source.PairSelection;
        Parameters.ExpectedWidth = source.ExpectedWidth;
        Parameters.MinimumContrast = source.MinimumContrast;
        Parameters.PresetName = source.PresetName;
    }

    #endregion
}

/// <summary>
/// Overlay shape for result visualization
/// </summary>
public class OverlayShape
{
    public ShapeType Type { get; set; }
    public System.Windows.Rect Bounds { get; set; }
    public System.Windows.Point[] Corners { get; set; } = [];
    public System.Windows.Point StartPoint { get; set; }
    public System.Windows.Point EndPoint { get; set; }
    public string Label { get; set; } = string.Empty;
    public bool IsHighlighted { get; set; }
}

public enum ShapeType
{
    Rectangle,
    Ellipse,
    Line,
    Point
}
