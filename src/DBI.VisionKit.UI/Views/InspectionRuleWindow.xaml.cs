using System.IO;
using System.Text.Json;
using System.Windows;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class InspectionRuleWindow : Window
{
    private readonly InspectionRule rule;
    internal JsonElement? Result { get; private set; }

    internal InspectionRuleWindow(InspectionRule rule, JsonElement? current)
    {
        InitializeComponent();
        this.rule = rule;
        Heading.Text = rule.Metric;
        Instructions.Text = rule.IsText
            ? "A successful read is OK when the text matches. A different value is NG."
            : "A result inside these limits is OK, including both endpoints. Use the same number twice for an exact match.";
        RemoveRule.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        LimitsPanel.Visibility = rule.IsText ? Visibility.Collapsed : Visibility.Visible;
        TextPanel.Visibility = rule.IsText ? Visibility.Visible : Visibility.Collapsed;
        if (rule.IsText)
        {
            if (current?.Deserialize<TextCompareSettings>() is { } settings)
            {
                Expected.Text = settings.Expected;
                IgnoreCase.IsChecked = settings.IgnoreCase;
            }
            Loaded += (_,_) => Expected.Focus();
        }
        else
        {
            if (current?.Deserialize<Limits>() is { } limits)
            {
                Minimum.Text = limits.Minimum.ToString();
                Maximum.Text = limits.Maximum.ToString();
            }
            Loaded += (_,_) => Minimum.Focus();
        }
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        try
        {
            Result = rule.Parse(Minimum.Text,Maximum.Text,Expected.Text,IgnoreCase.IsChecked == true);
            DialogResult = true;
        }
        catch (InvalidDataException error)
        {
            ErrorText.Text = error.Message;
        }
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = true;
    }
}
