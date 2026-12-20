using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PhoneSync.Core
{
    /// <summary>"Show phone screen": runs scrcpy (Apache-2.0, github.com/Genymobile/scrcpy) over adb, by USB or Wi-Fi
    /// (Android 11+ wireless debugging). Checks what is missing and tells the user what to do on the phone.</summary>
    internal static class PhoneScreen
    {
        // shortcut: version and checksum are fixed; a new scrcpy release needs these 3 lines updated.
        private const string ZipUrl = "https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip";
        private const string ZipSha256 = "c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4";
        public const long ZipSize = 11_573_911;

        /// <summary>Where the downloaded scrcpy goes (program files belong in Local, not Roaming).</summary>
        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneSync", "scrcpy");

        private static string Downloaded()
        {
            try { return Directory.Exists(Dir) ? Directory.EnumerateFiles(Dir, "scrcpy.exe", SearchOption.AllDirectories).FirstOrDefault() : null; }
            catch { return null; }
        }

        /// <summary>adb.exe that comes with the downloaded scrcpy, or null.</summary>
        public static string BundledAdb()
        {
            var s = Downloaded();
            var a = s == null ? null : Path.Combine(Path.GetDirectoryName(s)!, "adb.exe");
            return a != null && File.Exists(a) ? a : null;
        }

        /// <summary>The downloaded scrcpy first (checked), else one on the PATH (for example from winget).</summary>
        public static string FindScrcpy()
        {
            var d = Downloaded();
            if (d != null) return d;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try { var p = Path.Combine(dir.Trim(), "scrcpy.exe"); if (File.Exists(p)) return p; } catch { }
            }
            return null;
        }

        /// <summary>Downloads the fixed scrcpy release from GitHub, checks its SHA-256, and unpacks it into <see cref="Dir"/>.</summary>
        public static async Task DownloadAsync(Action<int> progress, CancellationToken ct)
        {
            var zip = Path.Combine(Path.GetTempPath(), $"phonesync-scrcpy-{Guid.NewGuid():N}.zip");
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
                using (var resp = await http.GetAsync(ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = File.Create(zip);
                    using var sha = SHA256.Create();
                    var buf = new byte[81920];
                    long got = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        got += n;
                        if (got > ZipSize) throw new IOException("The download is larger than expected. Nothing was installed.");
                        sha.TransformBlock(buf, 0, n, null, 0);
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        progress?.Invoke((int)(got * 100 / ZipSize));
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    if (!string.Equals(Convert.ToHexString(sha.Hash), ZipSha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The download failed the safety check (wrong checksum). Nothing was installed.");
                }
                var tmp = Dir + ".new";
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                ZipFile.ExtractToDirectory(zip, tmp);   // .NET refuses entries that point outside tmp
                if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
                Directory.Move(tmp, Dir);
            }
            finally
            {
                try { File.Delete(zip); } catch { }
            }
        }

        // ---------------- checks ----------------

        public sealed class Result
        {
            /// <summary>adb serial of the phone. Set: ready to show the screen.</summary>
            public string Serial;
            /// <summary>What the user must do, in order.</summary>
            public List<string> Steps = new();
            /// <summary>Wi-Fi: show the pairing code box.</summary>
            public bool NeedPair;
        }

        internal sealed class Device { public string Serial, State, Model; }

        internal static bool IsWireless(string serial) =>
            serial.Contains("._adb-tls-connect", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(serial, @"^\d+\.\d+\.\d+\.\d+:\d+$");

        private static string IpOf(string serial) { int i = serial.LastIndexOf(':'); return i > 0 ? serial.Substring(0, i) : ""; }

        /// <summary>Parses "adb devices -l". Skips the header and "* daemon started" lines.</summary>
        internal static List<Device> ParseDevices(string text) =>
            text.Split('\n').Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("*") && !l.StartsWith("List of devices"))
                .Select(l => l.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                .Where(p => p.Length >= 2)
                .Select(p => new Device
                {
                    Serial = p[0], State = p[1],
                    Model = p.FirstOrDefault(x => x.StartsWith("model:"))?.Substring(6).Replace('_', ' ') ?? "",
                }).ToList();

        /// <summary>Parses "adb mdns services": (kind "connect" or "pairing", ip, port).</summary>
        internal static List<(string Kind, string Ip, int Port)> ParseMdns(string text) =>
            Regex.Matches(text, @"_adb-tls-(connect|pairing)\._tcp\.?\s+(\d+\.\d+\.\d+\.\d+):(\d+)")
                 .Select(m => (m.Groups[1].Value, m.Groups[2].Value, int.Parse(m.Groups[3].Value))).ToList();

        /// <summary>With several phones, prefer the one whose model is in the paired phone's name.</summary>
        private static Device Pick(IEnumerable<Device> ready, string phoneModel)
        {
            static string Norm(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray());   // "SM_G991B" vs "SM-G991B"
            var l = ready.ToList();
            return l.FirstOrDefault(d => Norm(d.Model).Length > 0 && Norm(phoneModel).Contains(Norm(d.Model), StringComparison.OrdinalIgnoreCase)) ?? l.FirstOrDefault();
        }

        private static async Task<List<Device>> DevicesAsync(string adb, CancellationToken ct) =>
            ParseDevices(await Transports.RunAdbAsync(adb, "devices -l", ct));

        private static async Task<List<(string Kind, string Ip, int Port)>> MdnsAsync(string adb, CancellationToken ct)
        {
            try { return ParseMdns(await Transports.RunAdbAsync(adb, "mdns services", ct)); }
            catch { return new(); }
        }

        /// <summary>Is the phone ready on the chosen link? If not, which steps are left.
        /// <paramref name="phoneIps"/>: the phone's known addresses, to find it among other devices on the Wi-Fi.</summary>
        public static async Task<Result> CheckAsync(string adb, bool wifi, PhoneInfo info, ICollection<string> phoneIps, CancellationToken ct)
        {
            var r = new Result();
            if (adb == null) { r.Steps.Add("adb.exe was not found. Set its path in Settings › Connect by › USB cable."); return r; }
            var devs = await DevicesAsync(adb, ct);
            if (!wifi)
            {
                var usb = devs.Where(d => !IsWireless(d.Serial)).ToList();
                var ok = Pick(usb.Where(d => d.State == "device"), info.Model);
                if (ok != null) { r.Serial = ok.Serial; return r; }
                PhoneSteps(info, r, false);
                if (usb.Any(d => d.State == "unauthorized"))
                    r.Steps.Add("On the phone, tap Allow on \"Allow USB debugging?\". Tick \"Always allow from this computer\" first.");
                else if (usb.Count == 0)
                    r.Steps.Add("Connect the phone to this PC with a USB cable. Use a data cable: some cables only charge.");
                else
                    r.Steps.Add("Disconnect the USB cable and connect it again.");
            }
            else
            {
                Device Ready(List<Device> l)
                {
                    var w = l.Where(d => IsWireless(d.Serial) && d.State == "device").ToList();
                    return w.FirstOrDefault(d => phoneIps.Contains(IpOf(d.Serial))) ?? Pick(w, info.Model);
                }
                var ok = Ready(devs);
                if (ok == null && info.WifiDebug != false)
                {
                    // a paired phone announces its (changing) port on the network: connect to it
                    foreach (var s in (await MdnsAsync(adb, ct)).Where(s => s.Kind == "connect" && (phoneIps.Count == 0 || phoneIps.Contains(s.Ip))))
                        try { await Transports.RunAdbAsync(adb, $"connect {s.Ip}:{s.Port}", ct); } catch { }
                    ok = Ready(await DevicesAsync(adb, ct));
                }
                if (ok != null) { r.Serial = ok.Serial; return r; }
                PhoneSteps(info, r, true);
                r.Steps.Add("Connect the phone and this PC to the same Wi-Fi.");
                if (info.WifiDebug != false)
                {
                    r.NeedPair = true;
                    r.Steps.Add("Pair one time: on the phone, open Developer options › Wireless debugging › Pair device with pairing code. Type the 6-digit code below and click Pair. Already paired? Type the IP address and port from the Wireless debugging screen and click Connect.");
                }
            }
            if (Regex.IsMatch(info.Model ?? "", "xiaomi|redmi|poco", RegexOptions.IgnoreCase))
                r.Steps.Add("Xiaomi, Redmi and POCO: also turn on Developer options › USB debugging (Security settings), then restart the phone. Without it, you can see the screen but you cannot control it.");
            return r;
        }

        /// <summary>Steps from the phone's own report. Unknown (null) adds nothing: the adb checks still find the problem.</summary>
        private static void PhoneSteps(PhoneInfo info, Result r, bool wifi)
        {
            if (info.DevOptions == false)
                r.Steps.Add("Turn on Developer options: Settings › About phone › tap Build number 7 times. (Samsung: About phone › Software information.)");
            if (info.UsbDebug == false)
                r.Steps.Add("Turn on USB debugging: Settings › System › Developer options › USB debugging.");
            if (wifi && info.WifiDebug == false)
                r.Steps.Add("Turn on Wireless debugging: Settings › System › Developer options › Wireless debugging. Tap Allow for this Wi-Fi.");
        }

        /// <summary>Pairs with the phone for wireless debugging. <paramref name="address"/> may be empty: then the pairing
        /// port is found on the network. Returns null when paired, else a message for the user.</summary>
        public static async Task<string> PairAsync(string adb, string address, string code, ICollection<string> phoneIps, CancellationToken ct)
        {
            code = new string((code ?? "").Where(char.IsDigit).ToArray());
            if (code.Length != 6) return "Type the 6-digit code that the phone shows.";
            address = (address ?? "").Trim();
            if (address.Length == 0)
            {
                var s = (await MdnsAsync(adb, ct)).Where(x => x.Kind == "pairing").ToList();
                var hit = s.FirstOrDefault(x => phoneIps.Contains(x.Ip));
                if (hit.Ip == null && s.Count == 1) hit = s[0];
                if (hit.Ip == null)
                    return "PhoneSync cannot find the phone's pairing screen. Type the IP address and port shown under the code on the phone (for example 192.168.1.5:37123).";
                address = $"{hit.Ip}:{hit.Port}";
            }
            if (!Regex.IsMatch(address, @"^\d+\.\d+\.\d+\.\d+:\d+$")) return "Type the address like this: 192.168.1.5:37123";
            try
            {
                var o = await Transports.RunAdbAsync(adb, $"pair {address} {code}", ct);
                return o.Contains("Successfully", StringComparison.OrdinalIgnoreCase) ? null : "Pairing failed: " + o.Trim();
            }
            catch (IOException e) { return "Pairing failed. Check the code and try again. (" + e.Message + ")"; }
        }

        /// <summary>Connects to an already paired phone at the IP:port its Wireless debugging screen shows
        /// (for networks where the phone cannot be found by itself). Returns null when connected, else a message.</summary>
        public static async Task<string> ConnectAsync(string adb, string address, CancellationToken ct)
        {
            address = (address ?? "").Trim();
            if (!Regex.IsMatch(address, @"^\d+\.\d+\.\d+\.\d+:\d+$")) return "Type the address like this: 192.168.1.5:41234";
            try
            {
                var o = await Transports.RunAdbAsync(adb, $"connect {address}", ct);
                return o.Contains("connected to", StringComparison.OrdinalIgnoreCase) && !o.Contains("cannot", StringComparison.OrdinalIgnoreCase)
                    ? null : "Could not connect: " + o.Trim();
            }
            catch (IOException e) { return "Could not connect. (" + e.Message + ")"; }
        }

        // ---------------- run ----------------

        /// <summary>Starts scrcpy. Returns null when it runs (or the user closed it), else its last messages.</summary>
        public static async Task<string> LaunchAsync(string scrcpy, string adb, string serial, string title)
        {
            var psi = new ProcessStartInfo(scrcpy)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(scrcpy)!,
            };
            psi.ArgumentList.Add("--serial=" + serial);
            psi.ArgumentList.Add("--window-title=" + title);
            // keep the phone awake while shown (scrcpy restores the phone's own delay on exit; --stay-awake works only when charging).
            // shortcut: 30 min, not "forever": if scrcpy crashes, the phone keeps this delay until changed in its Settings.
            psi.ArgumentList.Add("--screen-off-timeout=1800");
            psi.ArgumentList.Add("--power-off-on-close");   // closing the window turns the phone screen off (locks it)
            psi.Environment["ADB"] = adb;   // same adb as PhoneSync: two adb versions stop each other's server
            var log = new ConcurrentQueue<string>();
            void Add(string line) { if (string.IsNullOrWhiteSpace(line)) return; log.Enqueue(line); while (log.Count > 8) log.TryDequeue(out _); }
            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => Add(e.Data);
            p.ErrorDataReceived += (_, e) => Add(e.Data);
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            // scrcpy fails fast (no device, refused); a screen that shows keeps it running
            using var to = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await p.WaitForExitAsync(to.Token); }
            catch (OperationCanceledException) { return null; }
            p.WaitForExit();   // flush the output events
            return p.ExitCode == 0 ? null : string.Join("\n", log);
        }
    }
}
