using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DBI.VisionKit.Runtime;
using DBI.VisionKit.Core;
using OpenCvSharp.WpfExtensions;

namespace DBI.VisionKit.UI.Views;

public partial class MainWindow
{
    private static readonly string[] FlangeFrames = ["nominal", "shifted", "oversize"];
    private int previewRequest;
    private int previewIndex;
    private Point palettePress;
    private ToolBlockEditor.PaletteEntry? draggedTool;
    private WorkspaceCycleTotals cycleTotals = new();
    private bool InOperatorMode => OperatorPanel?.Visibility == Visibility.Visible;

    private void PreviewSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SourceSets.SelectedItem is ImageSet set) HomeSource.SelectedItem = set;
    }

    private void HomeSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        var set = HomeSource.SelectedItem as ImageSet;
        SourceSets.SelectedItem = set?.Camera == null ? set : null;
        previewIndex = 0;
        if (set == null) HidePreview(sender,e);
        else ShowPreview();
    }

    private void PreviewDemo(object sender, RoutedEventArgs e)
    {
        HomeSource.SelectedItem = null;
        previewIndex = 0;
        ShowPreview();
    }

    private void ShowPreview()
    {
        HomeOptions.Visibility = Visibility.Collapsed;
        if (PreviewPanel.IsVisible) RefreshHomePreview();
        else PreviewPanel.Visibility = Visibility.Visible;
    }

    private void HidePreview(object sender, RoutedEventArgs e)
    {
        PreviewPanel.Visibility = Visibility.Collapsed;
        HomeOptions.Visibility = Visibility.Visible;
    }

    private void ShowSandbox(object sender, RoutedEventArgs e)
    {
        ShowSidebar.IsChecked = true;
        ToolTab.IsSelected = true;
        UpdateSidebar();
    }

    private void TeachImagesClick(object sender,RoutedEventArgs e)
    {
        var images = HomeSource.SelectedItem as ImageSet;
        if (images is not { Camera: null, Files.Count: >= 2 })
        {
            images = ImageSet.Choose(this);
            if (images == null) return;
            if (images.Files.Count < 2) { WorkspaceRunStatus.Text = "Choose at least two images for teaching."; return; }
            imageSets.Add(images);
        }
        var editor = new ToolBlockEditor(imageSets);
        editor.ConfigureInspection(ToolBlockEditor.InspectionTasks.Single(t => t.TypeId == "dbi.blob"));
        editor.SourceSet.SelectedItem = images;
        AddEditorTab(editor);
        editor.OpenTeaching();
    }

    private void StartInspection(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolBlockEditor.InspectionTask task }) return;
        var editor = new ToolBlockEditor(imageSets);
        editor.ConfigureInspection(task);
        editor.SourceSet.SelectedItem = HomeSource.SelectedItem;
        if (previewIndex > 0 && editor.SourceSet.SelectedItem is ImageSet { Camera: null })
            editor.FramePicker.SelectedIndex = previewIndex;
        AddEditorTab(editor);
        Activate();
    }

    private void PreviewFrame(object sender, RoutedEventArgs e)
    {
        previewIndex += sender == PreviewPrevious ? -1 : 1;
        RefreshHomePreview();
    }

    private void PreviewVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshHomePreview();

    private async void RefreshHomePreview()
    {
        var request = ++previewRequest;
        HomePreview.Source = null;
        if (!HomePreview.IsVisible) return;
        var set = HomeSource.SelectedItem as ImageSet;
        HomeSample.Visibility = set == null ? Visibility.Visible : Visibility.Collapsed;
        PreviewVerdict.Visibility = Visibility.Collapsed;
        if (set?.Camera != null)
        {
            PreviewPrevious.IsEnabled = PreviewNext.IsEnabled = false;
            PreviewKind.Text = "CAMERA";
            HomeSourceName.Text = set.Name;
            HomePreview.Source = set.CameraPreview;
            PreviewMessage.Text = set.CameraPreview == null ? "No camera snapshot" : "";
            PreviewCaption.Text = "Configured camera. Run the inspection to acquire a new image.";
            return;
        }
        int count = set?.Files.Count ?? FlangeFrames.Length;
        previewIndex = Math.Clamp(previewIndex, 0, count - 1);
        PreviewPrevious.IsEnabled = previewIndex > 0;
        PreviewNext.IsEnabled = previewIndex + 1 < count;
        var folder = Path.Combine(AppContext.BaseDirectory, "Samples", "Flange");
        var path = set?.Files[previewIndex] ?? Path.Combine(folder, "images", FlangeFrames[previewIndex] + ".png");
        PreviewKind.Text = set == null ? "DEMO   /   FLANGE BORE" : "IMAGE PREVIEW";
        var source = set == null ? "Synthetic   /   " : "";
        HomeSourceName.Text = $"{source}{previewIndex + 1} / {count}    {Path.GetFileName(path)}";
        PreviewCaption.Text = set == null ? "Measuring sample bore..." : "Choose a task to inspect this image.";
        PreviewVerdict.Visibility = Visibility.Collapsed;
        PreviewMessage.Text = "Loading preview...";
        try
        {
            if (set == null)
            {
                var sample = await Task.Run(() => MeasureSample(folder, path));
                if (request != previewRequest) return;
                HomePreview.Source = sample.Image;
                PreviewCaption.Text = sample.Caption;
                PreviewVerdict.Text = sample.Result.ToString();
                PreviewVerdict.Background = (Brush)FindResource(sample.Result == Verdict.OK ? "StudioRun" :
                    sample.Result == Verdict.NG ? "StudioStop" : "StudioDark");
                PreviewVerdict.Visibility = Visibility.Visible;
            }
            else
            {
                var image = await Task.Run(() => LoadPreview(path));
                if (request != previewRequest) return;
                HomePreview.Source = image;
            }
            PreviewMessage.Text = "";
        }
        catch (Exception ex)
        {
            if (request != previewRequest) return;
            PreviewMessage.Text = "Preview unavailable. Select another image.";
            PreviewCaption.Text = ex.Message;
        }
    }

    private static BitmapSource LoadPreview(string path)
    {
        using var stream = File.OpenRead(path);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 1280;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    // Only the bundled sample runs on Home. Imported images remain raw previews.
    private static async Task<(BitmapSource Image, string Caption, Verdict Result)> MeasureSample(string folder, string path)
    {
        var recipe = await new RecipeStore().LoadAsync(Path.Combine(folder, "part.vision.json"));
        using var pixels = OpenCvSharp.Cv2.ImRead(path, OpenCvSharp.ImreadModes.Grayscale);
        using var frame = DBI.VisionKit.Core.Frame.CopyOf(pixels, path);
        using var run = await new CaliperInspection().RunAsync(recipe, frame);
        if (run.Status != GraphRunStatus.Completed) throw new InvalidDataException("Sample measurement failed.");

        var measure = run.Nodes["measure"].Outputs;
        var distance = (Distance)measure["distance"]!;
        var verdict = (Verdict)run.Nodes["judge"].Outputs["verdict"]!;
        var limits = CaliperInspection.Settings<Limits>(recipe.Nodes.Single(node => node.Id == "judge"));
        var scan = CaliperInspection.Settings<ScanSettings>(recipe.Nodes.Single(node => node.Id == "measure"));
        var pose = (Pose2D)run.Nodes["locate"].Outputs["pose"]!;
        using var overlay = pixels.CvtColor(OpenCvSharp.ColorConversionCodes.GRAY2BGR);
        using var template = OpenCvSharp.Cv2.ImDecode(recipe.Assets[CaliperInspection.TemplateAsset], OpenCvSharp.ImreadModes.Grayscale);
        var match = new OpenCvSharp.Rect((int)pose.X, (int)pose.Y, template.Width, template.Height);
        var roi = CaliperInspection.FrameRoi(scan.Roi, pose);
        var cyan = new OpenCvSharp.Scalar(255, 216, 40);
        overlay.Rectangle(match, cyan, 2);
        overlay.PutText("LOCATE", new(match.X, match.Y - 7), OpenCvSharp.HersheyFonts.HersheySimplex, 0.5, cyan, 1, OpenCvSharp.LineTypes.AntiAlias);
        overlay.Rectangle(roi, cyan);
        overlay.Line((OpenCvSharp.Point)measure["edge0"]!, (OpenCvSharp.Point)measure["edge1"]!, new(10, 220, 255), 2);
        var image = overlay.ToBitmapSource();
        image.Freeze();
        return (image, $"Bore width   {distance.Value:G5} px      |      Limits   {limits.Minimum} - {limits.Maximum} px", verdict);
    }

    private GridLength sidebarWidth = new(196);

    private bool narrowWorkspace;
    private bool widePanelOpen = true;

    private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 1080;
        if (narrow != narrowWorkspace)
        {
            if (narrow) widePanelOpen = ShowSidebar.IsChecked;
            ShowSidebar.IsChecked = !narrow && widePanelOpen;
            narrowWorkspace = narrow;
        }
        OpenWorkspaceButton.Visibility = narrowWorkspace ? Visibility.Collapsed : Visibility.Visible;
        UpdateSidebar();
    }

    private void ShowProject(object sender,RoutedEventArgs e)
    {
        ShowSidebar.IsChecked = SidebarTabs.Visibility != Visibility.Visible;
        ToggleSidebar(sender,e);
        if (ShowSidebar.IsChecked) SidebarTabs.SelectedIndex = 0;
    }

    private void ShowToolPalette()
    {
        ShowSidebar.IsChecked = true;
        UpdateSidebar();
        SidebarTabs.SelectedItem = WorkspacePaletteTab;
        ToolSearch.Focus();
    }

    private void ToggleSidebar(object sender, RoutedEventArgs e)
    {
        if (ShowSidebar.IsChecked) ActiveEditor?.ShowSequence();
        UpdateSidebar();
    }

    private void UpdateSidebar()
    {
        if (HomeTab == null || BlockList == null || ShowSidebar == null) return;
        InspectionHeading.Text = BlockList.HasItems ? "Add inspection to workspace" : "New inspection";
        var available = !HomeTab.IsSelected || BlockList.HasItems || AcquisitionDevices.HasItems;
        ShowSidebar.IsEnabled = available;
        ProjectButton.Visibility = available && (narrowWorkspace || !ShowSidebar.IsChecked) ? Visibility.Visible : Visibility.Collapsed;
        var show = ShowSidebar.IsChecked && ActiveEditor?.FocusedInspection != true && available;
        if (!show && SidebarColumn.Width.Value > 0) sidebarWidth = SidebarColumn.Width;
        if (!show || SidebarColumn.Width.Value == 0)
            SidebarColumn.Width = show ? sidebarWidth : new GridLength(0);
        SidebarTabs.Visibility = SidebarSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.MinWidth = show ? 160 : 0;
        SidebarColumn.MaxWidth = show ? 320 : 0;
    }

    private void SetWorkspacePalette(ToolBlockEditor? editor)
    {
        if (editor == null)
        {
            WorkspacePalette.ItemsSource = null;
            return;
        }
        // The editor owns an unfiltered list. A separate view keeps its selection and order intact.
        var view = new ListCollectionView((System.Collections.IList)editor.Palette.ItemsSource);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ToolBlockEditor.PaletteEntry.Group)));
        view.Filter = item => item is ToolBlockEditor.PaletteEntry tool && tool.Matches(ToolSearch.Text.Trim());
        WorkspacePalette.ItemsSource = view;
    }

    private void FilterPalette(object sender, TextChangedEventArgs e)
    {
        if (WorkspacePalette?.ItemsSource is not ListCollectionView view) return;
        view.Refresh();
        if (view.Count > 0) WorkspacePalette.SelectedIndex = 0;
    }

    private void PalettePressed(object sender, MouseButtonEventArgs e)
    {
        palettePress = e.GetPosition(WorkspacePalette);
        draggedTool = e.ClickCount == 1 && e.OriginalSource is DependencyObject child &&
            ItemsControl.ContainerFromElement(WorkspacePalette, child) is ListBoxItem row
            ? row.Content as ToolBlockEditor.PaletteEntry : null;
    }

    private void PaletteDragged(object sender, MouseEventArgs e)
    {
        if (draggedTool == null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(WorkspacePalette) - palettePress;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var tool = draggedTool;
        draggedTool = null;
        DragDrop.DoDragDrop(WorkspacePalette, new DataObject(typeof(ToolBlockEditor.PaletteEntry), tool), DragDropEffects.Copy);
    }

    private void OpenCycleOptions(object sender,RoutedEventArgs e)
    {
        var item = new MenuItem { Header = "Cycle image sets",IsCheckable = true,IsChecked = CycleWorkspaceImages.IsChecked };
        item.Click += (_,_) => CycleWorkspaceImages.IsChecked = item.IsChecked;
        var menu = new ContextMenu { PlacementTarget = CycleOptions,Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(item);
        menu.IsOpen = true;
    }

    private TabItem[] RunningBlocks() => WorkspaceTabs.Items.OfType<TabItem>()
        .Where(tab => tab.Tag is ToolBlockEditor { IsPlaying: true }).ToArray();

    private void RefreshPlayback()
    {
        if (workspaceRun != null) return;
        var blocks = RunningBlocks();
        RunWorkspaceButton.IsEnabled = RepeatWorkspaceButton.IsEnabled = blocks.Length == 0 && BlockList.HasItems;
        StopWorkspaceButton.IsEnabled = blocks.Length > 0;
        PlaybackScope.Text = blocks.Length switch
        {
            0 => "",
            1 => blocks[0].Header.ToString(),
            _ => $"{blocks.Length} blocks"
        };
        StopWorkspaceButton.ToolTip = blocks.Length > 1 ? "Choose a block to stop (Shift+F5)" : "Stop the running operation (Shift+F5)";
    }

    private void StopPlayback()
    {
        if (workspaceRun != null) { workspaceRun.Cancel(); return; }
        var blocks = RunningBlocks();
        if (blocks.Length == 1) ((ToolBlockEditor)blocks[0].Tag).StopPlayback();
        if (blocks.Length < 2) return;
        var menu = new ContextMenu { PlacementTarget = StopWorkspaceButton,Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var block in blocks)
        {
            var item = new MenuItem { Header = $"Stop {block.Header}" };
            var stop = ((ToolBlockEditor)block.Tag).CurrentStop;
            item.Click += (_,_) => stop();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    protected override async void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || e.Key != Key.F5) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            StopPlayback();
            return;
        }
        if (Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control && RunWorkspaceButton.IsEnabled)
            await StartWorkspace(Keyboard.Modifiers == ModifierKeys.Control);
    }

    private void ToggleOperator(object sender, RoutedEventArgs e)
    {
        if (workspaceRun != null || ActiveEditor is not {} editor) return;
        bool enter = !InOperatorMode;
        if (enter && (floatingHome != null || WorkspaceTabs.Items.OfType<TabItem>().Any(tab =>
            tab.Tag is ToolBlockEditor block && (tab.Content != block || !block.EditorDock.IsEnabled))))
        {
            WorkspaceRunStatus.Text = "Dock floating tabs and stop block playback before entering operator mode.";
            return;
        }
        if (enter)
        {
            var record = editor.ImageRecords.SelectedItem as ToolBlockEditor.ImageRecord;
            string view = record?.Label == "Selected tool" ? (editor.Steps.SelectedItem as RecipeNode)?.Id ?? "" : record?.Label ?? "";
            OperatorBlock.Text = $"{((TabItem)WorkspaceTabs.SelectedItem).Header}   /   {view}";
            OperatorFrame.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = editor.FrameLabel });
            OperatorRecords.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("ItemsSource") { Source = editor.Records });
            OperatorImage.Fill = new VisualBrush(editor.Surface) { Stretch = Stretch.Uniform };
        }
        else
        {
            OperatorImage.Fill = null;
            BindingOperations.ClearAllBindings(OperatorFrame);
            BindingOperations.ClearAllBindings(OperatorRecords);
        }
        WorkspaceBody.Visibility = enter ? Visibility.Hidden : Visibility.Visible;
        OperatorPanel.Visibility = OperatorBar.Visibility = enter ? Visibility.Visible : Visibility.Collapsed;
        StudioMenu.Visibility = FileBar.Visibility = enter ? Visibility.Collapsed : Visibility.Visible;
        OperatorButton.Tag = enter ? FluentIcons.Toolbox : FluentIcons.Desktop;
        OperatorButton.Content = enter ? "Engineering" : "Operator";
        CommandManager.InvalidateRequerySuggested();
    }

    private void InvalidateOperatorCycle()
    {
        if (workspaceRun != null) return;
        ShowCycle(null);
        WorkspaceRunStatus.Text = "Ready";
    }

    private void ShowCycle(WorkspaceRunEntry? entry)
    {
        string label = entry?.Status switch
        {
            nameof(GraphRunStatus.Faulted) => "ERROR",
            nameof(GraphRunStatus.Cancelled) => "STOPPED",
            nameof(GraphRunStatus.Completed) => entry.Result,
            _ => "WAITING"
        };
        CycleVerdict.Text = label;
        LastCycle.Text = entry == null ? "Awaiting workspace run" : $"Last cycle   {label}    {entry.Milliseconds} ms";
        LastCycle.Background = CycleVerdict.Background = (Brush)FindResource(label switch
        {
            "OK" => "StudioRun",
            "NG" or "ERROR" => "StudioStop",
            _ => "StudioDark"
        });
        CycleTime.Text = entry == null ? "" : $"Last cycle    {entry.Milliseconds} ms";
        CycleCounts.Text = $"OK   {cycleTotals.Ok}      NG   {cycleTotals.Ng}      Errors   {cycleTotals.Errors}      Other   {cycleTotals.Other}";
    }
}
