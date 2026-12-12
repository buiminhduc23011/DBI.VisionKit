using System.Text.Json.Serialization;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

public enum CalibrationModel { Similarity, Affine, Perspective }

public sealed record CalibrationPair([property: JsonRequired] double PixelX, [property: JsonRequired] double PixelY,
    [property: JsonRequired] double WorldX, [property: JsonRequired] double WorldY);

public sealed record CalibrationSettings(CalibrationModel Model, CalibrationPair[] Points);

/// <summary>Least-squares mapping of image pixel centers to a planar coordinate system in millimeters.</summary>
public sealed class PlanarCalibration
{
    private readonly Transform toWorld, toImage;
    private readonly Point2d imageCenter, worldCenter;
    public double RmsErrorPixels { get; private set; }

    // Both transforms operate on centered coordinates; the denominator is one at the center.
    private readonly record struct Transform(double A,double B,double C,double D,double E,double F,double G = 0,double H = 0)
    {
        public Point2d Apply(double x,double y,Point2d origin)
        {
            double denominator = 1 + G*x + H*y;
            if (denominator <= 1e-12*(1 + Math.Abs(G*x) + Math.Abs(H*y)))
                throw new InvalidDataException("Point lies on or beyond the calibration horizon.");
            var point = new Point2d(origin.X+(A*x+B*y+C)/denominator,origin.Y+(D*x+E*y+F)/denominator);
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                throw new InvalidDataException("Mapped coordinates exceed the numeric range.");
            return point;
        }

        public static Transform FromNormalized(Mat matrix,double inputScale,double outputScale)
        {
            double h = matrix.At<double>(2,2);
            if (!double.IsFinite(h) || Math.Abs(h) <= 1e-12*Cv2.Norm(matrix))
                throw new InvalidDataException("Calibration horizon intersects the point grid.");
            double M(int row,int col) => matrix.At<double>(row,col)/h;
            double scale = outputScale/inputScale;
            return new(M(0,0)*scale,M(0,1)*scale,M(0,2)*outputScale,
                M(1,0)*scale,M(1,1)*scale,M(1,2)*outputScale,M(2,0)/inputScale,M(2,1)/inputScale);
        }
    }

    private PlanarCalibration(Transform toWorld,Transform toImage,Point2d imageCenter,Point2d worldCenter)
    {
        this.toWorld = toWorld;
        this.toImage = toImage;
        this.imageCenter = imageCenter;
        this.worldCenter = worldCenter;
    }

    public Point2d Map(double x,double y) => toWorld.Apply(x-imageCenter.X,y-imageCenter.Y,worldCenter);

    public Point2d Reproject(double worldX,double worldY) =>
        toImage.Apply(worldX-worldCenter.X,worldY-worldCenter.Y,imageCenter);

    /// <summary>Samples the calibrated world rectangle at a uniform mm/pixel pitch. The caller owns the returned image.</summary>
    public Mat Rectify(Mat image,Point2d worldOrigin,Size outputSize,double pitchMm)
    {
        if (image.Empty() || outputSize.Width < 2 || outputSize.Height < 2 || !double.IsFinite(pitchMm) || pitchMm <= 0)
            throw new InvalidDataException("Rectification requires an image, a positive pitch and at least two pixels per axis.");
        // The integer coordinates of raster pixel centers correspond to worldOrigin + pitch * (column,row).
        // Compose that mapping with the stored world-to-image homography; WarpPerspective samples the source directly.
        double x = worldOrigin.X-worldCenter.X, y = worldOrigin.Y-worldCenter.Y;
        double w = 1 + toImage.G*x + toImage.H*y;
        foreach (var dx in new[] {0,outputSize.Width-1})
        foreach (var dy in new[] {0,outputSize.Height-1})
            Reproject(worldOrigin.X+dx*pitchMm,worldOrigin.Y+dy*pitchMm);
        using var matrix = Mat.FromArray(new double[,] {
            { (toImage.A+imageCenter.X*toImage.G)*pitchMm,(toImage.B+imageCenter.X*toImage.H)*pitchMm,
                toImage.A*x + toImage.B*y + toImage.C + imageCenter.X*w },
            { (toImage.D+imageCenter.Y*toImage.G)*pitchMm,(toImage.E+imageCenter.Y*toImage.H)*pitchMm,
                toImage.D*x + toImage.E*y + toImage.F + imageCenter.Y*w },
            { toImage.G*pitchMm,toImage.H*pitchMm,w }
        });
        var output = new Mat();
        try
        {
            Cv2.WarpPerspective(image,output,matrix,outputSize,InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap);
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    public static CalibrationPair[] DetectCheckerboard(Mat image,int columns,int rows,double pitchMm)
    {
        if (image.Empty() || columns < 3 || rows < 3 || columns >= image.Width || rows >= image.Height)
            throw new InvalidDataException("Specify the number of inner corners (at least 3 per axis) in the reference image.");
        if (!double.IsFinite(pitchMm) || pitchMm <= 0) throw new InvalidDataException("Enter the measured square pitch in mm.");
        if (!Cv2.FindChessboardCornersSB(image,new Size(columns,rows),out Point2f[] corners,ChessboardFlags.NormalizeImage))
            throw new InvalidDataException($"Cannot find a {columns} x {rows} inner-corner grid.");
        return corners.Select((p,i) => new CalibrationPair(p.X,p.Y,(i%columns)*pitchMm,(i/columns)*pitchMm)).ToArray();
    }

    public static PlanarCalibration Fit(CalibrationSettings settings)
    {
        var pairs = settings.Points;
        if (!Enum.IsDefined(settings.Model)) throw new InvalidDataException("Unknown calibration model.");
        int required = settings.Model switch { CalibrationModel.Perspective => 4, CalibrationModel.Affine => 3, _ => 2 };
        if (pairs == null || pairs.Length < required)
            throw new InvalidDataException($"Enter at least {required} point pairs for {settings.Model} calibration.");
        if (pairs.Any(p => p == null || !double.IsFinite(p.PixelX) || !double.IsFinite(p.PixelY) ||
            !double.IsFinite(p.WorldX) || !double.IsFinite(p.WorldY)))
            throw new InvalidDataException("Calibration coordinates must be finite.");

        var image = new Point2d(pairs.Average(p => p.PixelX),pairs.Average(p => p.PixelY));
        var world = new Point2d(pairs.Average(p => p.WorldX),pairs.Average(p => p.WorldY));
        var fit = settings.Model == CalibrationModel.Perspective
            ? FitPerspective(pairs,image,world)
            : FitLinear(settings,image,world);
        double squaredError = 0;
        foreach (var p in pairs)
        {
            var predicted = fit.Reproject(p.WorldX,p.WorldY);
            fit.Map(p.PixelX,p.PixelY);
            squaredError += Math.Pow(predicted.X-p.PixelX,2) + Math.Pow(predicted.Y-p.PixelY,2);
        }
        fit.RmsErrorPixels = Math.Sqrt(squaredError/pairs.Length);
        if (!double.IsFinite(fit.RmsErrorPixels)) throw new InvalidDataException("Calibration residual exceeds the numeric range.");
        return fit;
    }

    private static PlanarCalibration FitLinear(CalibrationSettings settings,Point2d image,Point2d world)
    {
        var pairs = settings.Points;
        double xx = 0, xy = 0, yy = 0, xu = 0, yu = 0, xv = 0, yv = 0;
        foreach (var p in pairs)
        {
            double x = p.WorldX-world.X, y = p.WorldY-world.Y;
            double u = p.PixelX-image.X, v = p.PixelY-image.Y;
            xx += x*x; xy += x*y; yy += y*y;
            xu += x*u; yu += y*u; xv += x*v; yv += y*v;
        }

        double a,b,c,d;
        if (settings.Model == CalibrationModel.Affine)
        {
            double determinant = xx*yy - xy*xy;
            if (determinant <= 1e-12 * (xx+yy)*(xx+yy))
                throw new InvalidDataException("Affine calibration requires non-collinear world points.");
            a = (yy*xu - xy*yu)/determinant;
            b = (xx*yu - xy*xu)/determinant;
            c = (yy*xv - xy*yv)/determinant;
            d = (xx*yv - xy*xv)/determinant;
        }
        else
        {
            if (xx+yy == 0) throw new InvalidDataException("Enter distinct world points.");
            a = d = (xu+yv)/(xx+yy);
            c = (xv-yu)/(xx+yy);
            b = -c;
        }
        double det = a*d-b*c;
        if (!double.IsFinite(det) || Math.Abs(det) <= 1e-12*(a*a+b*b+c*c+d*d))
            throw new InvalidDataException("The point pairs do not define a usable world coordinate system.");
        return new(new(d/det,-b/det,0,-c/det,a/det,0),new(a,b,0,c,d,0),image,world);
    }

    private static PlanarCalibration FitPerspective(CalibrationPair[] pairs,Point2d image,Point2d world)
    {
        // Normalize each point cloud before calling OpenCV, which internally converts the point arrays to float.
        var pixels = pairs.Select(p => new Point2d(p.PixelX-image.X,p.PixelY-image.Y)).ToArray();
        var metric = pairs.Select(p => new Point2d(p.WorldX-world.X,p.WorldY-world.Y)).ToArray();
        static double Normalize(Point2d[] points)
        {
            double scale = Math.Sqrt(points.Average(p => p.X*p.X+p.Y*p.Y));
            if (!double.IsFinite(scale) || scale == 0) throw new InvalidDataException("Choose distinct calibration points.");
            for (int i=0; i<points.Length; i++) points[i] = new(points[i].X/scale,points[i].Y/scale);
            return scale;
        }
        double imageScale = Normalize(pixels);
        double worldScale = Normalize(metric);

        // A homography has eight independent parameters. Repeated or collinear correspondences can leave them undetermined.
        using var design = new Mat(2*pairs.Length,9,MatType.CV_64FC1,Scalar.All(0));
        for (int i=0; i<pairs.Length; i++)
        {
            var (x,y) = (metric[i].X,metric[i].Y);
            var (u,v) = (pixels[i].X,pixels[i].Y);
            double[] rowX = [x,y,1,0,0,0,-u*x,-u*y,-u];
            double[] rowY = [0,0,0,x,y,1,-v*x,-v*y,-v];
            for (int j=0; j<9; j++)
            {
                design.Set(2*i,j,rowX[j]);
                design.Set(2*i+1,j,rowY[j]);
            }
        }
        using var singular = new Mat();
        using var left = new Mat();
        using var right = new Mat();
        Cv2.SVDecomp(design,singular,left,right,SVD.Flags.NoUV);
        if (singular.At<double>(7) <= 1e-10*singular.At<double>(0))
            throw new InvalidDataException("Perspective calibration requires four independent point pairs spanning the plane.");
        using var forward = Cv2.FindHomography(metric,pixels);
        using var inverse = new Mat();
        if (forward.Empty() || !(Cv2.Invert(forward,inverse,DecompTypes.SVD) > 1e-12))
            throw new InvalidDataException("The point pairs do not define an invertible perspective mapping.");
        return new(Transform.FromNormalized(inverse,imageScale,worldScale),
            Transform.FromNormalized(forward,worldScale,imageScale),image,world);
    }

    public override string ToString() => $"Planar calibration (RMS {RmsErrorPixels:G5} px)";

    internal static void Register(ToolRegistry registry)
    {
        var calibration = new PortDescriptor("calibration",PortType.Calibration);
        registry.Register(new("dbi.calibration.planar","1",[],[calibration,new("rmsPixels",PortType.Number,Unit:"px")]),
            () => new FitTool());
        registry.Register(new("dbi.distance.calibrated","1",
            [calibration,new("edge0",PortType.Point,Unit:"px"),new("edge1",PortType.Point,Unit:"px")],
            [new("start",PortType.Point,Unit:"mm"),new("end",PortType.Point,Unit:"mm"),
             new("distance",PortType.Distance,Unit:"mm")]),() => new Measure());
    }

    private sealed class FitTool : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var fit = Fit(CaliperInspection.Settings<CalibrationSettings>(node));
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> {
                ["calibration"] = fit, ["rmsPixels"] = fit.RmsErrorPixels
            });
        }
    }

    private sealed class Measure : IGraphTool
    {
        public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var fit = (PlanarCalibration)inputs["calibration"]!;
            var p = CaliperInspection.PointValue(inputs["edge0"]);
            var q = CaliperInspection.PointValue(inputs["edge1"]);
            var start = fit.Map(p.X,p.Y);
            var end = fit.Map(q.X,q.Y);
            double width = Math.Sqrt(Math.Pow(start.X-end.X,2) + Math.Pow(start.Y-end.Y,2));
            if (!double.IsFinite(width)) throw new InvalidDataException("Measured distance exceeds the numeric range.");
            return Task.FromResult<IReadOnlyDictionary<string,object?>>(new Dictionary<string,object?> {
                ["start"] = start, ["end"] = end, ["distance"] = new Distance(width,"mm",CoordinateSpace.Calibrated)
            });
        }
    }
}
