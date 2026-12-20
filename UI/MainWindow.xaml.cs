using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PhoneSync.Core;

namespace PhoneSync.UI
{
    public partial class MainWindow : Window
    {
        private readonly Controller _ctl = App.Ctl;
        private readonly DispatcherTimer _footerTimer;
        private bool _placed;

        public MainWindow()
        {
            InitializeComponent();
            CloseButtonOnly.Apply(this);
            DataContext = _ctl;
            Icon = AppIcon.Image;
            Width = Math.Max(MinWidth, App.Cfg.WinWidth);
            Height = Math.Max(MinHeight, App.Cfg.WinHeight);

            _ctl.PropertyChanged += (_, e) => Refresh();
            _ctl.Info.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PhoneInfo.Battery)) CheckBatteryFull();
                Refresh();
            };
            _ctl.Items.CollectionChanged += (_, e) => Refresh();
            _ctl.Log.CollectionChanged += (_, e) => Refresh();
            _ctl.Toast += msg => Footer(msg);
            _ctl.NewNotification += n =>
            {
                if (n.IsCall) { if (App.Cfg.CallPopups) ToastWindow.Show(n); }
                else if (App.Cfg.DesktopPopups) ToastWindow.Show(n);
            };
            // refresh after the view has handled the current list change, or it can show a card twice
            _ctl.Regrouped += () => Dispatcher.BeginInvoke(new Action(() => { _view?.Refresh(); Refresh(); }), DispatcherPriority.Background);
            _ctl.ClipFromPhone += OnClipFromPhone;
            // the list shows group heads only
            _view = System.Windows.Data.CollectionViewSource.GetDefaultView(_ctl.Items);
            _view.Filter = o => o is NotificationItem n && n.GroupHead == null;
            // clipboard watch for "send PC clipboard to phone" (needs a window handle even while hidden)
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
            System.Windows.Interop.HwndSource.FromHwnd(hwnd).AddHook(ClipHook);
            AddClipboardFormatListener(hwnd);
            _footerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _footerTimer.Tick += (_, __) => { _footerTimer.Stop(); FadeFlash(false); };

            // closing or minimising only hides the window; Exit is in the tray menu
            Closing += (_, e) => { e.Cancel = true; HideToTray(); };
            StateChanged += (_, __) => { if (WindowState == WindowState.Minimized) HideToTray(); };
            // clicking anywhere outside the window hides it to the tray (like the Windows clock/volume flyouts)
            // While a mouse button is still down (for example dragging an APK from Explorer), wait:
            // the window must stay open so the file can be dropped on it. Hide when the button is released.
            Deactivated += (_, __) =>
            {
                _deactivatedAt = Environment.TickCount64;
                if (IsVisible) WaitThenAutoHide();
            };
            SizeChanged += (_, __) => SaveBounds();
            LocationChanged += (_, __) => SaveBounds();
            Refresh();
        }

        private ICollectionView _view;

        // ---------------- clipboard ----------------

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr h);
        private const int WM_CLIPBOARDUPDATE = 0x031D;
        private string _lastClip;   // text that came from the phone: do not send it back

        private IntPtr ClipHook(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
        {
            if (msg == WM_CLIPBOARDUPDATE && App.Cfg.ClipboardToPhone && _ctl.IsConnected && _ctl.Info.CanClip)
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    var t = ReadClipText();
                    if (t != null && t != _lastClip) { _lastClip = t; await _ctl.SendClipboardAsync(t); }
                }), DispatcherPriority.Background);
            return IntPtr.Zero;
        }

        /// <summary>Clipboard text, or null. Skips what password managers mark as private.</summary>
        private static string ReadClipText()
        {
            try
            {
                if (Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing")) return null;
                if (!Clipboard.ContainsText()) return null;
                var t = Clipboard.GetText();
                return string.IsNullOrEmpty(t) ? null : t;
            }
            catch { return null; }
        }

        private void OnClipFromPhone(string text)
        {
            _lastClip = text;
            ClipboardUtil.Set(text);
            Footer("Copied from phone");
            // own popup, not a Windows balloon: a balloon stays in the Action Center
            ToastWindow.ShowMessage("Copied from phone", text.Length > 80 ? text.Substring(0, 80) + "…" : text);
        }

        private async void SendClip_Click(object s, RoutedEventArgs e)
        {
            var t = ReadClipText();
            if (t == null) { Footer("The clipboard has no text."); return; }
            _lastClip = t;
            Footer(await _ctl.SendClipboardAsync(t) ? "Clipboard sent to phone" : "Not connected");
        }

        // ---------------- find my phone ----------------

        private bool _ringing;
        private DispatcherTimer _ringTimer;

        private async void Ring_Click(object s, RoutedEventArgs e)
        {
            bool on = !_ringing;
            if (!await _ctl.RingAsync(on)) { Footer("Not connected"); return; }
            SetRinging(on);
            Footer(on ? "Phone is ringing. Click again to stop." : "Ringing stopped");
        }

        private void SetRinging(bool on)
        {
            _ringing = on;
            RingBtn.Content = on ? "\uE74F" : "\uEA8F";   // mute speaker while ringing, bell otherwise
            RingBtn.ToolTip = on ? "Stop ringing" : "Find my phone: make it ring";
            _ringTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Normal, (_, __) => { _ringTimer.Stop(); SetRinging(false); }, Dispatcher);
            _ringTimer.Stop();
            if (on) _ringTimer.Start();   // the phone stops by itself after 60 s
        }

        private void Resume_Click(object s, RoutedEventArgs e) => _ctl.SetPaused(false);

        // ---------------- battery full ----------------

        private bool _fullShown;   // the "battery full" popup shows one time; it is armed again when the battery goes below 100%

        private void CheckBatteryFull()
        {
            int b = _ctl.Info.Battery;
            if (b < 0) return;
            if (b < 100) { _fullShown = false; return; }
            if (_fullShown) return;
            _fullShown = true;
            ToastWindow.ShowMessage("Phone battery is full", _ctl.Info.Charging ? "100%. You can unplug the charger." : "100%");
        }

        private void Refresh()
        {
            Dot.Fill = (Brush)FindResource(_ctl.State switch
            {
                LinkState.Connected => "Good",
                LinkState.Connecting or LinkState.Pairing => "Warn",
                _ => "Bad",
            });
            bool none = _history ? _ctl.Log.Count == 0 : (_view == null ? _ctl.Items.Count == 0 : _view.IsEmpty);
            EmptyText.Text = _history ? "No history yet." : "No notifications yet.";
            EmptyText.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            // footer buttons act on the live list: off in history, and off when there is nothing to act on
            FooterButtons.IsEnabled = !_history && _ctl.Items.Count > 0;
            InfoRow.Visibility = _ctl.IsConnected ? Visibility.Visible : Visibility.Collapsed;
            var rm = RingerModes.FirstOrDefault(m => m.Mode == _ctl.Info.Ringer);
            RingerBtn.Content = rm.Glyph ?? RingerModes[0].Glyph;
            RingerBtn.ToolTip = rm.Label == null ? "Phone ringer mode" : $"Phone ringer: {rm.Label}";
            StatusRow.Visibility = _ctl.IsConnected ? Visibility.Collapsed : Visibility.Visible;   // when connected, the link type shows on the first line
            string warn = null;
            if (_ctl.IsConnected && !_ctl.Info.ListenerOn)
                warn = "Notification access is OFF on the phone. Open PhoneSync on the phone and tap \"Allow notification access\".";
            WarnText.Text = warn ?? "";
            WarnBox.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Shows a short message in a box over the bottom of the list. It fades away after 5 s.</summary>
        private void Footer(string msg)
        {
            FooterMsg.Text = msg;
            FadeFlash(true);
            _footerTimer.Stop();
            _footerTimer.Start();
        }

        private void FadeFlash(bool show)
        {
            var anim = new System.Windows.Media.Animation.DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 150 : 300));
            if (show) FlashBox.Visibility = Visibility.Visible;
            else anim.Completed += (_, __) => { if (!_footerTimer.IsEnabled) FlashBox.Visibility = Visibility.Collapsed; };
            FlashBox.BeginAnimation(OpacityProperty, anim);
        }

        // ---------------- show / hide ----------------

        // no title bar: drag the header to move the window (buttons handle their own clicks)
        private void Header_MouseDown(object s, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        // Esc hides the window to the tray (the title bar's X is gone)
        private void Window_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; HideToTray(); }
        }

        private long _deactivatedAt, _autoHiddenAt;

        /// <summary>Tray left-click: hide if the window was in front, else show it.
        /// Clicking the tray takes focus first, so "was active a moment ago" counts as active.</summary>
        public void Toggle()
        {
            // the tray click itself takes focus away, which already hid the window: keep it hidden
            if (!IsVisible && Environment.TickCount64 - _autoHiddenAt < 400) return;
            bool wasActive = IsActive || Environment.TickCount64 - _deactivatedAt < 400;
            if (IsVisible && WindowState != WindowState.Minimized && wasActive) HideToTray();
            else ShowNearTray();
        }

        public void ShowNearTray()
        {
            if (!_placed) Place();
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true; Topmost = false; // bring to front
            // the window now shows everything: close the popups
            ToastWindow.CloseAll();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        private static bool MouseButtonDown => (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
        private DispatcherTimer _hideWait;
        private bool _keepOpen;   // a file was just dropped: stay open

        private void WaitThenAutoHide()
        {
            _keepOpen = false;
            _hideWait ??= new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Input, (_, __) => HideWaitTick(), Dispatcher);
            _hideWait.Stop();
            if (!MouseButtonDown) { HideWaitTick(); return; }
            _hideWait.Start();
        }

        private void HideWaitTick()
        {
            if (IsActive || !IsVisible || _keepOpen) { _hideWait?.Stop(); return; }
            if (MouseButtonDown) return;   // still dragging or clicking: check again soon
            _hideWait?.Stop();
            HideToTray();
            _autoHiddenAt = Environment.TickCount64;
        }

        // ---------------- drop files on the window: install an APK, or send files to the phone ----------------

        private bool _sending;

        /// <summary>Dropped files that exist (no folders).</summary>
        private static string[] DroppedFiles(DragEventArgs e) =>
            e.Data.GetData(DataFormats.FileDrop) is string[] f ? f.Where(System.IO.File.Exists).ToArray() : Array.Empty<string>();

        private void Window_DragOver(object s, DragEventArgs e)
        {
            e.Effects = DroppedFiles(e).Length > 0 && !_sending ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>Drop on the window: one .apk is installed on the phone; other files go to the phone's Downloads folder.</summary>
        private async void Window_Drop(object s, DragEventArgs e)
        {
            e.Handled = true;
            var files = DroppedFiles(e);
            if (files.Length == 0) { Footer("Drop files (not folders) to send them to the phone."); return; }
            if (_sending) { Footer("Still sending. Please wait."); return; }
            _keepOpen = true;
            Activate();
            _sending = true;
            try
            {
                bool install = files.Length == 1 && files[0].EndsWith(".apk", StringComparison.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    var name = System.IO.Path.GetFileName(files[i]);
                    var count = files.Length > 1 ? $" ({i + 1} of {files.Length})" : "";
                    int last = -1;
                    void Progress(int p) { if (p != last && p % 5 == 0) { last = p; Footer($"Sending {name}{count}… {p}%"); } }
                    Footer($"Sending {name}{count}…");
                    var err = install ? await _ctl.SendApkAsync(files[i], Progress) : await _ctl.SendFileAsync(files[i], Progress);
                    if (err != null) { Footer($"{name}: {err}"); return; }
                    Footer(install ? $"{name} sent. Tap Install on the phone." : $"{name} sent{count}.");
                }
            }
            catch (Exception ex) { Footer("Could not send the file: " + ex.Message); }
            finally { _sending = false; }
        }

        private void HideToTray()
        {
            SaveBounds();
            Hide();
        }

        private void Place()
        {
            _placed = true;
            var wa = SystemParameters.WorkArea;
            double l = App.Cfg.WinLeft ?? double.NaN, t = App.Cfg.WinTop ?? double.NaN;
            bool valid = !double.IsNaN(l) && !double.IsNaN(t) &&
                         l >= SystemParameters.VirtualScreenLeft - 50 && t >= SystemParameters.VirtualScreenTop - 50 &&
                         l + 100 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
                         t + 100 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
            if (valid) { Left = l; Top = t; }
            else
            {
                Height = Math.Min(Height, wa.Height - 24);
                Left = wa.Right - Width - 12;
                Top = wa.Bottom - Height - 12;
            }
        }

        private void SaveBounds()
        {
            if (!IsLoaded || WindowState != WindowState.Normal || !IsVisible) return;
            App.Cfg.WinWidth = ActualWidth;
            App.Cfg.WinHeight = ActualHeight;
            App.Cfg.WinLeft = Left;
            App.Cfg.WinTop = Top;
            SaveLater();
        }

        private DispatcherTimer _saveT;
        private void SaveLater()
        {
            _saveT ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, __) => { _saveT.Stop(); App.Cfg.Save(); }, Dispatcher);
            _saveT.Stop();
            _saveT.Start();
        }

        // ---------------- toolbar ----------------

        private void Sync_Click(object s, RoutedEventArgs e) { _ctl.Sync(); Footer("Syncing…"); }
        private void Settings_Click(object s, RoutedEventArgs e) => SettingsWindow.Open();
        private void PhoneScreen_Click(object s, RoutedEventArgs e) => ScreenWindow.Open();
        private void MarkAllRead_Click(object s, RoutedEventArgs e) => _ctl.MarkAllRead();

        private void ClearAll_Click(object s, RoutedEventArgs e) => _ctl.ClearAll();

        private void ReadAndClear_Click(object s, RoutedEventArgs e) => _ctl.ReadAndClearAll();

        // ---------------- card actions ----------------

        private static NotificationItem ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as NotificationItem;

        private void Card_Click(object s, MouseButtonEventArgs e)
        {
            var n = ItemOf(s);
            if (n != null && !n.Read) _ctl.MarkRead(n);
        }

        private void MarkUnread_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n != null) _ctl.MarkRead(n, false);
        }

        private void CopyOtp_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n?.Otp == null) return;
            ClipboardUtil.Set(n.Otp);
            _ctl.MarkRead(n);
            Footer($"Copied {n.Otp}");
            e.Handled = true;
        }

        private void CopyText_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n == null) return;
            var txt = string.IsNullOrWhiteSpace(n.Title) ? n.Text : n.Title + "\n" + n.Text;
            ClipboardUtil.Set(txt);
            Footer("Text copied");
        }

        private void Dismiss_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n != null) _ctl.Dismiss(n, false);
        }

        private void DismissBoth_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n != null) _ctl.Dismiss(n, true);
        }

        private void ToggleReply_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n == null) return;
            n.ReplyOpen = !n.ReplyOpen;
            _ctl.MarkRead(n);
        }

        private async void SendReply_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n != null) await _ctl.Reply(n, n.ReplyText);
        }

        private async void ReplyBox_KeyDown(object s, KeyEventArgs e)
        {
            var n = ItemOf(s);
            if (n == null) return;
            if (e.Key == Key.Enter) { e.Handled = true; await _ctl.Reply(n, n.ReplyText); }
            else if (e.Key == Key.Escape) { e.Handled = true; n.ReplyOpen = false; }
        }

        private void ReplyBox_Visible(object s, DependencyPropertyChangedEventArgs e)
        {
            if (s is TextBox tb && tb.IsVisible) tb.Dispatcher.BeginInvoke(new Action(() => { tb.Focus(); tb.CaretIndex = tb.Text.Length; }), DispatcherPriority.Input);
        }

        private void Earlier_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n != null) n.ShowEarlier = !n.ShowEarlier;
        }

        private void OpenLink_Click(object s, RoutedEventArgs e)
        {
            var u = ItemOf(s)?.Link;   // already checked: http or https only
            if (u == null) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
            catch { Footer("Could not open the link"); }
        }

        private void MuteQuiet_Click(object s, RoutedEventArgs e) => Mute(s, false);
        private void MuteHide_Click(object s, RoutedEventArgs e) => Mute(s, true);

        private void Ignore_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            if (n == null) return;
            _ctl.Ignore(n);
            Footer("Ignored from now on. Undo in Settings.");
        }

        // ---------------- phone ringer mode ----------------

        private static readonly (string Mode, string Label, string Glyph)[] RingerModes =
        {
            ("normal", "Ring", "\uE995"),      // speaker with sound
            ("vibrate", "Vibrate", "\uE877"),
            ("silent", "Silent", "\uE74F"),    // speaker muted
        };

        /// <summary>Ringer button: a menu with Ring / Vibrate / Silent; the current mode is checked.</summary>
        private void Ringer_Click(object s, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = RingerBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var m in RingerModes)
            {
                var item = new MenuItem
                {
                    Header = m.Label,
                    IsChecked = m.Mode == _ctl.Info.Ringer,
                    Icon = new TextBlock { Text = m.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center },
                };
                var mode = m.Mode;
                item.Click += async (_, __) =>
                {
                    if (!await _ctl.SetRingerAsync(mode)) Footer("Not connected");
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        // ---------------- history view ----------------

        private bool _history;

        /// <summary>History button: switch between the live list and the last 500 notifications.</summary>
        private void History_Click(object s, RoutedEventArgs e)
        {
            _history = !_history;
            ListScroll.Visibility = _history ? Visibility.Collapsed : Visibility.Visible;
            LogScroll.Visibility = _history ? Visibility.Visible : Visibility.Collapsed;
            HistoryBtn.Background = _history ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            HistoryBtn.ToolTip = _history ? "Back to notifications" : "History: the last 500 notifications";
            if (_history) LogScroll.ScrollToTop();
            Refresh();
        }

        private void Mute(object s, bool hideAll)
        {
            var n = ItemOf(s);
            if (n == null) return;
            _ctl.Mute(n.Pkg, n.App, hideAll);
            Footer(hideAll ? $"{n.App}: hidden. Undo in Settings." : $"{n.App}: no popups. Undo in Settings.");
        }

        private async void MarkReadPhone_Click(object s, RoutedEventArgs e)
        {
            var n = ItemOf(s);
            var a = n?.MarkReadAction;
            if (a == null) return;
            _ctl.MarkRead(n);
            await _ctl.RunAction(n, a);
        }

        private async void Action_Click(object s, RoutedEventArgs e)
        {
            if (s is not Button b || b.DataContext is not NotifAction a) return;
            // find the owning notification
            DependencyObject p = b;
            NotificationItem n = null;
            while (p != null && n == null)
            {
                p = VisualTreeHelper.GetParent(p);
                if (p is FrameworkElement fe && fe.DataContext is NotificationItem ni) n = ni;
            }
            if (n == null) return;
            await _ctl.RunAction(n, a);
            _ctl.MarkRead(n);
        }
    }
}
