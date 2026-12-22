using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using CvRect = OpenCvSharp.Rect;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    internal enum RoiHandle { None, Move, Left, Top, Right, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

    private sealed record RoiDragState(RoiHandle Handle, WpfRect StartBox, WpfPoint StartPoint);

    private RoiDragState? roiDrag;
    private WpfRect? roiDraft;
    private WpfRect? editableRoi;
    private bool roiChromeWasVisible;

    internal WpfRect? EditableRoi => editableRoi;

    private void UpdateRoiEditor(RecipeNode? node, ImageRecord? record)
    {
        if (roiDrag != null) return;
        if (node == null || record != SelectedStep || drawingRegion || operatorView ||
            !TryReadEditableRoi(node, out var box))
        {
            editableRoi = null;
            HideRoiOverlay();
            return;
        }
        editableRoi = box;
        DrawRoiOverlay(box);
        if (!drawingRegion && !Keyboard.IsKeyDown(Key.Space)) Surface.Cursor = null;
    }

    private bool TryReadEditableRoi(RecipeNode node, out WpfRect box)
    {
        box = default;
        if (Preview.Source == null || Surface.Width < 1 || Surface.Height < 1) return false;
        if (node.TypeId == "dbi.image.colorrange" && referenceBox is {} current &&
            current.Node == node.Id && ReferenceEquals(current.Source, Preview.Source))
            return TryMakeRoiBox(current.Box.X, current.Box.Y, current.Box.Width, current.Box.Height, out box);
        // Direct editing is safe for a scan in image pixels. Other poses use
        // the existing fixture-aware drawing tool instead of axis-aligned handles.
        if (node.TypeId is "dbi.caliper.center" or "dbi.caliper.edge")
        {
            var link = recipe.Links.FirstOrDefault(l => l.ToNode == node.Id && l.ToPort == "pose");
            if (link?.FromPort != "value" || recipe.Nodes.FirstOrDefault(n => n.Id == link.FromNode &&
                n.TypeId == "dbi.input.pose") is not {} origin) return false;
            try
            {
                if (PoseInputForTeaching(origin) != default) return false;
                var scan = JsonSerializer.Deserialize<ScanSettings>(Settings.Text);
                return scan?.Roi is {} roi && TryMakeRoiBox(roi.X,roi.Y,roi.Width,roi.Height,out box);
            }
            catch (Exception e) when (e is JsonException or System.IO.InvalidDataException or ArgumentException) { return false; }
        }
        if (node.TypeId is not ("dbi.blob" or "dbi.histogram" or "dbi.ocr" or "dbi.barcode" or "dbi.appearance" or "dbi.locate"))
            return false;
        JsonObject data;
        try { data = ReadObject(Settings.Text); }
        catch (JsonException) { return false; }

        if (node.TypeId == "dbi.locate")
        {
            if (!Flag(data,"UseSearchRegion")) return false;
            return TryNumber(data,"SearchX",out var sx) && TryNumber(data,"SearchY",out var sy) &&
                TryNumber(data,"SearchWidth",out var sw) && TryNumber(data,"SearchHeight",out var sh) &&
                TryMakeRoiBox(sx,sy,sw,sh,out box);
        }

        if (!Flag(data,"UseRoi")) return false;
        if (node.TypeId is "dbi.ocr" or "dbi.barcode" or "dbi.appearance" && Flag(data,"RegionInFixture")) return false;
        if (node.TypeId == "dbi.histogram" && data["PolygonRegion"] is JsonObject polygon &&
            polygon["Vertices"] is JsonArray { Count: >= 3 }) return false;

        JsonObject region = (data["RoiRegions"] as JsonArray)?.FirstOrDefault() as JsonObject ?? data;
        string prefix = ReferenceEquals(region,data) ? "Roi" : "";
        return TryNumber(region,prefix + "X",out var x) && TryNumber(region,prefix + "Y",out var y) &&
            TryNumber(region,prefix + "Width",out var width) && TryNumber(region,prefix + "Height",out var height) &&
            TryMakeRoiBox(x,y,width,height,out box);
    }

    private bool TryMakeRoiBox(double x, double y, double width, double height, out WpfRect box)
    {
        box = default;
        if (!(width > 0 && height > 0 && x >= 0 && y >= 0 &&
              x + width <= Surface.Width + 1e-6 && y + height <= Surface.Height + 1e-6)) return false;
        box = new WpfRect(x,y,width,height);
        return true;
    }

    private static bool Flag(JsonObject data, string key) =>
        bool.TryParse(data[key]?.ToString(),out bool value) && value;

    private static bool TryNumber(JsonObject data, string key, out double value)
    {
        value = 0;
        if (data[key] is JsonValue json && json.TryGetValue<double>(out double direct))
        {
            value = direct;
            return double.IsFinite(value);
        }
        return double.TryParse(data[key]?.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out value) &&
            double.IsFinite(value);
    }

    private void DrawRoiOverlay(WpfRect box)
    {
        double scale = Math.Max(ImageViewer.Scale,1e-4);
        var frame = new StreamGeometry();
        using (var context = frame.Open())
        {
            context.BeginFigure(new WpfPoint(box.Left,box.Top),true,true);
            context.LineTo(new WpfPoint(box.Right,box.Top),true,false);
            context.LineTo(new WpfPoint(box.Right,box.Bottom),true,false);
            context.LineTo(new WpfPoint(box.Left,box.Bottom),true,false);
        }
        frame.Freeze();

        double half = 4 / scale;
        var handles = new GeometryGroup { FillRule = FillRule.Nonzero };
        double cx = (box.Left + box.Right) / 2, cy = (box.Top + box.Bottom) / 2;
        foreach (var (x,y) in new[] {
            (box.Left,box.Top),(cx,box.Top),(box.Right,box.Top),
            (box.Left,cy),(box.Right,cy),
            (box.Left,box.Bottom),(cx,box.Bottom),(box.Right,box.Bottom) })
            handles.Children.Add(new RectangleGeometry(new WpfRect(x - half,y - half,half * 2,half * 2)));
        handles.Freeze();

        RoiEditFrame.Data = frame;
        RoiEditFrame.Stroke = Steps.SelectedItem is RecipeNode { TypeId: "dbi.locate" } ? Brushes.Orange : Brushes.DeepSkyBlue;
        RoiEditFrame.StrokeThickness = 1.5 / scale;
        RoiEditHandles.Data = handles;
        RoiEditHandles.StrokeThickness = 1 / scale;
        ResizeHint.Data = new EllipseGeometry(new WpfPoint(box.Right,cy), 12 / scale, 12 / scale);
        ResizeHint.StrokeThickness = 3 / scale;
        RoiEditFrame.Visibility = Visibility.Visible;
        RoiEditHandles.Visibility = EditorDock.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HideRoiOverlay()
    {
        RoiEditFrame.Visibility = RoiEditHandles.Visibility = Visibility.Collapsed;
        ResizeHint.Visibility = Visibility.Collapsed;
        RoiEditFrame.Data = RoiEditHandles.Data = null;
    }

    private RoiHandle HitTestRoi(WpfPoint point)
    {
        if (editableRoi is not WpfRect box || !RoiEditFrame.IsVisible) return RoiHandle.None;
        double scale = Math.Max(ImageViewer.Scale,1e-4);
        double tolerance = Math.Min(7 / scale,Math.Max(2 / scale,Math.Min(box.Width,box.Height) * 0.3));
        double left = box.Left, top = box.Top, right = box.Right, bottom = box.Bottom;

        var inner = new WpfRect(left + tolerance,top + tolerance,
            Math.Max(0,box.Width - tolerance * 2),Math.Max(0,box.Height - tolerance * 2));
        if (inner.Width > 0 && inner.Height > 0 && inner.Contains(point)) return RoiHandle.Move;

        bool nearLeft = Math.Abs(point.X - left) <= tolerance, nearRight = Math.Abs(point.X - right) <= tolerance;
        bool nearTop = Math.Abs(point.Y - top) <= tolerance, nearBottom = Math.Abs(point.Y - bottom) <= tolerance;
        bool inX = point.X >= left - tolerance && point.X <= right + tolerance;
        bool inY = point.Y >= top - tolerance && point.Y <= bottom + tolerance;

        if (nearLeft && nearTop) return RoiHandle.TopLeft;
        if (nearRight && nearTop) return RoiHandle.TopRight;
        if (nearLeft && nearBottom) return RoiHandle.BottomLeft;
        if (nearRight && nearBottom) return RoiHandle.BottomRight;
        if (nearLeft && inY) return RoiHandle.Left;
        if (nearRight && inY) return RoiHandle.Right;
        if (nearTop && inX) return RoiHandle.Top;
        if (nearBottom && inX) return RoiHandle.Bottom;
        if (point.X >= left && point.X <= right && point.Y >= top && point.Y <= bottom) return RoiHandle.Move;
        return RoiHandle.None;
    }

    internal RoiHandle HitTestEditableRoi(WpfPoint point) => HitTestRoi(point);

    private void UpdateRoiHoverCursor(WpfPoint point)
    {
        if (drawingRegion || polygonDraft != null || pickCalibrationPoint != null) return;
        if (Keyboard.IsKeyDown(Key.Space))
        {
            if (Surface.Cursor != Cursors.Hand) Surface.Cursor = Cursors.Hand;
            return;
        }
        Surface.Cursor = HitTestRoi(point) switch
        {
            RoiHandle.Move => Cursors.SizeAll,
            RoiHandle.Left or RoiHandle.Right => Cursors.SizeWE,
            RoiHandle.Top or RoiHandle.Bottom => Cursors.SizeNS,
            RoiHandle.TopLeft or RoiHandle.BottomRight => Cursors.SizeNWSE,
            RoiHandle.TopRight or RoiHandle.BottomLeft => Cursors.SizeNESW,
            _ => CanDrawDirectly ? Cursors.Cross : null
        };
    }

    internal bool BeginRoiDrag(WpfPoint point)
    {
        if (drawingRegion || pickCalibrationPoint != null || polygonDraft != null || editableRoi is not WpfRect box)
            return false;
        var handle = HitTestRoi(point);
        if (handle == RoiHandle.None) return false;
        CancelElectricRun();
        roiDrag = new RoiDragState(handle,box,point);
        roiDraft = box;
        Surface.Focus();
        if (!Surface.CaptureMouse())
        {
            roiDrag = null;
            roiDraft = null;
            return false;
        }
        if (Steps.SelectedItem is RecipeNode { TypeId: "dbi.locate" })
            SearchRegionOutline.Visibility = Visibility.Collapsed;
        Outline.Visibility = RunGraphics.Visibility = Visibility.Collapsed;
        Status.Text = handle == RoiHandle.Move
            ? "Move ROI: drag to position, release to apply. Arrow keys nudge 1 px (Shift 10 px). Esc cancels."
            : "Resize ROI: drag the handle, release to apply. Esc cancels.";
        RefreshBoxGuide();
        UpdateInspectionReport();
        return true;
    }

    internal void UpdateRoiDrag(WpfPoint point)
    {
        if (roiDrag is not { } drag) return;
        var box = ResizeRoi(drag,point);
        roiDraft = box;
        DrawRoiOverlay(box);
        BoxHint.Text = $"{Math.Round(box.Width):0} × {Math.Round(box.Height):0} px    ·    Release to apply";
        Status.Text = $"ROI  X {Math.Round(box.X):0}  Y {Math.Round(box.Y):0}  W {Math.Round(box.Width):0}  H {Math.Round(box.Height):0} px   (release to apply, Esc cancels)";
    }

    internal void FinishRoiDrag(WpfPoint point)
    {
        if (roiDrag is not { } drag) return;
        var box = ResizeRoi(drag,point);
        roiDraft = box;
        bool changed = box != drag.StartBox;
        roiDrag = null;
        roiDraft = null;
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        CancelRegion();
        if (changed)
        {
            var rect = new CvRect((int)Math.Round(box.X),(int)Math.Round(box.Y),
                (int)Math.Round(box.Width),(int)Math.Round(box.Height));
            Try(() => ApplyRoiBox(rect));
        }
        else Status.Text = "ROI unchanged.";
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
    }

    private WpfRect ResizeRoi(RoiDragState drag, WpfPoint point)
    {
        var start = drag.StartBox;
        double dx = point.X - drag.StartPoint.X;
        double dy = point.Y - drag.StartPoint.Y;
        if (drag.Handle == RoiHandle.Move)
        {
            double x = Math.Clamp(Math.Round(start.X + dx),0,Math.Max(0,Surface.Width - start.Width));
            double y = Math.Clamp(Math.Round(start.Y + dy),0,Math.Max(0,Surface.Height - start.Height));
            return new WpfRect(x,y,start.Width,start.Height);
        }

        double left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        bool movesLeft = drag.Handle is RoiHandle.Left or RoiHandle.TopLeft or RoiHandle.BottomLeft;
        bool movesRight = drag.Handle is RoiHandle.Right or RoiHandle.TopRight or RoiHandle.BottomRight;
        bool movesTop = drag.Handle is RoiHandle.Top or RoiHandle.TopLeft or RoiHandle.TopRight;
        bool movesBottom = drag.Handle is RoiHandle.Bottom or RoiHandle.BottomLeft or RoiHandle.BottomRight;
        if (movesLeft) left = Math.Clamp(Math.Round(left + dx),0,right - 1);
        if (movesRight) right = Math.Clamp(Math.Round(right + dx),left + 1,Surface.Width);
        if (movesTop) top = Math.Clamp(Math.Round(top + dy),0,bottom - 1);
        if (movesBottom) bottom = Math.Clamp(Math.Round(bottom + dy),top + 1,Surface.Height);
        return new WpfRect(left,top,right - left,bottom - top);
    }

    internal bool TryNudgeEditableRoi(int dx, int dy)
    {
        if (drawingRegion || roiDrag != null || polygonDraft != null || editableRoi is not WpfRect box) return false;
        double x = Math.Clamp(box.X + dx,0,Math.Max(0,Surface.Width - box.Width));
        double y = Math.Clamp(box.Y + dy,0,Math.Max(0,Surface.Height - box.Height));
        var moved = new WpfRect(Math.Round(x),Math.Round(y),box.Width,box.Height);
        if (moved == box) return false;
        var rect = new CvRect((int)Math.Round(moved.X),(int)Math.Round(moved.Y),
            (int)Math.Round(moved.Width),(int)Math.Round(moved.Height));
        ApplyRoiBox(rect);
        return true;
    }

    private void ApplyRoiBox(CvRect rect)
    {
        if (Steps.SelectedItem is not RecipeNode node) return;
        resizeExample = null;
        if (node.TypeId == "dbi.locate") TeachSearchRegion(rect);
        else TeachRegion(rect);
    }
}
