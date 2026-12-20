using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PhoneSync.Core
{
    /// <summary>App logic: the notification list, phone info, and commands. All public members run on the UI thread.</summary>
    internal sealed class Controller : Bindable
    {
        private readonly Settings _cfg;
        private readonly Dispatcher _ui;
        private readonly Dictionary<string, ImageSource> _icons = new();
        private readonly DispatcherTimer _saveTimer;
        private static string HistoryFile => Path.Combine(Settings.Dir, "history.json");
        private static string HiddenFile => Path.Combine(Settings.Dir, "hidden.json");
        private static string LogFile => Path.Combine(Settings.Dir, "recent.json");
        private const int LogMax = 500;

        // Items the user removed on the PC while they are still on the phone: key -> version.
        // A reconnect or sync sends them again; they stay hidden until the app changes them (new message).
        private Dictionary<string, string> _hidden = new();
        private static string Version(NotificationItem n) => $"{n.Title}\u0001{n.When}";
        private void Hide(NotificationItem n) { if (!string.IsNullOrEmpty(n.Key)) _hidden[n.Key] = Version(n); }
        private static string IconDir => Path.Combine(Settings.Dir, "icons");

        public Connection Link { get; }
        public ObservableCollection<NotificationItem> Items { get; } = new();
        public PhoneInfo Info { get; } = new();
        /// <summary>History: the last 500 notifications received, newest first. Kept after Clear all or ✕.</summary>
        public ObservableCollection<NotificationItem> Log { get; } = new();

        private string _pairCode;
        public string PairCode { get => _pairCode; private set { if (Set(ref _pairCode, value)) Raise(nameof(IsPairing)); } }
        public bool IsPairing => !string.IsNullOrEmpty(PairCode);

        public LinkState State => Link.State;
        public bool IsConnected => Link.State == LinkState.Connected;
        public string StatusLine => Link.State == LinkState.Connected ? $"Connected via {Link.TransportText}" : Link.StatusText;
        /// <summary>One word for the header: "Wi-Fi", "Bluetooth" or "USB". Empty when not connected.</summary>
        public string TransportWord => !IsConnected ? "" : Link.TransportText.StartsWith("Bluetooth") ? "Bluetooth" : Link.TransportText;
        public string PhoneTitle => !string.IsNullOrEmpty(Info.Model) ? Info.Model : (string.IsNullOrEmpty(_cfg.PhoneName) ? "No phone paired" : _cfg.PhoneName);
        public int UnreadCount => Items.Count(i => !i.Read);

        public event Action<NotificationItem> NewNotification;
        public event Action<string> Toast;   // short status message for the user
        public event Action Regrouped;       // group heads changed: the list view must refresh its filter
        public event Action<string> ClipFromPhone;

        public bool Paused => _cfg.Paused;
        public bool IsMuted(string pkg) => _cfg.MutedApps.Any(m => m.Pkg == pkg);

        public Controller(Settings cfg, Dispatcher ui)
        {
            _cfg = cfg;
            _ui = ui;
            Link = new Connection(cfg);
            Link.StateChanged += () => _ui.BeginInvoke(new Action(OnState));
            Link.PairingCode += c => _ui.BeginInvoke(new Action(() => PairCode = c));
            Link.Message += m => _ui.BeginInvoke(new Action(() => Handle(m)));
            Info.PropertyChanged += (_, __) => Raise(nameof(PhoneTitle));
            Items.CollectionChanged += (_, __) => { Raise(nameof(UnreadCount)); Regroup(); };
            _saveTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, __) => SaveHistoryNow(), _ui);
            LoadHistory();
            LoadLog();
        }

        public void Start(bool pairNew = false) => Link.Start(pairNew);
        public void Restart(bool pairNew = false) => Link.Start(pairNew);

        public void Shutdown()
        {
            Link.Stop();
            SaveHistoryNow();
        }

        private void OnState()
        {
            Raise(nameof(State)); Raise(nameof(IsConnected)); Raise(nameof(StatusLine)); Raise(nameof(TransportWord)); Raise(nameof(PhoneTitle));
        }

        // ---------------- messages from the phone ----------------

        private void Handle(JsonObject m)
        {
            switch ((string)m["t"])
            {
                case "info":
                    Info.Update(m);
                    if (m["ips"] is JsonArray ips) RememberHosts(ips.Select(x => (string)x).Where(x => !string.IsNullOrWhiteSpace(x)).ToList());
                    _infoWait?.TrySetResult(true);
                    break;
                case "icon":
                    SaveIcon((string)m["pkg"], (string)m["png"]);
                    break;
                case "clip":
                    var clip = (string)m["text"];
                    if (!string.IsNullOrEmpty(clip)) ClipFromPhone?.Invoke(clip);
                    break;
                case "list":
                    if (Paused) { PausedSkip(m["items"] as JsonArray); break; }
                    MergeList(m["items"] as JsonArray);
                    if ((bool?)m["listener"] == false) Info.ListenerOn = false;
                    break;
                case "posted":
                    if (m["n"] is JsonObject n)
                    {
                        if (Paused) { PausedSkip(new JsonArray(n.DeepClone())); break; }
                        Upsert(NotificationItem.FromJson(n), true);
                    }
                    break;
                case "removed":
                    var key = (string)m["key"];
                    if (key != null && _hidden.Remove(key)) SaveSoon();
                    var it = Items.FirstOrDefault(i => i.Key == key);
                    if (it != null && it.Call != null) { Items.Remove(it); break; }   // call ended: calls are not kept
                    if (it != null)
                    {
                        if (_cfg.RemoveWhenGoneOnPhone) Items.Remove(it); else it.Gone = true;
                        SaveSoon();
                    }
                    break;
                case "result":
                    var k = (string)m["key"];
                    var target = Items.FirstOrDefault(i => i.Key == k);
                    var msg = (string)m["msg"];
                    if (target != null) target.Status = (bool?)m["ok"] == true ? "✓ " + msg : "⚠ " + msg;
                    else Toast?.Invoke(msg);
                    break;
            }
        }

        /// <summary>Keep the phone's current addresses first, then older ones (up to 8), so a later
        /// connect can try every network the phone was seen on.</summary>
        private void RememberHosts(List<string> now)
        {
            var merged = now.Concat(_cfg.KnownHosts ?? new()).Distinct().Take(8).ToList();
            if (_cfg.KnownHosts != null && merged.SequenceEqual(_cfg.KnownHosts)) return;
            _cfg.KnownHosts = merged;   // a new list: the connect thread reads it without a lock
            _cfg.Save();
        }

        /// <summary>While paused, notifications are not shown or saved. They are remembered as removed,
        /// so they do not appear after Resume either (until the app changes them).</summary>
        private void PausedSkip(JsonArray arr)
        {
            if (arr == null) return;
            foreach (var j in arr.OfType<JsonObject>())
            {
                var f = NotificationItem.FromJson(j);
                if (string.IsNullOrEmpty(f.Key) || f.Call != null) continue;
                var old = Items.FirstOrDefault(i => i.Key == f.Key);
                if (old != null && old.Title == f.Title && old.Text == f.Text) continue; // already shown before the pause
                Hide(f);
            }
            SaveSoon();
        }

        public void SetPaused(bool on)
        {
            if (_cfg.Paused == on) return;
            _cfg.Paused = on;
            _cfg.Save();
            Raise(nameof(Paused));
        }

        /// <summary>Hide an app's notifications (hideAll) or only its popups.</summary>
        public void Mute(string pkg, string name, bool hideAll)
        {
            _cfg.MutedApps.RemoveAll(m => m.Pkg == pkg);
            _cfg.MutedApps.Add(new MutedApp { Pkg = pkg, Name = string.IsNullOrEmpty(name) ? pkg : name, HideAll = hideAll });
            _cfg.Save();
            if (hideAll)
                foreach (var n in Items.Where(i => i.Pkg == pkg).ToList()) Items.Remove(n);
            SaveSoon();
        }

        public void Unmute(string pkg)
        {
            if (_cfg.MutedApps.RemoveAll(m => m.Pkg == pkg) == 0) return;
            _cfg.Save();
            Sync();   // bring back its notifications that are still on the phone
        }

        public bool IsIgnored(NotificationItem n) => n.Call == null && _cfg.IgnoreRules.Any(r => r.Matches(n.Pkg, n.Title, n.Text));

        /// <summary>Ignore notifications like this one from now on: by app + title, or by app + text when it has no title.</summary>
        public void Ignore(NotificationItem n)
        {
            var r = new IgnoreRule { Pkg = n.Pkg ?? "", App = string.IsNullOrEmpty(n.App) ? n.Pkg : n.App,
                                     Title = n.HasTitle ? n.Title.Trim() : "", Text = n.HasTitle ? "" : (n.Text ?? "").Trim() };
            if (!_cfg.IgnoreRules.Any(x => x.Pkg == r.Pkg && x.Title == r.Title && x.Text == r.Text)) _cfg.IgnoreRules.Add(r);
            _cfg.Save();
            foreach (var i in Items.Where(IsIgnored).ToList()) Items.Remove(i);
            foreach (var i in Log.Where(IsIgnored).ToList()) Log.Remove(i);   // also gone from History
            SaveSoon();
        }

        public void Unignore(IgnoreRule r)
        {
            if (!_cfg.IgnoreRules.Remove(r)) return;
            _cfg.Save();
            Sync();   // bring back matching notifications that are still on the phone
        }

        public Task<bool> SendClipboardAsync(string text) =>
            Link.SendAsync(new JsonObject { ["t"] = "clip", ["text"] = text.Length > 100_000 ? text.Substring(0, 100_000) : text });

        /// <summary>Set the phone's ringer mode: "normal", "vibrate" or "silent". The phone answers with a result and new info.</summary>
        public Task<bool> SetRingerAsync(string mode) => Link.SendAsync(new JsonObject { ["t"] = "ringer", ["mode"] = mode });

        /// <summary>Sends an APK to the phone, which opens the Android install screen (the user taps Install there).
        /// Returns null when sent, else a message for the user.</summary>
        public Task<string> SendApkAsync(string path, Action<int> progress) =>
            !Info.CanInstallApk && IsConnected ? Task.FromResult("Update the phone app first: this one cannot install apps from the PC.")
                                               : SendFileCoreAsync(path, "apk", 1L << 30, progress);

        /// <summary>Sends a file to the phone's Downloads folder. Returns null when sent, else a message for the user.</summary>
        public Task<string> SendFileAsync(string path, Action<int> progress) =>
            !Info.CanSendFile && IsConnected ? Task.FromResult("Update the phone app first: this one cannot receive files.")
                                             : SendFileCoreAsync(path, "file", 2L << 30, progress);

        /// <summary>Sends a file in parts (kind + "Start", "Chunk"..., "End") with a SHA-256 check.</summary>
        private async Task<string> SendFileCoreAsync(string path, string kind, long max, Action<int> progress)
        {
            if (!IsConnected) return "Not connected";
            var fi = new FileInfo(path);
            if (fi.Length > max || (kind == "apk" && fi.Length == 0)) return $"The file is too large (the limit is {max >> 30} GB).";
            var id = Guid.NewGuid().ToString("N");
            if (!await Link.SendAsync(new JsonObject { ["t"] = kind + "Start", ["id"] = id, ["name"] = fi.Name, ["size"] = fi.Length }))
                return "Not connected";
            using var sha = System.Security.Cryptography.SHA256.Create();
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
            var buf = new byte[192 * 1024];   // about 256 KB per message after base64
            long sent = 0;
            int n;
            while ((n = await fs.ReadAsync(buf)) > 0)
            {
                sha.TransformBlock(buf, 0, n, null, 0);
                if (!await Link.SendAsync(new JsonObject { ["t"] = kind + "Chunk", ["id"] = id, ["d"] = Convert.ToBase64String(buf, 0, n) }))
                    return "The connection was lost while sending.";
                sent += n;
                progress?.Invoke(fi.Length == 0 ? 100 : (int)(sent * 100 / fi.Length));
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (!await Link.SendAsync(new JsonObject { ["t"] = kind + "End", ["id"] = id, ["sha256"] = Convert.ToHexString(sha.Hash) }))
                return "The connection was lost while sending.";
            return null;
        }

        private TaskCompletionSource<bool> _infoWait;
        /// <summary>Asks the phone for fresh info and waits for it (up to 3 s). False when not connected or no answer.</summary>
        public async Task<bool> RefreshInfoAsync()
        {
            var w = _infoWait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!await Link.SendAsync(new JsonObject { ["t"] = "info" })) return false;
            return await Task.WhenAny(w.Task, Task.Delay(3000)) == w.Task;
        }

        public Task<bool> RingAsync(bool on) => Link.SendAsync(new JsonObject { ["t"] = on ? "ring" : "stopRing" });

        private string _groupSig = "";
        /// <summary>Group by chat: notifications with the same app and title fold under the newest one.
        /// Each Android notification stays its own item (reply, Mark Read and removal need its key).</summary>
        private void Regroup()
        {
            var heads = new Dictionary<string, NotificationItem>();
            var members = new Dictionary<NotificationItem, List<NotificationItem>>();
            var sig = new System.Text.StringBuilder();
            foreach (var i in Items.OrderByDescending(x => x.When))
            {
                NotificationItem head = null;
                if (!i.IsCall && !i.IsSmsCopy && !string.IsNullOrWhiteSpace(i.Title))
                {
                    var g = i.Pkg + "\u0001" + i.Title;
                    if (heads.TryGetValue(g, out head)) members[head].Add(i);
                    else { heads[g] = i; members[i] = new List<NotificationItem>(); }
                }
                i.GroupHead = head;
                if (head != null) sig.Append(i.Key).Append('>').Append(head.Key).Append('|');
            }
            foreach (var i in Items)
            {
                var m = members.TryGetValue(i, out var l) ? l : new List<NotificationItem>();
                if (m.Count != i.Members.Count || !m.SequenceEqual(i.Members)) i.SetMembers(m);
            }
            var s = sig.ToString();
            if (s == _groupSig) return;
            _groupSig = s;
            Regrouped?.Invoke();
        }

        private void Upsert(NotificationItem fresh, bool announce)
        {
            if (string.IsNullOrEmpty(fresh.Key)) return;
            fresh.Icon = IconFor(fresh.Pkg);
            // calls: show only while ringing
            if (fresh.Call != null && fresh.Call != "incoming")
            {
                var c = Items.FirstOrDefault(i => i.Key == fresh.Key);
                if (c != null) Items.Remove(c);
                return;
            }
            if (IsIgnored(fresh))
            {
                var gone = Items.FirstOrDefault(i => i.Key == fresh.Key);
                if (gone != null) { Items.Remove(gone); SaveSoon(); }
                return;
            }
            var mute = _cfg.MutedApps.FirstOrDefault(x => x.Pkg == fresh.Pkg);
            if (mute != null)
            {
                if (mute.HideAll) return;
                announce = false;
            }
            if (_hidden.TryGetValue(fresh.Key, out var ver))
            {
                if (ver == Version(fresh)) return;   // removed by the user, not changed since
                _hidden.Remove(fresh.Key);           // the app changed it: show it again
                SaveSoon();
            }
            var old = Items.FirstOrDefault(i => i.Key == fresh.Key);
            // keep the full SMS text that was merged in earlier (the phone sends the hidden text again on each update)
            if (old?.SmsText != null && fresh.LooksHidden) { fresh.SmsText = old.SmsText; fresh.Text = old.SmsText; }
            if (old == null && MergeSms(fresh, ref announce)) return;
            bool isNew = old == null;
            bool changed = isNew || old.Title != fresh.Title || old.Text != fresh.Text;
            if (old != null)
            {
                old.UpdateFrom(fresh);
                old.Icon = fresh.Icon ?? old.Icon;
                int idx = Items.IndexOf(old);
                if (changed && idx > 0) Items.Move(idx, 0);
            }
            else
            {
                Items.Insert(0, fresh);
                while (Items.Count > Math.Max(50, _cfg.HistoryLimit)) Items.RemoveAt(Items.Count - 1);
            }
            Raise(nameof(UnreadCount));
            Regroup();
            if (changed) AddToLog(old ?? fresh);
            SaveSoon();
            if (announce && changed) NewNotification?.Invoke(old ?? fresh);
        }

        /// <summary>With "Read SMS directly" on, one SMS comes two times: as the SMS copy and as the
        /// Messages app notification. Keep one item: the app notification (it has Reply and Mark Read),
        /// with the full SMS text when Android hid the text. Returns true when <paramref name="fresh"/> must not be added.</summary>
        private readonly HashSet<string> _mergedSms = new(); // SMS copies already merged; the phone resends them on sync
        /// <summary>True when this SMS copy was joined into its Messages app item (not removed by the user).</summary>
        public bool WasMerged(string key) => key != null && _mergedSms.Contains(key);
        private bool MergeSms(NotificationItem fresh, ref bool announce)
        {
            if (fresh.IsSmsCopy)
            {
                if (_mergedSms.Contains(fresh.Key)) return true;
                var app = Items.FirstOrDefault(i => i.IsFromSmsApp && SameSms(i, fresh));
                if (app == null) return false;
                _mergedSms.Add(fresh.Key);
                Hide(fresh);
                if (app.LooksHidden)
                {
                    app.SmsText = fresh.Text;
                    app.Text = fresh.Text;   // also finds the OTP
                    SaveSoon();
                    if (announce) NewNotification?.Invoke(app); // the popup now shows the code
                }
                return true;
            }
            if (fresh.IsFromSmsApp)
            {
                var sms = Items.FirstOrDefault(i => i.IsSmsCopy && SameSms(fresh, i));
                if (sms == null) return false;
                if (fresh.LooksHidden) { fresh.SmsText = sms.Text; fresh.Text = sms.Text; }
                fresh.Read = sms.Read;
                _mergedSms.Add(sms.Key);
                Hide(sms);
                Items.Remove(sms);
                announce = false; // the SMS copy already showed a popup
            }
            return false;
        }

        /// <summary>Same message: close in time, and the app text holds the SMS text (or Android hid the app text).</summary>
        private static bool SameSms(NotificationItem app, NotificationItem sms)
        {
            if (Math.Abs(app.When - sms.When) > 180_000) return false;
            if (app.LooksHidden) return true;
            static string Norm(string x) => System.Text.RegularExpressions.Regex.Replace(x ?? "", @"\s+", " ").Trim();
            var body = Norm(sms.Text);
            return body.Length > 0 && Norm(app.Text).Contains(body, StringComparison.OrdinalIgnoreCase);
        }

        private void MergeList(JsonArray arr)
        {
            var seen = new HashSet<string>();
            if (arr != null)
            {
                var fresh = arr.OfType<JsonObject>().Select(NotificationItem.FromJson).Where(f => !string.IsNullOrEmpty(f.Key))
                               .OrderBy(f => f.When).ToList();
                foreach (var f in fresh)
                {
                    seen.Add(f.Key);
                    var old = Items.FirstOrDefault(i => i.Key == f.Key);
                    if (old != null && old.Title == f.Title && old.Text == f.Text) { old.Gone = false; continue; }
                    Upsert(f, false);
                }
            }
            // forget hidden items the phone no longer has
            if (arr != null && _hidden.Keys.Any(k => !seen.Contains(k)))
            {
                foreach (var k in _hidden.Keys.Where(k => !seen.Contains(k)).ToList()) _hidden.Remove(k);
                SaveSoon();
            }
            foreach (var it in Items.ToList())
                if (!seen.Contains(it.Key) && !it.Gone && !IsDemo(it))   // samples are not on the phone: keep them
                {
                    if (_cfg.RemoveWhenGoneOnPhone) Items.Remove(it); else it.Gone = true;
                }
            // keep newest first
            var sorted = Items.OrderByDescending(i => i.When).ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                int cur = Items.IndexOf(sorted[i]);
                if (cur != i) Items.Move(cur, i);
            }
            SaveSoon();
        }

        // ---------------- commands from the UI ----------------

        public async void Sync()
        {
            if (!await Link.SendAsync(new JsonObject { ["t"] = "sync" }))
            {
                Toast?.Invoke("Not connected. Trying to connect again…");
                if (Link.State == LinkState.Disconnected) Restart();
            }
        }

        public async Task<bool> RunAction(NotificationItem n, NotifAction a, string text = null)
        {
            var m = new JsonObject { ["t"] = "action", ["key"] = n.Key, ["i"] = a.Index };
            if (text != null) m["text"] = text;
            n.Status = "Sending…";
            bool ok = await Link.SendAsync(m);
            if (!ok) n.Status = "⚠ Not connected";
            return ok;
        }

        public async Task<bool> Reply(NotificationItem n, string text)
        {
            var a = n.ReplyAction;
            if (a == null || string.IsNullOrWhiteSpace(text)) return false;
            var ok = await RunAction(n, a, text.Trim());
            if (ok) { n.ReplyOpen = false; n.ReplyText = ""; n.Read = true; SaveSoon(); }
            return ok;
        }

        public void Dismiss(NotificationItem n, bool alsoOnPhone)
        {
            foreach (var m in n.Members.ToList()) DismissOne(m, alsoOnPhone);   // a group goes away as a whole
            DismissOne(n, alsoOnPhone);
            SaveSoon();
        }

        private void DismissOne(NotificationItem n, bool alsoOnPhone)
        {
            Items.Remove(n);
            if (!n.Gone) Hide(n);
            if (alsoOnPhone && !n.Gone) _ = Link.SendAsync(new JsonObject { ["t"] = "dismiss", ["key"] = n.Key });
            SaveSoon();
        }

        public void ClearAll()
        {
            var list = Items.ToList();
            Items.Clear();
            foreach (var n in list.Where(x => !x.Gone)) Hide(n);
            if (_cfg.ClearAlsoOnPhone)
                foreach (var n in list.Where(x => !x.Gone))
                    _ = Link.SendAsync(new JsonObject { ["t"] = "dismiss", ["key"] = n.Key });
            SaveSoon();
        }

        public void MarkRead(NotificationItem n, bool read = true)
        {
            n.Read = read;
            foreach (var m in n.Members) m.Read = read;
            Raise(nameof(UnreadCount));
            SaveSoon();
        }

        /// <summary>Marks all read here. Also presses the app's own "Mark as read" button on the phone
        /// (WhatsApp and others), so the chat is read in the phone app too.</summary>
        public void MarkAllRead()
        {
            foreach (var n in Items.ToList())
            {
                n.Read = true;
                var a = n.MarkReadAction;
                if (a != null && !n.Gone)
                    _ = Link.SendAsync(new JsonObject { ["t"] = "action", ["key"] = n.Key, ["i"] = a.Index });
            }
            Raise(nameof(UnreadCount));
            SaveSoon();
        }

        /// <summary>Marks all read (also in the phone apps, like WhatsApp), then clears the list.</summary>
        public void ReadAndClearAll()
        {
            MarkAllRead();
            ClearAll();
        }

        public void ForgetPhone()
        {
            _cfg.PhoneId = "";
            _cfg.PhoneName = "";
            _cfg.PhoneHost = "";
            _cfg.KnownHosts = new();
            _cfg.Save();
            Info.Model = "";
            Restart(true);
        }

        // ---------------- icons ----------------

        private ImageSource IconFor(string pkg)
        {
            if (string.IsNullOrEmpty(pkg)) return null;
            if (_icons.TryGetValue(pkg, out var img)) return img;
            var f = Path.Combine(IconDir, Safe(pkg) + ".png");
            img = File.Exists(f) ? LoadPng(File.ReadAllBytes(f)) : null;
            if (img != null) _icons[pkg] = img;
            return img;
        }

        private void SaveIcon(string pkg, string b64)
        {
            if (string.IsNullOrEmpty(pkg) || string.IsNullOrEmpty(b64)) return;
            try
            {
                var bytes = Convert.FromBase64String(b64);
                var img = LoadPng(bytes);
                if (img == null) return;
                _icons[pkg] = img;
                Directory.CreateDirectory(IconDir);
                File.WriteAllBytes(Path.Combine(IconDir, Safe(pkg) + ".png"), bytes);
                foreach (var n in Items.Where(i => i.Pkg == pkg)) n.Icon = img;
            }
            catch { }
        }

        private static string Safe(string pkg) => string.Concat(pkg.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '_' ? c : '_'));

        private static ImageSource LoadPng(byte[] b)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = new MemoryStream(b);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        // ---------------- sample notifications (start with --demo) ----------------

        private const string DemoPrefix = "demo|";
        private static bool IsDemo(NotificationItem n) => n.Key != null && n.Key.StartsWith(DemoPrefix);

        /// <summary>Adds 20 different sample notifications, to check the layout. They are not saved to disk.</summary>
        public void AddDemo()
        {
            long now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            int k = 0;
            void Add(string pkg, string app, int minAgo, string title, string text, bool read = false, params string[] actions)
            {
                var n = new NotificationItem { Key = DemoPrefix + (k++), Pkg = pkg, App = app, When = now - minAgo * 60_000L, Read = read };
                for (int i = 0; i < actions.Length; i++)
                    n.Actions.Add(new NotifAction { Index = i, Title = actions[i], Reply = actions[i] == "Reply" });
                n.Title = title;
                n.Text = text;
                n.Icon = IconFor(pkg);
                Items.Add(n);
                AddToLog(n);
            }
            Add("com.whatsapp", "WhatsApp", 1, "Ayesha", "Are we still meeting at 5?", false, "Reply", "Mark as read");
            Add("com.whatsapp", "WhatsApp", 3, "Ayesha", "I am leaving the office now", false, "Reply", "Mark as read");
            Add("com.whatsapp", "WhatsApp", 9, "Ayesha", "Ok 👍", false, "Reply", "Mark as read");
            Add("com.google.android.apps.messaging", "Messages", 2, "HBL", "Your OTP for login is 482913. It is valid for 5 minutes. Do not share it with anyone.");
            Add("com.google.android.gm", "Gmail", 5, "Jira", "[PS-142] Footer buttons look wrong on small windows. Assigned to you.", false, "Archive", "Reply");
            Add("com.slack", "Slack", 7, "#releases", "Bilal: Build 2.4.1 is ready for QA. Notes: https://example.com/releases/2.4.1");
            Add("com.google.android.calendar", "Calendar", 12, "Stand-up meeting", "10:30 – 10:45 · Meet room 2");
            Add("com.whatsapp", "WhatsApp", 15, "Family Group", "Mom: Dinner at 8. Do not be late!", false, "Reply", "Mark as read");
            Add("com.whatsapp", "WhatsApp", 18, "Family Group", "Ali: I will bring the dessert 🍰", false, "Reply", "Mark as read");
            Add("com.android.vending", "Google Play", 25, "3 apps updated", "Chrome, Maps and YouTube were updated.", true);
            Add("com.google.android.youtube", "YouTube", 40, "New video from Tech Talks", "The fastest way to build desktop apps in 2026");
            Add("com.daraz.android", "Daraz", 55, "Your order is on the way", "Order #882140 was shipped. It arrives tomorrow between 10 AM and 2 PM.", true);
            Add("com.google.android.apps.maps", "Maps", 70, "Traffic on your route", "Heavy traffic on Shahrah-e-Faisal. Your drive home takes 45 min.");
            Add("com.linkedin.android", "LinkedIn", 95, "Sara Khan", "Sara viewed your profile.", true);
            Add("com.google.android.gm", "Gmail", 130, "GitHub", "A new sign-in to your account was detected from Windows. If this was not you, change your password now.", false, "Archive");
            Add("com.android.systemui", "System", 180, "Battery low", "26% left. Turn on Battery Saver?", true);
            Add("com.spotify.music", "Spotify", 240, "Now playing", "Coke Studio · Pasoori");
            Add("com.instagram.android", "Instagram", 600, "zain.dev", "liked your photo.", true);
            Add("com.google.android.apps.photos", "Photos", 1440, "Memories", "Look back on this day 3 years ago. You have 24 photos and 2 videos from your trip to Hunza. Tap to see them and make a short movie.", true);
            Add("com.microsoft.teams", "Teams", 2900, "Weekly sync", "Hamza: Please review the PhoneSync design doc before Monday. I added comments on the header and the footer layout.", false, "Reply");
            var sorted = Items.OrderByDescending(i => i.When).ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                int at = Items.IndexOf(sorted[i]);
                if (at != i) Items.Move(at, i);
            }
            Raise(nameof(UnreadCount));
            Regroup();
        }

        // ---------------- history log (last 500 received) ----------------

        private static NotificationItem Snapshot(NotificationItem n)
        {
            var c = new NotificationItem { Key = n.Key, Pkg = n.Pkg, App = n.App, Sub = n.Sub, When = n.When, Src = n.Src, Read = true };
            c.Title = n.Title;
            c.Text = n.Text;
            return c;
        }

        private void AddToLog(NotificationItem n)
        {
            if (n.Call != null) return;   // calls are not kept
            // a sync after Unmute or Unignore sends old ones again: do not list them twice
            if (Log.Any(l => l.Key == n.Key && l.Title == n.Title && l.Text == n.Text)) return;
            var c = Snapshot(n);
            c.Icon = n.Icon ?? IconFor(n.Pkg);
            int at = 0;
            while (at < Log.Count && Log[at].When > c.When) at++;
            Log.Insert(at, c);
            while (Log.Count > LogMax) Log.RemoveAt(Log.Count - 1);
        }

        private void LoadLog()
        {
            try
            {
                if (File.Exists(LogFile))
                {
                    var list = JsonSerializer.Deserialize<List<NotificationItem>>(File.ReadAllText(LogFile));
                    foreach (var n in (list ?? new()).OrderByDescending(x => x.When).Take(LogMax))
                    {
                        n.Read = true;
                        n.Icon = IconFor(n.Pkg);
                        Log.Add(n);
                    }
                    return;
                }
            }
            catch { }
            foreach (var n in Items) AddToLog(n);   // first run: start the history with the current list
        }

        // ---------------- history on disk ----------------

        private void SaveSoon() { _saveTimer.Stop(); _saveTimer.Start(); }

        private void SaveHistoryNow()
        {
            _saveTimer.Stop();
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                var tmp = HistoryFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Items.Where(i => i.Call == null && !IsDemo(i)).ToList()));   // calls and samples are not kept
                File.Move(tmp, HistoryFile, true);
                File.WriteAllText(LogFile + ".tmp", JsonSerializer.Serialize(Log.Where(i => !IsDemo(i)).ToList()));
                File.Move(LogFile + ".tmp", LogFile, true);
                File.WriteAllText(HiddenFile + ".tmp", JsonSerializer.Serialize(_hidden));
                File.Move(HiddenFile + ".tmp", HiddenFile, true);
            }
            catch { }
        }

        private void LoadHistory()
        {
            try
            {
                if (File.Exists(HiddenFile))
                    _hidden = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(HiddenFile)) ?? new();
            }
            catch { }
            try
            {
                if (!File.Exists(HistoryFile)) return;
                var list = JsonSerializer.Deserialize<List<NotificationItem>>(File.ReadAllText(HistoryFile));
                if (list == null) return;
                foreach (var n in list.Where(x => !IsIgnored(x)).OrderByDescending(x => x.When))
                {
                    n.Gone = true; // unknown until the next sync
                    n.Icon = IconFor(n.Pkg);
                    Items.Add(n);
                }
            }
            catch { }
        }
    }
}
