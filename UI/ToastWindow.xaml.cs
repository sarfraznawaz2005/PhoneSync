using System;
using System.Collections.Generic;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using PhoneSync.Core;

namespace PhoneSync.UI
{
    /// <summary>Small desktop popup in the bottom-right corner (optional, see Settings).</summary>
    public partial class ToastWindow : Window
    {
        private static readonly List<ToastWindow> Open = new();
        private readonly NotificationItem _n;
        private readonly DispatcherTimer _timer;
        private bool _replying, _ownAction;

        /// <summary>Close the popup when the same item is handled in the main window:
        /// marked read, removed from the list, or gone on the phone.</summary>
        private void Item_Changed(object s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_ownAction || _replying) return;
            if ((e.PropertyName == nameof(NotificationItem.Read) && _n.Read) || (e.PropertyName == nameof(NotificationItem.Gone) && _n.Gone))
                Close();
        }

        private void Items_Changed(object s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) { Close(); return; } // Clear all
            // an SMS copy joined into its Messages item keeps its popup
            if (!_ownAction && !App.Ctl.Items.Contains(_n) && !App.Ctl.WasMerged(_n.Key)) Close();
        }

        public static void Show(NotificationItem n)
        {
            // one popup per notification: replace an existing one for the same key
            foreach (var t in Open.Where(t => t._n.Key == n.Key).ToList()) t.Close();
            while (Open.Count >= 4) Open[0].Close();
            var w = new ToastWindow(n);
            Open.Add(w);
            w.Show();
            Restack();
            if (App.Cfg.PopupSound) SystemSounds.Asterisk.Play();
        }

        private ToastWindow(NotificationItem n)
        {
            InitializeComponent();
            _n = n;
            DataContext = n;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(App.Cfg.PopupSeconds, 3, 120)) };
            _timer.Tick += (_, __) => { if ((!IsMouseOver || _n.IsCall) && !_replying) Close(); };
            if (!n.IsCall) _timer.Start();   // a call popup stays until the call stops ringing
            MouseEnter += (_, __) => _timer.Stop();
            MouseLeave += (_, __) => { if (!_replying && !_n.IsCall) _timer.Start(); };
            _n.PropertyChanged += Item_Changed;
            App.Ctl.Items.CollectionChanged += Items_Changed;
            Closed += (_, __) =>
            {
                _timer.Stop(); Open.Remove(this); Restack();
                _n.PropertyChanged -= Item_Changed;
                App.Ctl.Items.CollectionChanged -= Items_Changed;
            };
            SizeChanged += (_, __) => Restack();
        }

        private static void Restack()
        {
            var wa = SystemParameters.WorkArea;
            double bottom = wa.Bottom;
            for (int i = Open.Count - 1; i >= 0; i--)
            {
                var w = Open[i];
                double h = w.ActualHeight > 0 ? w.ActualHeight : 140;
                w.Left = wa.Right - w.Width;
                w.Top = bottom - h;
                bottom -= h;
            }
        }

        private void Close_Click(object s, RoutedEventArgs e) => Close();

        private void CopyOtp_Click(object s, RoutedEventArgs e)
        {
            if (_n.Otp == null) return;
            ClipboardUtil.Set(_n.Otp);
            _ownAction = true; // keep the popup open for "Copied"
            App.Ctl.MarkRead(_n);
            ShowStatus($"Copied {_n.Otp}");
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Start();
        }

        private void Open_Click(object s, RoutedEventArgs e)
        {
            App.Win.ShowNearTray();
            Close();
        }

        /// <summary>A click on the empty part of the popup opens the main window. Buttons and the reply box keep their own clicks.</summary>
        private void Body_Click(object s, MouseButtonEventArgs e)
        {
            for (var d = e.OriginalSource as DependencyObject; d != null && d != s; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
                if (d is System.Windows.Controls.Primitives.ButtonBase || d is System.Windows.Controls.Primitives.TextBoxBase) return;
            if (_replying) return;
            App.Win.ShowNearTray();
            Close();
        }

        private async void Action_Click(object s, RoutedEventArgs e)
        {
            if (s is not System.Windows.Controls.Button b || b.DataContext is not NotifAction a) return;
            bool ok = await App.Ctl.RunAction(_n, a);
            ShowStatus(ok ? a.Title + " ✓" : "⚠ Not connected");
            // the call's removal normally closes this popup; close it anyway after 2 s
            _timer.Interval = TimeSpan.FromSeconds(2);
            _timer.Start();
        }

        private void Reply_Click(object s, RoutedEventArgs e)
        {
            _replying = true;
            _timer.Stop();
            ReplyRow.Visibility = Visibility.Visible;
            Activate();
            ReplyBox.Focus();
        }

        private async void Send_Click(object s, RoutedEventArgs e) => await Send();

        private async void ReplyBox_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; await Send(); }
            else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        }

        private async System.Threading.Tasks.Task Send()
        {
            var text = ReplyBox.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            ShowStatus("Sending…");
            _ownAction = true; // keep the popup open for "Sent"
            if (await App.Ctl.Reply(_n, text))
            {
                ShowStatus("Sent ✓");
                _replying = false;
                _timer.Interval = TimeSpan.FromSeconds(1.5);
                _timer.Start();
            }
            else ShowStatus("⚠ Not sent. Not connected.");
        }

        private void ShowStatus(string s)
        {
            StatusT.Text = s;
            StatusT.Visibility = Visibility.Visible;
        }
    }
}
