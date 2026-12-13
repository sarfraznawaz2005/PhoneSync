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

        /// <summary>Phone shape with a big status badge in the corner. The badge shows the unread count,
        /// or two bars when paused. Badge colour: green connected, orange connecting, red not connected, grey paused.</summary>
        private static Icon Draw(LinkState st, int unread, bool paused)
        {
            int size = Math.Max(16, WinForms.SystemInformation.SmallIconSize.Width);
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                float s = size / 16f;
                // phone body (left part)
                var body = new RectangleF(1f * s, 0.5f * s, 8f * s, 13.5f * s);
                using (var path = Rounded(body, 1.8f * s))
                using (var fill = new SolidBrush(unread > 0 ? Color.FromArgb(37, 99, 235) : Color.FromArgb(100, 116, 139)))
                    g.FillPath(fill, path);
                using (var screen = new SolidBrush(Color.White))
                    g.FillRectangle(screen, 2.4f * s, 2.2f * s, 5.2f * s, 8.6f * s);
                // status badge (bottom right, big)
                var color = paused ? Color.FromArgb(107, 114, 128) : st switch
                {
                    LinkState.Connected => Color.FromArgb(22, 163, 74),
                    LinkState.Connecting or LinkState.Pairing => Color.FromArgb(234, 138, 0),
                    _ => Color.FromArgb(220, 38, 38),
                };
                var dot = new RectangleF(5.5f * s, 5.5f * s, 10.5f * s, 10.5f * s);
                using (var ring = new SolidBrush(Color.White)) g.FillEllipse(ring, dot);
                dot.Inflate(-1f * s, -1f * s);
                using (var b = new SolidBrush(color)) g.FillEllipse(b, dot);
                using var white = new SolidBrush(Color.White);
                if (paused)
                {
                    float w = 1.6f * s, h = 4.4f * s, cy = dot.Y + (dot.Height - h) / 2, cx = dot.X + dot.Width / 2;
                    g.FillRectangle(white, cx - w - 0.6f * s, cy, w, h);
                    g.FillRectangle(white, cx + 0.6f * s, cy, w, h);
                }
                else if (unread > 0)
                {
                    string t = unread > 9 ? "9+" : unread.ToString();
                    float fs = (t.Length > 1 ? 5.2f : 7f) * s;
                    using var f = new Font("Segoe UI", fs, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    var r = dot; r.Offset(0, 0.3f * s);
                    g.DrawString(t, f, white, r, sf);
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
