using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Needle.Services
{
    public sealed class TrayIconService : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly ToolStripMenuItem _playPauseItem;
        private readonly ToolStripMenuItem _muteItem;
        private Icon? _icon;

        public event EventHandler? ShowRequested;
        public event EventHandler? PlayPauseRequested;
        public event EventHandler? NextRequested;
        public event EventHandler? PreviousRequested;
        public event EventHandler? ToggleMuteRequested;
        public event EventHandler? ExitRequested;

        public TrayIconService()
        {
            _icon = CreateAppIcon();

            var menu = new ContextMenuStrip
            {
                BackColor = Color.FromArgb(24, 24, 28),
                ForeColor = Color.FromArgb(238, 238, 242),
                ShowImageMargin = false
            };

            _playPauseItem = new ToolStripMenuItem("Play / Pause", null, (_, _) => PlayPauseRequested?.Invoke(this, EventArgs.Empty));
            var nextItem = new ToolStripMenuItem("Next", null, (_, _) => NextRequested?.Invoke(this, EventArgs.Empty));
            var prevItem = new ToolStripMenuItem("Previous", null, (_, _) => PreviousRequested?.Invoke(this, EventArgs.Empty));
            _muteItem = new ToolStripMenuItem("Mute", null, (_, _) => ToggleMuteRequested?.Invoke(this, EventArgs.Empty));
            var showItem = new ToolStripMenuItem("Show Needle", null, (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty));
            var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

            menu.Items.Add(_playPauseItem);
            menu.Items.Add(nextItem);
            menu.Items.Add(prevItem);
            menu.Items.Add(_muteItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(showItem);
            menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon
            {
                Icon = _icon,
                Text = "Needle",
                ContextMenuStrip = menu,
                Visible = true
            };

            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ShowRequested?.Invoke(this, EventArgs.Empty);
            };
            _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
        }

        public void UpdateState(string? nowPlayingTitle, bool isPlaying, bool isMuted)
        {
            _playPauseItem.Text = isPlaying ? "Pause" : "Play";
            _muteItem.Text = isMuted ? "Unmute" : "Mute";

            var tip = string.IsNullOrWhiteSpace(nowPlayingTitle)
                ? "Needle"
                : $"Needle — {nowPlayingTitle}";
            if (tip.Length > 63)
                tip = tip.Substring(0, 60) + "...";
            _notifyIcon.Text = tip;
        }

        private static Icon CreateAppIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using var bgBrush = new SolidBrush(Color.FromArgb(20, 20, 24));
                g.FillEllipse(bgBrush, 1, 1, 30, 30);

                using var ringPen = new Pen(Color.FromArgb(124, 156, 255), 2.5f);
                g.DrawEllipse(ringPen, 3, 3, 26, 26);

                using var centerBrush = new SolidBrush(Color.FromArgb(124, 156, 255));
                g.FillEllipse(centerBrush, 12, 12, 8, 8);
            }

            var hIcon = bmp.GetHicon();
            try
            {
                using var temp = Icon.FromHandle(hIcon);
                return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _icon?.Dispose();
            _icon = null;
        }
    }
}
