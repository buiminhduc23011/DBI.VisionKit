using System.Collections.ObjectModel;
using Path = System.IO.Path;
using Microsoft.Win32;
using System.Windows;
using System.Diagnostics;
using System.ComponentModel;
using System.Reflection;
using System.Windows.Navigation;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Controls;
using System.Windows.Media;
using DBI.VisionKit.UI.ViewModels;
using DBI.VisionKit.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace DBI.VisionKit.UI.Views;

/// <summary>
/// Main window code-behind with DI ViewModel injection and ROI drawing
/// </summary>
public partial class MainWindow
{
    private void OpenDbiWebsite(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            MessageBox.Show(this, $"Open {e.Uri} in your browser.", "DBI VisionKit");
        }
    }

    private void ToolSelected(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && e.AddedItems.Count > 0) ToolTab.IsSelected = true;
    }

    private void ActivateTool(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement((ListBox)sender, e.OriginalSource as DependencyObject) != null)
            ToolTab.IsSelected = true;
    }

    private void ToolKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ToolTab.IsSelected = true;
    }

    private async void ImportToolVideo(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import video for single tool",
            Filter = "Video files|*.mp4;*.avi;*.mov;*.mkv;*.wmv;*.m4v"
        };
        if (_viewModel == null || dialog.ShowDialog(this) != true) return;
        ToolTab.IsSelected = true;
        await _viewModel.ImportVideoAsync(dialog.FileName);
    }

    private void OpenToolImage(object sender, RoutedEventArgs e)
    {
        ToolTab.IsSelected = true;
        _viewModel?.LoadImageCommand.Execute(null);
    }

    private readonly ObservableCollection<ImageSet> imageSets = new();
    private void AddCamera(object sender,RoutedEventArgs e)
    {
        var dialog = new AddDeviceWindow { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedCamera is not {} camera) return;
        var previous = AcquisitionDevices.Items.Cast<GigECamera>().FirstOrDefault(item => string.Equals(item.Mac,camera.Mac,StringComparison.OrdinalIgnoreCase));
        if (previous != null) AcquisitionDevices.Items.Remove(previous);
        foreach (var source in imageSets.Where(set => string.Equals(set.Camera?.Device.Mac,camera.Mac,StringComparison.OrdinalIgnoreCase)))
        {
            if (source.Camera!.Device == camera) continue;
            source.Camera = source.Camera! with { Device = camera };
            source.CameraPreview = null;
            foreach (var editor in WorkspaceTabs.Items.OfType<TabItem>().Select(tab => tab.Tag).OfType<ToolBlockEditor>())
                editor.CameraSourceChanged(source);
        }
        AcquisitionDevices.SelectedIndex = AcquisitionDevices.Items.Add(camera);
        ShowCameraSetup(camera);
    }

    private void OpenCameraSetup(object sender,MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject child && ItemsControl.ContainerFromElement(AcquisitionDevices,child) is ListBoxItem { Content: GigECamera camera })
            ShowCameraSetup(camera);
    }

    private void ShowCameraSetup(GigECamera camera)
    {
        var tab = WorkspaceTabs.Items.OfType<TabItem>().FirstOrDefault(item => item.Tag is GigECamera device && string.Equals(device.Mac,camera.Mac,StringComparison.OrdinalIgnoreCase));
        if (tab == null)
        {
            tab = new TabItem();
            WorkspaceTabs.Items.Add(tab);
        }
        if (!Equals(tab.Tag,camera))
        {
            tab.Header = camera.Label;
            tab.Tag = camera;
            var setup = new CameraSetupEditor(camera,source =>
            {
                if (source.Camera != null)
                {
                    var existing = imageSets.FirstOrDefault(set => string.Equals(set.Camera?.Device.Mac,camera.Mac,StringComparison.OrdinalIgnoreCase) && set.Camera?.Format == source.Camera.Format);
                    if (existing == null) imageSets.Add(source);
                    else
                    {
                        existing.Camera = source.Camera;
                        existing.CameraPreview = source.CameraPreview;
                        foreach (var editor in WorkspaceTabs.Items.OfType<TabItem>().Select(item => item.Tag).OfType<ToolBlockEditor>())
                            editor.CameraSourceChanged(existing);
                    }
                    HomeSource.SelectedItem = existing ?? source;
                    return;
                }
                imageSets.Add(source);
                SourceSets.SelectedItem = source;
            },imageSets.Select(set => set.Camera).OfType<CameraSource>().Where(source => string.Equals(source.Device.Mac,camera.Mac,StringComparison.OrdinalIgnoreCase)));
            setup.InspectionRequested += profile =>
            {
                if (imageSets.FirstOrDefault(set => set.Camera == profile) is not { } source)
                {
                    setup.Status.Text = "Camera settings changed. Capture another frame to continue.";
                    return;
                }
                HomeSource.SelectedItem = source;
                ShowHome(this,new RoutedEventArgs());
                ShowHomeStep(true);
            };
            tab.Content = setup;
        }
        WorkspaceTabs.SelectedItem = tab;
    }
    private int blockCount;
    private CancellationTokenSource? workspaceRun;
    private readonly ObservableCollection<WorkspaceRunEntry> workspaceHistory = new();
    private long workspaceRunNumber;

    private void ClearWorkspaceHistory(object sender,RoutedEventArgs e)
    {
        workspaceHistory.Clear();
        cycleTotals = new();
        ShowCycle(null);
    }

    private async void ExportWorkspaceHistory(object sender,RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "CSV files|*.csv", DefaultExt = ".csv", FileName = "workspace-history.csv" };
        if (dialog.ShowDialog(this) != true) return;
        var snapshot = workspaceHistory.ToArray();
        try { await WorkspaceRunHistory.ExportCsv(dialog.FileName,snapshot); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Export history"); }
    }

    private void StopWorkspace(object sender, RoutedEventArgs e) => StopPlayback();

    protected override void OnClosed(EventArgs e)
    {
        workspaceRun?.Cancel();
        _viewModel?.RunVideoCommand.Cancel();
        base.OnClosed(e);
    }

    private async void RunWorkspace(object sender, RoutedEventArgs e) => await StartWorkspace(false);
    private async void RepeatWorkspace(object sender, RoutedEventArgs e) => await StartWorkspace(true);

    private async Task StartWorkspace(bool continuous)
    {
        if (workspaceRun != null) return;
        var tabs = WorkspaceTabs.Items.OfType<TabItem>().Where(tab => tab.Tag is ToolBlockEditor).ToArray();
        var editors = tabs.Select(tab => (ToolBlockEditor)tab.Tag).ToArray();
        if (editors.Length == 0) return;
        int needsSample = Array.FindIndex(editors,editor => editor.WaitingForObject && !editor.EditingRegion);
        if (needsSample >= 0)
        {
            if (!InOperatorMode) WorkspaceTabs.SelectedItem = tabs[needsSample];
            WorkspaceRunStatus.Text = "Teach one object or choose Use thresholds before counting.";
            return;
        }
        int editing = Array.FindIndex(editors,editor => editor.EditingRegion);
        if (editing >= 0)
        {
            if (!InOperatorMode) WorkspaceTabs.SelectedItem = tabs[editing];
            WorkspaceRunStatus.Text = "Finish the selection or press Esc before running.";
            return;
        }
        if (editors.Any(editor => !editor.EditorDock.IsEnabled))
        {
            WorkspaceRunStatus.Text = "Wait for the current ToolBlock operation to finish.";
            return;
        }
        if (continuous)
            foreach (var editor in editors) editor.ShowLiveResults();
        using var stop = new CancellationTokenSource();
        workspaceRun = stop;
        OperatorButton.IsEnabled = false;
        WorkspaceBody.IsEnabled = RunWorkspaceButton.IsEnabled = RepeatWorkspaceButton.IsEnabled = false;
        StopWorkspaceButton.IsEnabled = true;
        PlaybackScope.Text = continuous ? (CycleWorkspaceImages.IsChecked ? "Cycling sets" : "Fixed index") : "All blocks";
        int current = 0;
        long runNumber = ++workspaceRunNumber;
        long started = 0;
        long cycleStart = 0;
        long currentCycle = 1;
        var outcomes = new List<WorkspaceBlockOutcome>();
        void AddHistory(long cycle,string block,string status,string result,long start,string detail)
        {
            workspaceHistory.Insert(0,new(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",System.Globalization.CultureInfo.InvariantCulture),$"{runNumber} / {cycle}",block,status,result,
                (start == 0 ? 0 : Stopwatch.GetElapsedTime(start).TotalMilliseconds).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture),detail));
            if (workspaceHistory.Count > 200) workspaceHistory.RemoveAt(workspaceHistory.Count - 1);
        }
        void StartBlock(long cycle,int index)
        {
            current = index;
            currentCycle = cycle;
            started = Stopwatch.GetTimestamp();
            if (index == 0)
            {
                cycleStart = started;
                if (InOperatorMode && (!continuous || cycle == 1))
                {
                    CycleVerdict.Background = (Brush)FindResource("StudioDark");
                    CycleVerdict.Text = "RUNNING";
                }
            }
            WorkspaceRunStatus.Text = $"{(continuous ? $"Cycle {cycle}: " : "")}Running {tabs[index].Header} ({index + 1}/{tabs.Length})";
        }
        void FinishBlock(long cycle,int index,GraphRunStatus status,string detail)
        {
            var records = editors[index].Records.Items.Cast<ToolBlockEditor.RunRecord>()
                .Where(record => record.Verdicts is { Length: > 0 }).ToArray();
            var summary = records.Length > 0 ? string.Join("; ",records.Select(record => $"{record.Step}: {record.Detail}")) : detail;
            var verdicts = records.SelectMany(record => record.Verdicts!).ToArray();
            bool evaluated = !editors[index].WorkspaceRunHasSkippedTools;
            outcomes.Add(new(status,verdicts,evaluated));
            AddHistory(cycle,tabs[index].Header.ToString() ?? "ToolBlock",status.ToString(),WorkspaceRunHistory.Result(status,verdicts,evaluated),started,summary);
        }
        void FinishCycle(long cycle,GraphRunStatus status,string detail)
        {
            var result = status == GraphRunStatus.Completed ? WorkspaceRunHistory.CycleResult(outcomes,editors.Length) : "Undetermined";
            AddHistory(cycle,"Workspace",status.ToString(),result,cycleStart,detail);
            var entry = workspaceHistory[0];
            cycleTotals.Add(entry);
            ShowCycle(entry);
            outcomes.Clear();
        }
        try
        {
            if (continuous)
                await StudioWorkspace.RunContinuous(editors,StartBlock,cycle =>
                    { FinishCycle(cycle,GraphRunStatus.Completed,$"Completed {editors.Length} ToolBlock(s)."); WorkspaceRunStatus.Text = $"Completed cycle {cycle}."; },stop.Token,
                    CycleWorkspaceImages.IsChecked == true,FinishBlock);
            else
            {
                await StudioWorkspace.RunOnce(editors,index => StartBlock(1,index),stop.Token,
                    finished: (index,status,detail) => FinishBlock(1,index,status,detail));
                FinishCycle(1,GraphRunStatus.Completed,$"Completed {editors.Length} ToolBlock(s).");
                WorkspaceRunStatus.Text = $"Completed {tabs.Length} ToolBlock(s).";
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            if (outcomes.Count > 0) FinishCycle(currentCycle,GraphRunStatus.Cancelled,"Stopped before the cycle completed.");
            WorkspaceRunStatus.Text = $"Stopped at {tabs[current].Header}.";
        }
        catch (Exception ex)
        {
            if (outcomes.Count > 0) FinishCycle(currentCycle,GraphRunStatus.Faulted,ex.Message);
            if (!InOperatorMode) WorkspaceTabs.SelectedItem = tabs[current];
            WorkspaceRunStatus.Text = $"{tabs[current].Header}: {ex.Message}";
        }
        finally
        {
            workspaceRun = null;
            WorkspaceBody.IsEnabled = true;
            RunWorkspaceButton.IsEnabled = RepeatWorkspaceButton.IsEnabled = editors.Length > 0;
            StopWorkspaceButton.IsEnabled = false;
            PlaybackScope.Text = "";
            OperatorButton.IsEnabled = ActiveEditor != null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public static readonly RoutedCommand AssignImageSetCommand = new();

    private ToolBlockEditor? ActiveEditor =>
        (WorkspaceTabs?.SelectedItem as TabItem)?.Tag as ToolBlockEditor;

    private void CanAssignImageSet(object sender, CanExecuteRoutedEventArgs e) =>
        e.CanExecute = SourceSets?.SelectedItem is ImageSet && ActiveEditor?.SourceSet.IsEnabled == true &&
                       ActiveEditor.SourceSet.SelectedItem != SourceSets.SelectedItem;

    private void AssignImageSet(object sender, ExecutedRoutedEventArgs e)
    {
        if (ActiveEditor is {} editor && editor.SourceSet.IsEnabled && SourceSets.SelectedItem is ImageSet source)
            editor.SourceSet.SelectedItem = source;
    }

    private void BlockSelected(object sender, SelectionChangedEventArgs e)
    {
        if (BlockList.SelectedItem is ListBoxItem { Tag: TabItem tab }) tab.IsSelected = true;
    }

    private void ChooseBlockOutput(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var menu = new ContextMenu { PlacementTarget = button };
        if (ActiveEditor is {} target && target.SourceSet.IsEnabled)
        {
            var editors = BlockList.Items.Cast<ListBoxItem>().Select(item => (ToolBlockEditor)((TabItem)item.Tag).Tag);
            int index = 0;
            foreach (var producer in editors.TakeWhile(editor => editor != target))
            {
                foreach (var link in producer.ImageOutputs(index))
                {
                    var option = new MenuItem { Header = link.Label };
                    option.Click += (_,_) => target.LinkImage(producer,link);
                    menu.Items.Add(option);
                }
                foreach (var output in producer.NumberOutputs)
                    foreach (var input in target.NumberInputs)
                    {
                        var link = new BlockNumberLink(index,output.Name,input);
                        var option = new MenuItem { Header = $"ToolBlock {index + 1}.{output.Name} → {input}" };
                        option.Click += (_,_) => target.LinkNumber(producer,link);
                        menu.Items.Add(option);
                    }
                foreach (var output in producer.TextOutputs)
                    foreach (var input in target.TextInputs)
                    {
                        var link = new BlockTextLink(index,output.Name,input);
                        var option = new MenuItem { Header = $"ToolBlock {index + 1}.{output.Name} → {input}" };
                        option.Click += (_,_) => target.LinkText(producer,link);
                        menu.Items.Add(option);
                    }
                foreach (var output in producer.PoseOutputs)
                    foreach (var input in target.PoseInputs)
                    {
                        var link = new BlockPoseLink(index,output.Name,input);
                        var option = new MenuItem { Header = $"ToolBlock {index + 1}.{output.Name} → {input}" };
                        option.Click += (_,_) => target.LinkPose(producer,link);
                        menu.Items.Add(option);
                    }
                index++;
            }
            foreach (var input in target.NumberInputs.Where(target.HasNumberLink))
            {
                var option = new MenuItem { Header = $"Use default value for {input}" };
                option.Click += (_,_) => target.UnlinkNumber(input);
                menu.Items.Add(option);
            }
            foreach (var input in target.TextInputs.Where(target.HasTextLink))
            {
                var option = new MenuItem { Header = $"Use default value for {input}" };
                option.Click += (_,_) => target.UnlinkText(input);
                menu.Items.Add(option);
            }
            foreach (var input in target.PoseInputs.Where(target.HasPoseLink))
            {
                var option = new MenuItem { Header = $"Use default value for {input}" };
                option.Click += (_,_) => target.UnlinkPose(input);
                menu.Items.Add(option);
            }
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No compatible outputs from earlier ToolBlocks.", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void WorkspaceTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        if (((TabControl)sender).SelectedItem is TabItem selected && selected != HomeTab) lastWorkTab = selected;
        BlockList.SelectedItem = BlockList.Items.OfType<ListBoxItem>()
            .FirstOrDefault(item => item.Tag == ((TabControl)sender).SelectedItem);
        UpdateSidebar();
        var editor = ActiveEditor;
        WorkspacePaletteTab.IsEnabled = editor != null;
        OperatorButton.IsEnabled = editor != null && workspaceRun == null;
        SetWorkspacePalette(editor);
        WorkspacePalette.SelectedItem = editor?.Palette.SelectedItem;
        if (WorkspacePalette.HasItems && WorkspacePalette.SelectedIndex == -1) WorkspacePalette.SelectedIndex = 0;
        if (editor == null) SidebarTabs.SelectedIndex = 0;
        else
        {
            WorkspacePalettePanel.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled") { Source = editor.EditorDock });
            SidebarTabs.SelectedItem = WorkspacePaletteTab;
        }
    }

    private void AddWorkspaceToolClick(object sender,RoutedEventArgs e) => AddPaletteSelection();

    private void WorkspacePaletteDoubleClick(object sender,MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject child && ItemsControl.ContainerFromElement(WorkspacePalette,child) != null)
            AddPaletteSelection();
    }

    private void WorkspacePaletteKeyDown(object sender,KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddPaletteSelection();
        e.Handled = true;
    }

    private void AddPaletteSelection()
    {
        if (ActiveEditor is not {} editor || WorkspacePalette.SelectedItem == null) return;
        editor.Palette.SelectedItem = WorkspacePalette.SelectedItem;
        editor.AddPaletteTool(WorkspacePalette.SelectedItem);
        editor.SetupTab.IsSelected = true;
        if (narrowWorkspace)
        {
            ShowSidebar.IsChecked = false;
            UpdateSidebar();
        }
    }

    private void AddImageSet(object sender, RoutedEventArgs e)
    {
        if (ImageSet.Choose(this) is not {} images) return;
        imageSets.Add(images);
        SourceSets.SelectedItem = images;
    }

    private void AddImageDirectory(object sender,RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose image directory" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var images = ImageSet.FromDirectory(dialog.FolderName);
            imageSets.Add(images);
            SourceSets.SelectedItem = images;
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Add image directory"); }
    }

    private const string DatabaseFilter = "VisionKit image database|*.images.json";
    private async void OpenImageDatabase(object sender,RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = DatabaseFilter };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var source = await ImageSet.OpenDatabase(dialog.FileName);
            imageSets.Add(source);
            SourceSets.SelectedItem = source;
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Open image database"); }
    }

    private async void SaveImageDatabase(object sender,RoutedEventArgs e)
    {
        if (SourceSets.SelectedItem is not ImageSet source) return;
        var dialog = new SaveFileDialog { Filter = DatabaseFilter, DefaultExt = ".images.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { await source.SaveDatabase(dialog.FileName); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Save image database"); }
    }

    private void NewWorkspace(object sender,RoutedEventArgs e) => new MainWindow().Show();
    private Window? floatingHome;
    private Point tabDragOrigin;
    private TabItem? lastWorkTab;

    private void ShowHome(object sender,RoutedEventArgs e)
    {
        if (floatingHome != null)
        {
            if (floatingHome.WindowState == WindowState.Minimized) floatingHome.WindowState = WindowState.Normal;
            floatingHome.Activate();
            return;
        }
        HomeTab.Visibility = Visibility.Visible;
        HomeTab.IsSelected = true;
    }

    private void CloseHome(object sender,RoutedEventArgs e)
    {
        if (HomeTab.IsSelected) WorkspaceTabs.SelectedItem = lastWorkTab ?? ToolTab;
        HomeTab.Visibility = Visibility.Collapsed;
    }

    private void UndockHome(object sender,RoutedEventArgs e)
    {
        if (floatingHome != null) return;
        var content = (FrameworkElement)HomeTab.Content;
        CloseHome(sender,e);
        HomeTab.Content = null;
        var panel = new DockPanel();
        var dock = new Button { Content = "Dock Home", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(5) };
        DockPanel.SetDock(dock,Dock.Top);
        panel.Children.Add(dock);
        panel.Children.Add(content);
        panel.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled") { Source = WorkspaceBody });
        var window = new Window { Title = "Home | DBI VisionKit", Content = panel, Owner = this, DataContext = DataContext,
            Width = Math.Min(850,ActualWidth), Height = Math.Min(600,ActualHeight), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        floatingHome = window;
        window.Activated += (_,_) => RefreshRecentWorkspaces();
        window.Closed += (_,_) =>
        {
            panel.Children.Remove(content);
            HomeTab.Content = content;
            floatingHome = null;
        };
        dock.Click += (_,args) => { window.Close(); ShowHome(this,args); };
        window.Show();
    }

    private void UndockActiveBlock(object sender,RoutedEventArgs e)
    {
        if (WorkspaceTabs.SelectedItem is not TabItem { Tag: ToolBlockEditor editor } tab || !editor.EditorDock.IsEnabled) return;
        if (tab.Content is Button { Tag: Window existing })
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new Window { Owner = this, Title = $"{tab.Header} | DBI VisionKit", Width = Math.Min(1050,ActualWidth),
            Height = Math.Min(700,ActualHeight), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var activate = new Button { Content = $"Show {tab.Header}", Tag = window,
            HorizontalAlignment = HorizontalAlignment.Center,VerticalAlignment = VerticalAlignment.Center,Padding = new Thickness(10,4,10,4) };
        activate.Click += UndockActiveBlock;
        tab.Content = activate;
        var panel = new DockPanel();
        var dock = new Button { Content = "Dock ToolBlock", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(5) };
        dock.Click += (_,_) => window.Close();
        DockPanel.SetDock(dock,Dock.Top);
        panel.Children.Add(dock);
        panel.Children.Add(editor);
        panel.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled") { Source = WorkspaceBody });
        window.Content = panel;
        window.Activated += (_,_) => tab.IsSelected = true;
        window.PreviewKeyDown += (_,args) =>
        {
            if (args.Key != Key.F5 || Keyboard.Modifiers != ModifierKeys.Shift) return;
            args.Handled = true;
            if (!args.IsRepeat) StopPlayback();
        };
        window.Closed += (_,_) =>
        {
            panel.Children.Remove(editor);
            tab.Content = editor;
            if (tab.IsSelected)
            {
                WorkspaceTabs.SelectedIndex = -1;
                tab.IsSelected = true;
            }
        };
        window.Show();
    }

    private void StartTabDrag(object sender,MouseButtonEventArgs e)
    {
        var header = (TextBlock)sender;
        if (header.Tag is not TabItem tab) return;
        tab.IsSelected = true;
        tabDragOrigin = e.GetPosition(header);
        header.CaptureMouse();
        e.Handled = true;
    }

    private void MoveTabDrag(object sender,MouseEventArgs e)
    {
        var header = (TextBlock)sender;
        if (!header.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(header) - tabDragOrigin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (header.Tag is not TabItem tab) return;
        var screenPoint = header.PointToScreen(e.GetPosition(header));
        header.ReleaseMouseCapture();
        if (tab == HomeTab) UndockHome(sender,e);
        else UndockActiveBlock(sender,e);
        var window = tab == HomeTab ? floatingHome : (tab.Content as Button)?.Tag as Window;
        if (window == null) return;
        var source = PresentationSource.FromVisual(window);
        if (source?.CompositionTarget is {} target)
        {
            var pointer = target.TransformFromDevice.Transform(screenPoint);
            window.Left = pointer.X - Math.Clamp(tabDragOrigin.X,8,window.ActualWidth / 2);
            window.Top = pointer.Y - SystemParameters.CaptionHeight / 2;
        }
        if (Mouse.LeftButton == MouseButtonState.Pressed) window.DragMove();
        e.Handled = true;
    }

    private void EndTabDrag(object sender,MouseButtonEventArgs e) => ((TextBlock)sender).ReleaseMouseCapture();

    private async void LoadWorkspaceBlock(object sender,RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = ToolBlockEditor.Filter };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var editor = new ToolBlockEditor(imageSets);
            await editor.LoadBlock(dialog.FileName);
            editor.SelectInspectionTool();
            editor.SourceSet.SelectedItem = HomeTab.IsSelected ? HomeSource.SelectedItem : SourceSets.SelectedItem;
            AddEditorTab(editor);
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Load ToolBlock"); }
    }

    private void AddToolBlock(object sender, RoutedEventArgs e)
    {
        var editor = new ToolBlockEditor(imageSets);
        editor.SourceSet.SelectedItem = sender == HomeNewBlock ? HomeSource.SelectedItem : SourceSets.SelectedItem;
        AddEditorTab(editor);
    }

    private void RemoveActiveBlock(object sender,RoutedEventArgs e)
    {
        if (ActiveEditor is not {} editor || !editor.EditorDock.IsEnabled) return;
        if (MessageBox.Show(this,"Remove the selected ToolBlock? Links to its outputs will be disconnected.",
            "Remove ToolBlock",MessageBoxButton.YesNo,MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { RemoveEditor(editor); }
        catch (InvalidOperationException ex) { WorkspaceRunStatus.Text = ex.Message; }
    }

    internal void RemoveEditor(ToolBlockEditor editor)
    {
        var items = BlockList.Items.Cast<ListBoxItem>().ToArray();
        int index = Array.FindIndex(items,item => ReferenceEquals(((TabItem)item.Tag).Tag,editor));
        if (index < 0) return;
        if (items.Select(item => (ToolBlockEditor)((TabItem)item.Tag).Tag).Any(block => !block.EditorDock.IsEnabled))
            throw new InvalidOperationException("Wait for ToolBlock operations to finish.");
        var tab = (TabItem)items[index].Tag;
        if (tab.Content is Button { Tag: Window floating }) floating.Close();
        foreach (var item in items.Where((_,i) => i != index))
            ((ToolBlockEditor)((TabItem)item.Tag).Tag).RemoveBlockReference(index);
        editor.ResultsInvalidated -= InvalidateOperatorCycle;
        editor.PlaybackChanged -= RefreshPlayback;
        editor.HelpRequested -= ShowQuickStart;
        editor.PaletteRequested -= ShowToolPalette;
        editor.DetachFromWorkspace();
        InvalidateOperatorCycle();
        if (ReferenceEquals(lastWorkTab,tab)) lastWorkTab = null;
        BlockList.Items.Remove(items[index]);
        WorkspaceTabs.Items.Remove(tab);
        int sequence = 0;
        foreach (var item in BlockList.Items.Cast<ListBoxItem>())
        {
            var remaining = (TabItem)item.Tag;
            remaining.Header = ((ToolBlockEditor)remaining.Tag).BlockTitle(++sequence);
            item.Content = remaining.Header;
            if (remaining.Content is Button { Tag: Window window } button)
            {
                button.Content = $"Show {remaining.Header}";
                window.Title = $"{remaining.Header} | DBI VisionKit";
            }
        }
        blockCount = sequence;
        UpdateSidebar();
        RunWorkspaceButton.IsEnabled = sequence > 0;
        RepeatWorkspaceButton.IsEnabled = sequence > 0;
        WorkspaceRunStatus.Text = "";
    }

    private void AddEditorTab(ToolBlockEditor editor)
    {
        InvalidateOperatorCycle();
        editor.ResultsInvalidated += InvalidateOperatorCycle;
        editor.PlaybackChanged += RefreshPlayback;
        editor.HelpRequested += ShowQuickStart;
        editor.PaletteRequested += ShowToolPalette;
        editor.FocusInspection();
        editor.PaletteColumn.Width = new GridLength(0);
        editor.LocalPalettePanel.Visibility = Visibility.Collapsed;
        var tab = new TabItem { Header = editor.BlockTitle(++blockCount), Content = editor, Tag = editor,
            HeaderTemplate = (DataTemplate)FindResource("BlockTabHeader") };
        WorkspaceTabs.Items.Add(tab);
        var entry = new ListBoxItem { Content = tab.Header, Tag = tab };
        BlockList.Items.Add(entry);
        editor.InspectionExpanded += () =>
        {
            entry.Content = tab.Header = editor.BlockTitle(BlockList.Items.IndexOf(entry) + 1);
            ShowSidebar.IsChecked = true;
            UpdateSidebar();
        };
        RunWorkspaceButton.IsEnabled = true;
        RepeatWorkspaceButton.IsEnabled = true;
        WorkspaceTabs.SelectedItem = tab;
        UpdateSidebar();
        RefreshPlayback();
    }

    private const string WorkspaceFilter = "VisionKit workspace|*.workspace.json|JSON|*.json";
    private readonly RecentWorkspaces recentWorkspaces = new();

    private void RefreshRecentWorkspaces()
    {
        try
        {
            var entries = recentWorkspaces.Read();
            if (RecentList.ItemsSource is not RecentWorkspaces.Entry[] previous || !entries.SequenceEqual(previous))
                RecentList.ItemsSource = entries;
        }
        catch (Exception ex) when (IsHistoryError(ex)) { RecentList.ItemsSource = null; }
    }

    private static bool IsHistoryError(Exception ex) =>
        ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException;

    private void RememberWorkspace(string path)
    {
        try { recentWorkspaces.Remember(path); }
        catch (Exception ex) when (IsHistoryError(ex)) { WorkspaceRunStatus.Text = ex.Message; }
        RefreshRecentWorkspaces();
    }

    private async void OpenRecentWorkspace(object sender,RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is RecentWorkspaces.Entry entry)
            await OpenWorkspaceFile(entry.FilePath);
    }

    public static readonly RoutedUICommand SaveWorkspaceCommand = new("Save workspace","SaveWorkspace",typeof(MainWindow));
    public static readonly RoutedUICommand SaveWorkspaceAsCommand = new("Save workspace as","SaveWorkspaceAs",typeof(MainWindow));
    private WorkspaceDocument workspaceDocument = new();
    private readonly WorkspaceChangeTracker workspaceChanges = new();
    private bool closeApproved;
    private bool workspaceSaving;
    private void CanSaveWorkspace(object sender,CanExecuteRoutedEventArgs e) => e.CanExecute = WorkspaceBody?.IsEnabled == true && !workspaceSaving && !InOperatorMode;
    private async void SaveWorkspaceCommandExecuted(object sender,ExecutedRoutedEventArgs e) => await SaveWorkspaceFile(false);
    private async void SaveWorkspaceAsCommandExecuted(object sender,ExecutedRoutedEventArgs e) => await SaveWorkspaceFile(true);
    private async void SaveWorkspace(object sender, RoutedEventArgs e) => await SaveWorkspaceFile(false);
    private async void SaveWorkspaceAs(object sender, RoutedEventArgs e) => await SaveWorkspaceFile(true);

    private async void ConfirmWorkspaceClose(object? sender,CancelEventArgs e)
    {
        if (closeApproved) return;
        if (workspaceSaving || !WorkspaceBody.IsEnabled)
        {
            e.Cancel = true;
            WorkspaceRunStatus.Text = "Wait for the current workspace operation to finish.";
            return;
        }
        try
        {
            if (!workspaceChanges.HasChanges(CaptureWorkspace(ChangeReferencePath))) return;
            var answer = MessageBox.Show(this,"Save changes to this workspace before closing?", "Unsaved workspace",
                MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
            if (answer == MessageBoxResult.No) return;
            e.Cancel = true;
            if (answer != MessageBoxResult.Yes || !await SaveWorkspaceFile(false)) return;
            if (!workspaceChanges.HasChanges(CaptureWorkspace(ChangeReferencePath))) closeApproved = true;
            Close();
        }
        catch (Exception ex)
        {
            e.Cancel = true;
            MessageBox.Show(this,ex.Message,"Cannot close workspace");
        }
    }

    private StudioWorkspace CaptureWorkspace(string path)
    {
        var editors = WorkspaceTabs.Items.OfType<TabItem>().Select(t => t.Tag).OfType<ToolBlockEditor>();
        var selected = WorkspaceTabs.SelectedItem as TabItem;
        var savedTabs = WorkspaceTabs.Items.OfType<TabItem>().Where(tab => tab.Tag is not GigECamera).ToList();
        return StudioWorkspace.Capture(path,imageSets,editors,Math.Max(0,savedTabs.IndexOf(selected!)))
            with { Cameras = AcquisitionDevices.Items.Cast<GigECamera>().ToArray(), ActiveCamera = (selected?.Tag as GigECamera)?.Mac,
                CycleImageSets = CycleWorkspaceImages.IsChecked == true };
    }

    private string ChangeReferencePath => workspaceDocument.Path ?? Path.Combine(Path.GetTempPath(),"visionkit-untitled.workspace.json");

    private async Task<bool> SaveWorkspaceFile(bool saveAs)
    {
        if (workspaceSaving || !WorkspaceBody.IsEnabled) return false;
        var path = workspaceDocument.Path;
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog { Filter = WorkspaceFilter, DefaultExt = ".workspace.json", FileName = path ?? "" };
            if (dialog.ShowDialog(this) != true) return false;
            path = dialog.FileName;
        }
        workspaceSaving = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var state = CaptureWorkspace(path);
            await workspaceDocument.Save(state,path);
            workspaceChanges.MarkSaved(state);
            Title = $"{Path.GetFileName(path)} | DBI VisionKit";
            RememberWorkspace(path);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Save workspace"); return false; }
        finally { workspaceSaving = false; CommandManager.InvalidateRequerySuggested(); }
    }

    private async void OpenWorkspace(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = WorkspaceFilter };
        if (dialog.ShowDialog(this) != true) return;
        await OpenWorkspaceFile(dialog.FileName);
    }

    internal async Task<MainWindow?> OpenWorkspaceFile(string path)
    {
        MainWindow? opened = null;
        try
        {
            var document = new WorkspaceDocument();
            path = Path.GetFullPath(path);
            var state = await document.Open(path);
            opened = new MainWindow();
            opened.workspaceDocument = document;
            opened.CycleWorkspaceImages.IsChecked = state.CycleImageSets;
            foreach (var camera in state.Cameras ?? []) opened.AcquisitionDevices.Items.Add(camera);
            foreach (var source in state.ResolveSources(path)) opened.imageSets.Add(source);
            foreach (var camera in opened.imageSets.Select(source => source.Camera?.Device).OfType<GigECamera>())
            {
                if (!opened.AcquisitionDevices.Items.Cast<GigECamera>().Any(item =>
                    string.Equals(item.Mac,camera.Mac,StringComparison.OrdinalIgnoreCase)))
                    opened.AcquisitionDevices.Items.Add(camera);
            }
            foreach (var block in state.Blocks)
            {
                var editor = new ToolBlockEditor(opened.imageSets);
                editor.RestoreSession(block);
                foreach (var number in block.NumberLinks ?? [])
                {
                    var item = (ListBoxItem)opened.BlockList.Items[number.BlockIndex];
                    editor.LinkNumber((ToolBlockEditor)((TabItem)item.Tag).Tag,number);
                }
                foreach (var text in block.TextLinks ?? [])
                {
                    var item = (ListBoxItem)opened.BlockList.Items[text.BlockIndex];
                    editor.LinkText((ToolBlockEditor)((TabItem)item.Tag).Tag,text);
                }
                foreach (var pose in block.PoseLinks ?? [])
                {
                    var item = (ListBoxItem)opened.BlockList.Items[pose.BlockIndex];
                    editor.LinkPose((ToolBlockEditor)((TabItem)item.Tag).Tag,pose);
                }
                if (block.ImageLink is {} link)
                {
                    var item = (ListBoxItem)opened.BlockList.Items[link.BlockIndex];
                    editor.LinkImage((ToolBlockEditor)((TabItem)item.Tag).Tag,link);
                }
                opened.AddEditorTab(editor);
            }
            opened.WorkspaceTabs.SelectedIndex = Math.Clamp(state.ActiveTab,0,opened.WorkspaceTabs.Items.Count-1);
            if (opened.AcquisitionDevices.Items.Cast<GigECamera>().FirstOrDefault(camera => string.Equals(camera.Mac,state.ActiveCamera,StringComparison.OrdinalIgnoreCase)) is {} activeCamera)
                opened.ShowCameraSetup(activeCamera);
            opened.Title = $"{Path.GetFileName(path)} | DBI VisionKit";
            opened.workspaceChanges.MarkSaved(opened.CaptureWorkspace(path));
            opened.Show();
            opened.RememberWorkspace(path);
            return opened;
        }
        catch (Exception ex)
        {
            if (opened != null) { opened.closeApproved = true; opened.Close(); }
            RefreshRecentWorkspaces();
            MessageBox.Show(this,ex.Message,"Open workspace");
            return null;
        }
    }

    // Preview only guided checks backed by local files. Never start a camera on launch.
    internal async Task PreviewLocalInspection()
    {
        if (ActiveEditor == null) return;
        var editors = WorkspaceTabs.Items.OfType<TabItem>().Select(tab => tab.Tag).OfType<ToolBlockEditor>().ToArray();
        if (editors.Any(editor => !editor.FocusedInspection ||
            editor.SourceSet.SelectedItem is not ImageSet { Camera: null, Files.Count: > 0 })) return;
        foreach (var editor in editors) editor.ElectricMode.IsChecked = true;
        await StartWorkspace(false);
    }

    private void OpenGuide(object sender, RoutedEventArgs e) => ShowQuickStart(ActiveEditor?.SelectedTask);

    private async void ShowQuickStart(ToolBlockEditor.InspectionTask? task)
    {
        if (new QuickStartWindow(task) { Owner = this }.ShowDialog() == true)
            await OpenExample(task ?? ToolBlockEditor.InspectionTasks.Single(t => t.TypeId == "dbi.blob"),0);
    }

    private async void OpenCaliperSample(object sender,RoutedEventArgs e) =>
        await OpenSample("Caliper", "Caliper inspection", ["reference","shifted","lower","upper","wide","missing","single-edge","outside"]);

    private async void OpenFlangeSample(object sender,RoutedEventArgs e) =>
        await OpenSample("Flange", "Flange bore", InspectionExamples.FlangeFrames);

    private async void OpenHoleSample(object sender,RoutedEventArgs e) =>
        await OpenExample(ToolBlockEditor.InspectionTasks.Single(task => task.TypeId == "dbi.blob"),
            HomeSource.SelectedItem == null ? previewIndex : 0);

    private Task OpenExample(ToolBlockEditor.InspectionTask task,int index) =>
        ShowExampleWindow(task.Title,editor => InspectionExamples.Prepare(editor,task,index));

    private Task OpenSample(string sample, string title, string[] frames, int index = 0) =>
        ShowExampleWindow(title,async editor =>
        {
            var folder = Path.Combine(AppContext.BaseDirectory,"Samples",sample);
            await editor.LoadBlock(Path.Combine(folder,"part.vision.json"));
            editor.LoadImages(frames.Select(name => Path.Combine(folder,"images",name + ".png")).ToArray());
            editor.Steps.SelectedIndex = 2;
            editor.FramePicker.SelectedIndex = index;
        });

    private async Task ShowExampleWindow(string title,Func<ToolBlockEditor,Task> prepare)
    {
        MainWindow? opened = null;
        try
        {
            opened = new MainWindow();
            var editor = new ToolBlockEditor(opened.imageSets);
            await prepare(editor);
            opened.SourceSets.SelectedIndex = 0;
            opened.AddEditorTab(editor);
            opened.Title = $"{title} example | DBI VisionKit";
            opened.workspaceChanges.MarkSaved(opened.CaptureWorkspace(opened.ChangeReferencePath));
            opened.Show();
            await opened.StartWorkspace(false);
        }
        catch (Exception ex)
        {
            if (opened != null) { opened.closeApproved = true; opened.Close(); }
            MessageBox.Show(this,ex.Message,"Open sample workspace");
        }
    }

    private void OpenInspection(object sender, RoutedEventArgs e) =>
        new InspectionWindow { Owner = this }.ShowDialog();

    private MainViewModel? _viewModel;
    private Dictionary<Rectangle, int> _roiRectToId = new();

    public MainWindow()
    {
        InitializeComponent();
        HomeSource.ItemsSource = imageSets;
        InspectionTasks.ItemsSource = ToolBlockEditor.InspectionTasks;
        PreviewStrip.FrameSelected += index =>
        {
            previewIndex = index;
            RefreshHomePreview();
        };
        ChooseSourceStep(this,new RoutedEventArgs());
        UpdateSidebar();
        WorkspaceHistoryList.ItemsSource = workspaceHistory;
        ShowCycle(null);
        RefreshRecentWorkspaces();
        Activated += (_,_) => RefreshRecentWorkspaces();
        SourceSets.ItemsSource = new System.Windows.Data.ListCollectionView(imageSets)
            { Filter = item => item is ImageSet { Camera: null } };
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var assembly = typeof(MainWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString();
        VersionLabel.Text = $"VisionKit v{version}";
        _viewModel = App.ServiceProvider.GetRequiredService<MainViewModel>();
        DataContext = _viewModel;
        
        SourceImageContainer.SizeChanged += (_, _) => DrawAllRoiRectangles();
        SandboxOutput.SizeChanged += (_, _) => DrawSandboxResults();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.OriginalImage)) DrawAllRoiRectangles();
            if (e.PropertyName == nameof(MainViewModel.ProcessedImage)) DrawSandboxResults();
        };

        // Subscribe to RoiRegions changes to update display
        _viewModel.Parameters.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(_viewModel.Parameters.RoiRegions))
            {
                Dispatcher.Invoke(DrawAllRoiRectangles);
            }
        };
        workspaceChanges.MarkSaved(CaptureWorkspace(ChangeReferencePath));
        Closing += ConfirmWorkspaceClose;
    }

    // The bitmap contains the full-resolution marks. Redraw the outlines in
    // screen units so that they stay legible on a small monitor or a 4K frame.
    private void DrawSandboxResults()
    {
        SandboxBoxes.Data = SandboxMeasurement.Data = null;
        if (_viewModel?.ProcessedImage is not {} image || SandboxOutput.ActualWidth <= 0 || SandboxOutput.ActualHeight <= 0) return;
        double scale = Math.Min(SandboxOutput.ActualWidth / image.PixelWidth, SandboxOutput.ActualHeight / image.PixelHeight);
        double left = (SandboxOutput.ActualWidth - image.PixelWidth * scale) / 2;
        double top = (SandboxOutput.ActualHeight - image.PixelHeight * scale) / 2;
        Point ToView(Point pixel) => new(left + pixel.X * scale, top + pixel.Y * scale);
        var boxes = new StreamGeometry();
        using (var context = boxes.Open())
        {
            foreach (var shape in _viewModel.OverlayShapes)
            {
                if (shape.Type == ShapeType.Rectangle)
                {
                    if (shape.Corners is { Length: 4 } corners)
                    {
                        context.BeginFigure(ToView(corners[0]),false,true);
                        for (int i = 1; i < corners.Length; i++) context.LineTo(ToView(corners[i]),true,false);
                        continue;
                    }
                    var box = shape.Bounds;
                    context.BeginFigure(ToView(box.TopLeft),false,true);
                    context.LineTo(ToView(box.TopRight),true,false);
                    context.LineTo(ToView(box.BottomRight),true,false);
                    context.LineTo(ToView(box.BottomLeft),true,false);
                }
                else if (shape.Type == ShapeType.Line)
                {
                    var a = ToView(shape.StartPoint);
                    var b = ToView(shape.EndPoint);
                    var marks = new GeometryGroup();
                    marks.Children.Add(new LineGeometry(a,b));
                    marks.Children.Add(new EllipseGeometry(a,3,3));
                    marks.Children.Add(new EllipseGeometry(b,3,3));
                    marks.Freeze();
                    SandboxMeasurement.Data = marks;
                }
            }
        }
        boxes.Freeze();
        SandboxBoxes.Data = boxes;
    }

    private void SourceImageContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.OriginalImage == null || sender is not Grid container) return;

        var position = e.GetPosition(container);
        
        // Check if clicking on an existing ROI
        int clickedRoiId = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : GetRoiAtPoint(position);
        if (clickedRoiId > 0)
        {
            _viewModel.SelectRoi(clickedRoiId);
            DrawAllRoiRectangles(); // Redraw to show selection
            return;
        }

        // Start drawing new ROI
        if (!container.CaptureMouse()) return;
        container.Focus();
        _viewModel.StartRoiSelection(position, container.ActualWidth, container.ActualHeight);
        
        // Show drawing rectangle
        RoiRectangle.Visibility = Visibility.Visible;
        UpdateDrawingRectangle();
    }

    private void SourceImageContainer_MouseMove(object sender, MouseEventArgs e)
    {
        if (_viewModel == null || !_viewModel.IsDrawingRoi || sender is not Grid container) return;

        var position = e.GetPosition(container);
        _viewModel.UpdateRoiSelection(position, container.ActualWidth, container.ActualHeight);
        UpdateDrawingRectangle();
    }

    private void SourceImageContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.IsDrawingRoi != true || sender is not Grid container) return;

        _viewModel.UpdateRoiSelection(e.GetPosition(container),container.ActualWidth,container.ActualHeight);
        _viewModel.EndRoiSelection();
        container.ReleaseMouseCapture();
        
        // Hide drawing rectangle and redraw all saved ROIs
        RoiRectangle.Visibility = Visibility.Collapsed;
        DrawAllRoiRectangles();
    }

    private void CancelSandboxBox(object sender,RoutedEventArgs e)
    {
        if (_viewModel?.IsDrawingRoi != true) return;
        _viewModel.CancelRoiSelection();
        RoiRectangle.Visibility = Visibility.Collapsed;
        if (SourceImageContainer.IsMouseCaptured) SourceImageContainer.ReleaseMouseCapture();
    }

    /// <summary>
    /// Get ROI ID at canvas point (for click selection)
    /// </summary>
    private int GetRoiAtPoint(Point canvasPoint)
    {
        // A Shift-drag may have placed a smaller box on top of an older one.
        foreach (var kvp in _roiRectToId.Reverse())
        {
            var rect = kvp.Key;
            double left = Canvas.GetLeft(rect);
            double top = Canvas.GetTop(rect);
            
            if (canvasPoint.X >= left && canvasPoint.X <= left + rect.Width &&
                canvasPoint.Y >= top && canvasPoint.Y <= top + rect.Height)
            {
                return kvp.Value;
            }
        }
        return -1;
    }

    /// <summary>
    /// Update the current drawing rectangle (real-time feedback while dragging)
    /// </summary>
    private void UpdateDrawingRectangle()
    {
        if (_viewModel == null || _viewModel.OriginalImage == null) return;

        var roiRect = _viewModel.RoiRect;
        
        if (roiRect.Width > 0 && roiRect.Height > 0)
        {
            var (left, top, width, height) = ImageToCanvasRect(roiRect);
            
            Canvas.SetLeft(RoiRectangle, left);
            Canvas.SetTop(RoiRectangle, top);
            RoiRectangle.Width = width;
            RoiRectangle.Height = height;
            RoiRectangle.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Draw all saved ROI rectangles on canvas
    /// </summary>
    private void DrawAllRoiRectangles()
    {
        if (_viewModel == null) return;

        // Clear existing ROI rectangles (except the drawing rectangle)
        _roiRectToId.Clear();
        for (int i = RoiCanvas.Children.Count - 1; i >= 0; i--)
        {
            if (RoiCanvas.Children[i] != RoiRectangle)
            {
                RoiCanvas.Children.RemoveAt(i);
            }
        }

        if (_viewModel.OriginalImage == null) return;

        foreach (var roi in _viewModel.Parameters.RoiRegions)
        {
            var roiRect = new System.Windows.Rect(roi.X, roi.Y, roi.Width, roi.Height);
            var (left, top, width, height) = ImageToCanvasRect(roiRect);

            bool isSelected = roi.Id == _viewModel.SelectedRoiId;
            bool active = isSelected || !_viewModel.HasSelectedRoi && roi == _viewModel.Parameters.RoiRegions[0];

            // Create rectangle
            var rect = new Rectangle
            {
                Width = width,
                Height = height,
                Stroke = active ? Brushes.DeepSkyBlue : Brushes.LightSteelBlue,
                StrokeThickness = active ? 2.5 : 1.5,
                StrokeDashArray = active ? null : new DoubleCollection { 4,3 },
                Fill = new SolidColorBrush(Color.FromArgb(active ? (byte)35 : (byte)12, 0, 178, 255)),
                Cursor = Cursors.Hand
            };
            
            // Store mapping for click detection
            _roiRectToId[rect] = roi.Id;

            Canvas.SetLeft(rect, left);
            Canvas.SetTop(rect, top);
            RoiCanvas.Children.Add(rect);

            // Add label with delete button if selected
            var labelPanel = new StackPanel { Orientation = Orientation.Horizontal };
            
            labelPanel.Children.Add(new TextBlock
            {
                Text = roi.Name,
                Foreground = Brushes.White,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (isSelected)
            {
                var deleteBtn = new Button
                {
                    Content = "X",
                    Width = 18,
                    Height = 18,
                    Margin = new Thickness(5, 0, 0, 0),
                    Background = new SolidColorBrush(Colors.Red),
                    Foreground = Brushes.White,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Cursor = Cursors.Hand
                };
                deleteBtn.Click += (s, e) =>
                {
                    _viewModel.DeleteSelectedRoiCommand.Execute(null);
                    DrawAllRoiRectangles();
                };
                labelPanel.Children.Add(deleteBtn);
            }

            var label = new Border
            {
                Background = active ? Brushes.RoyalBlue : Brushes.SlateGray,
                Padding = new Thickness(4, 2, 4, 2),
                Child = labelPanel
            };

            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, Math.Max(0,top - 22));
            RoiCanvas.Children.Add(label);
        }
    }

    /// <summary>
    /// Convert image coordinates to canvas coordinates
    /// </summary>
    private (double left, double top, double width, double height) ImageToCanvasRect(System.Windows.Rect imageRect)
    {
        if (_viewModel?.OriginalImage == null)
            return (0, 0, 0, 0);

        double imageWidth = _viewModel.OriginalImage.PixelWidth;
        double imageHeight = _viewModel.OriginalImage.PixelHeight;
        double canvasWidth = SourceImageContainer.ActualWidth;
        double canvasHeight = SourceImageContainer.ActualHeight;

        // Calculate uniform scale
        double scale = Math.Min(canvasWidth / imageWidth, canvasHeight / imageHeight);

        // Calculate offset (letterboxing)
        double offsetX = (canvasWidth - imageWidth * scale) / 2;
        double offsetY = (canvasHeight - imageHeight * scale) / 2;

        return (
            imageRect.X * scale + offsetX,
            imageRect.Y * scale + offsetY,
            imageRect.Width * scale,
            imageRect.Height * scale
        );
    }
}
