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

    private void OpenInspection(object sender, RoutedEventArgs e) =>
        new InspectionWindow { Owner = this }.ShowDialog();

    private MainViewModel? _viewModel;
    private Dictionary<Rectangle, int> _roiRectToId = new();

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var assembly = typeof(MainWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString();
        VersionLabel.Text = $"VisionKit v{version}";
        _viewModel = App.ServiceProvider.GetRequiredService<MainViewModel>();
        DataContext = _viewModel;
        
        SourceImageContainer.SizeChanged += (_, _) => DrawAllRoiRectangles();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.OriginalImage)) DrawAllRoiRectangles();
        };

        // Subscribe to RoiRegions changes to update display
        _viewModel.Parameters.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(_viewModel.Parameters.RoiRegions))
            {
                Dispatcher.Invoke(DrawAllRoiRectangles);
            }
        };
    }

    private void SourceImageContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel == null || sender is not Grid container) return;

        var position = e.GetPosition(container);
        
        // Check if clicking on an existing ROI
        int clickedRoiId = GetRoiAtPoint(position);
        if (clickedRoiId > 0)
        {
            _viewModel.SelectRoi(clickedRoiId);
            DrawAllRoiRectangles(); // Redraw to show selection
            return;
        }

        // Start drawing new ROI
        container.CaptureMouse();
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
        if (_viewModel == null || sender is not Grid container) return;

        container.ReleaseMouseCapture();
        _viewModel.EndRoiSelection();
        
        // Hide drawing rectangle and redraw all saved ROIs
        RoiRectangle.Visibility = Visibility.Collapsed;
        DrawAllRoiRectangles();
    }

    /// <summary>
    /// Get ROI ID at canvas point (for click selection)
    /// </summary>
    private int GetRoiAtPoint(Point canvasPoint)
    {
        foreach (var kvp in _roiRectToId)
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

        // Draw all saved ROIs
        var colors = new[] { "#00FF00", "#FF6600", "#00AAFF", "#FF00FF", "#FFFF00" };
        int colorIndex = 0;

        foreach (var roi in _viewModel.Parameters.RoiRegions)
        {
            var roiRect = new System.Windows.Rect(roi.X, roi.Y, roi.Width, roi.Height);
            var (left, top, width, height) = ImageToCanvasRect(roiRect);

            var color = colors[colorIndex % colors.Length];
            colorIndex++;
            
            bool isSelected = roi.Id == _viewModel.SelectedRoiId;

            // Create rectangle
            var rect = new Rectangle
            {
                Width = width,
                Height = height,
                Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
                StrokeThickness = isSelected ? 4 : 2,
                Fill = new SolidColorBrush(Color.FromArgb(isSelected ? (byte)64 : (byte)32, 0, 255, 0)),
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
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
                Padding = new Thickness(4, 2, 4, 2),
                Child = labelPanel
            };

            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, top - 22);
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
