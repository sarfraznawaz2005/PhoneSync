using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PhoneSync.Core;
using PhoneSync.UI;

namespace PhoneSync
{
    public partial class App : Application
    {
        private const string MutexName = "PhoneSync.SingleInstance.v1";
        private const string ShowEventName = "PhoneSync.ShowWindow.v1";
        private Mutex _mutex;
        private EventWaitHandle _showEvent;

        // Selected text: show "Copy". No selection: show the card's own menu (or nothing).
        private void SelText_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
        {
            var tb = (System.Windows.Controls.TextBox)sender;
            if (tb.SelectionLength > 0) return;
            e.Handled = true;
            for (var p = VisualTreeHelper.GetParent(tb); p != null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is FrameworkElement fe && fe.ContextMenu != null)
                {
                    fe.ContextMenu.PlacementTarget = fe;
                    fe.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                    fe.ContextMenu.IsOpen = true;
                    return;
                }
            }
        }

        internal static Settings Cfg { get; private set; }
        internal static Controller Ctl { get; private set; }
        internal static Tray TrayIcon { get; private set; }
        internal static MainWindow Win { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            _mutex = new Mutex(true, MutexName, out bool first);
            if (!first)
            {
                // already running: ask that copy to show its window, then quit
                try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
                Shutdown();
                return;
            }
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var t = new Thread(() =>
            {
                while (_showEvent.WaitOne())
                    Dispatcher.BeginInvoke(new Action(() => Win?.ShowNearTray()));
            }) { IsBackground = true };
            t.Start();

            base.OnStartup(e);
            ApplyTheme();
            SystemEvents.UserPreferenceChanged += (_, a) =>
            {
                if (a.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(new Action(ApplyTheme));
            };

            Cfg = Settings.Load();
            AutoStart.Sync(Cfg.StartWithWindows);
            Ctl = new Controller(Cfg, Dispatcher);
            Win = new MainWindow(); // created hidden: the app always starts in the tray
            TrayIcon = new Tray();
            Ctl.Start();
            if (Array.IndexOf(e.Args, "--demo") >= 0) Ctl.AddDemo();   // 20 sample notifications, to check the layout
        }

        internal static void Quit()
        {
            try { Ctl?.Shutdown(); } catch { }
            try { TrayIcon?.Dispose(); } catch { }
            Current.Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { TrayIcon?.Dispose(); } catch { }
            base.OnExit(e);
        }

        internal static bool IsDark
        {
            get
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                    return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
                }
                catch { return false; }
            }
        }

        private void ApplyTheme()
        {
            bool dark = IsDark;
            void Set(string key, string hex) => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            if (dark)
            {
                Set("Bg", "#18181B"); Set("Card", "#232327"); Set("CardHover", "#2A2A2F"); Set("Fg", "#F4F4F5");
                Set("Muted", "#C8C8CF"); Set("Line", "#34343A"); Set("Accent", "#60A5FA"); Set("AccentSoft", "#1E3A5F");
                Set("Good", "#22C55E"); Set("Bad", "#F87171"); Set("Warn", "#FBBF24"); Set("Unread", "#60A5FA");
            }
            else
            {
                Set("Bg", "#F3F4F6"); Set("Card", "#FFFFFF"); Set("CardHover", "#F9FAFB"); Set("Fg", "#111827");
                Set("Muted", "#4B5563"); Set("Line", "#E5E7EB"); Set("Accent", "#2563EB"); Set("AccentSoft", "#DBEAFE");
                Set("Good", "#16A34A"); Set("Bad", "#DC2626"); Set("Warn", "#D97706"); Set("Unread", "#2563EB");
            }
        }
    }
}
