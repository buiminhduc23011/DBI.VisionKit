using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace DBI.VisionKit.UI.Views;

public partial class ImageFilmstrip : UserControl
{
    private sealed class Item(int index, string filePath, string label) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string FilePath { get; } = filePath;
        public string Label { get; } = label;
        public string Caption { get; private set; } = $"#{index + 1:00}";

        internal void SetOutcome(string? value)
        {
            var next = value ?? $"#{index + 1:00}";
            if (next == Caption) return;
            Caption = next;
            PropertyChanged?.Invoke(this,new(nameof(Caption)));
        }
    }

    // Only realized tiles request a decode. Keep the file handles and decoded pixels
    // out of the list model so a folder of production images stays cheap to browse.
    private static readonly SemaphoreSlim decoders = new(2);
    private IReadOnlyList<string>? files;
    private Item[] frames = [];
    private bool settingFrame;
    internal event Action<int>? FrameSelected;

    public ImageFilmstrip() => InitializeComponent();

    internal void ShowFrame(IReadOnlyList<string>? paths, int index, string[]? labels = null)
    {
        settingFrame = true;
        try
        {
            if (!ReferenceEquals(files,paths))
            {
                files = paths;
                frames = paths is { Count: > 1 }
                    ? paths.Select((path,i) => new Item(i, path, labels?[i] ?? Path.GetFileNameWithoutExtension(path))).ToArray()
                    : [];
                Frames.ItemsSource = frames;
            }
            Visibility = frames.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (frames.Length <= 1) return;
            Frames.SelectedIndex = index;
            Previous.IsEnabled = index > 0;
            Next.IsEnabled = index < frames.Length - 1;
            Frames.ScrollIntoView(Frames.SelectedItem);
        }
        finally { settingFrame = false; }
    }

    internal void ClearOutcomes()
    {
        foreach (var frame in frames) frame.SetOutcome(null);
    }

    internal void SetOutcome(int index, string outcome)
    {
        if ((uint)index < (uint)frames.Length) frames[index].SetOutcome(outcome);
    }

    private void Picked(object sender, SelectionChangedEventArgs e)
    {
        if (!settingFrame && Frames.SelectedIndex >= 0) FrameSelected?.Invoke(Frames.SelectedIndex);
    }

    private void Step(object sender, RoutedEventArgs e)
    {
        int next = Frames.SelectedIndex + (sender == Previous ? -1 : 1);
        if ((uint)next < (uint)frames.Length) FrameSelected?.Invoke(next);
    }

    private async void LoadThumbnail(object sender, RoutedEventArgs e)
    {
        if (sender is not Image { DataContext: Item item } image || image.Source != null) return;
        await decoders.WaitAsync();
        try
        {
            if (!image.IsLoaded || image.DataContext != item) return;
            var bitmap = await Task.Run(() => LoadPreview(item.FilePath,108));
            if (image.DataContext == item) image.Source = bitmap;
        }
        catch (Exception)
        {
            // Leave the placeholder. The main preview reports the full error on selection.
        }
        finally { decoders.Release(); }
    }

    internal static BitmapSource LoadPreview(string path, int width)
    {
        using var stream = File.OpenRead(path);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = width;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
