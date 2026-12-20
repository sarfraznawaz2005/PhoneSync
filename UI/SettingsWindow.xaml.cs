using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using PhoneSync.Core;

namespace PhoneSync.UI
{
    public partial class SettingsWindow : Window
    {
        private static SettingsWindow _open;
        private readonly Settings _cfg = App.Cfg;

        public static void Open()
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new SettingsWindow();
            _open.Closed += (_, __) => _open = null;
            _open.Show();
            _open.Activate();
        }

        private SettingsWindow()
        {
            InitializeComponent();
            CloseButtonOnly.Apply(this);
            Icon = AppIcon.Image;
            Load();
        }

        private void Load()
        {
            ShowPhone();
            try { PcIdText.Text = $"This PC's ID: {Crypto.Fingerprint(Identity.Get().PubRaw)}"; } catch { }
            RbWifi.IsChecked = _cfg.Transport == TransportKind.Wifi;
            RbUsb.IsChecked = _cfg.Transport == TransportKind.Usb;
            RbBt.IsChecked = _cfg.Transport == TransportKind.Bluetooth;
            HostBox.Text = _cfg.FixedHost;
            FoundHostText.Text = string.IsNullOrEmpty(_cfg.PhoneHost) ? "Found address: none yet" : $"Found address: {_cfg.PhoneHost}";
            CbBtFallback.IsChecked = _cfg.BluetoothFallback;
            RbScreenUsb.IsChecked = !_cfg.ScreenOverWifi;
            RbScreenWifi.IsChecked = _cfg.ScreenOverWifi;
            AdbBox.Text = _cfg.AdbPath;
            var adb = Transports.FindAdb(_cfg.AdbPath);
            AdbFound.Text = adb == null ? "adb.exe not found on this PC." : $"Using: {adb}";
            CbPopups.IsChecked = _cfg.DesktopPopups;
            PopupSecs.Text = _cfg.PopupSeconds.ToString();
            CbSound.IsChecked = _cfg.PopupSound;
            CbRemoveGone.IsChecked = _cfg.RemoveWhenGoneOnPhone;
            CbClearPhone.IsChecked = _cfg.ClearAlsoOnPhone;
            CbStartup.IsChecked = _cfg.StartWithWindows;
            CbCallPopups.IsChecked = _cfg.CallPopups;
            CbClip.IsChecked = _cfg.ClipboardToPhone;
            FillMuted();
            FillIgnored();
            DataText.Text = $"Settings and history are saved in {Settings.Dir}";
            var cur = string.IsNullOrEmpty(_cfg.BluetoothDeviceId)
                ? new Transports.BtDevice { Id = "", Name = "Find automatically" }
                : new Transports.BtDevice { Id = _cfg.BluetoothDeviceId, Name = _cfg.BluetoothDeviceName };
            BtCombo.Items.Add(cur);
            BtCombo.SelectedItem = cur;
            UpdatePanels();
        }

        private void ShowPhone()
        {
            var ctl = App.Ctl;
            PhoneText.Text = string.IsNullOrEmpty(_cfg.PhoneId)
                ? "No phone is paired. Open PhoneSync on the phone, then click \"Pair a phone\"."
                : $"Paired with {(_cfg.PhoneName == "" ? "phone" : _cfg.PhoneName)} " +
                  $"(ID {Crypto.Fingerprint(Convert.FromBase64String(_cfg.PhoneId))}). Now: {ctl.StatusLine}";
            bool paired = !string.IsNullOrEmpty(_cfg.PhoneId);
            PairBtn.Content = paired ? "Pair a different phone" : "Pair a phone";
            ForgetBtn.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Transport_Changed(object s, RoutedEventArgs e) => UpdatePanels();

        private void UpdatePanels()
        {
            if (WifiPanel == null) return;
            WifiPanel.Visibility = RbWifi.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UsbPanel.Visibility = RbUsb.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            // the Bluetooth picker also shows for the Wi-Fi fallback
            bool bt = RbBt.IsChecked == true || (RbWifi.IsChecked == true && CbBtFallback.IsChecked == true);
            BtPanel.Visibility = bt ? Visibility.Visible : Visibility.Collapsed;
            if (bt && BtCombo.Items.Count <= 1) BtRefresh_Click(null, null); // fill the list once
        }

        private async void Find_Click(object s, RoutedEventArgs e)
        {
            FoundList.Items.Clear();
            FoundList.Visibility = Visibility.Visible;
            FoundList.Items.Add("Looking…");
            try
            {
                var list = await Transports.DiscoverAsync(2000, CancellationToken.None);
                FoundList.Items.Clear();
                if (list.Count == 0) FoundList.Items.Add("No phone found. Is PhoneSync open on the phone? Same Wi-Fi?");
                foreach (var f in list) FoundList.Items.Add(f);
            }
            catch (Exception ex)
            {
                FoundList.Items.Clear();
                FoundList.Items.Add("Error: " + ex.Message);
            }
        }

        private void Found_Selected(object s, SelectionChangedEventArgs e)
        {
            if (FoundList.SelectedItem is FoundPhone f) HostBox.Text = f.Host;
        }

        private async void BtRefresh_Click(object s, RoutedEventArgs e)
        {
            try
            {
                var keep = (BtCombo.SelectedItem as Transports.BtDevice)?.Id;
                var keepName = (BtCombo.SelectedItem as Transports.BtDevice)?.Name;
                var list = await Transports.PairedBluetoothDevicesAsync();
                var auto = new Transports.BtDevice { Id = "", Name = "Find automatically" };
                BtCombo.Items.Clear();
                BtCombo.Items.Add(auto);
                foreach (var d in list) BtCombo.Items.Add(d);
                var sel = list.FirstOrDefault(d => d.Id == keep);
                if (sel == null && !string.IsNullOrEmpty(keep))
                {
                    // saved phone is not in the list now (Bluetooth off?): keep it, do not clear it on Save
                    sel = new Transports.BtDevice { Id = keep, Name = keepName ?? keep };
                }
                if (sel != null && !BtCombo.Items.Contains(sel)) BtCombo.Items.Add(sel);
                BtCombo.SelectedItem = sel ?? auto;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not read Bluetooth devices: " + ex.Message, "PhoneSync");
            }
        }

        private void PairNew_Click(object s, RoutedEventArgs e)
        {
            Apply(false);
            App.Ctl.Restart(true);
            App.Win.ShowNearTray();
            Close();
        }

        private void Forget_Click(object s, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_cfg.PhoneId)) return;
            if (MessageBox.Show(this, "Forget this phone? You will need to pair again.", "PhoneSync",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            App.Ctl.ForgetPhone();
            ShowPhone();
        }

        private void FillMuted()
        {
            MutedList.Items.Clear();
            foreach (var m in _cfg.MutedApps) MutedList.Items.Add(m);
            if (_cfg.MutedApps.Count == 0) MutedList.Items.Add("(none)");
        }

        private void FillIgnored()
        {
            IgnoredList.Items.Clear();
            foreach (var r in _cfg.IgnoreRules) IgnoredList.Items.Add(r);
            if (_cfg.IgnoreRules.Count == 0) IgnoredList.Items.Add("(none)");
        }

        /// <summary>Stop ignoring: matching notifications still on the phone come back.</summary>
        private void Unignore_Click(object s, RoutedEventArgs e)
        {
            if (IgnoredList.SelectedItem is not IgnoreRule r) return;
            App.Ctl.Unignore(r);   // takes effect at once
            FillIgnored();
        }

        private void Unmute_Click(object s, RoutedEventArgs e)
        {
            if (MutedList.SelectedItem is not MutedApp m) return;
            App.Ctl.Unmute(m.Pkg);   // takes effect at once
            FillMuted();
        }

        private void Save_Click(object s, RoutedEventArgs e)
        {
            Apply(true);
            Close();
        }

        private void Cancel_Click(object s, RoutedEventArgs e) => Close();

        private void Apply(bool reconnectIfChanged)
        {
            var oldT = _cfg.Transport; var oldHost = _cfg.FixedHost; var oldAdb = _cfg.AdbPath; var oldBt = _cfg.BluetoothDeviceId; var oldFb = _cfg.BluetoothFallback;
            _cfg.Transport = RbUsb.IsChecked == true ? TransportKind.Usb : RbBt.IsChecked == true ? TransportKind.Bluetooth : TransportKind.Wifi;
            _cfg.FixedHost = HostBox.Text.Trim();
            _cfg.AdbPath = AdbBox.Text.Trim().Trim('"');
            if (BtCombo.SelectedItem is Transports.BtDevice d)
            {
                _cfg.BluetoothDeviceId = d.Id;   // "" = find automatically
                _cfg.BluetoothDeviceName = d.Id == "" ? "" : d.Name;
            }
            _cfg.BluetoothFallback = CbBtFallback.IsChecked == true;
            _cfg.ScreenOverWifi = RbScreenWifi.IsChecked == true;
            _cfg.DesktopPopups = CbPopups.IsChecked == true;
            _cfg.PopupSeconds = int.TryParse(PopupSecs.Text, out var sec) ? Math.Clamp(sec, 3, 120) : 8;
            _cfg.PopupSound = CbSound.IsChecked == true;
            _cfg.RemoveWhenGoneOnPhone = CbRemoveGone.IsChecked == true;
            _cfg.ClearAlsoOnPhone = CbClearPhone.IsChecked == true;
            _cfg.StartWithWindows = CbStartup.IsChecked == true;
            _cfg.CallPopups = CbCallPopups.IsChecked == true;
            _cfg.ClipboardToPhone = CbClip.IsChecked == true;
            _cfg.Save();
            AutoStart.Sync(_cfg.StartWithWindows);

            bool changed = oldT != _cfg.Transport || oldHost != _cfg.FixedHost || oldAdb != _cfg.AdbPath || oldBt != _cfg.BluetoothDeviceId || oldFb != _cfg.BluetoothFallback;
            if (reconnectIfChanged && (changed || !App.Ctl.IsConnected)) App.Ctl.Restart();
        }
    }
}
