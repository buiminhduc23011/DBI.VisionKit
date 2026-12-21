using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace DBI.VisionKit.UI.Views;

internal sealed record GigECamera(string Manufacturer, string Model, string Serial, string Name, string Address, string Mac, int? UsbIndex = null)
{
    public bool IsUsb => UsbIndex.HasValue;
    public string Label => $"{(Name.Length > 0 ? Name : Model)} ({Address})";
}

internal static class GigEVisionDiscovery
{
    public static async Task<GigECamera[]> Discover(CancellationToken token)
    {
        var searches = new List<Task<List<GigECamera>>>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var ip in adapter.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily != AddressFamily.InterNetwork || ip.PrefixLength >= 31) continue;
                var broadcast = ip.Address.GetAddressBytes();
                var mask = ip.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < broadcast.Length; i++) broadcast[i] |= (byte)~mask[i];
                searches.Add(Probe(ip.Address, new IPEndPoint(new IPAddress(broadcast),3956), token));
            }
        }
        var usb = Task.Run(() => GigECapture.UsbCameras(token),token);
        var devices = await Task.WhenAll(searches);
        return devices.SelectMany(list => list).Concat(await usb)
            .DistinctBy(device => device.Mac,StringComparer.OrdinalIgnoreCase).OrderBy(device => device.Label).ToArray();
    }

    internal static async Task<List<GigECamera>> Probe(IPAddress local, IPEndPoint destination, CancellationToken token)
    {
        var found = new List<GigECamera>();
        try
        {
            using var socket = new UdpClient(new IPEndPoint(local,0)) { EnableBroadcast = true };
            byte[] discovery = [0x42, 1, 0, 2, 0, 0, 0xff, 0xff];
            await socket.SendAsync(discovery,destination,token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(900));
            try
            {
                while (true)
                {
                    var reply = await socket.ReceiveAsync(timeout.Token);
                    if (reply.RemoteEndPoint.Port == destination.Port && Parse(reply.Buffer) is {} camera) found.Add(camera);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.NetworkUnreachable or SocketError.AddressNotAvailable or SocketError.NetworkDown) { }
        return found;
    }

    private static GigECamera? Parse(byte[] packet)
    {
        const int payloadSize = 248;
        if (packet.Length < 8 + payloadSize || BinaryPrimitives.ReadUInt32BigEndian(packet) != 3 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4)) != payloadSize ||
            BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6)) != ushort.MaxValue) return null;
        string Field(int offset, int length)
        {
            var bytes = packet.AsSpan(8 + offset,length);
            int end = bytes.IndexOf((byte)0);
            return Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]).Trim();
        }
        return new(Field(72,32), Field(104,32), Field(216,16), Field(232,16),
            new IPAddress(packet.AsSpan(8 + 36,4)).ToString(), Convert.ToHexString(packet.AsSpan(8 + 10,6)));
    }
}
