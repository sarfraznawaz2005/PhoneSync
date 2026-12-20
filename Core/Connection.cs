using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace PhoneSync.Core
{
    public enum LinkState { Disconnected, Connecting, Pairing, Connected }

    /// <summary>Keeps one connection to the phone alive and reconnects when it drops.</summary>
    internal sealed class Connection
    {
        private readonly Settings _cfg;
        private CancellationTokenSource _run;
        private Channel _ch;
        private volatile bool _pairingWanted;
        private string _lastDrop;
        private volatile bool _onFallback;          // Wi-Fi is selected, but this session runs on Bluetooth
        private Transports.BtDevice _btFound;       // Bluetooth device found automatically; saved after a good session

        public LinkState State { get; private set; } = LinkState.Disconnected;
        public string StatusText { get; private set; } = "Not connected";
        public string TransportText { get; private set; } = "";

        public event Action StateChanged;
        public event Action<string> PairingCode;          // null = hide
        public event Action<JsonObject> Message;

        public Connection(Settings cfg) { _cfg = cfg; }

        public void Start(bool pairNew = false)
        {
            Stop();
            _pairingWanted = pairNew || string.IsNullOrEmpty(_cfg.PhoneId);
            _run = new CancellationTokenSource();
            var ct = _run.Token;
            Task.Run(() => LoopAsync(ct));
        }

        public void Stop()
        {
            try { _run?.Cancel(); } catch { }
            _run = null;
            try { _ch?.Dispose(); } catch { }
            _ch = null;
            PairingCode?.Invoke(null);
            SetState(LinkState.Disconnected, "Not connected");
        }

        public async Task<bool> SendAsync(JsonObject m)
        {
            var ch = _ch;
            if (ch == null || State != LinkState.Connected) return false;
            try { await ch.SendAsync(m); return true; }
            catch { try { ch.Dispose(); } catch { } return false; }
        }

        private void SetState(LinkState s, string text)
        {
            State = s;
            StatusText = text;
            StateChanged?.Invoke();
        }

        private async Task LoopAsync(CancellationToken ct)
        {
            int delay = 2;
            while (!ct.IsCancellationRequested)
            {
                bool hadSession = false;
                try
                {
                    SetState(LinkState.Connecting, "Connecting…");
                    var (stream, owner) = await OpenAsync(ct);
                    using var ch = new Channel(stream, owner);
                    _ch = ch;
                    await ch.HandshakeAsync(Environment.MachineName, ct).WaitAsync(TimeSpan.FromSeconds(20), ct);
                    hadSession = await SessionAsync(ch, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception e)
                {
                    SetState(LinkState.Disconnected, Friendly(e));
                }
                finally
                {
                    _ch = null;
                    PairingCode?.Invoke(null);
                }
                if (ct.IsCancellationRequested) break;
                if (State != LinkState.Disconnected)
                    SetState(LinkState.Disconnected, "Connection lost" + (_lastDrop != null ? $" ({_lastDrop})" : "") + ". Retrying…");
                _lastDrop = null;
                delay = hadSession ? 2 : Math.Min(delay * 2, 10);
                try { await Task.Delay(TimeSpan.FromSeconds(delay), ct); } catch { break; }
            }
        }

        private static string Friendly(Exception e)
        {
            var m = e is AggregateException a && a.InnerException != null ? a.InnerException.Message : e.Message;
            if (e is TimeoutException) m = "The phone did not answer.";
            return m.Length > 160 ? m.Substring(0, 160) + "…" : m;
        }

        private async Task<(Stream, IDisposable)> OpenAsync(CancellationToken ct)
        {
            _onFallback = false;
            switch (_cfg.Transport)
            {
                case TransportKind.Usb:
                    TransportText = "USB";
                    return await Transports.ConnectUsbAsync(_cfg.AdbPath, ct);
                case TransportKind.Bluetooth:
                    TransportText = "Bluetooth";
                    return await OpenBluetoothAnyAsync(ct);
                default:
                    TransportText = "Wi-Fi";
                    try { return await OpenWifiAsync(ct); }
                    catch (Exception wifiErr) when (!ct.IsCancellationRequested && _cfg.BluetoothFallback && !_pairingWanted)
                    {
                        SetState(LinkState.Connecting, "Wi-Fi failed. Trying Bluetooth…");
                        try
                        {
                            var r = await OpenBluetoothAnyAsync(ct);
                            TransportText = "Bluetooth (Wi-Fi not reachable)";
                            _onFallback = true;
                            return r;
                        }
                        catch (Exception btErr) when (!ct.IsCancellationRequested)
                        {
                            throw new IOException(Friendly(wifiErr) + " Bluetooth also failed: " + Friendly(btErr));
                        }
                    }
            }
        }

        /// <summary>Every address worth trying: the saved one, all addresses the phone reported, and this PC's
        /// gateways (the phone, when the PC uses its hotspot).</summary>
        private System.Collections.Generic.List<string> Candidates()
        {
            var list = new System.Collections.Generic.List<string>();
            void Add(string h) { h = h?.Trim(); if (!string.IsNullOrEmpty(h) && !list.Contains(h)) list.Add(h); }
            Add(_cfg.FixedHost);
            Add(_cfg.PhoneHost);
            foreach (var h in _cfg.KnownHosts ?? new()) Add(h);
            foreach (var g in Transports.Gateways()) Add(g);
            return list;
        }

        private void SaveHost(string host)
        {
            if (host == _cfg.PhoneHost) return;
            _cfg.PhoneHost = host;
            _cfg.Save();
        }

        private async Task<(Stream, IDisposable)> OpenWifiAsync(CancellationToken ct)
        {
            _onFallback = false;
            var tried = Candidates();
            var hit = await Transports.ConnectFirstAsync(tried, Transports.TcpPort, ct);
            if (hit is { } h) { SaveHost(h.host); return (h.stream, h.owner); }
            // the phone may have a new address on this network: search for it
            var pick = await FindPhoneOnWifiAsync(ct);
            if (pick == null)
                throw new IOException(tried.Count == 0
                    ? "Phone not found on the network. Open PhoneSync on the phone, or type its address in Settings."
                    : $"Phone not reachable (tried {string.Join(", ", tried)}). Is PhoneSync running on the phone?");
            SaveHost(pick.Host);
            return await Transports.ConnectTcpAsync(pick.Host, Transports.TcpPort, ct);
        }

        /// <summary>Looks for the paired phone on the local network. Returns null when it is not there.</summary>
        private async Task<FoundPhone> FindPhoneOnWifiAsync(CancellationToken ct)
        {
            var found = await Transports.DiscoverAsync(3000, ct);
            FoundPhone pick = null;
            if (!string.IsNullOrEmpty(_cfg.PhoneId))
            {
                var fp = Crypto.Fingerprint(Convert.FromBase64String(_cfg.PhoneId));
                pick = found.FirstOrDefault(f => f.Fingerprint == fp);
            }
            if (pick == null && _pairingWanted && found.Count == 1) pick = found[0];
            if (pick == null && found.Count > 1 && _pairingWanted) throw new IOException("More than one phone found. Pick yours in Settings.");
            return pick;
        }

        /// <summary>Bluetooth to the chosen device, or else to each paired Bluetooth device until one runs PhoneSync.
        /// The handshake then checks that it is the paired phone.</summary>
        private async Task<(Stream, IDisposable)> OpenBluetoothAnyAsync(CancellationToken ct)
        {
            _btFound = null;
            if (await Transports.BluetoothOnAsync() == false)
                throw new IOException("Bluetooth is off on this PC. Turn it on in Windows Settings › Bluetooth.");
            if (!string.IsNullOrEmpty(_cfg.BluetoothDeviceId))
                return await Transports.ConnectBluetoothAsync(_cfg.BluetoothDeviceId, ct);
            var list = await Transports.PairedBluetoothDevicesAsync();
            var phones = new System.Collections.Generic.List<Transports.BtDevice>();
            foreach (var d in list) if (await Transports.IsPhoneAsync(d.Id) != false) phones.Add(d);   // skip headphones, speakers...
            if (phones.Count == 0) throw new IOException("No phone is paired with this PC over Bluetooth. Pair it in Windows Settings › Bluetooth.");
            // the phone that has the paired phone's name first
            var name = _cfg.PhoneName ?? "";
            phones = phones.OrderBy(d => name.Length > 0 && (name.Contains(d.Name, StringComparison.OrdinalIgnoreCase) || d.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) ? 0 : 1).ToList();
            Exception last = null;
            foreach (var d in phones)
            {
                using var one = CancellationTokenSource.CreateLinkedTokenSource(ct);
                one.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    var r = await Transports.ConnectBluetoothAsync(d.Id, one.Token);
                    _btFound = d;
                    return r;
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { last = e; }
            }
            throw new IOException("Phone not found over Bluetooth. Pair the phone in Windows Bluetooth settings.", last);
        }

        /// <summary>The handshake proved this Bluetooth device is the paired phone: use it directly next time.</summary>
        private void RememberBt()
        {
            var d = _btFound; _btFound = null;
            if (d == null) return;
            _cfg.BluetoothDeviceId = d.Id;
            _cfg.BluetoothDeviceName = d.Name;
            _cfg.Save();
        }

        private async Task<bool> WifiBackAsync(CancellationToken ct)
        {
            try
            {
                var hit = await Transports.ConnectFirstAsync(Candidates(), Transports.TcpPort, ct);
                if (hit is { } h) { h.owner.Dispose(); h.stream.Dispose(); return true; }
                // a discovery reply is not enough: TCP must also work, or the link would flip every minute
                var pick = await FindPhoneOnWifiAsync(ct);
                if (pick == null) return false;
                var (st2, owner2) = await Transports.ConnectTcpAsync(pick.Host, Transports.TcpPort, ct);
                owner2.Dispose(); st2.Dispose();
                SaveHost(pick.Host);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Runs one connected session. Returns true if it got to the Connected state.</summary>
        private async Task<bool> SessionAsync(Channel ch, CancellationToken outer)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
            var ct = cts.Token;
            long lastRecv = Environment.TickCount64;
            bool reached = false;

            // keep-alive + dead-link detection
            int ticks = 0;
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try { await Task.Delay(15000, ct); } catch { return; }
                    if (Environment.TickCount64 - lastRecv > 50000) { cts.Cancel(); try { ch.Dispose(); } catch { } return; }
                    try { await ch.SendAsync(new JsonObject { ["t"] = "ping" }, ct); } catch { }
                    if (_onFallback && ++ticks % 4 == 0 && await WifiBackAsync(ct))
                    {
                        _lastDrop = "Wi-Fi works again, switching from Bluetooth";
                        cts.Cancel(); try { ch.Dispose(); } catch { }
                        return;
                    }
                }
            });

            string peerB64 = Convert.ToBase64String(ch.PeerId);
            bool pinnedMatch = _cfg.PhoneId == peerB64;
            if (!pinnedMatch && !_pairingWanted)
                throw new IOException("A different phone answered. Use Settings > Pair new phone if you changed phones.");

            byte[] npc = null;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var m = await ch.ReceiveAsync(ct);
                    lastRecv = Environment.TickCount64;
                    var t = (string)m["t"];
                    switch (t)
                    {
                        case "welcome":
                            var tr = (string)m["transport"];
                            if (tr == "usb") TransportText = "USB";
                            if ((bool?)m["paired"] == true && pinnedMatch)
                            {
                                reached = true; RememberBt();
                                SetState(LinkState.Connected, "Connected");
                                break;
                            }
                            // start pairing
                            npc = RandomNumberGenerator.GetBytes(32);
                            SetState(LinkState.Pairing, "Pairing…");
                            await ch.SendAsync(new JsonObject { ["t"] = "pair1", ["c"] = Convert.ToBase64String(Crypto.Sha256(npc)) }, ct);
                            break;
                        case "pair2":
                            if (npc == null) break;
                            var nph = Convert.FromBase64String((string)m["n"]);
                            await ch.SendAsync(new JsonObject { ["t"] = "pair3", ["n"] = Convert.ToBase64String(npc) }, ct);
                            PairingCode?.Invoke(Crypto.Sas(npc, nph, ch.Transcript));
                            SetState(LinkState.Pairing, $"Type the code on your phone ({ch.PeerName})");
                            break;
                        case "paired":
                            if (npc == null) break;
                            _cfg.PhoneId = peerB64;
                            _cfg.PhoneName = ch.PeerName;
                            _cfg.Save();
                            _pairingWanted = false;
                            pinnedMatch = true;
                            PairingCode?.Invoke(null);
                            reached = true; RememberBt();
                            SetState(LinkState.Connected, "Connected");
                            break;
                        case "pairFail":
                            PairingCode?.Invoke(null);
                            throw new IOException("Pairing failed: wrong code typed 3 times.");
                        case "pong":
                            break;
                        default:
                            if (State == LinkState.Connected) Message?.Invoke(m);
                            break;
                    }
                }
            }
            catch (Exception ex) when (reached && !outer.IsCancellationRequested)
            {
                // dropped after a good session: reconnect quickly
                _lastDrop = ex is OperationCanceledException ? "no answer from phone" : ex.Message;
            }
            finally { cts.Cancel(); }
            return reached;
        }
    }
}
