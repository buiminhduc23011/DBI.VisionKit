using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DBI.VisionKit.UI.Views;

public partial class CameraSetupEditor : System.Windows.Controls.UserControl
{
    private readonly GigECamera device;
    private CancellationTokenSource? acquisition;
    private void CancelCapture(object sender,RoutedEventArgs e) => acquisition?.Cancel();
    private void EditorUnloaded(object sender,RoutedEventArgs e)
    {
        acquisition?.Cancel();
        propertyRead?.Cancel();
    }
    private CancellationTokenSource? propertyRead;
    private GigECapture.CameraProperty[]? cameraProperties;
    private bool propertiesPending;

    private void PropertiesSelected(object sender,RoutedEventArgs e)
    {
        if (e.OriginalSource != sender || PropertyTab?.IsSelected != true || cameraProperties != null) return;
        propertiesPending = true;
        StartPendingPropertyRead();
    }

    private void StartPendingPropertyRead()
    {
        if (!propertiesPending || !IsLoaded || PropertyTab?.IsSelected != true ||
            propertyRead != null || !Controls.IsEnabled) return;
        propertiesPending = false;
        RefreshProperties(this,new RoutedEventArgs());
    }

    private async void RefreshProperties(object sender,RoutedEventArgs e)
    {
        if (device.IsUsb || propertyRead != null || !Controls.IsEnabled) return;
        using var stop = new CancellationTokenSource();
        propertyRead = stop;
        try
        {
            await Run(async () =>
            {
                cameraProperties = await Task.Run(() => GigECapture.ReadProperties(device,stop.Token),stop.Token);
                ApplyPropertyFilter();
                Status.Text = $"{cameraProperties.Length} camera properties.";
            });
        }
        finally
        {
            if (stop.IsCancellationRequested && cameraProperties == null) propertiesPending = true;
            propertyRead = null;
            StartPendingPropertyRead();
        }
    }

    private void FilterProperties(object sender,System.Windows.Controls.TextChangedEventArgs e) => ApplyPropertyFilter();

    private void PropertySelected(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var property = PropertyGrid.SelectedItem as GigECapture.CameraProperty;
        NewPropertyValue.Text = property?.Value ?? "";
        PropertyChoices.ItemsSource = property?.Choices;
        PropertyChoices.SelectedItem = property?.Value;
        PropertyChoices.Visibility = property?.Choices != null ? Visibility.Visible : Visibility.Collapsed;
        NewPropertyValue.Visibility = property?.Choices != null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ApplyPropertyClick(object sender,RoutedEventArgs e)
    {
        if (PropertyGrid.SelectedItem is not GigECapture.CameraProperty { CanWrite: true } property) return;
        var requested = property.Choices != null ? PropertyChoices.SelectedItem as string : NewPropertyValue.Text;
        if (requested == null) { Status.Text = "Choose an available value."; return; }
        await Run(async () =>
        {
            string? actual = null;
            IOException? writeError = null;
            try { actual = await Task.Run(() => GigECapture.WriteProperty(device,property,requested)); }
            catch (IOException ex) { writeError = ex; }
            try
            {
                cameraProperties = await Task.Run(() => GigECapture.ReadProperties(device,CancellationToken.None));
                await RefreshCameraSettings();
                ApplyPropertyFilter();
                PropertyGrid.SelectedItem = PropertyGrid.Items.OfType<GigECapture.CameraProperty>().FirstOrDefault(row => row.Name == property.Name);
            }
            catch (IOException ex)
            {
                cameraProperties = null;
                PropertyGrid.ItemsSource = null;
                Status.Text = writeError == null
                    ? $"{property.Name} = {actual}. Refresh failed: {ex.Message}"
                    : $"{writeError.Message} Refresh failed: {ex.Message}";
                return;
            }
            Status.Text = writeError?.Message ?? $"{property.Name} = {actual}";
        });
    }

    private async Task RefreshCameraSettings()
    {
        try
        {
            sensor = await Task.Run(() => GigECapture.Sensor(device));
            SensorSize.Text = $"Sensor: {sensor.Width} × {sensor.Height} px";
            if (ManualRegion.IsChecked != true)
            {
                RegionX.Text = sensor.Current.X.ToString();
                RegionY.Text = sensor.Current.Y.ToString();
                RegionWidth.Text = sensor.Current.Width.ToString();
                RegionHeight.Text = sensor.Current.Height.ToString();
            }
        }
        catch (IOException ex) { SensorSize.Text = ex.Message; }

        try
        {
            exposureRange = await Task.Run(() => GigECapture.Exposure(device));
            ManualExposure.IsEnabled = exposureRange != null;
            if (exposureRange is {} exposure)
            {
                ExposureTime.ToolTip = $"{exposure.MinimumMs} – {exposure.MaximumMs} ms";
                if (ManualExposure.IsChecked != true) ExposureTime.Text = exposure.CurrentMs.ToString();
            }
        }
        catch (IOException ex) { ManualExposure.ToolTip = ex.Message; }

        blackLevelRange = await ReadCameraLevel(GigECapture.Level.BlackLevel,ManualBrightness);
        gainRange = await ReadCameraLevel(GigECapture.Level.Gain,ManualContrast);
        if (ManualBrightness.IsChecked != true) Brightness.Text = blackLevelRange?.Current.ToString() ?? "";
        if (ManualContrast.IsChecked != true) Contrast.Text = gainRange?.Current.ToString() ?? "";
        try
        {
            packetRange = await Task.Run(() => GigECapture.PacketSize(device));
            PacketLimits.Text = $"{packetRange.Minimum}–{packetRange.Maximum} bytes, step {packetRange.Increment}";
            if (ManualPacket.IsChecked != true) PacketBytes.Text = packetRange.Current.ToString();
        }
        catch (IOException ex) { PacketLimits.Text = ex.Message; }
    }

    private void ApplyPropertyFilter()
    {
        if (PropertyGrid == null || cameraProperties == null) return;
        var text = PropertyFilter.Text.Trim();
        PropertyGrid.ItemsSource = cameraProperties.Where(p => p.Name.Contains(text,StringComparison.OrdinalIgnoreCase) ||
            p.Category.Contains(text,StringComparison.OrdinalIgnoreCase) || p.Value.Contains(text,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    private const string DeviceDefault = "Camera setting";
    private readonly Action<ImageSet> addSource;
    internal event Action<CameraSource>? InspectionRequested;
    private CameraSource? capturedProfile;
    private bool initialized;
    private GigECapture.ExposureRange? exposureRange;
    private GigECapture.LevelRange? blackLevelRange,gainRange;
    private GigECapture.PacketRange? packetRange;
    private GigECapture.SensorArea? sensor;
    private readonly Dictionary<string,CameraSource> saved;
    internal CameraSetupEditor(GigECamera device,Action<ImageSet> addSource,IEnumerable<CameraSource>? settings = null)
    {
        InitializeComponent();
        this.device = device;
        if (device.IsUsb)
        {
            DeviceName.Text = $"USB Video Class: {device.Name} ({device.Address})";
            SerialNumber.Text = "USB camera";
            PropertyTab.Visibility = Visibility.Collapsed;
            TuneImagingButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            DeviceName.Text = $"GigE Vision: {device.Manufacturer} {device.Model} ({device.Address})";
            SerialNumber.Text = device.Serial;
        }
        this.addSource = addSource;
        saved = (settings ?? []).DistinctBy(source => source.Format).ToDictionary(source => source.Format);
    }

    private void FormatChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        capturedProfile = null;
        InspectFrame.Visibility = Visibility.Collapsed;
        Preview.Source = null;
        Save.IsEnabled = false;
        GrabFrame.IsEnabled = false;
        if (Formats.SelectedItem is not string format) return;
        saved.TryGetValue(format,out var profile);
        ManualExposure.IsEnabled = exposureRange != null || profile?.ExposureMs != null;
        ManualBrightness.IsEnabled = blackLevelRange != null || profile?.BlackLevel != null;
        ManualContrast.IsEnabled = gainRange != null || profile?.Gain != null;
        ManualPacket.IsEnabled = packetRange != null || profile?.PacketSize != null;
        ManualRegion.IsEnabled = sensor != null || profile?.Region != null;
        TriggerInput.SelectedItem = profile?.TriggerSource ?? (profile?.SoftwareTrigger == true ? "Software" : DeviceDefault);
        ManualExposure.IsChecked = profile?.ExposureMs != null;
        ExposureTime.Text = (profile?.ExposureMs ?? exposureRange?.CurrentMs)?.ToString() ?? "";
        TimeoutTime.Text = (profile?.TimeoutMs ?? 3000).ToString();
        UseTimeout.IsChecked = profile?.TimeoutDisabled != true;
        ManualBrightness.IsChecked = profile?.BlackLevel != null;
        Brightness.Text = (profile?.BlackLevel ?? blackLevelRange?.Current)?.ToString() ?? "";
        ManualContrast.IsChecked = profile?.Gain != null;
        Contrast.Text = (profile?.Gain ?? gainRange?.Current)?.ToString() ?? "";
        ManualPacket.IsChecked = profile?.PacketSize != null;
        PacketBytes.Text = profile?.PacketSize?.ToString() ?? packetRange?.Current.ToString() ?? "";
        ManualRegion.IsChecked = profile?.Region != null;
        var region = profile?.Region ?? sensor?.Current;
        RegionX.Text = region?.X.ToString() ?? "";
        RegionY.Text = region?.Y.ToString() ?? "";
        RegionWidth.Text = region?.Width.ToString() ?? "";
        RegionHeight.Text = region?.Height.ToString() ?? "";
    }

    private void EditorLoaded(object sender,RoutedEventArgs e)
    {
        if (initialized)
        {
            if (PropertyTab.IsSelected && cameraProperties == null) propertiesPending = true;
            StartPendingPropertyRead();
            return;
        }
        initialized = true;
        RefreshFormats(sender,e);
    }

    private async Task Run(Func<Task> action)
    {
        if (!Controls.IsEnabled) return;
        Controls.IsEnabled = false;
        try { await action(); }
        catch (DllNotFoundException) { Status.Text = "Install the 64-bit Aravis 0.8 runtime and add its bin directory to PATH before starting Studio."; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            Controls.IsEnabled = true;
            StartPendingPropertyRead();
        }
    }

    private async void RefreshFormats(object sender,RoutedEventArgs e) => await Run(async () =>
    {
        Acquire.IsEnabled = false;
        ManualBrightness.IsEnabled = ManualContrast.IsEnabled = false;
        blackLevelRange = gainRange = null;
        var previousFormat = Formats.SelectedItem as string ?? saved.Keys.FirstOrDefault();
        ManualExposure.IsChecked = ManualExposure.IsEnabled = false;
        ExposureTime.Clear();
        packetRange = null;
        ManualPacket.IsEnabled = false;
        ManualPacket.IsChecked = false;
        PacketBytes.Clear();
        PacketLimits.Text = "";
        sensor = null;
        ManualRegion.IsChecked = ManualRegion.IsEnabled = false;
        SensorSize.Text = "";
        TriggerInput.IsEnabled = false;
        TriggerInput.ItemsSource = new[] { DeviceDefault };
        TriggerStatus.Text = "";
        Formats.ItemsSource = null;
        Status.Text = "Reading camera formats…";
        var formats = await Task.Run(() => GigECapture.Formats(device));
        Formats.ItemsSource = formats;
        Acquire.IsEnabled = formats.Length > 0;
        if (device.IsUsb)
        {
            Status.Text = formats.Length == 0 ? "No supported video formats on this camera." : $"{device.Label}   Select a format and click Capture frame.";
            Formats.SelectedItem = formats.Contains(previousFormat) ? previousFormat : formats.FirstOrDefault();
            return;
        }
        Status.Text = formats.Length == 0 ? "No supported video formats on this camera." : device.Label;
        exposureRange = null;
        try
        {
            try
            {
                packetRange = await Task.Run(() => GigECapture.PacketSize(device));
                ManualPacket.IsEnabled = true;
                PacketLimits.Text = $"{packetRange.Minimum}–{packetRange.Maximum} bytes, step {packetRange.Increment}";
            }
            catch (IOException ex) { PacketLimits.Text = ex.Message; }
            try
            {
                sensor = await Task.Run(() => GigECapture.Sensor(device));
                ManualRegion.IsEnabled = true;
                RegionX.IsEnabled = RegionY.IsEnabled = sensor.HasOffsets;
                SensorSize.Text = $"Sensor: {sensor.Width} × {sensor.Height} px";
            }
            catch (IOException ex) { SensorSize.Text = ex.Message; }
            try
            {
                var sources = await Task.Run(() => GigECapture.TriggerSources(device));
                TriggerInput.ItemsSource = new[] { DeviceDefault }.Concat(sources).ToArray();
                TriggerInput.IsEnabled = sources.Length > 0;
                TriggerStatus.Text = sources.Length > 0 ? "" : "Frame trigger selection is unavailable on this device.";
            }
            catch (IOException ex) { TriggerStatus.Text = ex.Message; }
            blackLevelRange = await ReadCameraLevel(GigECapture.Level.BlackLevel,ManualBrightness);
            gainRange = await ReadCameraLevel(GigECapture.Level.Gain,ManualContrast);
            exposureRange = await Task.Run(() => GigECapture.Exposure(device));
            if (exposureRange is {} range)
            {
                ManualExposure.IsEnabled = true;
                ExposureTime.ToolTip = $"{range.MinimumMs} – {range.MaximumMs} ms";
            }
        }
        finally
        {
            Formats.SelectedItem = formats.Contains(previousFormat) ? previousFormat : formats.FirstOrDefault();
        }
    });

    private async Task<GigECapture.LevelRange?> ReadCameraLevel(GigECapture.Level level,System.Windows.Controls.CheckBox control)
    {
        try
        {
            var range = await Task.Run(() => GigECapture.CameraLevel(device,level));
            control.IsEnabled = range != null;
            control.ToolTip = range == null ? $"{level} unavailable on this camera." : $"{level}: {range.Min} – {range.Max}";
            return range;
        }
        catch (IOException ex) { control.ToolTip = ex.Message; return null; }
    }

    private static double? ReadSetting(bool? enabled,string text,GigECapture.LevelRange? range,string name)
    {
        if (enabled != true) return null;
        if (range == null) throw new InvalidDataException($"{name} is unavailable on this camera.");
        if (!double.TryParse(text,out var value) || !double.IsFinite(value) || value < range.Min || value > range.Max)
            throw new InvalidDataException($"Enter {name} between {range.Min} and {range.Max}.");
        return value;
    }

    private CameraSource ReadProfile()
    {
        if (Formats.SelectedItem is not string format) throw new InvalidDataException("Choose a video format.");
        bool timeoutDisabled = UseTimeout.IsChecked != true;
        if (!int.TryParse(TimeoutTime.Text,out int timeout) || timeout < 1)
        {
            if (!timeoutDisabled) throw new InvalidDataException("Enter a positive whole number of milliseconds for the timeout.");
            timeout = saved.GetValueOrDefault(format)?.TimeoutMs ?? 3000;
        }
        double? exposure = null;
        if (ManualExposure.IsChecked == true && exposureRange == null)
            throw new InvalidDataException("Exposure is unavailable on this camera.");
        if (ManualExposure.IsChecked == true && exposureRange is {} range)
        {
            if (!double.TryParse(ExposureTime.Text,out double value) || !double.IsFinite(value) || value < range.MinimumMs || value > range.MaximumMs)
                throw new InvalidDataException($"Enter an exposure between {range.MinimumMs} and {range.MaximumMs} ms.");
            exposure = value;
        }
        int? packetSize = null;
        if (ManualPacket.IsChecked == true && packetRange == null)
            throw new InvalidDataException("Packet size is unavailable on this camera.");
        if (ManualPacket.IsChecked == true && packetRange is {} limits)
        {
            if (!int.TryParse(PacketBytes.Text,out int bytes) || !limits.Contains(bytes))
                throw new InvalidDataException($"Enter a packet size from {limits.Minimum} to {limits.Maximum} bytes in increments of {limits.Increment}.");
            packetSize = bytes;
        }
        CameraRegion? region = null;
        if (ManualRegion.IsChecked == true && sensor == null)
            throw new InvalidDataException("Acquisition region is unavailable on this camera.");
        if (ManualRegion.IsChecked == true && sensor != null)
        {
            if (!int.TryParse(RegionX.Text,out int x) || !int.TryParse(RegionY.Text,out int y) ||
                !int.TryParse(RegionWidth.Text,out int width) || !int.TryParse(RegionHeight.Text,out int height))
                throw new InvalidDataException("Enter whole pixel values for the acquisition region.");
            region = new(x,y,width,height);
            sensor.Validate(region);
        }
        if (TriggerInput.SelectedItem is not string trigger)
            throw new InvalidDataException("Choose an available trigger source.");
        return new(device,format,exposure,timeout,packetSize,region,trigger == "Software",
            trigger is DeviceDefault or "Software" ? null : trigger,
            ReadSetting(ManualBrightness.IsChecked,Brightness.Text,blackLevelRange,"brightness"),
            ReadSetting(ManualContrast.IsChecked,Contrast.Text,gainRange,"contrast"),timeoutDisabled);
    }

    private void UseSource(object sender,RoutedEventArgs e)
    {
        try
        {
            var profile = ReadProfile();
            saved[profile.Format] = profile;
            addSource(new ImageSet(profile));
            capturedProfile = null;
            InspectFrame.Visibility = Visibility.Collapsed;
            Status.Text = $"{device.Label}   {profile.Format}   Available in the ToolBlock image source list.";
        }
        catch (InvalidDataException ex) { Status.Text = ex.Message; }
    }

    private async void TuneImaging(object sender,RoutedEventArgs e)
    {
        if (device.IsUsb) { Status.Text = "Auto Tune imaging is available for GigE Vision cameras."; return; }
        await Run(async () =>
        {
        var profile = ReadProfile();
        if (profile.TriggerSource != null || profile.SoftwareTrigger || profile.Region != null ||
            profile.BlackLevel != null || profile.PacketSize != null)
            throw new InvalidDataException("Use camera defaults for trigger, acquisition region, packet size and black level while tuning.");
        using var stop = new CancellationTokenSource();
        acquisition = stop;
        StopCapture.Visibility = Visibility.Visible;
        Status.Text = "Keep the target still. Testing exposure and gain...";
        try
        {
            var result = await Task.Run(() => GigECapture.TuneImaging(profile,stop.Token),stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            Preview.Source = result.Image;
            capturedProfile = null;
            InspectFrame.Visibility = Visibility.Collapsed;
            Save.IsEnabled = true;
            ManualExposure.IsChecked = true;
            ExposureTime.Text = result.Exposure.ToString();
            if (result.Gain is double gain)
            {
                ManualContrast.IsChecked = true;
                Contrast.Text = gain.ToString();
            }
            Status.Text = $"Suggested exposure {result.Exposure:G5} ms, gain {result.Gain?.ToString("G5") ?? "unchanged"}. Original camera levels restored. Acquire to test or add this source to keep the suggestion.";
        }
        catch (OperationCanceledException) { Status.Text = "Tuning cancelled."; }
        finally { acquisition = null; StopCapture.Visibility = Visibility.Collapsed; }
        });
    }

    private async void Grab(object sender,RoutedEventArgs e) => await Run(async () =>
    {
        var profile = ReadProfile();
        Status.Text = profile.TriggerSource is {} external ? $"Waiting for {external}…" : "Acquiring image…";
        using var stop = new CancellationTokenSource();
        acquisition = stop;
        StopCapture.Visibility = Visibility.Visible;
        BitmapSource image;
        try
        {
            image = await Task.Run(() => GigECapture.Acquire(profile,stop.Token),stop.Token);
            stop.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Status.Text = "Acquisition stopped.";
            return;
        }
        finally
        {
            StopCapture.Visibility = Visibility.Collapsed;
            acquisition = null;
        }
        PresentCapture(profile,image);
    });

    internal void PresentCapture(CameraSource profile, BitmapSource image)
    {
        Preview.Source = image;
        saved[profile.Format] = profile;
        addSource(new ImageSet(profile) { CameraPreview = image });
        capturedProfile = profile;
        InspectFrame.Visibility = Visibility.Visible;
        Save.IsEnabled = true;
        GrabFrame.IsEnabled = true;
        Status.Text = $"{image.PixelWidth} × {image.PixelHeight}   {profile.Format}   Choose an inspection task or adjust the settings and capture again.";
    }

    private void InspectCapture(object sender, RoutedEventArgs e)
    {
        if (capturedProfile is { } profile) InspectionRequested?.Invoke(profile);
    }

    private async void SaveFrame(object sender,RoutedEventArgs e)
    {
        if (Preview.Source is not BitmapSource image) return;
        var dialog = new SaveFileDialog { Filter = "PNG image|*.png", DefaultExt = ".png" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await Run(async () =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            await File.WriteAllBytesAsync(dialog.FileName,memory.ToArray());
            addSource(new ImageSet([dialog.FileName]));
            Status.Text = $"Added {Path.GetFileName(dialog.FileName)} to workspace image sources.";
        });
    }
}
