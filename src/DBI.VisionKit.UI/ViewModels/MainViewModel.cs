using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Interfaces;
using Microsoft.Win32;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using DBI.VisionKit.Core.Services;

namespace DBI.VisionKit.UI.ViewModels;

/// <summary>
/// Main ViewModel demonstrating CommunityToolkit.Mvvm Source Generators
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly IEnumerable<IVisionTool> _tools;
    private Mat? _sourceMat;
    private CancellationTokenSource? _debounceTokenSource;

    #region Observable Properties (Source Generator)

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private BitmapSource? _originalImage;

    [ObservableProperty]
    private BitmapSource? _processedImage;

    [ObservableProperty]
    private IVisionTool? _selectedTool;

    [ObservableProperty]
    private VisionParameters _parameters;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JudgementColor))]
    [NotifyPropertyChangedFor(nameof(JudgementText))]
    private VisionResult? _lastResult;

    [ObservableProperty]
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

        if (dialog.ShowDialog() == true)
        {
            try
            {
                StatusText = "Loading image...";

                // Dispose previous image
                _sourceMat?.Dispose();

                // Load with OpenCvSharp
                _sourceMat = Cv2.ImRead(dialog.FileName);

                if (_sourceMat.Empty())
                {
                    StatusText = "Failed to load image";
                    return;
                }

                // Convert to WPF BitmapSource
                OriginalImage = _sourceMat.ToBitmapSource();

                StatusText = $"Loaded: {Path.GetFileName(dialog.FileName)} ({_sourceMat.Width}x{_sourceMat.Height})";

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
    }

    [RelayCommand]
    private async Task ExecuteToolAsync()
    {
        if (_sourceMat == null || SelectedTool == null)
        {
            StatusText = "No image or tool selected";
            return;
        }

        try
        {
            IsProcessing = true;
            StatusText = $"Executing {SelectedTool.Name}...";

            var result = await SelectedTool.ExecuteAsync(_sourceMat, Parameters);
            LastResult = result;
            ExecutionTimeMs = result.ExecutionTimeMs;

            if (result.Success)
            {
                // Update processed image
                if (result.ProcessedImage != null)
                {
                    ProcessedImage = result.ProcessedImage.ToBitmapSource();
                }

                // Update overlays
                UpdateOverlays(result);

                StatusText = $"{SelectedTool.Name} completed in {result.ExecutionTimeMs:F1}ms";
            }
            else
            {
                StatusText = $"Failed: {result.ErrorMessage}";
            }
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsProcessing = false;
        }
    }

    [RelayCommand]
    private void ResetParameters()
    {
        Parameters.Reset();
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
                    CopyParameters(loaded);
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
            StatusText = $"Selected {roi.Name}: {roi.Width}x{roi.Height}";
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
        if (value != null && _sourceMat != null && IsRealTimeEnabled)
        {
            _ = ExecuteToolAsync();
        }
    }

    partial void OnIsRealTimeEnabledChanged(bool value)
    {
        StatusText = value ? "Real-time mode enabled" : "Manual mode - click Execute to run";
    }

    #endregion

    #region Private Methods

    private async Task DebouncedExecuteAsync()
    {
        // Cancel previous pending execution
        _debounceTokenSource?.Cancel();
        _debounceTokenSource = new CancellationTokenSource();

        try
        {
            // Wait for 150ms debounce
            await Task.Delay(150, _debounceTokenSource.Token);
            await ExecuteToolAsync();
        }
        catch (TaskCanceledException)
        {
            // Expected when new changes come in
        }
    }

    private void UpdateOverlays(VisionResult result)
    {
        OverlayShapes.Clear();

        // Add blob overlays
        if (result.Blobs != null)
        {
            foreach (var blob in result.Blobs)
            {
                OverlayShapes.Add(new OverlayShape
                {
                    Type = ShapeType.Rectangle,
                    Bounds = new System.Windows.Rect(
                        blob.BoundingBox.X,
                        blob.BoundingBox.Y,
                        blob.BoundingBox.Width,
                        blob.BoundingBox.Height),
                    Label = $"#{blob.Id} Area: {blob.Area:F0}"
                });
            }
        }

        // Add pattern match overlay
        if (result.MatchLocation.HasValue)
        {
            var loc = result.MatchLocation.Value;
            OverlayShapes.Add(new OverlayShape
            {
                Type = ShapeType.Rectangle,
                Bounds = new System.Windows.Rect(loc.X, loc.Y, loc.Width, loc.Height),
                Label = $"Match: {result.MatchScore:P1}",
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

    private void CopyParameters(VisionParameters source)
    {
        Parameters.ThresholdValue = source.ThresholdValue;
        Parameters.ThresholdType = source.ThresholdType;
        Parameters.UseAdaptiveThreshold = source.UseAdaptiveThreshold;
        Parameters.BlurKernelSize = source.BlurKernelSize;
        Parameters.MinArea = source.MinArea;
        Parameters.MaxArea = source.MaxArea;
        Parameters.Language = source.Language;
        Parameters.TessdataPath = source.TessdataPath;
        Parameters.MatchThreshold = source.MatchThreshold;
        Parameters.MatchMethod = source.MatchMethod;
        Parameters.CannyLowThreshold = source.CannyLowThreshold;
        Parameters.CannyHighThreshold = source.CannyHighThreshold;
        Parameters.SearchDirection = source.SearchDirection;
        Parameters.SearchDirection = source.SearchDirection;
        Parameters.PresetName = source.PresetName;
        
        // Teach / Verification
        Parameters.UseFixture = source.UseFixture;
        Parameters.FixtureMasterOrigin = source.FixtureMasterOrigin;
        Parameters.FixturePattern = source.FixturePattern?.Clone(); // Deep copy pattern if exists
        Parameters.MasterText = source.MasterText;
        Parameters.VerifyText = source.VerifyText;
        Parameters.MinScore = source.MinScore;
    }

    #endregion

    #region Teach Mode and Verification

    [ObservableProperty]
    private bool _isTeachMode;

    public string JudgementColor => LastResult?.Judgement switch
    {
        DBI.VisionKit.Core.Judgement.OK => "#00FF00", // Green
        DBI.VisionKit.Core.Judgement.NG => "#FF0000", // Red
        _ => "#555555" // Gray
    };

    public string JudgementText => LastResult?.Judgement switch
    {
        DBI.VisionKit.Core.Judgement.OK => "OK",
        DBI.VisionKit.Core.Judgement.NG => "NG",
        _ => "--"
    };

    [RelayCommand]
    private void TeachFixture()
    {
        if (_sourceMat == null || SelectedRoiId <= 0)
        {
            StatusText = "Please select a ROI to teach fixture.";
            return;
        }

        var region = Parameters.RoiRegions.FirstOrDefault(r => r.Id == SelectedRoiId);
        if (region == null) return;

        try
        {
            PositionAdjustmentService.Train(_sourceMat, region.ToRect(), Parameters);
            StatusText = $"Fixture Trained! Origin: {Parameters.FixtureMasterOrigin}";
        }
        catch (Exception ex)
        {
            StatusText = $"Train Failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void TeachMaster()
    {
        if (LastResult == null || !LastResult.Success)
        {
            StatusText = "No successful result to teach.";
            return;
        }

        if (SelectedTool?.Name == "OCR" && !string.IsNullOrEmpty(LastResult.Text))
        {
            Parameters.MasterText = LastResult.Text;
            Parameters.VerifyText = true;
            OnPropertyChanged(nameof(Parameters));
            StatusText = $"Master Text Set: {Parameters.MasterText}";
        }
        else
        {
            StatusText = "Tool does not support Master Teaching or result logic missing.";
        }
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
