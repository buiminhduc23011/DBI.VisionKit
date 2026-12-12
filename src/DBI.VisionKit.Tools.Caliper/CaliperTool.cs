using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Base;
using OpenCvSharp;

namespace DBI.VisionKit.Tools.Caliper;

/// <summary>
/// Caliper tool for measuring distances between edges
/// </summary>
public class CaliperTool : VisionToolBase
{
    private Rect _searchRegion;
    /// <summary>Measure between distinct edge crossings of the ROI center scan line.</summary>
    public bool CenterLineOnly { get; init; }
    /// <summary>Return the first matching edge in scan order.</summary>
    public bool SingleEdgeOnly { get; init; }
    /// <summary>Average across the scan width before detecting edges along the scan direction.</summary>
    public bool UseProjection { get; init; }
    /// <summary>Refine selected edge locations using the local intensity-gradient peak.</summary>
    public bool UseSubpixel { get; init; }
    /// <summary>Positive values select a Gaussian-derivative profile filter; zero retains Canny detection.</summary>
    public int FilterHalfSize { get; init; }
    public CaliperScoringSettings? Scoring { get; init; }

    public override string Name => "Caliper";
    public override string Description => "Measure distance between edges along a search direction";

    /// <summary>
    /// Set the region of interest for edge detection
    /// </summary>
    public void SetSearchRegion(Rect region)
    {
        _searchRegion = region;
    }

    /// <summary>
    /// Set search region from two points (line from start to end)
    /// </summary>
    public void SetSearchRegion(Point start, Point end, int width = 20)
    {
        int x = Math.Min(start.X, end.X) - width / 2;
        int y = Math.Min(start.Y, end.Y) - width / 2;
        int w = Math.Abs(end.X - start.X) + width;
        int h = Math.Abs(end.Y - start.Y) + width;
        _searchRegion = new Rect(x, y, w, h);
    }

    protected override VisionResult ExecuteCore(Mat source, VisionParameters parameters)
    {
        try
        {
            if (FilterHalfSize is < 0 or > 64) return VisionResult.Fail("Filter half size must be between 0 and 64");
            Scoring?.Validate(SingleEdgeOnly,parameters.ExpectedWidth);
            // Apply ROI cropping from VisionParameters if enabled
            using var roiImage = ApplyRoi(source, parameters, out var appliedBounds);
            
            // Use full image if no region set (VisionParameters ROI is already applied above)
            var roi = !parameters.UseRoi && _searchRegion.Width > 0 && _searchRegion.Height > 0
                ? ClampRect(_searchRegion, roiImage.Size())
                : new Rect(0, 0, roiImage.Width, roiImage.Height);

            using var roiMat = roi.Width == roiImage.Width && roi.Height == roiImage.Height 
                ? roiImage.Clone() 
                : new Mat(roiImage, roi);

            // Convert to grayscale
            using var gray = ToGrayscale(roiMat);

            using var projection = new Mat();
            using var projectionFloat = new Mat();
            bool horizontal = parameters.SearchDirection is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
            if (UseProjection)
            {
                Cv2.Reduce(gray,projectionFloat,horizontal ? ReduceDimension.Row : ReduceDimension.Column,ReduceTypes.Avg,MatType.CV_64F);
                projectionFloat.ConvertTo(projection,MatType.CV_8U);
            }
            var detectionGray = UseProjection ? projection : gray;

            // Apply Canny edge detection
            using var edges = new Mat();
            Cv2.Canny(detectionGray, edges,
                parameters.CannyLowThreshold,
                parameters.CannyHighThreshold);

            // Find edge points along search direction
            bool selectPair = parameters.FirstPolarity != EdgePolarity.Any || parameters.SecondPolarity != EdgePolarity.Any ||
                parameters.ExpectedWidth != 0 || parameters.MinimumContrast != 0 || parameters.PairSelection != EdgePairSelection.WidestOrExpected;
            if (!Enum.IsDefined(parameters.FirstPolarity) || !Enum.IsDefined(parameters.SecondPolarity) || !Enum.IsDefined(parameters.PairSelection) ||
                parameters.ExpectedWidth < 0 || !double.IsFinite(parameters.ExpectedWidth) || parameters.MinimumContrast is < 0 or > 255)
                return VisionResult.Fail("Invalid edge pair settings");
            var edgePoints = CenterLineOnly || SingleEdgeOnly || Scoring != null || selectPair || UseProjection || UseSubpixel
                ? ScanCenterLine(edges, parameters.SearchDirection)
                : FindEdgePoints(edges, parameters.SearchDirection);

            bool reverse = parameters.SearchDirection is SearchDirection.RightToLeft or SearchDirection.BottomToTop;
            int length = horizontal ? detectionGray.Width : detectionGray.Height;
            var samples = new double[length];
            for (int index = 0; index < length; index++)
            {
                int along = reverse ? length - 1 - index : index;
                samples[index] = horizontal ? detectionGray.At<byte>(detectionGray.Height / 2,along)
                    : detectionGray.At<byte>(along,detectionGray.Width / 2);
            }
            int ProfileIndex(Point point)
            {
                int position = horizontal ? point.X : point.Y;
                return reverse ? length - 1 - position : position;
            }
            double[]? response = null;
            if (FilterHalfSize > 0)
            {
                response = FilterProfile(samples,FilterHalfSize);
                edgePoints.Clear();
                edges.SetTo(Scalar.Black);
                for (int i = 1; i < length - 1; i++)
                {
                    double magnitude = Math.Abs(response[i]);
                    if (magnitude <= 1e-9 || magnitude < parameters.MinimumContrast ||
                        magnitude < Math.Abs(response[i-1]) || magnitude <= Math.Abs(response[i+1])) continue;
                    int along = reverse ? length-1-i : i;
                    var point = horizontal ? new Point(along,edges.Height/2) : new Point(edges.Width/2,along);
                    edgePoints.Add(point);
                    edges.Set(point.Y,point.X,(byte)255);
                }
            }
            var peaks = edgePoints.Select(point =>
            {
                int index = ProfileIndex(point);
                double gradient = response == null
                    ? samples[Math.Min(length-1,index+1)] - samples[Math.Max(0,index-1)] : response[index];
                var polarity = gradient switch { > 0 => EdgePolarity.DarkToLight, < 0 => EdgePolarity.LightToDark, _ => EdgePolarity.Any };
                double position = !UseSubpixel ? index : response == null ? RefineEdge(samples,index,0,length-1) : RefineResponse(response,index,0,length-1);
                return new CaliperPeak(index,position,polarity,Math.Abs(gradient));
            }).ToArray();
            var profile = new CaliperProfile(samples,-1,-1,edgePoints.Select(ProfileIndex).ToArray(), EdgeResponse: response, Peaks: peaks);
            VisionResult FailWithProfile(string message)
            {
                var failure = VisionResult.Fail(message);
                if (CenterLineOnly || SingleEdgeOnly || Scoring != null || selectPair || UseProjection || UseSubpixel) failure.CaliperProfile = profile;
                return failure;
            }
            if (edgePoints.Count < (SingleEdgeOnly ? 1 : 2)) return FailWithProfile(SingleEdgeOnly ? "No edge found for measurement" : "Less than 2 edges found for measurement");
            if (Scoring != null)
            {
                var patterns = ScorePatterns(peaks,parameters,Scoring,SingleEdgeOnly,length);
                profile = profile with { Patterns = patterns };
                if (patterns.Length == 0) return FailWithProfile("No edge pattern meets the scoring settings");
                var best = patterns[0];
                var points = edgePoints.ToDictionary(ProfileIndex);
                edgePoints = SingleEdgeOnly ? [points[best.FirstEdge]] : [points[best.FirstEdge],points[best.SecondEdge]];
            }
            else if (SingleEdgeOnly)
            {
                edgePoints = SelectSingleEdge(detectionGray,edgePoints,parameters,response,ProfileIndex);
                if (edgePoints.Count == 0) return FailWithProfile("No edge matches the polarity and contrast settings");
            }
            else if (selectPair)
            {
                edgePoints = SelectPair(detectionGray, edgePoints, parameters,response,ProfileIndex);
                if (edgePoints.Count == 0) return FailWithProfile("No edge pair matches the polarity and contrast settings");
            }
            profile = profile with { FirstEdge = ProfileIndex(edgePoints.First()), SecondEdge = SingleEdgeOnly ? -1 : ProfileIndex(edgePoints.Last()) };
            int sourceX = appliedBounds.X + roi.X, sourceY = appliedBounds.Y + roi.Y;
            Point2d[]? subpixelPoints = null;
            if (UseSubpixel)
            {
                double midpoint = SingleEdgeOnly ? length - 1 : (profile.FirstEdge + profile.SecondEdge) / 2d;
                double first = response == null ? RefineEdge(samples,profile.FirstEdge,0,midpoint) : RefineResponse(response,profile.FirstEdge,0,midpoint);
                double last = SingleEdgeOnly ? first : response == null ? RefineEdge(samples,profile.SecondEdge,midpoint,length-1) : RefineResponse(response,profile.SecondEdge,midpoint,length-1);
                if (!SingleEdgeOnly && first >= last) { first = profile.FirstEdge; last = profile.SecondEdge; }
                profile = profile with { FirstPosition = first, SecondPosition = SingleEdgeOnly ? null : last };
                Point2d ToPoint(double index)
                {
                    double along = reverse ? length - 1 - index : index;
                    return horizontal ? new Point2d(along + sourceX,gray.Height / 2 + sourceY)
                        : new Point2d(gray.Width / 2 + sourceX,along + sourceY);
                }
                subpixelPoints = SingleEdgeOnly ? [ToPoint(first)] : [ToPoint(first),ToPoint(last)];
            }

            if (UseProjection)
                edgePoints = edgePoints.Select(point => horizontal ? new Point(point.X,gray.Height / 2) : new Point(gray.Width / 2,point.Y)).ToList();

            // Convert points to source image coordinates
            var absolutePoints = edgePoints.Select(p => new Point(p.X + sourceX, p.Y + sourceY)).ToList();

            // Calculate distance between first and last edge
            double distance = SingleEdgeOnly ? 0 : subpixelPoints == null ? CalculateDistance(edgePoints.First(), edgePoints.Last())
                : subpixelPoints[0].DistanceTo(subpixelPoints[1]);

            var result = VisionResult.Ok();
            result.MeasuredDistance = distance;
            result.EdgePoints = absolutePoints;
            result.SubpixelEdgePoints = subpixelPoints;
            result.CaliperProfile = CenterLineOnly || SingleEdgeOnly || Scoring != null || selectPair || UseProjection || UseSubpixel ? profile : null;
            if (UseProjection)
            {
                result.ProcessedImage = new Mat();
                Cv2.Resize(edges,result.ProcessedImage,gray.Size(),0,0,InterpolationFlags.Nearest);
            }
            else result.ProcessedImage = edges.Clone();

            return result;
        }
        catch (Exception ex)
        {
            return VisionResult.Fail($"Caliper measurement failed: {ex.Message}");
        }
    }

    private static CaliperPatternCandidate[] ScorePatterns(CaliperPeak[] peaks,VisionParameters parameters,CaliperScoringSettings scoring,bool single,int length)
    {
        var best = new List<CaliperPatternCandidate>();
        long evaluated = 0;
        bool Match(CaliperPeak peak,EdgePolarity wanted) => peak.Contrast >= parameters.MinimumContrast &&
            (wanted == EdgePolarity.Any || peak.Polarity == wanted);
        for (int i = 0; i < peaks.Length; i++)
        {
            var first = peaks[i];
            if (!Match(first,parameters.FirstPolarity)) continue;
            int start = single ? i : i+1, end = single ? i+1 : peaks.Length;
            for (int j = start; j < end; j++)
            {
                var last = peaks[j];
                if (!single && !Match(last,parameters.SecondPolarity)) continue;
                if (++evaluated > 1000000) throw new InvalidDataException("Too many edge patterns; narrow the scan or increase contrast threshold.");
                double position = single ? first.Position : (first.Position + last.Position)/2;
                double width = single ? 0 : last.Position-first.Position;
                double contrast = single ? first.Contrast/256 : (first.Contrast+last.Contrast)/512;
                double[] scores = scoring.Rules.Select(rule => rule.Map(rule.Type switch
                {
                    CaliperScoreType.Position => Math.Abs(position-(length-1)/2d),
                    CaliperScoreType.Size => Math.Abs(width-parameters.ExpectedWidth),
                    CaliperScoreType.Contrast => contrast,
                    CaliperScoreType.PositionRelative => Math.Abs(position-(length-1)/2d)/parameters.ExpectedWidth,
                    CaliperScoreType.SizeRelative => Math.Abs(width-parameters.ExpectedWidth)/parameters.ExpectedWidth,
                    CaliperScoreType.Straddle => first.Position < (length-1)/2d && last.Position > (length-1)/2d ? 1 : 0,
                    _ => throw new InvalidDataException("Unknown scoring type.")
                })).ToArray();
                double overall = scores.Any(score => score == 0) ? 0 : Math.Exp(scores.Sum(Math.Log)/scores.Length);
                if (overall < scoring.MinimumScore) continue;
                best.Add(new(first.Index,single ? -1 : last.Index,position-(length-1)/2d,width,overall,scores));
                best.Sort((a,b) => { int compare = b.Score.CompareTo(a.Score); return compare != 0 ? compare : a.FirstEdge != b.FirstEdge ? a.FirstEdge.CompareTo(b.FirstEdge) : a.SecondEdge.CompareTo(b.SecondEdge); });
                if (best.Count > scoring.MaximumResults) best.RemoveAt(best.Count-1);
            }
        }
        return best.ToArray();
    }

    private static double[] FilterProfile(double[] samples,int halfSize)
    {
        double sigma = halfSize / 4d, weightSum = 0;
        var weights = new double[halfSize+1];
        for (int k = 1; k <= halfSize; k++)
        {
            weights[k] = k * Math.Exp(-k*k / (2*sigma*sigma));
            weightSum += weights[k];
        }
        var response = new double[samples.Length];
        for (int i = 0; i < samples.Length; i++)
            for (int k = 1; k <= halfSize; k++)
                response[i] += weights[k] * (samples[Math.Min(samples.Length-1,i+k)] - samples[Math.Max(0,i-k)]) / weightSum;
        return response;
    }

    private static double RefineResponse(double[] response,int candidate,double minimum,double maximum)
    {
        if (candidate <= 0 || candidate >= response.Length-1) return candidate;
        double left = Math.Abs(response[candidate-1]), center = Math.Abs(response[candidate]), right = Math.Abs(response[candidate+1]);
        double curvature = left - 2*center + right;
        return curvature >= -1e-9 ? candidate : Math.Clamp(candidate + Math.Clamp(0.5*(left-right)/curvature,-0.5,0.5),minimum,maximum);
    }

    private static double RefineEdge(double[] samples,int candidate,double minimum,double maximum)
    {
        if (samples.Length < 5) return candidate;
        double Gradient(int i) => Math.Abs(samples[Math.Min(samples.Length-1,i+1)] - samples[Math.Max(0,i-1)]);
        int low = Math.Max(1,Math.Max(candidate-1,(int)Math.Ceiling(minimum)));
        int high = Math.Min(samples.Length-2,Math.Min(candidate+1,(int)Math.Floor(maximum)));
        if (low > high) return candidate;
        int peak = Math.Clamp(candidate,low,high);
        for (int i = low; i <= high; i++) if (Gradient(i) > Gradient(peak)) peak = i;
        double left = Gradient(peak-1), center = Gradient(peak), right = Gradient(peak+1);
        double curvature = left - 2*center + right;
        if (curvature >= -1e-9) return peak;
        return Math.Clamp(peak + Math.Clamp(0.5*(left-right)/curvature,-0.5,0.5),minimum,maximum);
    }

    private static List<Point> ScanCenterLine(Mat edges, SearchDirection direction)
    {
        bool horizontal = direction is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        bool reverse = direction is SearchDirection.RightToLeft or SearchDirection.BottomToTop;
        int length = horizontal ? edges.Width : edges.Height;
        var points = new List<Point>();
        bool onEdge = false;
        for (int index = 0; index < length; index++)
        {
            int along = reverse ? length - 1 - index : index;
            var point = horizontal ? new Point(along, edges.Height / 2) : new Point(edges.Width / 2, along);
            bool detected = edges.At<byte>(point.Y, point.X) != 0;
            if (detected && !onEdge) points.Add(point);
            onEdge = detected;
        }
        return points;
    }

    private static List<Point> SelectSingleEdge(Mat gray, List<Point> edges, VisionParameters settings,double[]? response,Func<Point,int> profileIndex)
    {
        bool horizontal = settings.SearchDirection is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        int sign = settings.SearchDirection is SearchDirection.RightToLeft or SearchDirection.BottomToTop ? -1 : 1;
        int dx = horizontal ? sign : 0, dy = horizontal ? 0 : sign;
        foreach (var edge in edges)
        {
            int before = gray.At<byte>(Math.Clamp(edge.Y-dy,0,gray.Height-1),Math.Clamp(edge.X-dx,0,gray.Width-1));
            int after = gray.At<byte>(Math.Clamp(edge.Y+dy,0,gray.Height-1),Math.Clamp(edge.X+dx,0,gray.Width-1));
            double gradient = response == null ? after - before : response[profileIndex(edge)];
            if (Math.Abs(gradient) < settings.MinimumContrast) continue;
            var polarity = gradient switch { > 0 => EdgePolarity.DarkToLight, < 0 => EdgePolarity.LightToDark, _ => EdgePolarity.Any };
            if (settings.FirstPolarity == EdgePolarity.Any || settings.FirstPolarity == polarity) return [edge];
        }
        return [];
    }

    private static List<Point> SelectPair(Mat gray, List<Point> edges, VisionParameters settings,double[]? response,Func<Point,int> profileIndex)
    {
        bool horizontal = settings.SearchDirection is SearchDirection.LeftToRight or SearchDirection.RightToLeft;
        int sign = settings.SearchDirection is SearchDirection.RightToLeft or SearchDirection.BottomToTop ? -1 : 1;
        var starts = new List<(int Position, Point Point, double Strength)>();
        int strongestStart = 0;
        double bestStrength = -1;
        int nearest = 0;
        double bestError = double.PositiveInfinity;
        Point first = default, last = default;

        foreach (var edge in edges)
        {
            int dx = horizontal ? sign : 0;
            int dy = horizontal ? 0 : sign;
            int before = gray.At<byte>(Math.Clamp(edge.Y-dy,0,gray.Height-1), Math.Clamp(edge.X-dx,0,gray.Width-1));
            int after = gray.At<byte>(Math.Clamp(edge.Y+dy,0,gray.Height-1), Math.Clamp(edge.X+dx,0,gray.Width-1));
            double gradient = response == null ? after - before : response[profileIndex(edge)];
            if (Math.Abs(gradient) < settings.MinimumContrast) continue;
            var polarity = gradient switch { > 0 => EdgePolarity.DarkToLight, < 0 => EdgePolarity.LightToDark, _ => EdgePolarity.Any };
            int position = sign * (horizontal ? edge.X : edge.Y);
            if (starts.Count > 0 && (settings.SecondPolarity == EdgePolarity.Any || settings.SecondPolarity == polarity))
            {
                if (settings.PairSelection != EdgePairSelection.WidestOrExpected)
                {
                    int index = settings.PairSelection switch
                    {
                        EdgePairSelection.First => 0,
                        EdgePairSelection.Last => starts.Count - 1,
                        EdgePairSelection.Strongest => strongestStart,
                        _ => 0
                    };
                    double strength = Math.Min(starts[index].Strength, Math.Abs(gradient));
                    if (settings.PairSelection == EdgePairSelection.First)
                        return [starts[index].Point, edge];
                    if (settings.PairSelection == EdgePairSelection.Last || strength > bestStrength)
                    {
                        bestStrength = strength;
                        first = starts[index].Point;
                        last = edge;
                    }
                    goto AddStart;
                }
                // The target advances in scan order. Only its nearest eligible start can improve the width error.
                double target = position - settings.ExpectedWidth;
                if (settings.ExpectedWidth > 0)
                    while (nearest + 1 < starts.Count &&
                        Math.Abs(starts[nearest+1].Position-target) < Math.Abs(starts[nearest].Position-target)) nearest++;
                int width = position - starts[nearest].Position;
                double error = settings.ExpectedWidth == 0 ? -width : Math.Abs(width-settings.ExpectedWidth);
                if (error < bestError)
                {
                    bestError = error;
                    first = starts[nearest].Point;
                    last = edge;
                }
            }
            AddStart:
            if (settings.FirstPolarity == EdgePolarity.Any || settings.FirstPolarity == polarity)
            {
                if (starts.Count == 0 || Math.Abs(gradient) > starts[strongestStart].Strength)
                    strongestStart = starts.Count;
                starts.Add((position,edge,Math.Abs(gradient)));
            }
        }
        return double.IsFinite(bestError) || bestStrength >= 0 ? [first,last] : [];
    }

    private List<Point> FindEdgePoints(Mat edges, SearchDirection direction)
    {
        var points = new List<Point>();

        switch (direction)
        {
            case SearchDirection.LeftToRight:
                for (int x = 0; x < edges.Width; x++)
                {
                    for (int y = 0; y < edges.Height; y++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;

            case SearchDirection.RightToLeft:
                for (int x = edges.Width - 1; x >= 0; x--)
                {
                    for (int y = 0; y < edges.Height; y++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;

            case SearchDirection.TopToBottom:
                for (int y = 0; y < edges.Height; y++)
                {
                    for (int x = 0; x < edges.Width; x++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;

            case SearchDirection.BottomToTop:
                for (int y = edges.Height - 1; y >= 0; y--)
                {
                    for (int x = 0; x < edges.Width; x++)
                    {
                        if (edges.At<byte>(y, x) > 0)
                        {
                            points.Add(new Point(x, y));
                            break;
                        }
                    }
                }
                break;
        }

        // Remove duplicates and keep unique edge transitions
        return FilterToEdges(points, direction);
    }

    private List<Point> FilterToEdges(List<Point> points, SearchDirection direction)
    {
        if (points.Count < 2)
            return points;

        var edges = new List<Point> { points[0] };
        int threshold = 5; // Minimum distance between edges

        for (int i = 1; i < points.Count; i++)
        {
            double dist = CalculateDistance(edges.Last(), points[i]);
            if (dist > threshold)
            {
                edges.Add(points[i]);
            }
        }

        return edges;
    }

    private double CalculateDistance(Point p1, Point p2)
    {
        return Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
    }

    private Rect ClampRect(Rect rect, Size imageSize)
    {
        int x = Math.Max(0, rect.X);
        int y = Math.Max(0, rect.Y);
        int w = Math.Min(rect.Width, imageSize.Width - x);
        int h = Math.Min(rect.Height, imageSize.Height - y);
        return new Rect(x, y, w, h);
    }
}
