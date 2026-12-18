using System.Text.Json;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.Runtime;

/// <summary>Per-cell intensity envelope learned from aligned, known-good parts.</summary>
public sealed record AppearanceModel(byte[] Low,byte[] High,int X,int Y,int Width,int Height,bool Fixture)
{
    public const int Side = 64;
    public static AppearanceModel Learn(IReadOnlyList<byte[]> samples,Rect roi,bool fixture)
    {
        if (samples.Count < 2 || samples.Any(s => s.Length != Side*Side))
            throw new InvalidDataException("Teach at least two aligned OK images.");
        var low = samples[0].ToArray();
        var high = samples[0].ToArray();
        foreach (var sample in samples.Skip(1))
            for (int i = 0; i < low.Length; i++)
            {
                low[i] = Math.Min(low[i],sample[i]);
                high[i] = Math.Max(high[i],sample[i]);
            }
        return new(low,high,roi.X,roi.Y,roi.Width,roi.Height,fixture);
    }
}

public sealed class AppearanceSettings : VisionParameters
{
    public bool RegionInFixture { get; set; }
    public AppearanceModel? Model { get; set; }
    public int NoiseMargin { get; set; } = 15;
    public int DefectCells { get; set; } = 8;
}

public sealed class AppearanceTool : IGraphTool
{
    public static void Register(ToolRegistry registry) => registry.Register(new("dbi.appearance","1",
        [new("frame",PortType.Frame)],[new("verdict",PortType.Verdict),new("changedCells",PortType.Number,false),
        new("aligned",PortType.BlobImage),new("heatmap",PortType.BlobImage,false)]),() => new AppearanceTool());

    public Task<IReadOnlyDictionary<string,object?>> ExecuteAsync(RecipeNode node,IReadOnlyDictionary<string,object?> inputs,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var settings = node.Parameters?.Deserialize<AppearanceSettings>() ?? new();
        if (settings.NoiseMargin is < 0 or > 254 || settings.DefectCells is < 1 or > 4096)
            throw new InvalidDataException("Use a noise margin from 0 to 254 and 1 to 4096 changed cells.");
        var frame = (Frame)inputs["frame"]!;
        var roi = settings.UseRoi ? settings.GetRoiRect() : new Rect(0,0,frame.Width,frame.Height);
        if (roi.Width < 2 || roi.Height < 2 || settings.RegionInFixture && !settings.UseRoi)
            throw new InvalidRegionException("Draw an appearance region at least two pixels wide and high.");
        var pose = settings.RegionInFixture ? frame.FixtureToFrame : default;
        var origin = pose.ToFrame(new(roi.X,roi.Y));
        var end = pose.ToFrame(new((double)roi.X + roi.Width - 1,(double)roi.Y + roi.Height - 1));
        var corners = new[] { origin,end,pose.ToFrame(new(roi.X,(double)roi.Y+roi.Height-1)),pose.ToFrame(new((double)roi.X+roi.Width-1,roi.Y)) };
        if (corners.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || p.X < 0 || p.Y < 0 || p.X > frame.Width-1 || p.Y > frame.Height-1))
            throw new InvalidRegionException("Aligned region extends beyond the image.");
        const int side = AppearanceModel.Side;
        double a = pose.AngleDegrees*Math.PI/180;
        double x = (roi.Width-1)*pose.Scale/(side-1), y = (roi.Height-1)*pose.Scale/(side-1);
        using var matrix = Mat.FromArray(new double[,] { { x*Math.Cos(a),-y*Math.Sin(a),origin.X },{ x*Math.Sin(a),y*Math.Cos(a),origin.Y } });
        using var gray = frame.Pixels8.Channels() == 1 ? frame.Pixels8.Clone() : frame.Pixels8.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var patch = new Mat();
        Cv2.WarpAffine(gray,patch,matrix,new Size(side,side),InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap);
        patch.GetArray(out byte[] pixels);
        var bounds = new Rect(0,0,side,side);
        var outputs = new Dictionary<string,object?> { ["aligned"] = new BlobImage(bounds,pixels),["verdict"] = Verdict.Undetermined };
        if (settings.Model is {} model)
        {
            if (model.Low?.Length != pixels.Length || model.High?.Length != pixels.Length ||
                model.Fixture != settings.RegionInFixture || roi != new Rect(model.X,model.Y,model.Width,model.Height))
                throw new InvalidDataException("The region or model changed. Teach the OK images again.");
            var map = new byte[pixels.Length];
            int changes = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (model.Low[i] > model.High[i]) throw new InvalidDataException("Invalid appearance model.");
                int delta = Math.Max(model.Low[i] - pixels[i],pixels[i] - model.High[i]) - settings.NoiseMargin;
                if (delta <= 0) continue;
                changes++;
                map[i] = (byte)Math.Min(255,delta*4);
            }
            outputs["heatmap"] = new BlobImage(bounds,map);
            outputs["changedCells"] = changes;
            outputs["verdict"] = changes >= settings.DefectCells ? Verdict.NG : Verdict.OK;
        }
        return Task.FromResult<IReadOnlyDictionary<string,object?>>(outputs);
    }
}
