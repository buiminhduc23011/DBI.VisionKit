using OpenCvSharp;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DBI.VisionKit.Core;

public enum CoordinateSpace { Frame, Part, Calibrated }
public enum RegionRole { Include, Exclude }
public enum RegionKind { Rectangle, RotatedRectangle, Circle, Ellipse, Polygon }
public readonly record struct Pose2D(double X, double Y, double AngleDegrees)
{
    // Zero is the backing value for unit scale so default(Pose2D) remains the identity transform.
    private readonly double scale;
    public double Scale
    {
        get => scale == 0 ? 1 : scale;
        init => scale = double.IsFinite(value) && value > 0
            ? (value == 1 ? 0 : value) : throw new ArgumentOutOfRangeException(nameof(Scale));
    }

    public Point2d ToFrame(Point2d p)
    {
        var a = AngleDegrees * Math.PI / 180;
        return new((p.X * Math.Cos(a) - p.Y * Math.Sin(a))*Scale + X, (p.X * Math.Sin(a) + p.Y * Math.Cos(a))*Scale + Y);
    }
    public Point2d ToPart(Point2d p)
    {
        var a = AngleDegrees * Math.PI / 180;
        var x = (p.X - X)/Scale; var y = (p.Y - Y)/Scale;
        return new(x * Math.Cos(a) + y * Math.Sin(a), -x * Math.Sin(a) + y * Math.Cos(a));
    }
}

public record Region(string Id, RegionKind Kind, double X, double Y, double Width, double Height, double AngleDegrees, [property: JsonConverter(typeof(RegionVerticesConverter))] Point2d[] Vertices, RegionRole Role = RegionRole.Include, CoordinateSpace Space = CoordinateSpace.Frame)
{
    public static Region Rectangle(string id, double x, double y, double w, double h, RegionRole role = RegionRole.Include) => new(id, RegionKind.Rectangle, x, y, w, h, 0, Array.Empty<Point2d>(), role);
    public static Region RotatedRectangle(string id, double x, double y, double w, double h, double angle, RegionRole role = RegionRole.Include) => new(id, RegionKind.RotatedRectangle, x, y, w, h, angle, Array.Empty<Point2d>(), role);
    public static Region Circle(string id, double x, double y, double radius, RegionRole role = RegionRole.Include) => new(id, RegionKind.Circle, x, y, radius, radius, 0, Array.Empty<Point2d>(), role);
    public static Region Ellipse(string id, double x, double y, double a, double b, double angle, RegionRole role = RegionRole.Include) => new(id, RegionKind.Ellipse, x, y, a, b, angle, Array.Empty<Point2d>(), role);
    public static Region Polygon(string id, Point2d[] vertices, RegionRole role = RegionRole.Include)
    {
        var region = new Region(id, RegionKind.Polygon, 0, 0, 0, 0, 0, vertices.ToArray(), role);
        region.Validate(); return region;
    }
    public void Validate()
    {
        if (Space is not (CoordinateSpace.Frame or CoordinateSpace.Part)) throw new ArgumentException("Region must use frame or part coordinates");
        if (string.IsNullOrWhiteSpace(Id) || !double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) || !double.IsFinite(Height) || !double.IsFinite(AngleDegrees)) throw new ArgumentException("Invalid region");
        if (Kind != RegionKind.Polygon) { if (Width <= 0 || Height <= 0) throw new ArgumentException("Invalid region dimensions"); return; }
        if (Vertices is null || Vertices.Length < 3 || Vertices.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) throw new ArgumentException("Invalid polygon");
        double area = 0;
        for (var i = 0; i < Vertices.Length; i++)
        {
            var a = Vertices[i]; var b = Vertices[(i + 1) % Vertices.Length];
            if (a == b) throw new ArgumentException("Degenerate polygon");
            area += Cross(Vertices[0], a, b);
            for (var j = i + 1; j < Vertices.Length; j++)
            {
                if (j == i + 1 || (i == 0 && j == Vertices.Length - 1)) continue;
                var c = Vertices[j]; var d = Vertices[(j + 1) % Vertices.Length];
                if (Intersects(a,b,c,d)) throw new ArgumentException("Self-intersecting polygon");
            }
        }
        if (area == 0) throw new ArgumentException("Degenerate polygon");
    }
    private static double Cross(Point2d a, Point2d b, Point2d c) => (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
    private static bool Intersects(Point2d a, Point2d b, Point2d c, Point2d d)
    {
        static bool On(Point2d a, Point2d b, Point2d p) => p.X >= Math.Min(a.X,b.X) && p.X <= Math.Max(a.X,b.X) && p.Y >= Math.Min(a.Y,b.Y) && p.Y <= Math.Max(a.Y,b.Y);
        var x=Cross(a,b,c); var y=Cross(a,b,d); var z=Cross(c,d,a); var w=Cross(c,d,b);
        return (x==0 && On(a,b,c)) || (y==0 && On(a,b,d)) || (z==0 && On(c,d,a)) || (w==0 && On(c,d,b)) || ((x>0)!=(y>0) && (z>0)!=(w>0));
    }
    public bool Contains(Point2d p)
    {
        if (Kind == RegionKind.Rectangle) return p.X >= X && p.X < X+Width && p.Y >= Y && p.Y < Y+Height;
        if (Kind == RegionKind.Polygon)
        {
            bool inside=false;
            for (int i=0,j=Vertices.Length-1;i<Vertices.Length;j=i++)
            {
                var a=Vertices[j]; var b=Vertices[i];
                if (Cross(a,b,p)==0 && p.X>=Math.Min(a.X,b.X) && p.X<=Math.Max(a.X,b.X) && p.Y>=Math.Min(a.Y,b.Y) && p.Y<=Math.Max(a.Y,b.Y)) return true;
                if ((a.Y>p.Y)!=(b.Y>p.Y) && p.X < (b.X-a.X)*(p.Y-a.Y)/(b.Y-a.Y)+a.X) inside=!inside;
            }
            return inside;
        }
        var local = new Pose2D(X,Y,AngleDegrees).ToPart(p);
        return Kind == RegionKind.RotatedRectangle ? Math.Abs(local.X) <= Width/2 && Math.Abs(local.Y) <= Height/2 : local.X*local.X/(Width*Width)+local.Y*local.Y/(Height*Height)<=1;
    }
}

public sealed class RegionSet(bool fullFrame, IEnumerable<Region> regions)
{
    private readonly Region[] _regions = regions.Select(r => r with { Vertices = r.Vertices.ToArray() }).ToArray();
    public Mat CreateMask(int width, int height, Pose2D? pose = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        foreach (var r in _regions) { r.Validate(); if (r.Space == CoordinateSpace.Part && pose is null) throw new InvalidOperationException("Part pose required"); }
        if (_regions.All(r => r.Kind == RegionKind.Rectangle && r.Space == CoordinateSpace.Frame))
        {
            var mask = new Mat(height, width, MatType.CV_8UC1, fullFrame ? Scalar.White : Scalar.Black);
            try
            {
                foreach (var role in new[] { RegionRole.Include, RegionRole.Exclude })
                foreach (var region in _regions)
                {
                    if (region.Role != role) continue;
                    int left = (int)Math.Clamp(Math.Ceiling(region.X), 0, width);
                    int top = (int)Math.Clamp(Math.Ceiling(region.Y), 0, height);
                    int right = (int)Math.Clamp(Math.Ceiling(region.X + region.Width), 0, width);
                    int bottom = (int)Math.Clamp(Math.Ceiling(region.Y + region.Height), 0, height);
                    if (right > left && bottom > top)
                        Cv2.Rectangle(mask, new Rect(left, top, right-left, bottom-top), role == RegionRole.Include ? Scalar.White : Scalar.Black, -1);
                }
                if (Cv2.CountNonZero(mask) == 0) throw new InvalidOperationException("EmptyRegion");
                return mask;
            }
            catch { mask.Dispose(); throw; }
        }
        var bytes = new byte[checked(width * height)];
        bool any=false;
        for(int y=0;y<height;y++) for(int x=0;x<width;x++)
        {
            var point=new Point2d(x,y);
            var partPoint = pose.HasValue ? pose.Value.ToPart(point) : point;
            bool include = fullFrame, exclude = false;
            foreach (var region in _regions)
            {
                if ((region.Role == RegionRole.Include && include) || (region.Role == RegionRole.Exclude && exclude)) continue;
                if (!region.Contains(region.Space == CoordinateSpace.Part ? partPoint : point)) continue;
                if (region.Role == RegionRole.Include) include = true;
                else exclude = true;
            }
            var enabled=include && !exclude;
            if (enabled) { bytes[y*width+x] = 255; any=true; }
        }
        if (!any) throw new InvalidOperationException("EmptyRegion");
        var result = new Mat(height,width,MatType.CV_8UC1);
        System.Runtime.InteropServices.Marshal.Copy(bytes,0,result.Data,bytes.Length);
        return result;
    }
}

public sealed class RegionVerticesConverter : JsonConverter<Point2d[]>
{
    public override Point2d[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var pairs = JsonSerializer.Deserialize<double[][]>(ref reader, options) ?? throw new JsonException();
        if (pairs.Any(p => p.Length != 2)) throw new JsonException("Each point requires two coordinates");
        return pairs.Select(p => new Point2d(p[0], p[1])).ToArray();
    }
    public override void Write(Utf8JsonWriter writer, Point2d[] value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value.Select(p => new[] { p.X, p.Y }).ToArray(), options);
}
