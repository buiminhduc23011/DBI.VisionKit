using System.Windows.Controls;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using DBI.VisionKit.Core;

namespace DBI.VisionKit.UI.Views;

internal static class CaliperProfileGraph
{
    internal static void Draw(CaliperProfile profile,Polyline curve,Polyline responseCurve,Line first,Line second,System.Windows.Shapes.Path candidates,TextBlock summary,ItemsControl peakTable,ItemsControl patternTable)
    {
        peakTable.ItemsSource = profile.Peaks ?? [];
        patternTable.ItemsSource = profile.Patterns ?? [];
        var samples = profile.Intensities;
        int count = Math.Min(samples.Length,2048);
        var points = new PointCollection(count);
        for (int i = 0; i < count; i++)
        {
            int index = count == 1 ? 0 : (int)((long)i * (samples.Length - 1) / (count - 1));
            points.Add(new(samples.Length == 1 ? 0 : 511d * index / (samples.Length - 1),149 - 148 * samples[index] / 255));
        }
        curve.Points = points;
        var filtered = new PointCollection(count);
        if (profile.EdgeResponse is { } response)
            for (int i = 0; i < count; i++)
            {
                int index = count == 1 ? 0 : (int)((long)i * (samples.Length - 1) / (count - 1));
                filtered.Add(new(samples.Length == 1 ? 0 : 511d * index / (samples.Length - 1),
                    149 - 148 * (Math.Clamp(response[index],-255,255) + 255) / 510));
            }
        responseCurve.Points = filtered;
        double Marker(double index) => samples.Length == 1 ? 0 : 511d * index / (samples.Length - 1);
        var candidateGeometry = new StreamGeometry();
        using (var context = candidateGeometry.Open())
            foreach (int index in profile.CandidateEdges ?? [])
            {
                double x = Marker(index);
                context.BeginFigure(new(x,0),false,false);
                context.LineTo(new(x,149),true,false);
            }
        candidateGeometry.Freeze();
        candidates.Data = candidateGeometry;
        first.Visibility = profile.FirstEdge >= 0 ? Visibility.Visible : Visibility.Collapsed;
        second.Visibility = profile.SecondEdge >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (profile.FirstEdge >= 0) first.X1 = first.X2 = Marker(profile.FirstPosition ?? profile.FirstEdge);
        if (profile.SecondEdge >= 0) second.X1 = second.X2 = Marker(profile.SecondPosition ?? profile.SecondEdge);
        int candidateCount = profile.CandidateEdges?.Length ?? 0;
        summary.Text = profile.FirstEdge >= 0 && profile.SecondEdge < 0
            ? $"{samples.Length} samples   {candidateCount} candidates   Selected edge: {profile.FirstPosition ?? profile.FirstEdge:G6}"
            : profile.FirstEdge < 0 || profile.SecondEdge < 0
            ? $"{samples.Length} samples   {candidateCount} candidates   No edge pair selected"
            : $"{samples.Length} samples   {candidateCount} candidates   First edge: {profile.FirstPosition ?? profile.FirstEdge:G6}   Second edge: {profile.SecondPosition ?? profile.SecondEdge:G6}";
    }
}
