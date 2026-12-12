using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    internal Pose2D? RotatedRegionTeachingPose()
    {
        if (Steps.SelectedItem is not RecipeNode node) return null;
        if (node.TypeId is "dbi.ocr" or "dbi.barcode")
        {
            try
            {
                if (ReadObject(Settings.Text)["RegionInFixture"]?.GetValue<bool>() != true) return null;
                var readerPose = ReaderFixturePose(node);
                return readerPose.HasValue && Math.Abs(readerPose.Value.AngleDegrees % 360) > 1e-9 ? readerPose : null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }
        if (node.TypeId is not ("dbi.caliper.center" or "dbi.caliper.edge")) return null;
        var link = recipe.Links.SingleOrDefault(item => item.ToNode == node.Id && item.ToPort == "pose");
        var source = recipe.Nodes.FirstOrDefault(item => item.Id == link?.FromNode);
        if (source == null || link == null) return null;
        try
        {
            Pose2D? pose = source.TypeId switch
            {
                "dbi.frame" when link.FromPort == "fixturePose" => sourcePose,
                "dbi.input.pose" when link.FromPort == "value" => PoseInputForTeaching(source),
                "dbi.pose.offset" when link.FromPort == "pose" => PoseInputForTeaching(source),
                "dbi.locate" when link.FromPort == "pose" && poseTeachingValues.TryGetValue((source.Id,link.FromPort),out var found) => found,
                _ => null
            };
            return pose.HasValue && Math.Abs(pose.Value.AngleDegrees % 360) > 1e-9 ? pose : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static Region CaliperDragRegion(Point2d start,Point2d end,Pose2D pose)
    {
        var a = pose.ToPart(start);
        var b = pose.ToPart(end);
        var left = Math.Floor(Math.Round(Math.Min(a.X,b.X),9));
        var top = Math.Floor(Math.Round(Math.Min(a.Y,b.Y),9));
        var right = Math.Ceiling(Math.Round(Math.Max(a.X,b.X),9));
        var bottom = Math.Ceiling(Math.Round(Math.Max(a.Y,b.Y),9));
        return Region.Rectangle("scan",left,top,right-left,bottom-top) with { Space = CoordinateSpace.Part };
    }

    private void ShowFixtureDrag(Point2d start,Point2d end,Pose2D pose)
    {
        var region = CaliperDragRegion(start,end,pose);
        if (region.Width <= 0 || region.Height <= 0) return;
        PoseOverlay.Place(Outline,pose.ToFrame(new(region.X,region.Y)),(int)region.Width,(int)region.Height,pose.AngleDegrees,pose.Scale);
    }

    internal void TeachFixtureDrag(Point2d start,Point2d end,Pose2D pose)
    {
        if (Steps.SelectedItem is not RecipeNode node || node.TypeId is not ("dbi.caliper.center" or "dbi.caliper.edge" or "dbi.ocr" or "dbi.barcode") || Preview.Source == null)
            throw new InvalidDataException("Select a Caliper or reader and an image.");
        var region = CaliperDragRegion(start,end,pose);
        if (region.Width <= 0 || region.Height <= 0) throw new InvalidDataException("Draw a nonempty region.");
        var corners = new[] { pose.ToFrame(new(region.X,region.Y)), pose.ToFrame(new(region.X+region.Width,region.Y)),
            pose.ToFrame(new(region.X,region.Y+region.Height)), pose.ToFrame(new(region.X+region.Width,region.Y+region.Height)) };
        if (corners.Any(point => point.X < 0 || point.Y < 0 || point.X > Surface.Width || point.Y > Surface.Height))
            throw new InvalidDataException("The rotated region must be inside the image.");
        var data = ReadObject(Settings.Text);
        if (node.TypeId is "dbi.caliper.center" or "dbi.caliper.edge") data["Roi"] = JsonSerializer.SerializeToNode(region);
        else
        {
            if (data["RegionInFixture"]?.GetValue<bool>() != true) throw new InvalidDataException("Enable fixture coordinates before drawing this region.");
            data["UseRoi"] = true;
            data["RoiX"] = (int)region.X;
            data["RoiY"] = (int)region.Y;
            data["RoiWidth"] = (int)region.Width;
            data["RoiHeight"] = (int)region.Height;
            if (data["RoiRegions"] is JsonArray regions && regions.FirstOrDefault() is JsonObject first)
            {
                first["X"] = (int)region.X;
                first["Y"] = (int)region.Y;
                first["Width"] = (int)region.Width;
                first["Height"] = (int)region.Height;
            }
        }
        Settings.Text = data.ToJsonString(indented);
        PoseOverlay.Place(Outline,pose.ToFrame(new(region.X,region.Y)),(int)region.Width,(int)region.Height,pose.AngleDegrees,pose.Scale);
        Status.Text = $"{node.Id}: {region.Width} x {region.Height} fixture pixels";
    }
}
