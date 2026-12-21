using System.Windows;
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
        new("dbi.barcode", "Read a barcode or QR code", "Barcode   /   Decode the label on a part.",
            "Run tool to decode the image. Draw a region to limit the search to one label."),
        new("dbi.ocr", "Read printed text", "OCR   /   Extract a lot number or date.",
            "Draw a region around the printed text, select the language, then run the tool."),
        new("dbi.blob", "Count objects", "Blob   /   Separate objects by brightness and area.",
            "Draw the inspection region. Adjust the threshold and area range, then run the tool to check the count."),
        new("dbi.caliper.center", "Measure a width or gap", "Caliper   /   Measure between two edges in pixels.",
            "Draw a region across both edges. Set the scan direction and contrast, then run the tool."),
        new("dbi.locate", "Find a matching part", "Pattern locator   /   Find a taught shape.",
            "Draw a region around the reference pattern to teach it, then set the search region and run the tool."),
        new("dbi.appearance", "Learn normal appearance", "Compare aligned parts with known-good images.",
            "Draw a region, then use Auto Tune with at least two OK images. Inspect the heatmap on independent parts."),
        new("dbi.histogram", "Check brightness", "Histogram   /   Measure intensity within a region.",
            "Draw a rectangle or polygon, then run the tool to inspect the intensity values."),
        new("dbi.image.colorrange", "Detect color", "Color range   /   Keep pixels within a sampled color range.",
            "Click Draw ROI and drag over the target color to sample its range, then run the tool to see the color mask.")
    ];

    internal event Action? InspectionExpanded;
    internal bool FocusedInspection => AdvancedSetup.Visibility == Visibility.Visible;

    internal void FocusInspection()
    {
        if (!IsSingleInspection || !ReferenceEquals(Steps.SelectedItem,recipe.Nodes[^1])) return;
        SetupTab.IsSelected = true;
        AdvancedSetup.Visibility = Visibility.Visible;
        BlockCommands.Visibility = SequencePanel.Visibility = SequenceSplitter.Visibility =
            InputSection.Visibility = OutputsTab.Visibility = Visibility.Collapsed;
        ArrangeWorkArea(WorkArea.ActualWidth);
    }

    private void ExpandInspection(object sender, RoutedEventArgs e) => ShowSequence();

    internal void ShowSequence()
    {
        if (!FocusedInspection) return;
        SetPanelsHidden(false);
        AdvancedSetup.Visibility = Visibility.Collapsed;
        BlockCommands.Visibility = SequencePanel.Visibility = SequenceSplitter.Visibility =
            InputSection.Visibility = OutputsTab.Visibility = Visibility.Visible;
        ArrangeWorkArea(WorkArea.ActualWidth);
        InspectionExpanded?.Invoke();
    }

    internal string BlockTitle(int index) => FocusedInspection
        ? $"{index}   /   {InspectionTasks.First(t => t.TypeId == recipe.Nodes[^1].TypeId).Title}"
        : $"ToolBlock {index}";

    private bool IsSingleInspection =>
        recipe.Nodes.Count is 2 or 3 && recipe.Nodes[0].TypeId == "dbi.frame" &&
        InspectionTasks.Any(task => task.TypeId == recipe.Nodes[^1].TypeId) &&
        (recipe.Nodes.Count == 2 || recipe.Nodes[1].TypeId == "dbi.input.pose") &&
        Describe(recipe.Nodes[^1]).Inputs.Where(input => input.Required).All(input =>
            recipe.Links.Any(link => link.ToNode == recipe.Nodes[^1].Id && link.ToPort == input.Id));

    internal void ConfigureInspection(InspectionTask task)
    {
        if (recipe.Nodes.Count != 1 || recipe.Nodes[0].TypeId != "dbi.frame")
            throw new InvalidOperationException("Start an inspection in an empty block.");

        string id = task.TypeId.StartsWith("dbi.image.",StringComparison.Ordinal)
            ? task.TypeId["dbi.image.".Length..] : task.TypeId.Split('.')[1];
        var tool = NewTool(id,task.TypeId);
        recipe.Links.Add(new RecipeLink(recipe.Nodes[0].Id,"frame",tool.Id,"frame"));
        if (task.TypeId == "dbi.caliper.center")
        {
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
