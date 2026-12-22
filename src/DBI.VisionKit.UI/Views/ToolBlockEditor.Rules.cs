using System.IO;
using System.Text.Json;
using System.Windows;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    // Only manage a terminal, private verdict. Leave shared outputs and custom wiring to Advanced setup.
    private RecipeNode? RuleNode
    {
        get
        {
            if (recipe.Nodes.Count < 3) return null;
            var node = recipe.Nodes[^1];
            var tool = recipe.Nodes[^2];
            var rule = InspectionRule.For(tool.TypeId);
            return rule != null && node.TypeId == rule.DecisionType &&
                recipe.Links.Contains(new(tool.Id,rule.Output,node.Id,rule.Input)) &&
                recipe.Links.Count(l => l.ToNode == node.Id) == 1 &&
                !recipe.Links.Any(l => l.FromNode == node.Id) &&
                !recipe.Outputs.Any(o => o.FromNode == node.Id) ? node : null;
        }
    }

    private JsonElement? ReadRule()
    {
        if (RuleNode is not { } node) return null;
        var current = drafts.TryGetValue(node.Id,out var draft)
            ? JsonSerializer.Deserialize<JsonElement>(draft) : node.Parameters;
        CaliperInspection.ValidateToolSettings(recipe,node with { Parameters = current });
        return current;
    }

    private void UpdateRuleSummary()
    {
        if (InspectionNode is not { } tool || InspectionRule.For(tool.TypeId) is not { } rule)
        {
            RulePanel.Visibility = Visibility.Collapsed;
            return;
        }
        RulePanel.Visibility = Visibility.Visible;
        RuleButton.Content = RuleNode == null ? "Add OK / NG rule" : "Edit OK / NG rule";
        try
        {
            RuleDescription.Text = ReadRule() is { } current ? rule.Describe(current) : $"Optional · {rule.Metric}";
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            RuleDescription.Text = "Fix the rule in Advanced setup.";
        }
    }

    private void EditRule(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (InspectionNode is not { } tool || InspectionRule.For(tool.TypeId) is not { } rule) return;
        var dialog = new InspectionRuleWindow(rule,ReadRule()) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) ApplyInspectionRule(dialog.Result);
    });

    internal void ApplyInspectionRule(JsonElement? settings)
    {
        if (InspectionNode is not { } tool || InspectionRule.For(tool.TypeId) is not { } rule)
            throw new InvalidOperationException("Select a supported inspection first.");
        var existing = RuleNode;
        if (settings != null)
        {
            var decision = new RecipeNode(existing?.Id ?? AvailableId("accept"),rule.DecisionType) { Parameters = settings };
            CaliperInspection.ValidateToolSettings(recipe,decision);
            if (existing == null)
            {
                recipe.Nodes.Add(decision);
                recipe.Links.Add(new(tool.Id,rule.Output,decision.Id,rule.Input));
            }
            else recipe.Nodes[^1] = decision;
        }
        else
        {
            if (existing == null) return;
            recipe.Links.RemoveAll(link => link.ToNode == existing.Id);
            recipe.Nodes.Remove(existing);
        }
        if (existing != null) drafts.Remove(existing.Id);
        var auto = ElectricMode.IsChecked;
        var sample = referenceBox;
        Refresh(tool);
        referenceBox = sample;
        DrawRunRegion(tool);
        if (FocusedInspection) UpdateRuleSummary();
        ElectricMode.IsChecked = auto;
        ScheduleElectricRun();
    }
}
