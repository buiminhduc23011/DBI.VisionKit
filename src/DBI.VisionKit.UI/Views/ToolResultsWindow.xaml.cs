using System.Windows;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.Core;

namespace DBI.VisionKit.UI.Views;

internal sealed record ToolOutputValue(string Port,string Value);
internal sealed record ToolRunDisplay(NodeRunStatus Outcome,string Status,ToolOutputValue[] Outputs,BlobMeasurement[]? Blobs,HistogramBin[]? Bins,CaliperProfile? Profile, string Elapsed, string VerdictLabel);

public partial class ToolResultsWindow : Window
{
    internal ToolResultsWindow(string step)
    {
        InitializeComponent();
        Title = $"{step} | Tool results";
    }

    internal void Display(ToolRunDisplay? record)
    {
        RunStatus.Text = record?.Status ?? "No current run result.";
        Outputs.ItemsSource = record?.Outputs;
        Blobs.ItemsSource = record?.Blobs;
        Bins.ItemsSource = record?.Bins;
        BlobTab.Visibility = record?.Blobs == null ? Visibility.Collapsed : Visibility.Visible;
        HistogramTab.Visibility = record?.Bins == null ? Visibility.Collapsed : Visibility.Visible;
        CaliperProfileTab.Visibility = record?.Profile == null ? Visibility.Collapsed : Visibility.Visible;
        if (record?.Profile is {} profile)
            CaliperProfileGraph.Draw(profile,CaliperProfileCurve,CaliperResponseCurve,CaliperFirstMarker,CaliperSecondMarker,CaliperCandidates,CaliperProfileSummary,CaliperPeakTable,CaliperPatternTable);
        else
        {
            CaliperProfileCurve.Points.Clear(); CaliperResponseCurve.Points.Clear();
            CaliperCandidates.Data = null; CaliperPeakTable.ItemsSource = null; CaliperPatternTable.ItemsSource = null;
            CaliperProfileSummary.Text = "";
        }
    }
}
