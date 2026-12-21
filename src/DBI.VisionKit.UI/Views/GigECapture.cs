using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;

namespace DBI.VisionKit.UI.Views;

internal static partial class GigECapture
{
    private const string Aravis = "libaravis-0.8-0.dll";
    [DllImport(Aravis)] private static extern IntPtr arv_camera_dup_available_enumerations_as_strings(IntPtr camera,[MarshalAs(UnmanagedType.LPUTF8Str)] string feature,out uint count,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_gc_feature_node_set_value_from_string(IntPtr node,[MarshalAs(UnmanagedType.LPUTF8Str)] string value,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_gc_feature_node_is_locked(IntPtr node,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_range_check_policy(IntPtr camera,int policy);
    [DllImport(Aravis)] private static extern IntPtr arv_camera_get_device(IntPtr camera);
    [DllImport(Aravis)] private static extern IntPtr arv_device_get_feature(IntPtr device,[MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Aravis)] private static extern IntPtr arv_dom_node_get_node_name(IntPtr node);
    [DllImport(Aravis)] private static extern IntPtr arv_gc_category_get_features(IntPtr category);
    [DllImport(Aravis)] private static extern int arv_gc_feature_node_get_actual_access_mode(IntPtr node);
    [DllImport(Aravis)] private static extern IntPtr arv_gc_feature_node_get_value_as_string(IntPtr node,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_gc_feature_node_is_available(IntPtr node,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_camera_is_gain_available(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_camera_is_gain_auto_available(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_gain_auto(IntPtr camera,int mode,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_get_gain_bounds(IntPtr camera,out double min,out double max,out IntPtr error);
    [DllImport(Aravis)] private static extern double arv_camera_get_gain(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_gain(IntPtr camera,double value,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_camera_is_black_level_available(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_camera_is_black_level_auto_available(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_black_level_auto(IntPtr camera,int mode,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_get_black_level_bounds(IntPtr camera,out double min,out double max,out IntPtr error);
    [DllImport(Aravis)] private static extern double arv_camera_get_black_level(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_black_level(IntPtr camera,double value,out IntPtr error);
    [DllImport(Aravis)] private static extern IntPtr arv_camera_dup_available_trigger_sources(IntPtr camera,out uint count,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_software_trigger(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_camera_is_software_trigger_supported(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern IntPtr arv_camera_get_string(IntPtr camera,string feature,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_string(IntPtr camera,string feature,string value,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_get_region(IntPtr camera,out int x,out int y,out int width,out int height,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_region(IntPtr camera,int x,int y,int width,int height,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_get_sensor_size(IntPtr camera,out int width,out int height,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_camera_is_region_offset_available(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern uint arv_camera_gv_get_packet_size(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_gv_set_packet_size(IntPtr camera,int size,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_gv_set_packet_size_adjustment(IntPtr camera,int mode);
    [DllImport(Aravis)] private static extern void arv_camera_get_integer_bounds(IntPtr camera,string feature,out long min,out long max,out IntPtr error);
    [DllImport(Aravis)] private static extern long arv_camera_get_integer_increment(IntPtr camera,string feature,out IntPtr error);
    [DllImport(Aravis)] private static extern IntPtr arv_camera_new([MarshalAs(UnmanagedType.LPUTF8Str)] string address,out IntPtr error);
    [DllImport(Aravis)] private static extern IntPtr arv_camera_get_device_serial_number(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern IntPtr arv_camera_dup_available_pixel_formats_as_strings(IntPtr camera,out uint count,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_pixel_format_from_string(IntPtr camera,[MarshalAs(UnmanagedType.LPUTF8Str)] string format,out IntPtr error);
    [DllImport(Aravis)] private static extern IntPtr arv_camera_create_stream(IntPtr camera,IntPtr callback,IntPtr userData,out IntPtr error);
    [DllImport(Aravis)] private static extern uint arv_camera_get_payload(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern IntPtr arv_buffer_new_allocate(nuint bytes);
    [DllImport(Aravis)] private static extern void arv_stream_push_buffer(IntPtr stream,IntPtr buffer);
    [DllImport(Aravis)] private static extern IntPtr arv_stream_timeout_pop_buffer(IntPtr stream,ulong timeout);
    [DllImport(Aravis)] private static extern int arv_camera_is_enumeration_entry_available(IntPtr camera,string feature,string entry,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_acquisition_mode(IntPtr camera,int mode,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_start_acquisition(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_stop_acquisition(IntPtr camera,out IntPtr error);
    [DllImport("libgobject-2.0-0.dll",CallingConvention = CallingConvention.Cdecl)]
    private static extern void g_object_set(IntPtr obj,string property,int value,IntPtr end);
    [DllImport(Aravis)] private static extern int arv_camera_is_exposure_time_available(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_get_exposure_time_bounds(IntPtr camera,out double min,out double max,out IntPtr error);
    [DllImport(Aravis)] private static extern double arv_camera_get_exposure_time(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_camera_is_exposure_auto_available(IntPtr camera,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_exposure_time_auto(IntPtr camera,int mode,out IntPtr error);
    [DllImport(Aravis)] private static extern void arv_camera_set_exposure_time(IntPtr camera,double microseconds,out IntPtr error);
    [DllImport(Aravis)] private static extern int arv_buffer_get_status(IntPtr buffer);
    [DllImport(Aravis)] private static extern IntPtr arv_buffer_get_image_data(IntPtr buffer,out nuint size);
    [DllImport(Aravis)] private static extern int arv_buffer_get_image_width(IntPtr buffer);
    [DllImport(Aravis)] private static extern int arv_buffer_get_image_height(IntPtr buffer);
    [DllImport(Aravis)] private static extern uint arv_buffer_get_image_pixel_format(IntPtr buffer);
    [DllImport(Aravis)] private static extern void arv_buffer_get_image_padding(IntPtr buffer,out int x,out int y);
    [DllImport("libgobject-2.0-0.dll")] private static extern void g_object_unref(IntPtr obj);
    [DllImport("libglib-2.0-0.dll")] private static extern void g_free(IntPtr memory);
    [DllImport("libglib-2.0-0.dll")] private static extern void g_error_free(IntPtr error);

    private static void Check(IntPtr error)
    {
        if (error == IntPtr.Zero) return;
        try { throw new IOException(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error,8))); }
        finally { g_error_free(error); }
    }

    private static T WithCamera<T>(GigECamera device,Func<IntPtr,T> action)
    {
        var camera = arv_camera_new(device.Address,out var error);
        Check(error);
        if (camera == IntPtr.Zero) throw new IOException("Could not open the camera.");
        try
        {
            if (!string.IsNullOrEmpty(device.Serial))
            {
                var serial = arv_camera_get_device_serial_number(camera,out error);
                Check(error);
                if (Marshal.PtrToStringUTF8(serial) != device.Serial)
                    throw new IOException("The device at this address has a different serial number.");
            }
            return action(camera);
        }
        finally { g_object_unref(camera); }
    }

    internal static string[] Formats(GigECamera device) => device.IsUsb ? ["Default"] : WithCamera(device,camera =>
    {
        var list = arv_camera_dup_available_pixel_formats_as_strings(camera,out var count,out var error);
        Check(error);
        try
        {
            var formats = new List<string>();
            for (int i = 0; i < count; i++)
            {
                var format = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list,checked(i * IntPtr.Size)));
                if (format is "Mono8" or "Mono16" or "RGB8" or "RGB8Packed" or "BGR8" or "BGR8Packed"
                    or "BayerGR8" or "BayerRG8" or "BayerGB8" or "BayerBG8"
                    or "BayerGR16" or "BayerRG16" or "BayerGB16" or "BayerBG16") formats.Add(format);
            }
            return formats.ToArray();
        }
        finally { g_free(list); }
    });

    internal sealed record CameraProperty(string Category,string Name,string Value,bool CanWrite,string[]? Choices = null);

    private static bool IsWritable(IntPtr node)
    {
        if (arv_gc_feature_node_get_actual_access_mode(node) != 2) return false;
        int locked = arv_gc_feature_node_is_locked(node,out var error);
        Check(error);
        return locked == 0;
    }

    internal static string WriteProperty(GigECamera camera,CameraProperty property,string value) => WithCamera(camera,handle =>
    {
        var node = arv_device_get_feature(arv_camera_get_device(handle),property.Name);
        if (node == IntPtr.Zero || !property.CanWrite || !IsWritable(node))
            throw new IOException($"{property.Name} is not writable.");
        int available = arv_gc_feature_node_is_available(node,out var error);
        Check(error);
        if (available == 0) throw new IOException($"{property.Name} is unavailable.");
        arv_camera_set_range_check_policy(handle,1);
        arv_gc_feature_node_set_value_from_string(node,value,out error);
        Check(error);
        var actual = arv_gc_feature_node_get_value_as_string(node,out error);
        Check(error);
        return Marshal.PtrToStringUTF8(actual) ?? "";
    });

    internal static CameraProperty[] ReadProperties(GigECamera camera,CancellationToken token) => WithCamera(camera,handle =>
    {
        var device = arv_camera_get_device(handle);
        var result = new List<CameraProperty>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Read(string name,string category)
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(name)) return;
            var node = arv_device_get_feature(device,name);
            if (node == IntPtr.Zero) return;
            string? kind = Marshal.PtrToStringUTF8(arv_dom_node_get_node_name(node));
            if (kind == "Category")
            {
                string path = category.Length == 0 ? name : $"{category} / {name}";
                for (var item = arv_gc_category_get_features(node); item != IntPtr.Zero; item = Marshal.ReadIntPtr(item,IntPtr.Size))
                {
                    var child = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(item));
                    if (child != null) Read(child,name == "Root" ? "" : path);
                }
                return;
            }
            if (kind is "Command" or "Register" || arv_gc_feature_node_get_actual_access_mode(node) is not (0 or 2)) return;
            string value;
            bool writable = false;
            string[]? choices = null;
            try
            {
                int available = arv_gc_feature_node_is_available(node,out var error);
                Check(error);
                if (available == 0) return;
                var ptr = arv_gc_feature_node_get_value_as_string(node,out error);
                Check(error);
                value = Marshal.PtrToStringUTF8(ptr) ?? "";
                writable = IsWritable(node);
                if (writable && kind == "Enumeration")
                {
                    var entries = arv_camera_dup_available_enumerations_as_strings(handle,name,out uint count,out error);
                    Check(error);
                    try
                    {
                        choices = Enumerable.Range(0,checked((int)count))
                            .Select(i => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(entries,i * IntPtr.Size)) ?? "")
                            .ToArray();
                    }
                    finally { g_free(entries); }
                }
            }
            catch (IOException ex) { value = ex.Message; }
            result.Add(new(category,name,value,writable,choices));
        }
        Read("Root","");
        return result.ToArray();
    });

    internal sealed record ExposureRange(double MinimumMs,double MaximumMs,double CurrentMs);
    internal static ExposureRange? Exposure(GigECamera device) => WithCamera(device,ReadExposure);

    private static ExposureRange? ReadExposure(IntPtr camera)
    {
        int supported = arv_camera_is_exposure_time_available(camera,out var error);
        Check(error);
        if (supported == 0) return null;
        arv_camera_get_exposure_time_bounds(camera,out double min,out double max,out error);
        Check(error);
        var current = arv_camera_get_exposure_time(camera,out error);
        Check(error);
        return new(min / 1000,max / 1000,current / 1000);
    }

    internal sealed record PacketRange(long Minimum,long Maximum,long Increment,uint Current)
    {
        public bool Contains(int size) => size > 0 && size >= Minimum && size <= Maximum && (size - Minimum) % Increment == 0;
    }

    internal static PacketRange PacketSize(GigECamera device) => WithCamera(device,ReadPacketSize);

    private static PacketRange ReadPacketSize(IntPtr camera)
    {
        const string feature = "GevSCPSPacketSize";
        arv_camera_get_integer_bounds(camera,feature,out long min,out long max,out var error);
        Check(error);
        long increment = arv_camera_get_integer_increment(camera,feature,out error);
        Check(error);
        uint current = arv_camera_gv_get_packet_size(camera,out error);
        Check(error);
        return new(min,max,Math.Max(1,increment),current);
    }

    internal sealed record SensorArea(int Width,int Height,bool HasOffsets,CameraRegion Current)
    {
        public void Validate(CameraRegion roi)
        {
            if (roi.X < 0 || roi.Y < 0 || roi.Width < 1 || roi.Height < 1 ||
                roi.X > Width - roi.Width || roi.Y > Height - roi.Height)
                throw new InvalidDataException($"The acquisition region must fit inside the {Width} × {Height} sensor.");
            if (!HasOffsets && (roi.X != 0 || roi.Y != 0))
                throw new InvalidDataException("This camera does not support region offsets.");
        }
    }

    internal static SensorArea Sensor(GigECamera device) => WithCamera(device,ReadSensor);

    private static SensorArea ReadSensor(IntPtr camera)
    {
        arv_camera_get_sensor_size(camera,out int width,out int height,out var error);
        Check(error);
        int offsets = arv_camera_is_region_offset_available(camera,out error);
        Check(error);
        return new(width,height,offsets != 0,ReadRegion(camera));
    }

    private static CameraRegion ReadRegion(IntPtr camera)
    {
        arv_camera_get_region(camera,out int x,out int y,out int w,out int h,out var error);
        Check(error);
        return new(x,y,w,h);
    }

    private static void SetRegion(IntPtr camera,CameraRegion region)
    {
        arv_camera_set_region(camera,region.X,region.Y,region.Width,region.Height,out var error);
        Check(error);
        if (ReadRegion(camera) != region) throw new IOException("The camera did not accept the requested acquisition region.");
    }

    internal static string[] TriggerSources(GigECamera device) => WithCamera(device,camera =>
    {
        int supported = arv_camera_is_software_trigger_supported(camera,out var error);
        Check(error);
        int frameStart = arv_camera_is_enumeration_entry_available(camera,"TriggerSelector","FrameStart",out error);
        Check(error);
        if (frameStart == 0) return Array.Empty<string>();
        var selector = ReadFeature(camera,"TriggerSelector");
        if (selector != "FrameStart") WriteFeature(camera,"TriggerSelector","FrameStart");
        try
        {
            var list = arv_camera_dup_available_trigger_sources(camera,out var count,out error);
            Check(error);
            try
            {
                var sources = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    var name = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list,checked(i * IntPtr.Size)));
                    if (name != null && (name != "Software" || supported != 0)) sources.Add(name);
                }
                return sources.ToArray();
            }
            finally { g_free(list); }
        }
        finally { if (selector != "FrameStart") WriteFeature(camera,"TriggerSelector",selector); }
    });

    private static string ReadFeature(IntPtr camera,string name)
    {
        var ptr = arv_camera_get_string(camera,name,out var error);
        Check(error);
        return Marshal.PtrToStringUTF8(ptr) ?? throw new IOException($"Camera did not report {name}.");
    }

    private static void WriteFeature(IntPtr camera,string name,string value)
    {
        arv_camera_set_string(camera,name,value,out var error);
        Check(error);
    }

    private static BitmapSource ReceiveTriggeredFrame(IntPtr camera,int? timeoutMs,string requested,CancellationToken token)
    {
        var selector = ReadFeature(camera,"TriggerSelector");
        if (selector != "FrameStart") WriteFeature(camera,"TriggerSelector","FrameStart");
        try
        {
            var mode = ReadFeature(camera,"TriggerMode");
            var source = ReadFeature(camera,"TriggerSource");
            try
            {
                if (source != requested)
                {
                    if (mode != "Off") WriteFeature(camera,"TriggerMode","Off");
                    WriteFeature(camera,"TriggerSource",requested);
                }
                WriteFeature(camera,"TriggerMode","On");
                return ReceiveFrame(camera,timeoutMs,requested == "Software",token);
            }
            finally
            {
                if (source != requested)
                {
                    WriteFeature(camera,"TriggerMode","Off");
                    WriteFeature(camera,"TriggerSource",source);
                }
                WriteFeature(camera,"TriggerMode",mode);
            }
        }
        finally { if (selector != "FrameStart") WriteFeature(camera,"TriggerSelector",selector); }
    }

    internal sealed record LevelRange(double Min,double Max,double Current);
    internal enum Level { BlackLevel, Gain }
    internal static LevelRange? CameraLevel(GigECamera device,Level level) => WithCamera(device,camera => ReadLevel(camera,level));
    private static LevelRange? ReadLevel(IntPtr camera,Level level)
    {
        bool gain = level == Level.Gain;
        int available = gain ? arv_camera_is_gain_available(camera,out var error) : arv_camera_is_black_level_available(camera,out error);
        Check(error);
        if (available == 0) return null;
        double min,max;
        if (gain) arv_camera_get_gain_bounds(camera,out min,out max,out error);
        else arv_camera_get_black_level_bounds(camera,out min,out max,out error);
        Check(error);
        double current = gain ? arv_camera_get_gain(camera,out error) : arv_camera_get_black_level(camera,out error);
        Check(error);
        return new(min,max,current);
    }

    private static void ApplyLevel(IntPtr camera,Level level,double value)
    {
        var range = ReadLevel(camera,level) ?? throw new InvalidDataException($"Camera does not support {level}.");
        if (!double.IsFinite(value) || value < range.Min || value > range.Max)
            throw new InvalidDataException($"{level} must be between {range.Min} and {range.Max}.");
        bool gain = level == Level.Gain;
        int hasAuto = gain ? arv_camera_is_gain_auto_available(camera,out var error) : arv_camera_is_black_level_auto_available(camera,out error);
        Check(error);
        if (hasAuto != 0)
        {
            if (gain) arv_camera_set_gain_auto(camera,0,out error);
            else arv_camera_set_black_level_auto(camera,0,out error);
            Check(error);
        }
        if (gain) arv_camera_set_gain(camera,value,out error);
        else arv_camera_set_black_level(camera,value,out error);
        Check(error);
        var applied = gain ? arv_camera_get_gain(camera,out error) : arv_camera_get_black_level(camera,out error);
        Check(error);
        if (Math.Abs(applied - value) > 1e-6 * Math.Max(1,Math.Abs(value)))
            throw new InvalidDataException($"Camera applied {level} {applied}. Enter a supported value.");
    }

    internal static BitmapSource Acquire(CameraSource profile,CancellationToken token = default) =>
        profile.Device.UsbIndex is int usb ? AcquireUsb(usb,token) : WithCamera(profile.Device,camera =>
    {
        token.ThrowIfCancellationRequested();
        arv_camera_set_pixel_format_from_string(camera,profile.Format,out var error);
        Check(error);
        if (profile.TimeoutMs <= 0) throw new InvalidDataException("Acquisition timeout must be positive.");
        if (profile.BlackLevel is double offset) ApplyLevel(camera,Level.BlackLevel,offset);
        if (profile.Gain is double amplification) ApplyLevel(camera,Level.Gain,amplification);
        if (profile.ExposureMs is double value)
        {
            var range = ReadExposure(camera) ?? throw new InvalidDataException("Camera does not support manual exposure.");
            if (!double.IsFinite(value) || value < range.MinimumMs || value > range.MaximumMs)
                throw new InvalidDataException($"Exposure must be between {range.MinimumMs} and {range.MaximumMs} ms.");
            int hasAuto = arv_camera_is_exposure_auto_available(camera,out error);
            Check(error);
            if (hasAuto != 0)
            {
                arv_camera_set_exposure_time_auto(camera,0,out error);
                Check(error);
            }
            arv_camera_set_exposure_time(camera,value * 1000,out error);
            Check(error);
        }
        if (profile.PacketSize is int size)
        {
            var range = ReadPacketSize(camera);
            if (!range.Contains(size)) throw new InvalidDataException($"Packet size must be {range.Minimum}–{range.Maximum} bytes in increments of {range.Increment}.");
            arv_camera_gv_set_packet_size(camera,size,out error);
            Check(error);
            arv_camera_gv_set_packet_size_adjustment(camera,0); // Keep the manual size when creating this stream.
            uint actual = arv_camera_gv_get_packet_size(camera,out error);
            Check(error);
            if (actual != size) throw new IOException($"Camera applied a packet size of {actual} bytes instead of {size}.");
        }
        CameraRegion? original = null;
        try
        {
            if (profile.Region != null)
            {
                var sensor = ReadSensor(camera);
                sensor.Validate(profile.Region);
                if (sensor.Current != profile.Region)
                {
                    original = sensor.Current;
                    SetRegion(camera,profile.Region);
                }
            }
            var requested = profile.TriggerSource ?? (profile.SoftwareTrigger ? "Software" : null);
            int? timeout = profile.TimeoutDisabled ? null : profile.TimeoutMs;
            return requested != null ? ReceiveTriggeredFrame(camera,timeout,requested,token) : ReceiveFrame(camera,timeout,false,token);
        }
        finally { if (original != null) SetRegion(camera,original); }
    });

    private static BitmapSource ReceiveFrame(IntPtr camera,int? timeoutMs,bool softwareTrigger,CancellationToken token)
    {
        var stream = arv_camera_create_stream(camera,IntPtr.Zero,IntPtr.Zero,out var error);
        Check(error);
        if (stream == IntPtr.Zero) throw new IOException("Could not open the GigE Vision stream.");
        IntPtr buffer = IntPtr.Zero;
        try
        {
            // ARV_GV_STREAM_SOCKET_BUFFER_AUTO sizes the UDP receive buffer for the image payload.
            g_object_set(stream,"socket-buffer",1,IntPtr.Zero);
            uint bytes = arv_camera_get_payload(camera,out error);
            Check(error);
            if (bytes == 0) throw new IOException("Camera reported an empty image payload.");
            var input = arv_buffer_new_allocate(bytes);
            if (input == IntPtr.Zero) throw new IOException("Could not allocate a camera frame buffer.");
            arv_stream_push_buffer(stream,input);
            int single = arv_camera_is_enumeration_entry_available(camera,"AcquisitionMode","SingleFrame",out error);
            Check(error);
            arv_camera_set_acquisition_mode(camera,single != 0 ? 1 : 0,out error);
            Check(error);
            arv_camera_start_acquisition(camera,out error);
            Check(error);
            try
            {
                token.ThrowIfCancellationRequested();
                if (softwareTrigger)
                {
                    arv_camera_software_trigger(camera,out error);
                    Check(error);
                }
                var wait = System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    token.ThrowIfCancellationRequested();
                    long remaining = timeoutMs.HasValue ? timeoutMs.Value - wait.ElapsedMilliseconds : int.MaxValue;
                    if (remaining <= 0) break;
                    var interval = token.CanBeCanceled ? Math.Min(remaining,50) : remaining;
                    buffer = arv_stream_timeout_pop_buffer(stream,(ulong)interval * 1000);
                } while (buffer == IntPtr.Zero);
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                arv_camera_stop_acquisition(camera,out error);
                Check(error);
            }
            if (buffer == IntPtr.Zero) throw new IOException($"No camera frame arrived within {timeoutMs} ms.");
            return CopyImage(buffer);
        }
        finally
        {
            if (buffer != IntPtr.Zero) g_object_unref(buffer);
            g_object_unref(stream);
        }
    }

    private static BitmapSource CopyImage(IntPtr buffer)
    {
        int status = arv_buffer_get_status(buffer);
        if (status != 0)
        {
            string reason = status switch
            {
                2 => "timed out waiting for packets",
                3 => "missing packets",
                4 => "unexpected packet identifier",
                5 => "payload size mismatch",
                7 => "acquisition aborted",
                8 => "unsupported payload",
                _ => $"buffer status {status}"
            };
            throw new IOException($"Camera returned an incomplete frame: {reason}.");
        }
        uint format = arv_buffer_get_image_pixel_format(buffer);
        var pixels = format switch
        {
            0x01080001 => PixelFormats.Gray8,
            0x01080008 or 0x01080009 or 0x0108000a or 0x0108000b => PixelFormats.Gray8,
            0x01100007 => PixelFormats.Gray16,
            0x0110002e or 0x0110002f or 0x01100030 or 0x01100031 => PixelFormats.Gray16,
            0x02180014 => PixelFormats.Rgb24,
            0x02180015 => PixelFormats.Bgr24,
            _ => throw new IOException("Unsupported camera pixel format.")
        };
        int width = arv_buffer_get_image_width(buffer), height = arv_buffer_get_image_height(buffer);
        arv_buffer_get_image_padding(buffer,out int padding,out _);
        int stride = checked(width * (pixels.BitsPerPixel / 8) + padding);
        var data = arv_buffer_get_image_data(buffer,out var length);
        int bytes = checked(height * stride);
        if (width <= 0 || height <= 0 || padding < 0 || data == IntPtr.Zero || length < (nuint)bytes)
            throw new IOException("Camera returned invalid image dimensions.");
        if (format is >= 0x01080008 and <= 0x0108000b or >= 0x0110002e and <= 0x01100031)
        {
            using var raw = Mat.FromPixelData(height,width,pixels == PixelFormats.Gray16 ? MatType.CV_16UC1 : MatType.CV_8UC1,data,stride);
            using var color = DecodeBayer(raw,format);
            var bitmap = color.ToBitmapSource();
            bitmap.Freeze();
            return bitmap;
        }
        var image = BitmapSource.Create(width,height,96,96,pixels,null,data,bytes,stride);
        image.Freeze();
        return image;
    }

    internal static Mat DecodeBayer(Mat raw,uint format)
    {
        var conversion = format switch
        {
            0x01080008 or 0x0110002e => ColorConversionCodes.BayerGB2BGR,
            0x01080009 or 0x0110002f => ColorConversionCodes.BayerBG2BGR,
            0x0108000a or 0x01100030 => ColorConversionCodes.BayerGR2BGR,
            0x0108000b or 0x01100031 => ColorConversionCodes.BayerRG2BGR,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        return raw.CvtColor(conversion);
    }
}
