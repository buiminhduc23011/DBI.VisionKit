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
    private string? exampleTask;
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
        ShowHomeStep(set != null);
    }

    private void HomeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 1000;
        HomeActions.Margin = compact ? new Thickness(14,12,10,8) : new Thickness(26,20,20,14);
        InspectionHeading.FontSize = compact ? 20 : 24;
        GuideButton.Content = compact ? "Hướng dẫn" : "Hướng dẫn   F1";
        InspectionTasks.Tag = HomeActions.ActualWidth >= 410 ? 2 : 1;
    }

    private void ChooseSourceStep(object sender, RoutedEventArgs e) => ShowHomeStep(false);
    private void ChooseTaskStep(object sender, RoutedEventArgs e) => ShowHomeStep(true);
    private void ShowExample(object sender, RoutedEventArgs e) => HomeSource.SelectedItem = null;

    private void ShowHomeStep(bool tasks,bool examples = false)
    {
        exampleTask = examples ? "dbi.blob" : null;
        TeachImages.Visibility = examples ? Visibility.Collapsed : Visibility.Visible;
        if (examples) PreviewStrip.ClearOutcomes();
        HomeOptions.Visibility = tasks ? Visibility.Collapsed : Visibility.Visible;
        TaskOptions.Visibility = tasks ? Visibility.Visible : Visibility.Collapsed;
        ImageStep.Tag = tasks ? null : "Current";
        TaskStep.Tag = tasks ? "Current" : null;
        ContinueWithSource.IsEnabled = HomeSource.SelectedItem != null;
        TaskHeading.Text = examples ? "Try an example" : "What do you want to check?";
        TaskInstruction.Text = examples
            ? "Choose a task to run a prepared inspection. Then adjust the box or try another image."
            : HomeSource.SelectedItem != null
                ? "Choose a task. You can draw a box on the image in the next step."
                : "Choose a task now and open images in the editor, or select Explore examples.";
        StartScroll.ScrollToTop();
        OtherTools.IsExpanded = false;
        RefreshHomePreview();
    }

    private void UseSampleImages(object sender, RoutedEventArgs e) => ShowHomeStep(true,true);

    private void PreviewTask(object sender,RoutedEventArgs e)
    {
        if (exampleTask == null || sender is not Button { DataContext: ToolBlockEditor.InspectionTask task }) return;
        if (InspectionExamples.UsesLabels(exampleTask) == InspectionExamples.UsesLabels(task.TypeId)) return;
        exampleTask = task.TypeId;
        RefreshHomePreview();
    }

    private void OpenHomeImages(object sender, RoutedEventArgs e)
    {
        if (ImageSet.Choose(this) is not {} images) return;
        ShowHome(sender,e);
        imageSets.Add(images);
        HomeSource.SelectedItem = images;
    }

    private void PreviewImageDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        DropTarget.Visibility = Visibility.Visible;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void LeaveImageDrop(object sender, DragEventArgs e)
    {
        if (!new Rect(HomePage.RenderSize).Contains(e.GetPosition(HomePage))) DropTarget.Visibility = Visibility.Collapsed;
    }

    private void DropImages(object sender, DragEventArgs e)
    {
        DropTarget.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        try
        {
            var set = ImageSet.FromDrop(paths);
            imageSets.Add(set);
            HomeSource.SelectedItem = set;
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Open images"); }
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

    private async void StartInspection(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolBlockEditor.InspectionTask task }) return;
        if (exampleTask != null)
        {
            await OpenExample(task,previewIndex);
            return;
        }
        var source = HomeSource.SelectedItem as ImageSet;
        var index = previewIndex;
        var editor = new ToolBlockEditor(imageSets);
        editor.ConfigureInspection(task);
        editor.SourceSet.SelectedItem = source;
        if (index > 0 && source is { Camera: null }) editor.FramePicker.SelectedIndex = index;
        AddEditorTab(editor);
        // New guided checks give feedback after a drag. Editing camera parameters
        // reruns on the captured frame without requesting another acquisition.
        editor.ElectricMode.IsChecked = true;
        Activate();
    }

    private void PreviewVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshHomePreview();

    private async void RefreshHomePreview()
    {
        int request = ++previewRequest;
        if (!HomePreview.IsVisible) return;
        var set = HomeSource.SelectedItem as ImageSet;
        bool examples = exampleTask != null;
        bool demo = set == null && !examples;
        bool tasks = TaskOptions.Visibility == Visibility.Visible;
        HomePreview.Source = null;
        HomeSample.Visibility = UsePreviewImages.Visibility = EditPreview.Visibility = demo ? Visibility.Visible : Visibility.Collapsed;
        ChangeSource.Visibility = tasks && !demo ? Visibility.Visible : Visibility.Collapsed;
        PreviewExample.Visibility = !tasks && !demo ? Visibility.Visible : Visibility.Collapsed;
        DemoResult.Visibility = Visibility.Collapsed;
        if (set?.Camera != null)
        {
            PreviewStrip.ShowFrame(null,0);
            PreviewKind.Text = "CAMERA";
            HomeSourceName.Text = set.Name;
            HomePreview.Source = set.CameraPreview;
            PreviewMessage.Text = set.CameraPreview == null ? "No snapshot yet. Capture a frame in camera setup." : "";
            PreviewCaption.Text = "Running an inspection will capture a new frame.";
            return;
        }
        var files = set?.Files ?? InspectionExamples.Files(exampleTask);
        previewIndex = Math.Clamp(previewIndex,0,files.Count - 1);
        var path = files[previewIndex];
        bool labels = InspectionExamples.UsesLabels(exampleTask);
        PreviewStrip.ShowFrame(files,previewIndex,set != null ? null : labels
            ? ["Label 01","Label 02","Label 03"] : ["Nominal","Shifted","Oversize"]);
        PreviewKind.Text = set == null ? "EXAMPLE" : "SOURCE";
        HomeSourceName.Text = (set != null ? Path.GetFileName(path) : labels ? "Product label" : demo ? "Count holes" : "Flange") +
            $"     {previewIndex + 1} / {files.Count}";
        PreviewCaption.Text = demo ? "Counting holes…" : examples
            ? labels ? "The third label has a different number, QR code and color." : "Try Count objects to find all eight bolt holes."
            : tasks ? "Choose a task to inspect this image." : "Choose a task or open a different source.";
        PreviewMessage.Text = "Loading preview…";
        try
        {
            if (demo)
            {
                var folder = Path.Combine(AppContext.BaseDirectory, "Samples", "Flange");
                var sample = await Task.Run(() => CountSampleHoles(folder,path));
                if (request != previewRequest) return;
                HomePreview.Source = sample.Image;
                PreviewMeasurement.Text = sample.Caption;
                PreviewVerdict.Text = sample.Result.ToString();
                PreviewStrip.SetOutcome(previewIndex,PreviewVerdict.Text);
                PreviewVerdict.Background = (Brush)FindResource(sample.Result == Verdict.OK ? "StudioRun" :
                    sample.Result == Verdict.NG ? "StudioStop" : "StudioDark");
                DemoResult.Visibility = Visibility.Visible;
                PreviewCaption.Text = "Click the image to edit the blue inspection area. Green boxes mark the holes found.";
            }
            else
            {
                var image = await Task.Run(() => ImageFilmstrip.LoadPreview(path,1280));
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
    // Only the bundled sample runs on Home. Imported images remain raw previews.
    internal static async Task<(BitmapSource Image, string Caption, Verdict Result)> CountSampleHoles(string folder, string path)
    {
        var recipe = await new RecipeStore().LoadAsync(Path.Combine(folder, "holes.vision.json"));
        using var pixels = OpenCvSharp.Cv2.ImRead(path, OpenCvSharp.ImreadModes.Grayscale);
        using var frame = DBI.VisionKit.Core.Frame.CopyOf(pixels, path);
        var runtime = new VisionRuntime(ToolBlockCatalog.CreateRegistry());
        using var run = await runtime.RunAsync(recipe, frame);
        if (run.Status != GraphRunStatus.Completed) throw new InvalidDataException("Sample inspection failed.");

        var holes = run.Nodes["holes"].Outputs;
        var verdict = (Verdict)run.Nodes["accept"].Outputs["verdict"]!;
        var rule = CaliperInspection.Settings<Limits>(recipe.Nodes.Single(node => node.Id == "accept"));
        var settings = CaliperInspection.Settings<VisionParameters>(recipe.Nodes.Single(node => node.Id == "holes"));
        using var overlay = pixels.CvtColor(OpenCvSharp.ColorConversionCodes.GRAY2BGR);
        overlay.Rectangle(settings.GetRoiRect(), new(255,191,0), 3);
        foreach (var contour in (OpenCvSharp.Point[][])holes["contours"]!)
        {
            if (contour.Length == 0) continue;
            var box = OpenCvSharp.Cv2.BoundingRect(contour);
            overlay.Rectangle(box, new(38,25,9), 4);
            overlay.Rectangle(box, new(147,255,72), 2);
        }
        var image = overlay.ToBitmapSource();
        image.Freeze();
        return (image, $"{holes["count"]} holes found      |      Required   {rule.Minimum}", verdict);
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
        InspectionHeading.Text = BlockList.HasItems ? "Add an inspection" : "Start an inspection";
        WorkspaceTabs.Tag = HomeTab.IsSelected && !BlockList.HasItems && !AcquisitionDevices.HasItems &&
            ToolTab.Visibility == Visibility.Collapsed ? "SingleView" : null;
        RunWorkspaceButton.Visibility = ActiveEditor?.FocusedInspection == true && BlockList.Items.Count == 1 && !InOperatorMode
            ? Visibility.Collapsed : Visibility.Visible;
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
        if (!e.Handled && e.Key == Key.Escape && _viewModel?.IsDrawingRoi == true)
        {
            CancelSandboxBox(this,e);
            e.Handled = true;
            return;
        }
        if (!e.Handled && e.Key == Key.F1 && !e.IsRepeat && WorkspaceBody.IsEnabled && !InOperatorMode)
        {
            e.Handled = true;
            OpenGuide(this,e);
            return;
        }
        if (!e.Handled && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.Control &&
            WorkspaceBody.IsEnabled && !InOperatorMode && e.Key is Key.O or Key.I)
        {
            e.Handled = true;
            if (e.Key == Key.O) OpenWorkspace(this,e);
            else OpenHomeImages(this,e);
            return;
        }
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
            editor.SetOperatorView(true);
            var record = editor.ImageRecords.SelectedItem as ToolBlockEditor.ImageRecord;
            string view = record?.Label == "Selected tool" ? (editor.Steps.SelectedItem as RecipeNode)?.Id ?? "" : record?.Label ?? "";
            OperatorBlock.Text = editor.FocusedInspection ? editor.InspectionTitle.Text :
                $"{((TabItem)WorkspaceTabs.SelectedItem).Header}   /   {view}";
            OperatorFrame.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = editor.FrameLabel });
            OperatorRecords.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("ItemsSource") { Source = editor.Records });
            OperatorSummary.Visibility = editor.FocusedInspection ? Visibility.Visible : Visibility.Collapsed;
            OperatorDetails.IsExpanded = !editor.FocusedInspection;
            OperatorOutcome.SetBinding(Border.BackgroundProperty,new Binding("Background") { Source = editor.InspectionReport });
            OperatorArea.SetBinding(TextBlock.TextProperty,new Binding("Text") { Source = editor.AreaLabel });
            OperatorAreaSwatch.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new Binding("Stroke") { Source = editor.AreaSwatch });
            OperatorAreaSwatch.SetBinding(VisibilityProperty,new Binding("Visibility") { Source = editor.AreaSwatch });
            OperatorMark.SetBinding(VisibilityProperty,new Binding("Visibility") { Source = editor.ResultSwatch });
            OperatorMarkName.SetBinding(TextBlock.TextProperty,new Binding("Text") { Source = editor.ResultLabel });
            OperatorMarkSwatch.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new Binding("Stroke") { Source = editor.ResultSwatch });
            OperatorMarkSwatch.SetBinding(HeightProperty,new Binding("Height") { Source = editor.ResultSwatch });
            OperatorResult.SetBinding(TextBlock.TextProperty,new Binding("Text") { Source = editor.InspectionValue });
            OperatorState.SetBinding(TextBlock.TextProperty,new Binding("Text") { Source = editor.InspectionState });
            OperatorState.SetBinding(TextBlock.ForegroundProperty,new Binding("Foreground") { Source = editor.InspectionState });
            OperatorRule.SetBinding(TextBlock.TextProperty,new Binding("Text") { Source = editor.RuleDescription });
            OperatorRule.SetBinding(VisibilityProperty,new Binding("Visibility") { Source = editor.RulePanel });
            OperatorImage.Fill = new VisualBrush(editor.Surface) { Stretch = Stretch.Uniform };
        }
        else
        {
            OperatorImage.Fill = null;
            editor.SetOperatorView(false);
            foreach (var target in new FrameworkElement[] { OperatorState,OperatorResult,OperatorRule,OperatorFrame,
                OperatorRecords,OperatorOutcome,OperatorArea,OperatorAreaSwatch,OperatorMark,OperatorMarkName,OperatorMarkSwatch })
                BindingOperations.ClearAllBindings(target);
        }
        WorkspaceBody.Visibility = enter ? Visibility.Hidden : Visibility.Visible;
        OperatorPanel.Visibility = OperatorBar.Visibility = enter ? Visibility.Visible : Visibility.Collapsed;
        StudioMenu.Visibility = FileBar.Visibility = enter ? Visibility.Collapsed : Visibility.Visible;
        OperatorButton.Tag = enter ? FluentIcons.Toolbox : FluentIcons.Desktop;
        OperatorButton.Content = enter ? "Engineering" : "Operator";
        UpdateSidebar();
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
        LastCycle.Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
        LastCycle.Text = entry == null ? "" : $"Last cycle   {label}    {entry.Milliseconds} ms";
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
