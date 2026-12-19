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
        // true after a connect try fails; stays true through the retries until the phone connects (no blinking)
        private bool _failed;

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

        public void Update()
        {
            var ctl = App.Ctl;
            int unread = ctl.UnreadCount;
            var st = ctl.State;
            bool paused = ctl.Paused;
            _pause.Text = paused ? "Resume" : "Pause";
            _pause.Checked = paused;
            if (paused || st == LinkState.Connected) _failed = false;
            else if (st == LinkState.Disconnected) _failed = true;
            bool cross = _failed && !paused && st != LinkState.Connected;
            var key = $"{st}|{unread}|{paused}|{cross}";
            int battery = ctl.Info.Battery;
            string tip = paused ? "PhoneSync – Paused" : $"PhoneSync – {ctl.StatusLine}"
                + (ctl.IsConnected && battery >= 0 ? $" – {battery}%" : "")
                + (unread > 0 ? $" – {unread} unread" : "");
            _icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            if (key == _lastKey) return;
            _lastKey = key;
            var old = _current;
            _current = Draw(st, unread, paused, cross);
            _icon.Icon = _current;
            if (old != null) { DestroyIcon(old.Handle); old.Dispose(); }
        }

        /// <summary>Phone shape. Its colour shows the state:
        /// pink with a pink dot (bottom right) when there are unread items; else green connected, orange connecting or not connected, grey paused.
        /// A solid red X (top right) shows that the phone cannot connect.</summary>
        internal static Icon Draw(LinkState st, int unread, bool paused, bool cross)
        {
            int size = Math.Max(16, WinForms.SystemInformation.SmallIconSize.Width);
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float s = size / 16f;
                var color = unread > 0 ? Color.FromArgb(236, 72, 153)           // pink: unread items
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
                if (unread > 0)
                {
                    // badge dot, bottom right, with a white edge (the red X uses the top right)
                    float cx = 11.5f * s, cy = 11.5f * s;
                    using (var edge = new SolidBrush(Color.White))
                        g.FillEllipse(edge, cx - 4.5f * s, cy - 4.5f * s, 9f * s, 9f * s);
                    using (var dot = new SolidBrush(color))
                        g.FillEllipse(dot, cx - 3.6f * s, cy - 3.6f * s, 7.2f * s, 7.2f * s);
                }
                if (cross)
                {
                    // solid red X, top right, with a white edge so it stands out from the phone
                    float cx = 12.0f * s, cy = 4.0f * s, h = 2.3f * s;
                    void X(Color col, float width)
                    {
                        using var pen = new Pen(col, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                        g.DrawLine(pen, cx - h, cy - h, cx + h, cy + h);
                        g.DrawLine(pen, cx - h, cy + h, cx + h, cy - h);
                    }
                    X(Color.White, 3.6f * s);
                    X(Color.FromArgb(220, 38, 38), 2.2f * s);
                }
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
