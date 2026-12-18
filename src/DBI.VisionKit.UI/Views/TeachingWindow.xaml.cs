using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenCvSharp.WpfExtensions;
using DBI.VisionKit.Core;

namespace DBI.VisionKit.UI.Views;

internal sealed partial class TeachingRow(string path,string hash,BitmapSource thumbnail) : ObservableObject
{
    public string Name => System.IO.Path.GetFileName(path);
    public string Path => path;
    public BitmapSource Thumbnail => thumbnail;
    [ObservableProperty] private string label = "Ignore";
    [ObservableProperty] private string group = "";
    [ObservableProperty] private string reference = "";
    [ObservableProperty,NotifyPropertyChangedFor(nameof(Split))] private bool validation;
    [ObservableProperty] private string before = "";
    [ObservableProperty] private string after = "";
    public string Split => Validation ? "Check" : "Train";
    internal TeachingFile File => new(path,new(hash,Group,Label,Validation,double.TryParse(Reference,out var width) ? width : null));
}

public partial class TeachingWindow : Window
{
    private readonly InspectionTuner tuner;
    private readonly List<TeachingRow> rows = [];
    private TeachingRow[] active = [];
    private CancellationTokenSource? pending;
    private CancellationTokenSource? previewRequest;
    internal TuneResult? Result { get; private set; }

    internal TeachingWindow(InspectionTuner tuner,IReadOnlyList<string> files,IReadOnlyDictionary<string,string>? corrections = null)
    {
        this.tuner = tuner;
        InitializeComponent();
        Width = Math.Min(Width,SystemParameters.WorkArea.Width);
        Height = Math.Min(Height,SystemParameters.WorkArea.Height);
        Heading.Text = tuner.Appearance ? "Learn normal appearance   /   OK images" : tuner.Caliper ? "Tune Caliper   /   Reference widths" :
            tuner.Pattern ? "Teach OK / NG   /   Pattern presence" : "Teach OK / NG   /   Largest blob";
        if (tuner.Appearance) ShowMask.Content = "Heatmap";
        Hint.Text = (tuner.Appearance ? "Train on at least two aligned OK images. Mark all NG examples as Check. Scores count changed cells out of 4096." :
            tuner.Caliper ? "Enter independent widths in frame pixels. Labels select examples. Tolerances stay fixed." :
            tuner.Pattern ? "OK means the taught pattern is present. A missing match will stop the locator." :
            "Inspect the largest accepted component. Set the ROI and area filters in Tool setup first.") +
            "   Group related parts or lots together. Reserve separate groups for Check.";
        WidthColumn.Visibility = tuner.Caliper ? Visibility.Visible : Visibility.Collapsed;
        Loaded += async (_,_) => await LoadRows(files,corrections);
        Closing += (_,_) => { pending?.Cancel(); previewRequest?.Cancel(); };
    }

    private static BitmapSource ImageOf(string path,bool thumbnail)
    {
        using var image = OpenCvSharp.Cv2.ImRead(path,OpenCvSharp.ImreadModes.AnyColor | OpenCvSharp.ImreadModes.AnyDepth);
        if (image.Empty()) throw new InvalidDataException($"Cannot read {path}");
        using var frame = DBI.VisionKit.Core.Frame.CopyOf(image,path);
        var pixels = frame.Pixels8;
        double factor = thumbnail ? Math.Min(1,96d / Math.Max(frame.Width,frame.Height)) : 1;
        using var resized = pixels.Resize(new OpenCvSharp.Size(Math.Max(1,(int)(frame.Width*factor)),Math.Max(1,(int)(frame.Height*factor))));
        var source = resized.ToBitmapSource();
        source.Freeze();
        return source;
    }

    private async Task LoadRows(IReadOnlyList<string> files,IReadOnlyDictionary<string,string>? corrections)
    {
        using var request = pending = new();
        TuneButton.IsEnabled = false;
        Message.Text = "Loading images and checking content hashes…";
        try
        {
            var saved = tuner.Manifest?.Labels;
            foreach (var path in files)
            {
                request.Token.ThrowIfCancellationRequested();
                var row = await Task.Run(() => new TeachingRow(path,TeachingFile.HashOf(path),ImageOf(path,true)));
                var previous = saved?.FirstOrDefault(t => t.Hash == row.File.Tag.Hash);
                row.Group = previous?.Group ?? (rows.Count+1).ToString();
                row.Label = previous?.Label ?? "Ignore";
                row.Validation = previous?.Validation ?? false;
                row.Reference = previous?.Width?.ToString() ?? "";
                if (corrections?.TryGetValue(row.File.Tag.Hash,out var label) == true)
                {
                    row.Label = label;
                    if (tuner.Appearance && label == "NG") row.Validation = true;
                }
                row.PropertyChanged += (_,e) =>
                {
                    if (e.PropertyName is "Label" or "Group" or "Reference" or "Validation") ResetResults();
                };
                rows.Add(row);
            }
            request.Token.ThrowIfCancellationRequested();
            Table.ItemsSource = rows;
            Table.SelectedIndex = 0;
            TuneButton.IsEnabled = true;
            ResetResults();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Message.Text = ex.Message; }
        finally { pending = null; }
    }

    private void ResetResults()
    {
        if (Result != null)
        {
            Result = null;
            foreach (var row in rows) row.Before = row.After = "";
            ShowMask.IsEnabled = false;
            ShowMask.IsChecked = false;
            Proposal.Text = Summary.Text = ChartTitle.Text = Diff.Text = Detail.Text = "";
            Chart.Children.Clear();
            RefreshPreview();
        }
        ApplyButton.IsEnabled = false;
        Counts.Text = $"Train   {rows.Count(r => r.Label != "Ignore" && !r.Validation)}      Check   {rows.Count(r => r.Label != "Ignore" && r.Validation)}      Ignored   {rows.Count(r => r.Label == "Ignore")}";
        Message.Text = "Select one or more images, then assign OK or NG. Double-click Group to edit.";
    }

    private void LabelClick(object sender,RoutedEventArgs e)
    {
        foreach (var row in Table.SelectedItems.Cast<TeachingRow>().ToArray()) row.Label = (string)((Button)sender).Content;
    }

    private void SplitClick(object sender,RoutedEventArgs e)
    {
        foreach (var row in Table.SelectedItems.Cast<TeachingRow>().ToArray()) row.Validation = !row.Validation;
    }

    private async void TuneClick(object sender,RoutedEventArgs e)
    {
        if (pending != null) { pending.Cancel(); return; }
        Table.CommitEdit(DataGridEditingUnit.Cell,true);
        Table.CommitEdit(DataGridEditingUnit.Row,true);
        ResetResults();
        using var request = pending = new();
        Table.IsEnabled = false;
        TuneButton.Content = "Cancel";
        active = rows.Where(r => r.Label != "Ignore").ToArray();
        var files = active.Select(r => r.File).ToArray();
        var progress = new Progress<string>(s => { if (pending == request) Message.Text = s; });
        try
        {
            var result = await Task.Run(() => tuner.Tune(files,progress,request.Token));
            request.Token.ThrowIfCancellationRequested();
            Result = result;
            for (int i = 0; i < active.Length; i++)
            {
                active[i].Before = Format(result.Before[i]);
                active[i].After = Format(result.After[i]);
            }
            Proposal.Text = result.Description;
            Summary.Text = Metrics(false) + "\n" + Metrics(true);
            var previous = result.Settings["Teaching"]!["Previous"]!.AsObject();
            Diff.Text = string.Join("\n",result.Settings.Where(p => p.Key is not ("Teaching" or "Model") &&
                !JsonNode.DeepEquals(previous[p.Key],p.Value)).Select(p => $"{p.Key}   {previous[p.Key]?.ToJsonString() ?? "default"} → {p.Value?.ToJsonString()}"));
            var check = active.Where(r => r.Validation).ToArray();
            bool validated = check.Select(r => r.Label).Distinct().Count() == 2;
            int problem = Array.FindIndex(result.After,r => r.Decision == "Review");
            if (!tuner.Caliper)
                for (int i = 0; i < active.Length; i++)
                    if (active[i].Label != result.After[i].Decision) { problem = i; break; }
            ApplyButton.IsEnabled = problem < 0;
            Message.Text = problem >= 0 ? "Review failed examples before applying. Correct labels or add training images and retry." :
                !validated ? "Exploratory only. Check on independent OK and NG parts before production." :
                "Inspect the results before applying. Save the workspace to persist changes.";
            ShowMask.IsEnabled = !tuner.Pattern && !tuner.Caliper;
            Table.SelectedItem = active[Math.Max(problem,0)];
            Table.ScrollIntoView(Table.SelectedItem);
            RefreshPreview();
            DrawChart();
        }
        catch (OperationCanceledException) { Message.Text = "Cancelled. Settings unchanged."; }
        catch (Exception ex) { Message.Text = ex.Message; }
        finally { Table.IsEnabled = true; TuneButton.Content = "Auto Tune"; pending = null; }
    }

    private static string Format(Reading r) => r.Score is double s ? $"{s:0.####}\n{r.Decision}" : "Review";

    private string Metrics(bool validation)
    {
        var indices = Enumerable.Range(0,active.Length).Where(i => active[i].Validation == validation).ToArray();
        string name = validation ? "Check" : "Train";
        if (indices.Length == 0) return name + "   No examples";
        string Describe(Reading[] readings)
        {
            int Count(string label,string outcome) => indices.Count(i => active[i].Label == label && readings[i].Decision == outcome);
            if (tuner.Caliper)
            {
                var errors = indices.Where(i => readings[i].Score.HasValue)
                    .Select(i => Math.Abs(readings[i].Score!.Value - active[i].File.Tag.Width!.Value)).ToArray();
                return $"Max error {(errors.Length == 0 ? "—" : errors.Max().ToString("F3"))} px, {indices.Length-errors.Length} review";
            }
            if (indices.Any(i => readings[i].Decision == "Unjudged")) return "No decision rule";
            return $"{Count("NG","OK")} NG passed, {Count("OK","NG")} OK rejected, review OK {Count("OK","Review")} / NG {Count("NG","Review")}";
        }
        return $"{name} ({indices.Length})\nBefore   {Describe(Result!.Before)}\nAfter     {Describe(Result.After)}";
    }

    private void ChartSizeChanged(object sender,SizeChangedEventArgs e) => DrawChart();

    private void DrawChart()
    {
        if (Result == null || Chart.ActualWidth < 80) return;
        Chart.Children.Clear();
        var scores = Result.Before.Concat(Result.After).Where(v => v.Score.HasValue).Select(v => v.Score!.Value).ToArray();
        if (scores.Length == 0) return;
        double min = scores.Min(), max = scores.Max();
        ChartTitle.Text = $"Before / after   {min:0.###} – {max:0.###}     Green OK · Red NG";
        for (int j = 0; j < 2; j++)
        {
            var readings = j == 0 ? Result.Before : Result.After;
            var title = new TextBlock { Text = j == 0 ? "Before" : "After" };
            Canvas.SetTop(title,9+j*34);
            Chart.Children.Add(title);
            for (int i = 0; i < readings.Length; i++)
            {
                if (readings[i].Score is not double x) continue;
                bool ok = active[i].Label == "OK";
                var dot = new Ellipse { Width=9,Height=9,Fill=ok ? Brushes.SeaGreen : Brushes.Firebrick,
                    ToolTip=$"{active[i].Name} · {active[i].Split} · {x:0.####}" };
                Canvas.SetLeft(dot,52+(Chart.ActualWidth-65)*(x-min)/Math.Max(1e-12,max-min));
                Canvas.SetTop(dot,(ok ? 6 : 19)+34*j);
                Chart.Children.Add(dot);
            }
        }
    }

    private void SelectionChanged(object sender,SelectionChangedEventArgs e) => RefreshPreview();
    private void MaskClick(object sender,RoutedEventArgs e) => RefreshPreview();

    private async void RefreshPreview()
    {
        previewRequest?.Cancel();
        if (Table.SelectedItem is not TeachingRow row)
        {
            Preview.Source = null;
            FileName.Text = Detail.Text = "";
            return;
        }
        using var request = previewRequest = new();
        FileName.Text = row.Name;
        Preview.Source = row.Thumbnail;
        int i = Array.IndexOf(active,row);
        Detail.Text = i >= 0 && Result != null ? $"{Result.Before[i].Reason} → {Result.After[i].Reason}" : "";
        try
        {
            BitmapSource source;
            if (tuner.Appearance && i >= 0 && Result?.After[i] is {} sample && sample.Aligned is {} aligned)
            {
                var bytes = new byte[aligned.Pixels.Length*3];
                for (int k = 0; k < aligned.Pixels.Length; k++)
                {
                    int intensity = aligned.Pixels[k];
                    int heat = ShowMask.IsChecked == true ? sample.Mask?.Pixels[k] ?? 0 : 0;
                    bytes[k*3] = bytes[k*3+1] = (byte)(intensity*(255-heat)/255);
                    bytes[k*3+2] = (byte)Math.Min(255,intensity+heat);
                }
                source = BitmapSource.Create(64,64,96,96,PixelFormats.Bgr24,null,bytes,192);
            }
            else if (ShowMask.IsChecked == true && i >= 0 && Result is {} result)
            {
                var file = row.File;
                var reading = await Task.Run(() => tuner.Read(file,result.Settings,request.Token,true));
                if (request.IsCancellationRequested) return;
                if (reading.Mask is not {} mask) { Detail.Text = "Mask unavailable"; return; }
                source = BitmapSource.Create(mask.Bounds.Width,mask.Bounds.Height,96,96,PixelFormats.Gray8,null,mask.Pixels,mask.Bounds.Width);
            }
            else source = await Task.Run(() => ImageOf(row.Path,false));
            if (!request.IsCancellationRequested) Preview.Source = source;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) Detail.Text = ex.Message; }
        finally { if (previewRequest == request) previewRequest = null; }
    }

    private void ApplyClick(object sender,RoutedEventArgs e) => DialogResult = true;
    private void CloseClick(object sender,RoutedEventArgs e) => Close();
}
