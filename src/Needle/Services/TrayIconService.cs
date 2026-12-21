using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Needle.Services
{
    public sealed class TrayIconService : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly Font _menuFont;
        private readonly ToolStripMenuItem _playPauseItem;
        private readonly ToolStripMenuItem _muteItem;
        private Icon? _icon;
        private IntPtr _fallbackIconHandle;

        public event EventHandler? ShowRequested;
        public event EventHandler? PlayPauseRequested;
        public event EventHandler? NextRequested;
        public event EventHandler? PreviousRequested;
        public event EventHandler? ToggleMuteRequested;
        public event EventHandler? ExitRequested;

        public TrayIconService()
        {
            _icon = CreateAppIcon() ?? (Icon)SystemIcons.Application.Clone();

            _menuFont = new Font("Segoe UI", 10f);
            var menu = _menu = new ContextMenuStrip
            {
                BackColor = Color.FromArgb(26, 22, 19),
                ForeColor = Color.FromArgb(240, 234, 226),
                ShowImageMargin = false,
                RenderMode = ToolStripRenderMode.System,
                Font = _menuFont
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
                ContextMenuStrip = menu
            };
            try { _notifyIcon.Visible = true; } catch { }

            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ShowRequested?.Invoke(this, EventArgs.Empty);
            };
            _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
        }

        public void UpdateState(string? nowPlayingTitle, bool isPlaying, bool isMuted)
        {
            try
            {
                _playPauseItem.Text = isPlaying ? "Pause" : "Play";
                _muteItem.Text = isMuted ? "Unmute" : "Mute";

                var tip = string.IsNullOrWhiteSpace(nowPlayingTitle)
                    ? "Needle"
                    : $"Needle — {nowPlayingTitle}";
                if (tip.Length > 63)
                {
                    var cut = 60;
                    if (char.IsHighSurrogate(tip[cut - 1]) && char.IsLowSurrogate(tip[cut]))
                        cut--;
                    tip = tip[..cut] + "...";
                }
                _notifyIcon.Text = tip;
            }
            catch { }
        }

        // The tray uses the application's own icon, scaled down from the executable.
        private Icon? CreateAppIcon()
        {
            try
            {
                using var associated = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? System.Windows.Forms.Application.ExecutablePath);
                if (associated != null)
                    return (Icon)associated.Clone();
            }
            catch (Exception) { }

            // Fallback: a small disc in the accent color.
            try
            {
                using var bmp = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using var ring = new Pen(Color.FromArgb(233, 180, 86), 3f);
                    g.DrawEllipse(ring, 3, 3, 26, 26);
                    using var center = new SolidBrush(Color.FromArgb(233, 180, 86));
                    g.FillEllipse(center, 12, 12, 8, 8);
                }
                _fallbackIconHandle = bmp.GetHicon();
                return Icon.FromHandle(_fallbackIconHandle);
            }
            catch (Exception)
            {
                return null;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public void Dispose()
        {
            try { _notifyIcon.Visible = false; } catch { }
            try { _notifyIcon.ContextMenuStrip = null; } catch { }
            try { _notifyIcon.Dispose(); } catch { }
            try { _menu.Dispose(); } catch { }
            try { _menuFont.Dispose(); } catch { }
            try { _icon?.Dispose(); } catch { }
            _icon = null;
            if (_fallbackIconHandle != IntPtr.Zero)
            {
                try { DestroyIcon(_fallbackIconHandle); } catch { }
                _fallbackIconHandle = IntPtr.Zero;
            }
        }
    }
}
