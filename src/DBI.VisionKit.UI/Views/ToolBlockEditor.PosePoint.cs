using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.Core;
using OpenCvSharp;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    internal bool CompletePointPick(System.Windows.Point position)
    {
        if (pickCalibrationPoint is not {} pick) return false;
        CancelRegion();
        pick(position);
        return true;
    }

    private (RecipeNode Source,RecipeLink Link) PosePointSource(RecipeNode node)
    {
        var link = recipe.Links.SingleOrDefault(item => item.ToNode == node.Id && item.ToPort == "pose")
            ?? throw new InvalidDataException("Connect a pose before choosing a point.");
        var source = recipe.Nodes.FirstOrDefault(item => item.Id == link.FromNode)
            ?? throw new InvalidDataException("The pose source is unavailable.");
        return (source,link);
    }

    private Pose2D PosePointTeachingPose(RecipeNode node)
    {
        var (source,link) = PosePointSource(node);
        if (source.TypeId == "dbi.input.pose" && link.FromPort == "value" || source.TypeId == "dbi.pose.offset" && link.FromPort == "pose")
            return PoseInputForTeaching(source);
        if (source.TypeId == "dbi.frame" && link.FromPort == "fixturePose") return sourcePose;
        if (poseTeachingValues.TryGetValue((source.Id,link.FromPort),out var pose)) return pose;
        throw new InvalidDataException($"Run {source.Id} before choosing a point.");
    }

    private BitmapSource PosePointTeachingImage(RecipeNode node)
    {
        var (source,_) = PosePointSource(node);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (source.TypeId == "dbi.pose.offset" && visited.Add(source.Id))
        {
            var next = recipe.Links.SingleOrDefault(link => link.ToNode == source.Id && link.ToPort == "pose");
            source = recipe.Nodes.FirstOrDefault(item => item.Id == next?.FromNode)
                ?? throw new InvalidDataException("The pose source is unavailable.");
        }
        if (source.TypeId == "dbi.locate") return TeachingInputImage(source);
        return nativeGray16 ?? sourceGray8 ?? Preview.Source as BitmapSource
            ?? throw new InvalidDataException("Load an image before choosing a point.");
    }

    private void StartPosePointPick(object sender,RoutedEventArgs e)
    {
        if (Steps.SelectedItem is not RecipeNode { TypeId: "dbi.pose.point" } node) return;
        try { _ = PosePointTeachingPose(node); }
        catch (InvalidDataException ex) { Status.Text = ex.Message; return; }
        StartRegion(sender,e);
        if (!drawingRegion) return;
        drawingRegion = false;
        pickCalibrationPoint = position => Try(() => TeachPosePointAt(new(
            Math.Clamp(Math.Floor(position.X),0,Surface.Width - 1),Math.Clamp(Math.Floor(position.Y),0,Surface.Height - 1))));
        Status.Text = "Click the point on the image. Press Escape to cancel.";
    }

    internal void TeachPosePointAt(Point2d imagePoint)
    {
        if (Steps.SelectedItem is not RecipeNode { TypeId: "dbi.pose.point" } node || Preview.Source == null)
            throw new InvalidDataException("Select a point tool and an image.");
        if (!double.IsFinite(imagePoint.X) || !double.IsFinite(imagePoint.Y) || imagePoint.X < 0 || imagePoint.Y < 0 ||
            imagePoint.X >= Surface.Width || imagePoint.Y >= Surface.Height)
            throw new InvalidDataException("Choose a point inside the image.");
        var pose = PosePointTeachingPose(node);
        var image = PosePointTeachingImage(node);
        var local = pose.ToPart(imagePoint);
        if (!double.IsFinite(local.X) || !double.IsFinite(local.Y)) throw new InvalidDataException("Point coordinates exceed the numeric range.");
        var data = ReadObject(Settings.Text);
        data["X"] = Math.Round(local.X,6);
        data["Y"] = Math.Round(local.Y,6);
        Settings.Text = data.ToJsonString(indented);
        Canvas.SetLeft(RecordImageLayer,0);
        Canvas.SetTop(RecordImageLayer,0);
        RecordImageLayer.Width = image.PixelWidth;
        RecordImageLayer.Height = image.PixelHeight;
        RecordImageLayer.Source = image;
        RecordImageLayer.Tag = image;
        RecordBackground.Visibility = Visibility.Visible;
        ImageViewer.SetSampleImage(image,fixture: pose);
        ShowFixtureAxes(pose);
        var selected = pose.ToFrame(new(Math.Round(local.X,6),Math.Round(local.Y,6)));
        Canvas.SetLeft(SelectedPoint,selected.X + 0.5);
        Canvas.SetTop(SelectedPoint,selected.Y + 0.5);
        SelectedPoint.Visibility = Visibility.Visible;
        Status.Text = $"{node.Id}: ({local.X:G6}, {local.Y:G6}) fixture px";
    }
}
