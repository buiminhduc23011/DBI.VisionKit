using CommunityToolkit.Mvvm.ComponentModel;
using OpenCvSharp;
using System.Text.Json.Serialization;

namespace DBI.VisionKit.Core;

/// <summary>
/// Observable parameters for real-time tuning of vision algorithms
/// </summary>
public partial class VisionParameters : ObservableObject
{
    #region Common Parameters

    /// <summary>
    /// Binary threshold value (0-255)
    /// </summary>
    [ObservableProperty]
    private int _thresholdValue = 127;

    /// <summary>
    /// Threshold type for binarization
    /// </summary>
    [ObservableProperty]
    private ThresholdTypes _thresholdType = ThresholdTypes.Binary;

    /// <summary>
    /// Enable adaptive thresholding
    /// </summary>
    [ObservableProperty]
    private bool _useAdaptiveThreshold = false;

    /// <summary>
    /// Gaussian blur kernel size (odd number)
    /// </summary>
    [ObservableProperty]
    private int _blurKernelSize = 5;

    #endregion

    #region Blob Parameters

    [ObservableProperty]
    private BlobMorphology[] _blobMorphologySteps = [];

    // Zero selects the existing threshold-based segmentation.
    [ObservableProperty] private int _blobUnitWeightLevel;
    [ObservableProperty] private bool _useSoftBlobThreshold;
    [ObservableProperty] private bool _useDynamicBlobThreshold;
    [ObservableProperty] private int _blobSoftLow = 64;
    [ObservableProperty] private int _blobSoftHigh = 192;

    [ObservableProperty] private double _blobSoftLowPercent = 25;
    [ObservableProperty] private double _blobSoftHighPercent = 75;
    [ObservableProperty] private int _blobSoftSteps = 16;

    public void ValidateSoftBlobThreshold(int maxLevel)
    {
        if (UseRelativeBlobThreshold)
        {
            ValidateRelativeBlobThreshold();
            if (!double.IsFinite(BlobSoftLowPercent) || !double.IsFinite(BlobSoftHighPercent) ||
                BlobSoftLowPercent < 0 || BlobSoftHighPercent > 100 || BlobSoftLowPercent >= BlobSoftHighPercent)
                throw new ArgumentException("Soft threshold percentages require 0 <= low < high <= 100.");
            if (BlobSoftSteps is < 1 or > 65535) throw new ArgumentException("Choose 1 to 65535 softness steps.");
            return;
        }
        if (BlobSoftLow < 0 || BlobSoftHigh > maxLevel || BlobSoftLow >= BlobSoftHigh)
            throw new ArgumentException($"Soft thresholds require 0 <= low < high <= {maxLevel}.");
    }
    [ObservableProperty] private bool _useRelativeBlobThreshold;
    [ObservableProperty] private double _blobLeftTailPercent = 5;
    [ObservableProperty] private double _blobRightTailPercent = 5;
    [ObservableProperty] private double _blobThresholdPercent = 50;

    public void ValidateRelativeBlobThreshold()
    {
        if (!double.IsFinite(BlobLeftTailPercent) || !double.IsFinite(BlobRightTailPercent) ||
            BlobLeftTailPercent < 0 || BlobRightTailPercent < 0 || BlobLeftTailPercent + BlobRightTailPercent >= 100)
            throw new ArgumentException("Tail percentages must be nonnegative and total less than 100.");
        if (!UseSoftBlobThreshold && (!double.IsFinite(BlobThresholdPercent) || BlobThresholdPercent is < 0 or > 100))
            throw new ArgumentException("Relative threshold percentage must be between 0 and 100.");
    }

    /// <summary>
    /// Minimum contour area to detect
    /// </summary>
    [ObservableProperty]
    private double _minArea = 100;

    /// <summary>
    /// Maximum contour area to detect
    /// </summary>
    [ObservableProperty]
    private double _maxArea = 100000;

    #endregion

    #region OCR Parameters

    /// <summary>
    /// Tesseract language code (e.g., "eng", "vie")
    /// </summary>
    [ObservableProperty]
    private string _language = "eng";

    /// <summary>Choose page segmentation for the selected piece of text.</summary>
    [ObservableProperty] private OcrLayout _textLayout;

    /// <summary>Keep small strokes and accents before falling back to thresholding.</summary>
    [ObservableProperty] private bool _enhanceText;

    /// <summary>
    /// Path to tessdata folder
    /// </summary>
    [ObservableProperty]
    private string _tessdataPath = "./tessdata";

    #endregion

    #region Pattern Match Parameters

    [ObservableProperty]
    private string? _templatePath;

    /// <summary>
    /// Minimum confidence threshold for pattern matching (0.0 - 1.0)
    /// </summary>
    [ObservableProperty]
    private double _matchThreshold = 0.8;

    [ObservableProperty] private int _angleLimit;
    [ObservableProperty] private int _angleStep = 5;
    [ObservableProperty] private int _minScalePercent = 100;
    [ObservableProperty] private int _maxScalePercent = 100;
    [ObservableProperty] private int _scaleStepPercent = 5;

    /// <summary>
    /// Template matching method
    /// </summary>
    [ObservableProperty]
    private TemplateMatchModes _matchMethod = TemplateMatchModes.CCoeffNormed;

    #endregion

    #region Caliper Parameters

    /// <summary>
    /// Canny edge detection low threshold
    /// </summary>
    [ObservableProperty]
    private double _cannyLowThreshold = 50;

    /// <summary>
    /// Canny edge detection high threshold
    /// </summary>
    [ObservableProperty]
    private double _cannyHighThreshold = 150;

    /// <summary>
    /// Search direction for edge detection
    /// </summary>
    [ObservableProperty]
    private SearchDirection _searchDirection = SearchDirection.LeftToRight;

    [ObservableProperty] private EdgePolarity _firstPolarity;
    [ObservableProperty] private EdgePolarity _secondPolarity;
    [ObservableProperty] private EdgePairSelection _pairSelection;
    [ObservableProperty] private double _expectedWidth;
    [ObservableProperty] private int _minimumContrast;


    #endregion

    #region ROI (Region of Interest) Parameters

    /// <summary>
    /// Enable ROI cropping before processing
    /// </summary>
    [ObservableProperty]
    private bool _useRoi = false;

    /// <summary>
    /// List of ROI regions (supports multiple ROIs)
    /// </summary>
    private List<RoiRegion> _roiRegions = new();
    private int _nextRoiId = 1;
    
    /// <summary>
    /// Get all ROI regions
    /// </summary>
    [JsonInclude]
    public IReadOnlyList<RoiRegion> RoiRegions
    {
        get => _roiRegions;
        private set
        {
            _roiRegions = value?.ToList() ?? new();
            _nextRoiId = Math.Max(_nextRoiId, _roiRegions.Count == 0 ? 1 : _roiRegions.Max(r => r.Id) + 1);
        }
    }

    [JsonInclude]
    public int NextRoiId { get => _nextRoiId; private set => _nextRoiId = Math.Max(_nextRoiId, value); }

    public void CopyRoiStateFrom(VisionParameters source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = source.Clone();
        RoiRegions = copy.RoiRegions;
        _nextRoiId = copy._nextRoiId;
        RoiX = copy.RoiX; RoiY = copy.RoiY; RoiWidth = copy.RoiWidth; RoiHeight = copy.RoiHeight;
        UseRoi = copy.UseRoi;
        OnPropertyChanged(nameof(RoiRegions));
    }

    /// <summary>
    /// Legacy single ROI support - X coordinate
    /// </summary>
    [ObservableProperty]
    private int _roiX = 0;

    /// <summary>
    /// Legacy single ROI support - Y coordinate
    /// </summary>
    [ObservableProperty]
    private int _roiY = 0;

    /// <summary>
    /// Legacy single ROI support - Width
    /// </summary>
    [ObservableProperty]
    private int _roiWidth = 100;

    /// <summary>
    /// Legacy single ROI support - Height
    /// </summary>
    [ObservableProperty]
    private int _roiHeight = 100;

    /// <summary>
    /// Get first ROI as OpenCV Rect (legacy support)
    /// </summary>
    public Rect GetRoiRect() => _roiRegions.Count > 0 
        ? _roiRegions[0].ToRect() 
        : new Rect(RoiX, RoiY, RoiWidth, RoiHeight);

    /// <summary>
    /// Get all ROIs as OpenCV Rects
    /// </summary>
    public List<Rect> GetAllRoiRects() => _roiRegions.Select(r => r.ToRect()).ToList();

    /// <summary>
    /// Add a new ROI region
    /// </summary>
    public RoiRegion AddRoi(int x, int y, int width, int height, string name = "")
    {
        var roi = new RoiRegion
        {
            Id = _nextRoiId++,
            X = x,
            Y = y,
            Width = width,
            Height = height,
            Name = string.IsNullOrEmpty(name) ? $"ROI {_roiRegions.Count + 1}" : name
        };
        _roiRegions.Add(roi);
        UseRoi = true;
        
        // Update legacy properties for first ROI
        if (_roiRegions.Count == 1)
        {
            RoiX = x;
            RoiY = y;
            RoiWidth = width;
            RoiHeight = height;
        }
        
        OnPropertyChanged(nameof(RoiRegions));
        return roi;
    }

    /// <summary>
    /// Remove a ROI by ID
    /// </summary>
    public void RemoveRoi(int id)
    {
        _roiRegions.RemoveAll(r => r.Id == id);
        if (_roiRegions.Count == 0) UseRoi = false;
        OnPropertyChanged(nameof(RoiRegions));
    }

    /// <summary>
    /// Set ROI from OpenCV Rect (legacy - adds single ROI)
    /// </summary>
    public void SetRoi(Rect rect)
    {
        ClearAllRois();
        AddRoi(rect.X, rect.Y, rect.Width, rect.Height);
    }

    /// <summary>
    /// Clear all ROI regions
    /// </summary>
    public void ClearRoi() => ClearAllRois();

    /// <summary>
    /// Clear all ROI regions
    /// </summary>
    public void ClearAllRois()
    {
        _roiRegions.Clear();
        UseRoi = false;
        RoiX = 0;
        RoiY = 0;
        RoiWidth = 100;
        RoiHeight = 100;
        OnPropertyChanged(nameof(RoiRegions));
    }

    #endregion

    #region Preset Management

    /// <summary>
    /// Name of the current preset
    /// </summary>
    [ObservableProperty]
    private string _presetName = "Default";

    /// <summary>
    /// Create a deep copy of parameters
    /// </summary>
    public VisionParameters Clone()
    {
        return new VisionParameters
        {
            ThresholdValue = ThresholdValue,
            ThresholdType = ThresholdType,
            UseSoftBlobThreshold = UseSoftBlobThreshold,
            UseDynamicBlobThreshold = UseDynamicBlobThreshold,
            BlobSoftLow = BlobSoftLow,
            BlobSoftHigh = BlobSoftHigh,
            BlobSoftLowPercent = BlobSoftLowPercent,
            BlobSoftHighPercent = BlobSoftHighPercent,
            BlobSoftSteps = BlobSoftSteps,
            BlobUnitWeightLevel = BlobUnitWeightLevel,
            UseRelativeBlobThreshold = UseRelativeBlobThreshold,
            BlobLeftTailPercent = BlobLeftTailPercent,
            BlobRightTailPercent = BlobRightTailPercent,
            BlobThresholdPercent = BlobThresholdPercent,
            BlobMorphologySteps = BlobMorphologySteps.ToArray(),
            UseAdaptiveThreshold = UseAdaptiveThreshold,
            BlurKernelSize = BlurKernelSize,
            MinArea = MinArea,
            MaxArea = MaxArea,
            Language = Language,
            TextLayout = TextLayout,
            EnhanceText = EnhanceText,
            TessdataPath = TessdataPath,
            TemplatePath = TemplatePath,
            MatchThreshold = MatchThreshold,
            AngleLimit = AngleLimit,
            AngleStep = AngleStep,
            MinScalePercent = MinScalePercent,
            MaxScalePercent = MaxScalePercent,
            ScaleStepPercent = ScaleStepPercent,
            MatchMethod = MatchMethod,
            CannyLowThreshold = CannyLowThreshold,
            CannyHighThreshold = CannyHighThreshold,
            SearchDirection = SearchDirection,
            FirstPolarity = FirstPolarity,
            SecondPolarity = SecondPolarity,
            PairSelection = PairSelection,
            ExpectedWidth = ExpectedWidth,
            MinimumContrast = MinimumContrast,
            PresetName = PresetName,
            UseRoi = UseRoi,
            RoiX = RoiX,
            RoiY = RoiY,
            RoiWidth = RoiWidth,
            RoiHeight = RoiHeight,
            RoiRegions = _roiRegions.Select(r => new RoiRegion
            {
                Id = r.Id, Name = r.Name, X = r.X, Y = r.Y,
                Width = r.Width, Height = r.Height, Color = r.Color,
                IsSelected = r.IsSelected
            }).ToList(),
            NextRoiId = NextRoiId
        };
    }

    /// <summary>
    /// Reset to default values
    /// </summary>
    public void Reset()
    {
        ThresholdValue = 127;
        ThresholdType = ThresholdTypes.Binary;
        UseSoftBlobThreshold = false;
        UseDynamicBlobThreshold = false;
        BlobSoftLow = 64;
        BlobSoftHigh = 192;
        BlobSoftLowPercent = 25;
        BlobSoftHighPercent = 75;
        BlobSoftSteps = 16;
        BlobUnitWeightLevel = 0;
        UseRelativeBlobThreshold = false;
        BlobLeftTailPercent = BlobRightTailPercent = 5;
        BlobThresholdPercent = 50;
        BlobMorphologySteps = [];
        UseAdaptiveThreshold = false;
        BlurKernelSize = 5;
        MinArea = 100;
        MaxArea = 100000;
        Language = "eng";
        TextLayout = OcrLayout.Auto;
        EnhanceText = false;
        TessdataPath = "./tessdata";
        TemplatePath = null;
        MatchThreshold = 0.8;
        AngleLimit = 0;
        AngleStep = 5;
        MinScalePercent = 100;
        MaxScalePercent = 100;
        ScaleStepPercent = 5;
        MatchMethod = TemplateMatchModes.CCoeffNormed;
        CannyLowThreshold = 50;
        CannyHighThreshold = 150;
        SearchDirection = SearchDirection.LeftToRight;
        FirstPolarity = default;
        SecondPolarity = default;
        PairSelection = default;
        ExpectedWidth = default;
        MinimumContrast = default;
        PresetName = "Default";
    }

    #endregion
}

/// <summary>
/// Search direction for edge/caliper tools
/// </summary>
public enum SearchDirection
{
    LeftToRight,
    RightToLeft,
    TopToBottom,
    BottomToTop
}

public enum BlobMorphology { Erode, Dilate, Open, Close }

public enum EdgePolarity { Any, DarkToLight, LightToDark }

public enum EdgePairSelection { WidestOrExpected, First, Last, Strongest }
