using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace PhoneSync.Core
{
    internal sealed class FoundPhone
    {
        public string Name { get; set; }
        public string Host { get; set; }
        public string Fingerprint { get; set; }
        public override string ToString() => $"{Name}  ({Host})";
    }

    internal static class Transports
    {
        public const int TcpPort = 47800;
        public const int UdpPort = 47801;
        public const int UsbLocalPort = 47802;
        public static readonly Guid BtUuid = Guid.Parse("6b1f3a52-5c3e-4d7a-9a51-2f7c0e9b4a11");

        // ---------------- Wi-Fi ----------------

        public static async Task<(Stream, IDisposable)> ConnectTcpAsync(string host, int port, CancellationToken ct)
        {
            var c = new TcpClient { NoDelay = true };
            try
            {
                using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
                to.CancelAfter(TimeSpan.FromSeconds(15));   // a sleeping phone can take 10+ s to wake its Wi-Fi
                await c.ConnectAsync(host, port, to.Token);
                return (c.GetStream(), c);
            }
            catch { c.Dispose(); throw; }
        }

        /// <summary>Asks the local network "where is PhoneSync?" and collects answers.</summary>
        public static async Task<List<FoundPhone>> DiscoverAsync(int waitMs, CancellationToken ct)
        {
            var found = new Dictionary<string, FoundPhone>();
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            var probe = Encoding.UTF8.GetBytes("PHONESYNC?1");
            foreach (var target in BroadcastAddresses())
                try { await udp.SendAsync(probe, probe.Length, new IPEndPoint(target, UdpPort)); } catch { }
            // many phones ignore broadcasts (power saving), so also ask every address on the local network directly
            foreach (var target in SubnetHosts())
                try { await udp.SendAsync(probe, probe.Length, new IPEndPoint(target, UdpPort)); } catch { }

            var end = DateTime.UtcNow.AddMilliseconds(waitMs);
            while (DateTime.UtcNow < end && !ct.IsCancellationRequested)
            {
                using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
                to.CancelAfter(end - DateTime.UtcNow);
                try
                {
                    var r = await udp.ReceiveAsync(to.Token);
                    var s = Encoding.UTF8.GetString(r.Buffer);
                    if (!s.StartsWith("PHONESYNC!")) continue;
                    var j = JsonNode.Parse(s.Substring(10))!.AsObject();
                    var host = r.RemoteEndPoint.Address.ToString();
                    found[host] = new FoundPhone { Name = (string)j["name"] ?? "Phone", Host = host, Fingerprint = (string)j["fp"] ?? "" };
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
            return found.Values.ToList();
        }

        /// <summary>IPv4 gateways of this PC. When the PC uses the phone's hotspot, the gateway is the phone.</summary>
        public static List<string> Gateways()
        {
            var r = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var g in ni.GetIPProperties().GatewayAddresses)
                        if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))
                            r.Add(g.Address.ToString());
                }
            }
            catch { }
            return r.Distinct().ToList();
        }

        /// <summary>Tries all hosts at the same time. Returns the first that accepts a TCP connection, or null.</summary>
        public static async Task<(Stream stream, IDisposable owner, string host)?> ConnectFirstAsync(IList<string> hosts, int port, CancellationToken ct)
        {
            if (hosts.Count == 0) return null;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var tasks = hosts.Select(async h => { var (s, o) = await ConnectTcpAsync(h, port, stop.Token); return (s, o, h); }).ToList();
            (Stream, IDisposable, string)? winner = null;
            var pending = new List<Task<(Stream, IDisposable, string)>>(tasks);
            while (pending.Count > 0)
            {
                var t = await Task.WhenAny(pending);
                pending.Remove(t);
                if (t.Status == TaskStatus.RanToCompletion) { winner = t.Result; break; }
            }
            stop.Cancel();
            // close connections that finished after the winner
            foreach (var t in pending)
                _ = t.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion) { x.Result.Item2.Dispose(); } }, TaskScheduler.Default);
            ct.ThrowIfCancellationRequested();
            return winner;
        }

        /// <summary>Every host address of this PC's local networks (only networks of up to 1022 hosts).</summary>
        private static IEnumerable<IPAddress> SubnetHosts()
        {
            var list = new List<IPAddress>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null || ua.PrefixLength < 22) continue;
                    uint ip = ToUint(ua.Address), mask = ToUint(ua.IPv4Mask);
                    uint net = ip & mask, bcast = net | ~mask;
                    for (uint h = net + 1; h < bcast; h++)
                        if (h != ip) list.Add(FromUint(h));
                }
            }
            return list.Distinct();
        }

        private static uint ToUint(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        private static IPAddress FromUint(uint v) => new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });

        private static IEnumerable<IPAddress> BroadcastAddresses()
        {
            var list = new List<IPAddress> { IPAddress.Broadcast };
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var b = new byte[4];
                    for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                    list.Add(new IPAddress(b));
                }
            }
            return list.Distinct();
        }

        // ---------------- USB (adb forward) ----------------

        public static string FindAdb(string configured)
        {
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
            foreach (var v in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            {
                var d = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(d))
                {
                    var p = Path.Combine(d, "platform-tools", "adb.exe");
                    if (File.Exists(p)) return p;
                }
            }
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe");
            if (File.Exists(local)) return local;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    var p = Path.Combine(dir.Trim(), "adb.exe");
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            // the scrcpy that "Show phone screen" downloads comes with its own adb.exe
            return PhoneScreen.BundledAdb();
        }

        public static async Task<string> RunAdbAsync(string adb, string args, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(adb, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
            to.CancelAfter(TimeSpan.FromSeconds(15));
            try { await p.WaitForExitAsync(to.Token); }
            catch { try { p.Kill(); } catch { } throw new IOException("adb did not answer"); }
            var o = await outTask + await errTask;
            if (p.ExitCode != 0) throw new IOException("adb: " + o.Trim());
            return o;
        }

        public static async Task<(Stream, IDisposable)> ConnectUsbAsync(string adbConfigured, CancellationToken ct)
        {
            var adb = FindAdb(adbConfigured) ?? throw new IOException("adb.exe not found. Install Android platform-tools or set the adb path in Settings.");
            var devs = await RunAdbAsync(adb, "devices", ct);
            var lines = devs.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0) throw new IOException("No phone found on USB. Plug in the cable and turn on USB debugging.");
            if (lines.All(l => l.EndsWith("unauthorized"))) throw new IOException("On the phone, tap Allow on the \"Allow USB debugging?\" message.");
            await RunAdbAsync(adb, $"forward tcp:{UsbLocalPort} tcp:{TcpPort}", ct);
            return await ConnectTcpAsync("127.0.0.1", UsbLocalPort, ct);
        }

        // ---------------- Bluetooth (RFCOMM via WinRT) ----------------

        public sealed class BtDevice
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public override string ToString() => Name;
        }

        public static async Task<List<BtDevice>> PairedBluetoothDevicesAsync()
        {
            var sel = Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var all = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(sel);
            // Windows also keeps pairings made with an old or removed Bluetooth adapter. Those cannot connect:
            // keep only devices paired with the adapter in use now (its address is part of the device ID).
            string mine = null;
            try
            {
                var a = await Windows.Devices.Bluetooth.BluetoothAdapter.GetDefaultAsync();
                if (a != null)
                {
                    var hex = a.BluetoothAddress.ToString("x12");
                    mine = string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2))) + "-";
                }
            }
            catch { }
            return all.Where(d => mine == null || d.Id.Contains(mine, StringComparison.OrdinalIgnoreCase))
                      .Select(d => new BtDevice { Id = d.Id, Name = string.IsNullOrEmpty(d.Name) ? d.Id : d.Name }).ToList();
        }

        /// <summary>True when Windows lists the device as a phone (skips headphones, speakers, watches).
        /// Null when Windows cannot tell.</summary>
        public static async Task<bool?> IsPhoneAsync(string deviceId)
        {
            try
            {
                using var dev = await Windows.Devices.Bluetooth.BluetoothDevice.FromIdAsync(deviceId);
                if (dev?.ClassOfDevice == null) return null;
                return dev.ClassOfDevice.MajorClass == Windows.Devices.Bluetooth.BluetoothMajorClass.Phone;
            }
            catch { return null; }
        }

        /// <summary>False when this PC's Bluetooth is switched off. Null when it cannot be read.</summary>
        public static async Task<bool?> BluetoothOnAsync()
        {
            try
            {
                var radios = await Windows.Devices.Radios.Radio.GetRadiosAsync();
                var bt = radios.Where(r => r.Kind == Windows.Devices.Radios.RadioKind.Bluetooth).ToList();
                if (bt.Count == 0) return false;
                return bt.Any(r => r.State == Windows.Devices.Radios.RadioState.On);
            }
            catch { return null; }
        }

        public static async Task<(Stream, IDisposable)> ConnectBluetoothAsync(string deviceId, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(deviceId)) throw new IOException("Pick your phone in Settings > Bluetooth first.");
            var dev = await Windows.Devices.Bluetooth.BluetoothDevice.FromIdAsync(deviceId).AsTask(ct)
                      ?? throw new IOException("Bluetooth device not found. Is Bluetooth on?");
            var res = await dev.GetRfcommServicesForIdAsync(
                Windows.Devices.Bluetooth.Rfcomm.RfcommServiceId.FromUuid(BtUuid),
                Windows.Devices.Bluetooth.BluetoothCacheMode.Uncached).AsTask(ct);
            if (res.Services.Count == 0)
            {
                dev.Dispose();
                throw new IOException("PhoneSync is not ready on the phone over Bluetooth. Open the phone app and allow Bluetooth.");
            }
            var svc = res.Services[0];
            var sock = new Windows.Networking.Sockets.StreamSocket();
            try
            {
                await sock.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName).AsTask(ct);
            }
            catch
            {
                sock.Dispose(); dev.Dispose();
                throw;
            }
            var stream = new DuplexStream(
                System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(sock.InputStream, 0),
                System.IO.WindowsRuntimeStreamExtensions.AsStreamForWrite(sock.OutputStream, 0));
            return (stream, new Disposables(sock, dev));
        }

        private sealed class Disposables : IDisposable
        {
            private readonly IDisposable[] _d;
            public Disposables(params IDisposable[] d) { _d = d; }
            public void Dispose() { foreach (var x in _d) try { x.Dispose(); } catch { } }
        }
    }

    /// <summary>Joins a read stream and a write stream into one.</summary>
    internal sealed class DuplexStream : Stream
    {
        private readonly Stream _r, _w;
        public DuplexStream(Stream r, Stream w) { _r = r; _w = w; }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => _r.Read(b, o, c);
        public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => _r.ReadAsync(b, o, c, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default) => _r.ReadAsync(m, ct);
        public override void Write(byte[] b, int o, int c) => _w.Write(b, o, c);
        public override Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) => _w.WriteAsync(b, o, c, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> m, CancellationToken ct = default) => _w.WriteAsync(m, ct);
        public override void Flush() => _w.Flush();
        public override Task FlushAsync(CancellationToken ct) => _w.FlushAsync(ct);
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        protected override void Dispose(bool d) { if (d) { try { _r.Dispose(); } catch { } try { _w.Dispose(); } catch { } } base.Dispose(d); }
    }
}
