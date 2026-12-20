using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace PhoneSync.Core
{
    public abstract class Bindable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Raise([CallerMemberName] string n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        protected bool Set<T>(ref T f, T v, [CallerMemberName] string n = null)
        {
            if (EqualityComparer<T>.Default.Equals(f, v)) return false;
            f = v; Raise(n); return true;
        }
    }

    public sealed class NotifAction
    {
        public int Index { get; set; }
        public string Title { get; set; }
        public bool Reply { get; set; }

        private static readonly Regex MarkReadRx = new(@"^\s*mark\s+(as\s+)?read\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        /// <summary>True for the app's own "Mark as read" button (WhatsApp, Messages, Gmail...).</summary>
        [JsonIgnore] public bool IsMarkRead => !string.IsNullOrEmpty(Title) && MarkReadRx.IsMatch(Title);
    }

    public sealed class NotificationItem : Bindable
    {
        public string Key { get; set; }
        public string Pkg { get; set; }
        public string App { get; set; }
        private string _title, _text;
        public string Title { get => _title; set { if (Set(ref _title, value)) { Raise(nameof(HasTitle)); Raise(nameof(HasLink)); Raise(nameof(LinkHost)); Raise(nameof(IgnoreLabel)); } } }
        public string Text { get => _text; set { if (Set(ref _text, value)) { Otp = OtpFinder.Find(_title, value); Raise(nameof(Otp)); Raise(nameof(HasOtp)); Raise(nameof(LooksHidden)); Raise(nameof(HasLink)); Raise(nameof(LinkHost)); } } }
        public string Sub { get; set; }
        public long When { get; set; }
        public string Src { get; set; }
        /// <summary>Full text from the SMS copy, used when Android hides the text of the Messages notification.</summary>
        public string SmsText { get; set; }
        /// <summary>"incoming" or "ongoing" for call notifications, else null.</summary>
        public string Call { get; set; }
        [JsonIgnore] public bool IsCall => Call == "incoming";

        // ---- link in the text (only http/https, opened only on click) ----
        private static readonly Regex UrlRx = new(@"\b(?:https?://|www\.)[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        [JsonIgnore] public Uri Link
        {
            get
            {
                foreach (Match m in UrlRx.Matches((Text ?? "") + "\n" + (Title ?? "")))
                {
                    var s = m.Value.TrimEnd('.', ',', ')', ']', '!', '?', ';', ':');
                    if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;
                    if (Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(u.Host))
                        return u;
                }
                return null;
            }
        }
        [JsonIgnore] public bool HasLink => Link != null;
        [JsonIgnore] public string LinkHost => Link?.Host ?? "";

        // ---- group by chat: older notifications with the same app and title fold under the newest ----
        private NotificationItem _head;
        private List<NotificationItem> _members = new();
        private bool _showEarlier;
        [JsonIgnore] public NotificationItem GroupHead { get => _head; set => _head = value; }
        [JsonIgnore] public List<NotificationItem> Members => _members;
        [JsonIgnore] public bool HasEarlier => _members.Count > 0;
        [JsonIgnore] public string EarlierLabel => _members.Count == 1 ? "1 earlier" : $"{_members.Count} earlier";
        [JsonIgnore] public string EarlierText => string.Join("\n", _members.Select(m => $"{m.TimeText}  {m.Text}"));
        [JsonIgnore] public bool ShowEarlier { get => _showEarlier; set => Set(ref _showEarlier, value); }
        public void SetMembers(List<NotificationItem> m)
        {
            _members = m;
            Raise(nameof(Members)); Raise(nameof(HasEarlier)); Raise(nameof(EarlierLabel)); Raise(nameof(EarlierText));
            if (m.Count == 0 && _showEarlier) ShowEarlier = false;
        }
        [JsonIgnore] public bool IsSmsCopy => Src == "sms";
        /// <summary>A notification from an SMS app (Google Messages, Samsung Messages and others).</summary>
        [JsonIgnore] public bool IsFromSmsApp => !IsSmsCopy && Pkg != null &&
            (Pkg.Contains("messag", StringComparison.OrdinalIgnoreCase) || Pkg.Contains("mms", StringComparison.OrdinalIgnoreCase) || Pkg.Contains("sms", StringComparison.OrdinalIgnoreCase));
        public List<NotifAction> Actions { get; set; } = new();

        private bool _read, _gone;
        public bool Read { get => _read; set => Set(ref _read, value); }
        /// <summary>True when the notification was removed on the phone.</summary>
        public bool Gone { get => _gone; set { if (Set(ref _gone, value)) Raise(nameof(CanAct)); } }

        [JsonIgnore] public string Otp { get; private set; }
        [JsonIgnore] public bool HasOtp => !string.IsNullOrEmpty(Otp);
        [JsonIgnore] public bool HasTitle => !string.IsNullOrWhiteSpace(Title);
        /// <summary>Menu text for "Ignore this in future": names what is ignored (a whole chat when it has a title).</summary>
        [JsonIgnore] public string IgnoreLabel
        {
            get
            {
                static string Cut(string t) { t = (t ?? "").Trim().Replace("\n", " "); return t.Length > 40 ? t.Substring(0, 40) + "…" : t; }
                return HasTitle ? $"Ignore \"{Cut(Title)}\" from {App} in future" : $"Ignore this text from {App} in future";
            }
        }
        [JsonIgnore] public bool CanAct => !Gone;
        [JsonIgnore] public NotifAction ReplyAction => Actions?.FirstOrDefault(a => a.Reply);
        [JsonIgnore] public bool CanReply => ReplyAction != null;
        [JsonIgnore] public IEnumerable<NotifAction> ButtonActions => Actions?.Where(a => !a.Reply && !string.IsNullOrWhiteSpace(a.Title)).Where(a => !a.IsMarkRead) ?? Enumerable.Empty<NotifAction>();
        [JsonIgnore] public NotifAction MarkReadAction => Actions?.FirstOrDefault(a => !a.Reply && a.IsMarkRead);
        [JsonIgnore] public bool HasMarkRead => MarkReadAction != null;
        [JsonIgnore] public bool LooksHidden => OtpFinder.LooksRedacted(Text);
        [JsonIgnore] public DateTime Time => DateTimeOffset.FromUnixTimeMilliseconds(When).LocalDateTime;
        [JsonIgnore] public string TimeText
        {
            get
            {
                var t = Time;
                if (t.Date == DateTime.Today) return t.ToString("t");
                if (t.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + t.ToString("t");
                return t.ToString("d MMM, t");
            }
        }

        private ImageSource _icon;
        [JsonIgnore] public ImageSource Icon { get => _icon; set => Set(ref _icon, value); }
        [JsonIgnore] public string Initial => string.IsNullOrEmpty(App) ? "?" : App.Substring(0, 1).ToUpperInvariant();

        // UI state for the inline reply box
        private bool _replyOpen; private string _replyText = ""; private string _status;
        [JsonIgnore] public bool ReplyOpen { get => _replyOpen; set => Set(ref _replyOpen, value); }
        [JsonIgnore] public string ReplyText { get => _replyText; set => Set(ref _replyText, value); }
        [JsonIgnore] public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        [JsonIgnore] public bool HasStatus => !string.IsNullOrEmpty(Status);

        public static NotificationItem FromJson(JsonObject j)
        {
            var n = new NotificationItem
            {
                Key = (string)j["key"],
                Pkg = (string)j["pkg"] ?? "",
                App = (string)j["app"] ?? "",
                Sub = (string)j["sub"] ?? "",
                When = (long?)j["when"] ?? DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                Src = (string)j["src"] ?? "",
                Call = (string)j["call"],
            };
            if (j["actions"] is JsonArray arr)
                foreach (var a in arr)
                    if (a is JsonObject o)
                        n.Actions.Add(new NotifAction { Index = (int?)o["i"] ?? 0, Title = (string)o["title"] ?? "", Reply = (bool?)o["reply"] ?? false });
            n.Title = (string)j["title"] ?? "";
            n.Text = (string)j["text"] ?? "";
            return n;
        }

        /// <summary>Copy new content from a fresh copy of the same notification.</summary>
        public void UpdateFrom(NotificationItem f)
        {
            bool changed = f.Title != Title || f.Text != Text;
            App = f.App; Sub = f.Sub; When = f.When; Actions = f.Actions; Src = f.Src; Call = f.Call;
            SmsText = f.SmsText ?? SmsText;
            Title = f.Title; Text = f.Text; Gone = false;
            if (changed) Read = false;
            Raise(nameof(Actions)); Raise(nameof(ButtonActions)); Raise(nameof(HasMarkRead)); Raise(nameof(CanReply)); Raise(nameof(TimeText)); Raise(nameof(App)); Raise(nameof(IgnoreLabel));
        }
    }

    public sealed class PhoneInfo : Bindable
    {
        private string _model = "", _android = "";
        private int _battery = -1;
        private bool _charging, _listener = true;
        private long _free, _total;
        public string Model { get => _model; set => Set(ref _model, value); }
        public string Android { get => _android; set { if (Set(ref _android, value)) Raise(nameof(StorageTip)); } }
        public int Battery { get => _battery; set { if (Set(ref _battery, value)) Raise(nameof(BatteryText)); } }
        public bool Charging { get => _charging; set { if (Set(ref _charging, value)) Raise(nameof(BatteryText)); } }
        public bool ListenerOn { get => _listener; set => Set(ref _listener, value); }
        public long StorageFree { get => _free; set { if (Set(ref _free, value)) { Raise(nameof(StorageText)); Raise(nameof(StorageTip)); } } }
        public long StorageTotal { get => _total; set { if (Set(ref _total, value)) { Raise(nameof(StorageText)); Raise(nameof(StorageTip)); } } }
        public string BatteryText => Battery < 0 ? "" : $"{(Charging ? "⚡" : "🔋")} {Battery}%";
        public string StorageText => StorageTotal <= 0 ? "" : $"💾 {StorageFree / 1e9:0.#} GB free";
        /// <summary>Tooltip for the free-space text: free of total, and the Android version.</summary>
        public string StorageTip => StorageTotal <= 0 ? Android
            : $"{StorageFree / 1e9:0.#} GB free of {StorageTotal / 1e9:0.#} GB" + (Android == "" ? "" : $"\n{Android}");

        /// <summary>Features the phone app supports (older phone apps send none).</summary>
        private HashSet<string> _caps = new();
        public bool CanRing => _caps.Contains("ring");
        public bool CanClip => _caps.Contains("clip");
        public bool CanRinger => _caps.Contains("ringer");
        public bool CanInstallApk => _caps.Contains("apk");
        public bool CanSendFile => _caps.Contains("file");
        private string _ringer = "";
        /// <summary>Phone ringer mode: "normal", "vibrate" or "silent" ("" when not known).</summary>
        public string Ringer { get => _ringer; set => Set(ref _ringer, value); }
        /// <summary>Phone debug switches, for "Show phone screen". Null: not known (older phone app or not connected).</summary>
        public bool? DevOptions { get; private set; }
        public bool? UsbDebug { get; private set; }
        public bool? WifiDebug { get; private set; }

        public void Update(JsonObject j)
        {
            if (j["caps"] is JsonArray caps)
            {
                _caps = caps.Select(x => (string)x).Where(x => x != null).ToHashSet();
                Raise(nameof(CanRing)); Raise(nameof(CanClip)); Raise(nameof(CanRinger)); Raise(nameof(CanInstallApk)); Raise(nameof(CanSendFile));
            }
            Model = (string)j["model"] ?? Model;
            var a = (string)j["android"];
            if (a != null) Android = "Android " + a;
            Battery = (int?)j["battery"] ?? Battery;
            Charging = (bool?)j["charging"] ?? Charging;
            ListenerOn = (bool?)j["listener"] ?? ListenerOn;
            Ringer = (string)j["ringer"] ?? Ringer;
            DevOptions = (bool?)j["devOptions"] ?? DevOptions;
            UsbDebug = (bool?)j["usbDebug"] ?? UsbDebug;
            WifiDebug = (bool?)j["wifiDebug"] ?? WifiDebug;
            StorageFree = (long?)j["storageFree"] ?? StorageFree;
            StorageTotal = (long?)j["storageTotal"] ?? StorageTotal;
        }
    }

    /// <summary>Finds one-time codes in notification text.</summary>
    public static class OtpFinder
    {
        private static readonly Regex Keyword = new(
            @"\b(otp|code|passcode|pass code|pin|verification|verify|one[- ]time|password|token|2fa|login|auth\w*|کوڈ|رمز)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Number = new(@"(?<![\d\w])(\d{3}[- ]\d{3}|\d{4,8})(?![\d\w])", RegexOptions.Compiled);
        private static readonly Regex Mixed = new(@"(?<![\w])(?=[A-Z0-9]*\d)(?=[A-Z0-9]*[A-Z])[A-Z0-9]{5,8}(?![\w])", RegexOptions.Compiled);

        /// <summary>Looks in the message text first; the title is often a sender name or phone number.</summary>
        public static string Find(string title, string text)
        {
            title ??= ""; text ??= "";
            if (!Keyword.IsMatch(text) && !Keyword.IsMatch(title)) return null;
            return FindIn(text) ?? FindIn(title);
        }

        private static string FindIn(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var m = Number.Match(text);
            if (m.Success)
            {
                var v = m.Value.Replace("-", "").Replace(" ", "");
                // skip things that look like years
                if (!(v.Length == 4 && (v.StartsWith("19") || v.StartsWith("20")) && Number.Matches(text).Count > 1))
                    return v;
                var m2 = m.NextMatch();
                if (m2.Success) return m2.Value.Replace("-", "").Replace(" ", "");
                return v;
            }
            var mx = Mixed.Match(text);
            return mx.Success ? mx.Value : null;
        }

        public static bool LooksRedacted(string text) =>
            !string.IsNullOrEmpty(text) && text.Contains("ensitive notification content hidden", StringComparison.OrdinalIgnoreCase);
    }
}
