using System.IO;
using System.Text.Json;
using System.Windows;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

public partial class ToolBlockEditor
{
    private readonly Dictionary<(string Id,string Hash),string> corrections = new();

    private void QueueCorrection(object sender,RoutedEventArgs e) => Try(() =>
    {
        if (Steps.SelectedItem is not RecipeNode node || AutoTuneButton.Visibility != Visibility.Visible ||
            SetResults.SelectedItem is not ImageRun row || SourceSet.SelectedItem is not ImageSet { Camera: null } set ||
            imageLink != null || row.Index >= set.Files.Count)
            throw new InvalidDataException("Choose a local image result and a tool that supports Auto Tune.");
        var key = (node.Id,TeachingFile.HashOf(set.Files[row.Index]));
        string label = (string)((System.Windows.Controls.MenuItem)sender).Tag;
        if (label == "Ignore") corrections.Remove(key);
        else corrections[key] = label;
        Status.Text = label == "Ignore" ? "Removed queued label." :
            $"Queued {row.FileName} as {label} for {node.Id}. Open Auto Tune to review before closing this workspace.";
    });

    private void AutoTuneClick(object sender,RoutedEventArgs e) => OpenTeaching();

    internal InspectionTuner CreateTuner()
    {
        if (objectSample != null) throw new InvalidDataException("Clear the object sample before using Auto Tune.");
        if (Steps.SelectedItem is not RecipeNode node || imageLink != null)
            throw new InvalidDataException("Select a tool and use a local image set for teaching.");
        var snapshot = Snapshot(node.Id);
        if (ResolveNumberInputs(snapshot).Count + ResolvePoseInputs(snapshot).Count + ResolveTextInputs(snapshot).Count != 0)
            throw new InvalidDataException("Teaching requires self-contained ToolBlock inputs.");
        return new InspectionTuner(snapshot,node.Id);
    }

    internal void OpenTeaching() => Try(() =>
    {
        if (objectSample != null) throw new InvalidDataException("Clear the object sample before using Auto Tune.");
        if (Steps.SelectedItem is not RecipeNode node || imageLink != null)
            throw new InvalidDataException("Select a tool and use a local image set for teaching.");
        var owner = Window.GetWindow(this);
        if (SourceSet.SelectedItem is not ImageSet { Camera: null, Files.Count: >= 2 })
        {
            if (ImageSet.Choose(owner) is not {} images) return;
            if (images.Files.Count < 2) throw new InvalidDataException("Select at least two images for teaching.");
            Assign(images);
        }
        CancelElectricRun();
        var set = (ImageSet)SourceSet.SelectedItem;
        var dialog = new TeachingWindow(CreateTuner(),set.Files,
            corrections.Where(c => c.Key.Id == node.Id).ToDictionary(c => c.Key.Hash,c => c.Value)) { Owner = owner };
        if (dialog.ShowDialog() == true && dialog.Result is {} result)
        {
            newCounter = null;
            Settings.Text = result.Settings.ToJsonString(indented);
            foreach (var label in result.Settings["Teaching"]!.Deserialize<TeachingManifest>()!.Labels)
                corrections.Remove((node.Id,label.Hash));
            Status.Text = "Applied. " + result.Description;
        }
    });

    private void UpdateRestoreButton()
    {
        bool available = false;
        try { available = AutoTuneButton.Visibility == Visibility.Visible && ReadObject(Settings.Text)["Teaching"]?["Previous"] != null; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        RestoreTuneButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RestoreTuneClick(object sender,RoutedEventArgs e) => Try(() =>
    {
        var manifest = ReadObject(Settings.Text)["Teaching"]?.Deserialize<TeachingManifest>();
        if (manifest == null) return;
        Settings.Text = manifest.Previous.ToJsonString(indented);
        Status.Text = "Restored the settings from before the last tuning.";
    });
}
