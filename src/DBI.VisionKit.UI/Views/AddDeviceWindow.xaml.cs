using System.Windows;

namespace DBI.VisionKit.UI.Views;

public partial class AddDeviceWindow : Window
{
    private CancellationTokenSource? scan;
    internal GigECamera? SelectedCamera => Devices.SelectedItem as GigECamera;
    public AddDeviceWindow() => InitializeComponent();

    private async void RefreshDevices(object sender,RoutedEventArgs e)
    {
        if (scan != null) return;
        using var operation = new CancellationTokenSource();
        scan = operation;
        Refresh.IsEnabled = false;
        Devices.ItemsSource = null;
        Status.Text = "Searching for GigE Vision cameras…";
        try
        {
            var cameras = await GigEVisionDiscovery.Discover(operation.Token);
            Devices.ItemsSource = cameras;
            Status.Text = cameras.Length == 0 ? "No GigE Vision cameras found." : $"{cameras.Length} device(s) found.";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { scan = null; Refresh.IsEnabled = true; }
    }

    protected override void OnClosed(EventArgs e)
    {
        scan?.Cancel();
        base.OnClosed(e);
    }

    private void Accept(object sender,RoutedEventArgs e)
    {
        if (SelectedCamera != null) DialogResult = true;
    }
}
