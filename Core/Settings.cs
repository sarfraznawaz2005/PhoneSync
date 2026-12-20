using System;
using System.IO;
using System.Text.Json;

namespace PhoneSync.Core
{
    public enum TransportKind { Wifi, Usb, Bluetooth }

    public sealed class MutedApp
    {
        public string Pkg { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>True: hide its notifications. False: show them, but without a popup.</summary>
        public bool HideAll { get; set; }
        public override string ToString() => $"{Name} – {(HideAll ? "hidden" : "no popups")}";
    }

    /// <summary>"Ignore this in future": notifications from this app with this title (or, with no title, this text)
    /// are dropped. Plain match, not case-sensitive.</summary>
    public sealed class IgnoreRule
    {
        public string Pkg { get; set; } = "";
        public string App { get; set; } = "";
        public string Title { get; set; } = "";
        public string Text { get; set; } = "";

        public bool Matches(string pkg, string title, string text)
        {
            if (pkg != Pkg) return false;
            if (!string.IsNullOrWhiteSpace(Title)) return string.Equals((title ?? "").Trim(), Title.Trim(), StringComparison.OrdinalIgnoreCase);
            return string.Equals((text ?? "").Trim(), Text.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public override string ToString() => $"{App} – " + (string.IsNullOrWhiteSpace(Title) ? $"text \"{Text}\"" : $"\"{Title}\"");
    }

    /// <summary>User settings, saved as JSON in %APPDATA%\PhoneSync\settings.json.</summary>
    public sealed class Settings
    {
        // PHONESYNC_DATA lets a test run use its own folder instead of the real one.
        public static readonly string Dir =
            Environment.GetEnvironmentVariable("PHONESYNC_DATA") is { Length: > 0 } d ? d :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoneSync");
        private static string FilePath => Path.Combine(Dir, "settings.json");

        // connection
        public TransportKind Transport { get; set; } = TransportKind.Wifi;
        /// <summary>Last address where the phone was found. Set by the app.</summary>
        public string PhoneHost { get; set; } = "";
        /// <summary>Address typed by the user (optional). Tried first.</summary>
        public string FixedHost { get; set; } = "";
        /// <summary>Addresses the phone reported (Wi-Fi, hotspot...). Newest first. The PC tries all of them.</summary>
        public System.Collections.Generic.List<string> KnownHosts { get; set; } = new();
        public string PhoneId { get; set; } = "";       // pinned phone public key (base64)
        public string PhoneName { get; set; } = "";
        public string BluetoothDeviceId { get; set; } = "";
        public string BluetoothDeviceName { get; set; } = "";
        public string AdbPath { get; set; } = "";
        /// <summary>When Wi-Fi is selected but the phone cannot be reached, connect by Bluetooth instead.</summary>
        public bool BluetoothFallback { get; set; } = true;
        /// <summary>"Show phone screen" (scrcpy) connects over Wi-Fi (wireless debugging) instead of the USB cable.</summary>
        public bool ScreenOverWifi { get; set; } = false;

        // behaviour
        public bool StartWithWindows { get; set; } = false;
        public bool DesktopPopups { get; set; } = false;
        public int PopupSeconds { get; set; } = 8;
        public bool PopupSound { get; set; } = false;
        public bool RemoveWhenGoneOnPhone { get; set; } = false;
        public bool ClearAlsoOnPhone { get; set; } = false;
        public int HistoryLimit { get; set; } = 300;
        /// <summary>Paused from the tray menu: new notifications are not shown or saved.</summary>
        public bool Paused { get; set; } = false;
        /// <summary>Apps muted by the user (right-click a notification).</summary>
        public System.Collections.Generic.List<MutedApp> MutedApps { get; set; } = new();
        /// <summary>Notifications the user chose to ignore (right-click › Ignore).</summary>
        public System.Collections.Generic.List<IgnoreRule> IgnoreRules { get; set; } = new();
        /// <summary>Show a popup for incoming calls (even when desktop popups are off).</summary>
        public bool CallPopups { get; set; } = true;
        /// <summary>Send text copied on the PC to the phone automatically. Off by default: the clipboard can hold passwords.</summary>
        public bool ClipboardToPhone { get; set; } = false;

        // window
        public double WinWidth { get; set; } = 420;
        public double WinHeight { get; set; } = 620;
        public double? WinLeft { get; set; }
        public double? WinTop { get; set; }

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, true);
            }
            catch { }
        }
    }
}
