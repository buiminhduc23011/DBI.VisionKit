using System.Windows;
using System.Windows.Controls;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    internal sealed record InspectionTask(string TypeId, string Title, string Description, string Hint)
    {
        public System.Windows.Media.Geometry Icon { get; } = new PaletteEntry(Title,TypeId).Icon;
    }

    internal static readonly InspectionTask[] InspectionTasks =
    [
        new("dbi.blob", "Count objects", "Teach one object and count similar ones",
            "Select Teach object, then drag a box around one whole object on a plain background. Draw area limits where to count."),
        new("dbi.caliper.center", "Measure a gap", "Width between two edges in pixels",
            "Drag a narrow box across both edges. Pick the scan direction, then run to see the distance in yellow."),
        new("dbi.barcode", "Read barcode or QR", "Decode a product label",
            "Include a clear margin around the code. Run to see the decoded value and its position if available."),
        new("dbi.ocr", "Read printed text", "Read Vietnamese, English or printed codes",
            "Drag around the complete text, including accents. Leave a small margin. Select Single line if a line is missed."),
        new("dbi.locate", "Find a part", "Match a reference pattern",
            "Drag around a distinctive feature to teach a pattern. Optionally limit the search area, then run to locate the part."),
        new("dbi.image.colorrange", "Detect color", "Identify a color and find matching pixels",
            "Drag inside the color to see its name, RGB and HEX. The blue box samples the color. Green shows matches across the image."),
        new("dbi.histogram", "Check brightness", "Measure intensity in an area",
            "Use the full image or draw a box or polygon. Run to see mean intensity and the histogram."),
        new("dbi.appearance", "Check appearance", "Compare against good parts",
            "Use Auto Tune with at least two aligned OK images, then check other parts for changed areas.")
    ];

    internal event Action? InspectionExpanded;
    internal event Action<InspectionTask>? HelpRequested;
    internal InspectionTask? SelectedTask => Steps.SelectedItem is RecipeNode node
        ? InspectionTasks.FirstOrDefault(task => task.TypeId == node.TypeId) : null;

    private void HelpClick(object sender,RoutedEventArgs e)
    {
        if (SelectedTask is {} task) HelpRequested?.Invoke(task);
    }

    internal bool FocusedInspection => AdvancedSetup.Visibility == Visibility.Visible;

    internal void FocusInspection()
    {
        if (InspectionNode is not { } tool || !ReferenceEquals(Steps.SelectedItem,tool)) return;
        SetupTab.IsSelected = true;
        AdvancedSetup.Visibility = InspectionPanel.Visibility = Visibility.Visible;
        Inspector.Tag = "SingleView";
        InspectorColumn.Width = new GridLength(348);
        Inspector.FontSize = 13;
        ImageRecords.Visibility = Visibility.Collapsed;
        ImageRecords.SelectedItem = SelectedStep;
        OverlayLegend.Visibility = Visibility.Visible;
        BoxGuide.MinHeight = 40;
        InspectionTitle.Text = InspectionTasks.Single(task => task.TypeId == tool.TypeId).Title;
        UpdateRuleSummary();
        ToolName.Visibility = RunToolButton.Visibility = GuidedSetup.Visibility =
            JsonParameters.Visibility = HintPanel.Visibility = ToolSettingsActions.Visibility = Visibility.Collapsed;
        BlockCommands.Visibility = SequencePanel.Visibility = SequenceSplitter.Visibility =
            InputSection.Visibility = OutputsTab.Visibility = Visibility.Collapsed;
        SetPanelsHidden(true);
        PanelToggle.Content = "Show details";
        ArrangeWorkArea(WorkArea.ActualWidth);
        BuildFields(Steps.SelectedItem as RecipeNode);
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
        UpdateImageStrip();
    }

    private void ReturnToInspection(object sender, RoutedEventArgs e)
    {
        if (InspectionNode is not { } tool) return;
        Steps.SelectedItem = tool;
        FocusInspection();
        InspectionExpanded?.Invoke();
    }

    private void ExpandInspection(object sender, RoutedEventArgs e) => ShowSequence();

    internal void ShowSequence()
    {
        if (!FocusedInspection) return;
        AdvancedSetup.Visibility = InspectionPanel.Visibility = RulePanel.Visibility = Visibility.Collapsed;
        if (Steps.SelectedItem is RecipeNode { TypeId: "dbi.blob" }) SettingsPanel.Visibility = Visibility.Visible;
        BoxGuide.MinHeight = 0;
        ImageRecords.Visibility = Visibility.Visible;
        OverlayLegend.Visibility = Visibility.Collapsed;
        Inspector.Tag = null;
        InspectorColumn.Width = new GridLength(300);
        Inspector.ClearValue(FontSizeProperty);
        ToolName.Visibility = RunToolButton.Visibility = JsonParameters.Visibility = Visibility.Visible;
        ToolSettingsActions.Visibility = SettingsPanel.Visibility;
        HintPanel.Visibility = SetupHint.Visibility;
        GuidedSetup.Visibility = IsSingleInspection ? Visibility.Visible : Visibility.Collapsed;
        BlockCommands.Visibility = SequencePanel.Visibility = SequenceSplitter.Visibility =
            InputSection.Visibility = OutputsTab.Visibility = Visibility.Visible;
        SetPanelsHidden(false);
        PanelToggle.Content = "Hide panels";
        ArrangeWorkArea(WorkArea.ActualWidth);
        BuildFields(Steps.SelectedItem as RecipeNode);
        DrawRunRegion(Steps.SelectedItem as RecipeNode);
        UpdateImageStrip();
        InspectionExpanded?.Invoke();
    }

    private void GroupInspectionSettings()
    {
        // Share the actual controls and draft with the sequence editor. Keep
        // connections, file operations and raw JSON in the advanced view.
        foreach (FrameworkElement element in Fields.Children.Cast<FrameworkElement>().ToArray())
        {
            var field = element is Label { Target: FrameworkElement input } ? input : element;
            if (field.Tag is "OcrLanguage" or "TextLayout" or "EnhanceText" or "MainColorOnly") continue;
            if (Steps.SelectedItem is RecipeNode { TypeId: "dbi.ocr" } && field.Tag is "ThresholdValue" or "ReaderPolarity" or "Language")
            {
                Fields.Children.Remove(element);
                ExtraFields.Children.Add(element);
                continue;
            }
            if (field.Tag is "ThresholdValue" or "BlobPolarity" or "MinArea" or "MaxArea" or "Direction" or
                "MinimumContrast" or "FirstPolarity" or "SecondPolarity" or "Language" or "ReaderPolarity" or
                "Threshold" or "AngleLimit" or "BinMode" or "NumBins" or "SampleTolerance" or "NoiseMargin" or "DefectCells")
                continue;
            Fields.Children.Remove(element);
            ExtraFields.Children.Add(element);
        }
        if (ExtraFields.Children.Count == 0) return;
        ArrangeFields(ExtraFields);
        MoreParameters.Visibility = Visibility.Visible;
    }

    private void UpdateImageStrip()
    {
        FrameNavigation.Visibility = FocusedInspection && !shortArea ? Visibility.Collapsed : Visibility.Visible;
        if (!FocusedInspection || shortArea || imageLink != null || SourceSet.SelectedItem is not ImageSet { Camera: null } source)
        {
            ImageStrip.ShowFrame(null,0);
            return;
        }
        ImageStrip.ShowFrame(source.Files,frameIndex);
        foreach (var row in imageResults) ImageStrip.SetOutcome(row.Index,row.Outcome);
    }

    internal string BlockTitle(int index) => FocusedInspection
        ? $"{index}   /   {InspectionTitle.Text}"
        : $"ToolBlock {index}";

    private bool IsSingleInspection => InspectionNode != null;

    internal void SelectInspectionTool()
    {
        // A ToolBlock file has no saved selection. Prefer the measuring tool over a blank source.
        var tool = InspectionNode ?? recipe.Nodes.LastOrDefault(node => InspectionTasks.Any(task => task.TypeId == node.TypeId));
        if (tool != null) Steps.SelectedItem = tool;
    }

    private RecipeNode? InspectionNode
    {
        get
        {
            if (recipe.Nodes.Count is < 2 or > 4 || recipe.Nodes[0].TypeId != "dbi.frame") return null;
            var count = recipe.Nodes.Count - (RuleNode == null ? 0 : 1);
            if (count != 2 && !(count == 3 && recipe.Nodes[1].TypeId == "dbi.input.pose")) return null;
            var tool = recipe.Nodes[count-1];
            return InspectionTasks.Any(task => task.TypeId == tool.TypeId) &&
                Describe(tool).Inputs.Where(input => input.Required).All(input =>
                    recipe.Links.Any(link => link.ToNode == tool.Id && link.ToPort == input.Id)) ? tool : null;
        }
    }
    private RecipeNode? initialScan;

    // For a new measurement propose a visible, centered box once, when the
    // source dimensions are known. Leave saved or manually edited scans alone.
    private void PlaceInitialScan()
    {
        if (initialScan is not {} tool || !ReferenceEquals(Steps.SelectedItem,tool) || Preview.Source == null) return;
        initialScan = null;
        if (drafts.ContainsKey(tool.Id)) return;
        int width = (int)Surface.Width, height = (int)Surface.Height;
        int span = Math.Min(width,Math.Max(40,width / 3)), strip = Math.Min(height,Math.Max(10,height / 16));
        TeachRegion(new((width - span)/2,(height - strip)/2,span,strip));
    }

    internal void ConfigureInspection(InspectionTask task)
    {
        if (recipe.Nodes.Count != 1 || recipe.Nodes[0].TypeId != "dbi.frame")
            throw new InvalidOperationException("Start an inspection in an empty block.");

        string id = task.TypeId.StartsWith("dbi.image.",StringComparison.Ordinal)
            ? task.TypeId["dbi.image.".Length..] : task.TypeId.Split('.')[1];
        var tool = NewTool(id,task.TypeId);
        if (task.TypeId == "dbi.image.colorrange")
            tool = tool with { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(new ColorRangeSettings { MainColorOnly = true }) };
        if (task.TypeId == "dbi.blob") newCounter = tool;
        recipe.Links.Add(new RecipeLink(recipe.Nodes[0].Id,"frame",tool.Id,"frame"));
        if (task.TypeId == "dbi.caliper.center")
        {
            initialScan = tool;
            // A fixed camera needs only the identity pose for measurements in image pixels.
            var origin = NewTool("origin","dbi.input.pose");
            recipe.Nodes.Add(origin);
            recipe.Links.Add(new RecipeLink(origin.Id,"value",tool.Id,"pose"));
        }
        recipe.Nodes.Add(tool);
        Refresh(tool);
        SetupTab.IsSelected = true;
    }
}
