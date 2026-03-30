using CommunityToolkit.Mvvm.ComponentModel;
using OpenCvSharp;
using System.Xml.Serialization;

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

    /// <summary>
    /// Path to tessdata folder
    /// </summary>
    [ObservableProperty]
    private string _tessdataPath = "./tessdata";

    #endregion

    #region Pattern Match Parameters

    /// <summary>
    /// Minimum confidence threshold for pattern matching (0.0 - 1.0)
    /// </summary>
    [ObservableProperty]
    private double _matchThreshold = 0.8;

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
    
    /// <summary>
    /// Get all ROI regions
    /// </summary>
    public IReadOnlyList<RoiRegion> RoiRegions => _roiRegions;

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
    /// Get first ROI as OpenCV Rect (legacy support), with Position Adjustment applied
    /// </summary>
    public OpenCvSharp.Rect GetRoiRect()
    {
        var baseRect = _roiRegions.Count > 0 
            ? _roiRegions[0].ToRect() 
            : new OpenCvSharp.Rect(RoiX, RoiY, RoiWidth, RoiHeight);
            
        if (_useFixture)
        {
            return new OpenCvSharp.Rect(baseRect.X + RuntimeOffset.X, baseRect.Y + RuntimeOffset.Y, baseRect.Width, baseRect.Height);
        }
        return baseRect;
    }

    /// <summary>
    /// Get all ROIs as OpenCV Rects, with Position Adjustment applied
    /// </summary>
    public List<OpenCvSharp.Rect> GetAllRoiRects()
    {
        var rects = _roiRegions.Select(r => r.ToRect()).ToList();
        if (_useFixture)
        {
            for (int i = 0; i < rects.Count; i++)
            {
                rects[i] = new OpenCvSharp.Rect(
                    rects[i].X + RuntimeOffset.X, 
                    rects[i].Y + RuntimeOffset.Y, 
                    rects[i].Width, 
                    rects[i].Height);
            }
        }
        return rects;
    }

    /// <summary>
    /// Add a new ROI region
    /// </summary>
    public RoiRegion AddRoi(int x, int y, int width, int height, string name = "")
    {
        var roi = new RoiRegion
        {
            Id = _roiRegions.Count + 1,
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

    #endregion

    #region Position Adjustment (Fixturing)

    [ObservableProperty]
    private bool _useFixture = false;

    /// <summary>
    /// The template image used for position Reference
    /// </summary>
    [XmlIgnore]
    public Mat? FixturePattern { get; set; }

    /// <summary>
    /// The location of the fixture pattern when it was taught (Master Position)
    /// </summary>
    [ObservableProperty]
    private OpenCvSharp.Point _fixtureMasterOrigin;

    /// <summary>
    /// Current search region for the fixture (relative to image)
    /// If empty, searches whole image
    /// </summary>
    [ObservableProperty]
    private OpenCvSharp.Rect _fixtureSearchRegion = new OpenCvSharp.Rect(0, 0, 0, 0);

    /// <summary>
    /// NOT PERSISTED: The calculated offset for the current run.
    /// (CurrentPos - MasterPos)
    /// </summary>
    [XmlIgnore]
    public OpenCvSharp.Point RuntimeOffset { get; set; } = new OpenCvSharp.Point(0, 0);

    #endregion

    #region Verification (OK/NG)

    /// <summary>
    /// Master text for OCR verification
    /// </summary>
    [ObservableProperty]
    private string _masterText = string.Empty;

    /// <summary>
    /// Enable verification against master text
    /// </summary>
    [ObservableProperty]
    private bool _verifyText = false;

    /// <summary>
    /// Minimum score/confidence to be considered OK
    /// </summary>
    [ObservableProperty]
    private double _minScore = 0.5;

    #endregion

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
    public void SetRoi(OpenCvSharp.Rect rect)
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
            UseAdaptiveThreshold = UseAdaptiveThreshold,
            BlurKernelSize = BlurKernelSize,
            MinArea = MinArea,
            MaxArea = MaxArea,
            Language = Language,
            TessdataPath = TessdataPath,
            MatchThreshold = MatchThreshold,
            MatchMethod = MatchMethod,
            CannyLowThreshold = CannyLowThreshold,
            CannyHighThreshold = CannyHighThreshold,
            SearchDirection = SearchDirection,

            PresetName = PresetName,
            UseFixture = UseFixture,
            FixtureMasterOrigin = FixtureMasterOrigin,
            FixturePattern = FixturePattern?.Clone(),
            FixtureSearchRegion = FixtureSearchRegion,
            VerifyText = VerifyText,
            MasterText = MasterText,
            MinScore = MinScore
        };
    }

    /// <summary>
    /// Reset to default values
    /// </summary>
    public void Reset()
    {
        ThresholdValue = 127;
        ThresholdType = ThresholdTypes.Binary;
        UseAdaptiveThreshold = false;
        BlurKernelSize = 5;
        MinArea = 100;
        MaxArea = 100000;
        Language = "eng";
        TessdataPath = "./tessdata";
        MatchThreshold = 0.8;
        MatchMethod = TemplateMatchModes.CCoeffNormed;
        CannyLowThreshold = 50;
        CannyHighThreshold = 150;
        SearchDirection = SearchDirection.LeftToRight;
        PresetName = "Default";
        UseFixture = false;
        FixtureMasterOrigin = new OpenCvSharp.Point(0, 0);
        FixtureSearchRegion = new OpenCvSharp.Rect(0, 0, 0, 0);
        FixturePattern = null;
        VerifyText = false;
        MasterText = string.Empty;
        MinScore = 0.5;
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
