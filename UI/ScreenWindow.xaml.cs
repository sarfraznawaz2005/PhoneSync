using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PhoneSync.Core;

namespace PhoneSync.UI
{
    /// <summary>"Show phone screen": checks the phone, shows the steps that are left, then starts scrcpy.
    /// When all is ready it only shows "Opening…" and closes by itself.</summary>
    public partial class ScreenWindow : Window
    {
        private static ScreenWindow _open;
        private readonly Settings _cfg = App.Cfg;
        private bool _busy;

        public static void Open()
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new ScreenWindow();
            _open.Closed += (_, __) => _open = null;
            _open.Show();
            _open.Activate();
        }

        private ScreenWindow()
        {
            InitializeComponent();
            CloseButtonOnly.Apply(this);
            Icon = AppIcon.Image;
            RbUsb.IsChecked = !_cfg.ScreenOverWifi;
            RbWifi.IsChecked = _cfg.ScreenOverWifi;
            Loaded += (_, __) => Go();
        }

        private List<string> PhoneIps() =>
            new[] { _cfg.PhoneHost }.Concat(_cfg.KnownHosts ?? new()).Where(h => !string.IsNullOrWhiteSpace(h)).Distinct().ToList();

        private void Busy(bool on)
        {
            _busy = on;
            RetryBtn.IsEnabled = DownloadBtn.IsEnabled = PairBtn.IsEnabled = ConnectBtn.IsEnabled = RbUsb.IsEnabled = RbWifi.IsEnabled = !on;
        }

        private void Say(string status, string steps = "")
        {
            StatusText.Text = status;
            StepsText.Text = steps;
        }

        private async void Go()
        {
            if (_busy) return;
            Busy(true);
            try
            {
                PairPanel.Visibility = Visibility.Collapsed;
                DownloadBtn.Visibility = Visibility.Collapsed;
                RetryBtn.Visibility = Visibility.Visible;
                var scrcpy = PhoneScreen.FindScrcpy();
                if (scrcpy == null)
                {
                    Say("PhoneSync needs scrcpy to show the phone screen.",
                         $"scrcpy is a free, open-source tool (about {PhoneScreen.ZipSize / 1_000_000} MB). Click Download to get it from its official GitHub page. " +
                         "PhoneSync checks the file before it uses it.");
                    DownloadBtn.Visibility = Visibility.Visible;
                    RetryBtn.Visibility = Visibility.Collapsed;
                    return;
                }
                Say("Checking the phone…");
                await App.Ctl.RefreshInfoAsync();   // fresh debug switches; returns at once when not connected
                var adb = Transports.FindAdb(_cfg.AdbPath);
                var r = await PhoneScreen.CheckAsync(adb, _cfg.ScreenOverWifi, App.Ctl.Info, PhoneIps(), CancellationToken.None);
                if (r.Serial == null)
                {
                    Say("Do these steps, then click Try again:", string.Join("\n", r.Steps.Select((s, i) => $"{i + 1}. {s}")));
                    PairPanel.Visibility = r.NeedPair ? Visibility.Visible : Visibility.Collapsed;
                    return;
                }
                Say("Opening the phone screen…");
                var err = await PhoneScreen.LaunchAsync(scrcpy, adb, r.Serial, App.Ctl.PhoneTitle);
                if (err == null) { Close(); return; }
                Say("scrcpy could not show the screen:", err);
            }
            catch (Exception ex)
            {
                Say("Something went wrong:", ex.Message);
            }
            finally
            {
                Busy(false);
            }
        }

        private async void Download_Click(object s, RoutedEventArgs e)
        {
            if (_busy) return;
            Busy(true);
            try
            {
                Say("Downloading scrcpy… 0%");
                int last = -1;
                await PhoneScreen.DownloadAsync(p => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (p != last) { last = p; StatusText.Text = $"Downloading scrcpy… {p}%"; }
                })), CancellationToken.None);
            }
            catch (Exception ex)
            {
                Say("The download did not work:", ex.Message);
                Busy(false);
                return;
            }
            Busy(false);
            Go();
        }

        private void Pair_Click(object s, RoutedEventArgs e) =>
            WifiStep("Pairing…", adb => PhoneScreen.PairAsync(adb, AddrBox.Text, CodeBox.Text, PhoneIps(), CancellationToken.None));

        private void Connect_Click(object s, RoutedEventArgs e) =>
            WifiStep("Connecting…", adb => PhoneScreen.ConnectAsync(adb, AddrBox.Text, CancellationToken.None));

        /// <summary>Runs Pair or Connect; when it works, checks again (and opens the screen).</summary>
        private async void WifiStep(string doing, Func<string, Task<string>> step)
        {
            if (_busy) return;
            Busy(true);
            string err;
            try
            {
                StatusText.Text = doing;
                err = await step(Transports.FindAdb(_cfg.AdbPath));
            }
            catch (Exception ex) { err = ex.Message; }
            Busy(false);
            if (err != null) { StatusText.Text = err; return; }   // keep the steps on screen
            CodeBox.Text = "";
            Say("Done. Connecting…");
            await Task.Delay(1500);   // after pairing, the phone needs a moment to announce its connect port
            Go();
        }

        private void Mode_Changed(object s, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            _cfg.ScreenOverWifi = RbWifi.IsChecked == true;
            _cfg.Save();
            Go();
        }

        private void Retry_Click(object s, RoutedEventArgs e) => Go();
        private void Close_Click(object s, RoutedEventArgs e) => Close();
    }
}
