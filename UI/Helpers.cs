using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhoneSync.UI
{
    internal static class AppIcon
    {
        private static ImageSource _img;
        public static ImageSource Image
        {
            get
            {
                if (_img != null) return _img;
                try
                {
                    var d = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
                    d.Freeze();
                    _img = d;
                }
                catch { }
                return _img;
            }
        }
    }

    internal static class ClipboardUtil
    {
        /// <summary>Clipboard can be busy (another app holds it); retry a few times.</summary>
        public static void Set(string text)
        {
            for (int i = 0; i < 5; i++)
            {
                try { Clipboard.SetText(text ?? ""); return; }
                catch { Thread.Sleep(40); }
            }
        }
    }
}

namespace PhoneSync.UI
{
    /// <summary>Keeps a window resizable but with a Close button only: removes the Minimize and Maximize buttons,
    /// blocks title-bar double-click, Win+Up and Win+Down, and undoes any maximize that still gets through.</summary>
    internal static class CloseButtonOnly
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
        private const int GWL_STYLE = -16, WS_MAXIMIZEBOX = 0x10000, WS_MINIMIZEBOX = 0x20000, SC_MINIMIZE = 0xF020, WM_SYSCOMMAND = 0x0112, SC_MAXIMIZE = 0xF030;

        public static void Apply(Window w)
        {
            w.SourceInitialized += (_, __) =>
            {
                var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                SetWindowLong(h, GWL_STYLE, GetWindowLong(h, GWL_STYLE) & ~(WS_MAXIMIZEBOX | WS_MINIMIZEBOX));
                System.Windows.Interop.HwndSource.FromHwnd(h)?.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
                {
                    if (msg == WM_SYSCOMMAND && ((wp.ToInt64() & 0xFFF0) is SC_MAXIMIZE or SC_MINIMIZE)) handled = true;
                    return IntPtr.Zero;
                });
            };
            w.StateChanged += (_, __) => { if (w.WindowState == WindowState.Maximized) w.WindowState = WindowState.Normal; };
        }
    }
}
