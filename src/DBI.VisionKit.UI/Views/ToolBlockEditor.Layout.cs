using System.Windows;
using System.Windows.Controls;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    internal sealed record PaletteEntry(string Label, string TypeId)
    {
        public string Group => TypeId switch
        {
            "dbi.frame" or "dbi.input.number" or "dbi.input.text" or "dbi.input.pose" => "Inputs",
            "dbi.appearance" or "dbi.blob" or "dbi.histogram" or "dbi.blob.point" => "Analysis",
            "dbi.locate" or "dbi.fixture" or "dbi.pose.offset" or "dbi.pose.point" or "dbi.calibration.planar" => "Location & calibration",
            "dbi.ocr" or "dbi.barcode" => "Identification",
            "dbi.image.threshold" or "dbi.image.smooth" or "dbi.image.morphology" or "dbi.image.channel" or "dbi.image.colorrange" => "Image processing",
            "dbi.compare.text" or "dbi.tolerance.number" or "dbi.tolerance.px" or "dbi.tolerance.mm" or "dbi.tolerance.part" => "Decisions",
            _ => "Measurement"
        };

        public System.Windows.Media.Geometry Icon => TypeId switch
        {
            "dbi.frame" => FluentIcons.Image,
            "dbi.input.text" => FluentIcons.DocumentText,
            "dbi.input.number" => FluentIcons.NumberSymbol,
            "dbi.blob.point" or "dbi.pose.point" or "dbi.input.pose" => FluentIcons.Location,
            "dbi.image.smooth" or "dbi.image.threshold" => FluentIcons.Filter,
            "dbi.image.colorrange" or "dbi.image.channel" => FluentIcons.Color,
            "dbi.distance.pixel" or "dbi.distance.fixture" or "dbi.distance.calibrated" => FluentIcons.Resize,
            "dbi.ocr" => FluentIcons.ScanText,
            "dbi.barcode" => FluentIcons.BarcodeScanner,
            "dbi.histogram" => FluentIcons.DataHistogram,
            "dbi.appearance" => FluentIcons.Eye,
            _ => Group switch
            {
                "Inputs" => FluentIcons.ArrowEnter,
                "Analysis" => FluentIcons.Shapes,
                "Location & calibration" => FluentIcons.Target,
                "Image processing" => FluentIcons.ImageEdit,
                "Decisions" => FluentIcons.CheckmarkCircle,
                _ => FluentIcons.Ruler
            }
        };

        public bool Matches(string text) => Label.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            Group.Contains(text, StringComparison.OrdinalIgnoreCase) || TypeId.Contains(text, StringComparison.OrdinalIgnoreCase);

        public override string ToString() => $"PaletteEntry {{ Label = {Label}, TypeId = {TypeId} }}";
    }

    private bool panelsHidden;
    private bool shortArea;
    private GridLength imageHeight = new(1,GridUnitType.Star);
    private GridLength resultsHeight = new(0.43,GridUnitType.Star);

    private void BlockFilesClick(object sender,RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private void RequestPalette(object sender,RoutedEventArgs e)
    {
        if (PaletteRequested != null) PaletteRequested();
        else Palette.Focus();
    }

    private void QuickSelected(object sender,SelectionChangedEventArgs e)
    {
        if (QuickList.SelectedItem is not RecipeNode node) return;
        if (panelsHidden && !ReferenceEquals(Steps.SelectedItem,node) && Steps.Items.Contains(node))
            Steps.SelectedItem = node;
        if (panelsHidden) QuickList.ScrollIntoView(node);
    }

    private void TogglePanels(object sender,RoutedEventArgs e) => SetPanelsHidden(!panelsHidden);

    private void SetPanelsHidden(bool hide)
    {
        if (hide == panelsHidden) return;
        if (hide)
        {
            imageHeight = ImageRow.Height;
            resultsHeight = ResultsRow.Height;
        }
        panelsHidden = hide;
        ImageRow.Height = hide ? new GridLength(1,GridUnitType.Star) : imageHeight;
        ResultsRow.MinHeight = hide ? 0 : 116;
        ResultsRow.Height = hide ? GridLength.Auto : resultsHeight;
        DividerRow.Height = new GridLength(hide ? 0 : 4);
        Diagnostics.Visibility = ResultsSplitter.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        PanelToggle.Content = (hide ? "Show " : "Hide ") + (FocusedInspection ? "details" : "panels");
        ArrangeWorkArea(WorkArea.ActualWidth);
    }

    private void WorkAreaResized(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0 && shortArea != (e.NewSize.Height < 450))
        {
            shortArea = e.NewSize.Height < 450;
            InputsPanel.IsExpanded = !shortArea;
            if (!FocusedInspection || shortArea) SetPanelsHidden(shortArea);
            UpdateImageStrip();
        }
        ArrangeWorkArea(e.NewSize.Width);
    }

    private void ArrangeWorkArea(double width)
    {
        // On compact displays the sequence shares the lower row with run records.
        bool compact = !panelsHidden && !FocusedInspection && width < 840;
        bool fullImage = panelsHidden || compact || FocusedInspection;
        SequencePanel.Visibility = SequenceSplitter.Visibility = panelsHidden || FocusedInspection ? Visibility.Collapsed : Visibility.Visible;
        QuickSteps.Visibility = panelsHidden && !FocusedInspection ? Visibility.Visible : Visibility.Collapsed;
        if (panelsHidden && QuickList.SelectedItem != null) QuickList.ScrollIntoView(QuickList.SelectedItem);
        if (compact != (Grid.GetRow(SequencePanel) == 2)) EditCommands.IsExpanded = !compact;
        Grid.SetRow(SequencePanel, compact ? 2 : 0);
        Grid.SetRowSpan(SequencePanel, compact ? 1 : 3);
        Grid.SetRow(SequenceSplitter, compact ? 2 : 0);
        Grid.SetRowSpan(SequenceSplitter, compact ? 1 : 3);
        Grid.SetColumn(ImagePanel, fullImage ? 0 : 2);
        Grid.SetColumnSpan(ImagePanel, fullImage ? 3 : 1);
        Grid.SetRowSpan(Inspector, compact ? 1 : 3);
        Grid.SetRowSpan(InspectorSplitter, compact ? 1 : 3);
        Grid.SetColumn(ResultsSplitter, fullImage ? 0 : 2);
        Grid.SetColumnSpan(ResultsSplitter, compact ? 5 : FocusedInspection ? 3 : 1);
        Grid.SetColumn(Diagnostics, FocusedInspection ? 0 : 2);
        Grid.SetColumnSpan(Diagnostics, fullImage ? 3 : 1);
        SequenceColumn.MaxWidth = Math.Clamp(width * 0.27, 175, 380);
        InspectorColumn.MaxWidth = Math.Max(230, width - (fullImage ? 290 : SequenceColumn.MaxWidth + 310));
    }

    private void RecordSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Records.SelectedItem is not RunRecord record) return;
        var step = recipe.Nodes.FirstOrDefault(node => node.Id == record.Step);
        if (step == null) return;
        Steps.SelectedItem = step;
        Steps.ScrollIntoView(step);
        ImageRecords.SelectedItem = SelectedStep;
        ImageTab.IsSelected = true;
        SetupTab.IsSelected = true;
    }

    // Keep generated controls in their original logical order for tab navigation and automation.
    private static void ArrangeFields(Grid panel)
    {
        panel.RowDefinitions.Clear();
        panel.ColumnDefinitions.Clear();
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int index = 0; index < panel.Children.Count; index++)
        {
            var control = panel.Children[index];
            int row = panel.RowDefinitions.Count;
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(control, row);
            if (control is Label { Target: FrameworkElement input } && index + 1 < panel.Children.Count &&
                panel.Children[index + 1] == input)
            {
                ((Label)control).SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = input });
                Grid.SetColumn(input, 1);
                Grid.SetRow(input, row);
                input.Margin = new Thickness(1, 2, 1, 2);
                index++;
            }
            else Grid.SetColumnSpan(control, 2);
        }
    }
}
