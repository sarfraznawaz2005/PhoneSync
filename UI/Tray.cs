using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using PhoneSync.Core;
using WinForms = System.Windows.Forms;

namespace PhoneSync.UI
{
    /// <summary>Tray icon: phone shape with a green (connected) or red (not connected) dot.</summary>
    internal sealed class Tray : IDisposable
    {
        private readonly WinForms.NotifyIcon _icon;
        private Icon _current;
        private string _lastKey = "";

        private readonly WinForms.ToolStripMenuItem _pause;

        public Tray()
        {
            _icon = new WinForms.NotifyIcon { Visible = true, Text = "PhoneSync" };
            _icon.MouseUp += (_, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left) App.Win.Toggle();
            };
            var menu = new WinForms.ContextMenuStrip();
            _pause = new WinForms.ToolStripMenuItem("Pause", null, (_, __) => App.Ctl.SetPaused(!App.Ctl.Paused));
            menu.Items.Add(_pause);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, __) => App.Quit());
            _icon.ContextMenuStrip = menu;

            App.Ctl.PropertyChanged += (_, __) => Update();
            Update();
        }

        /// <summary>Short Windows notification from the tray icon.</summary>
        public void Balloon(string title, string text)
        {
            try { _icon.ShowBalloonTip(3000, title, string.IsNullOrEmpty(text) ? " " : text, WinForms.ToolTipIcon.None); } catch { }
        }

        public void Update()
        {
            var ctl = App.Ctl;
            int unread = ctl.UnreadCount;
            var st = ctl.State;
            bool paused = ctl.Paused;
            _pause.Text = paused ? "Resume" : "Pause";
            _pause.Checked = paused;
            var key = $"{st}|{unread}|{paused}";
            string tip = paused ? "PhoneSync – Paused" : $"PhoneSync – {ctl.StatusLine}" + (unread > 0 ? $" – {unread} unread" : "");
            _icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            if (key == _lastKey) return;
            _lastKey = key;
            var old = _current;
            _current = Draw(st, unread, paused);
            _icon.Icon = _current;
            if (old != null) { DestroyIcon(old.Handle); old.Dispose(); }
        }

        /// <summary>Phone shape, no badge. Its colour shows the state:
        /// red when there are unread items; else green connected, orange connecting or not connected, grey paused.</summary>
        private static Icon Draw(LinkState st, int unread, bool paused)
        {
            int size = Math.Max(16, WinForms.SystemInformation.SmallIconSize.Width);
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float s = size / 16f;
                var color = unread > 0 ? Color.FromArgb(220, 38, 38)            // red: unread items
                          : paused ? Color.FromArgb(107, 114, 128)              // grey: paused
                          : st == LinkState.Connected ? Color.FromArgb(22, 163, 74)   // green: connected
                          : Color.FromArgb(234, 138, 0);                        // orange: connecting or not connected
                // phone body, centred, using the full icon height
                var body = new RectangleF(3f * s, 0.5f * s, 10f * s, 15f * s);
                using (var path = Rounded(body, 2f * s))
                using (var fill = new SolidBrush(color))
                    g.FillPath(fill, path);
                using (var screen = new SolidBrush(Color.White))
                    g.FillRectangle(screen, 4.6f * s, 2.4f * s, 6.8f * s, 9.6f * s);
                // home button
                using (var btn = new SolidBrush(Color.White))
                    g.FillEllipse(btn, 7.1f * s, 12.7f * s, 1.8f * s, 1.8f * s);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr h);

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
    }
}
