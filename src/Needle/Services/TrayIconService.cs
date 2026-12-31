using System;
using System.Drawing;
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
                ShowImageMargin = false,
                RenderMode = ToolStripRenderMode.System,
                Font = _menuFont
            };
            ApplyMenuPalette();
            ThemeService.ThemeChanged += OnThemeChanged;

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

        // The tray uses the exact same embedded icon as the application itself.
        private Icon? CreateAppIcon()
        {
            try
            {
                if (System.Windows.Application.Current != null)
                {
                    var info = System.Windows.Application.GetResourceStream(
                        new Uri("pack://application:,,,/Needle;component/Needle.ico"));
                    if (info?.Stream != null)
                    {
                        using var stream = info.Stream;
                        return new Icon(stream);
                    }
                }
            }
            catch (Exception) { }

            try
            {
                using var associated = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? System.Windows.Forms.Application.ExecutablePath);
                if (associated != null)
                    return (Icon)associated.Clone();
            }
            catch (Exception) { }
            return null;
        }

        private void OnThemeChanged(object? sender, EventArgs e) => ApplyMenuPalette();

        private void ApplyMenuPalette()
        {
            var palette = ThemeService.CurrentPalette;
            _menu.BackColor = Color.FromArgb(palette.BgSurface.A, palette.BgSurface.R, palette.BgSurface.G, palette.BgSurface.B);
            _menu.ForeColor = Color.FromArgb(palette.TextPrimary.A, palette.TextPrimary.R, palette.TextPrimary.G, palette.TextPrimary.B);
        }

        public void Dispose()
        {
            ThemeService.ThemeChanged -= OnThemeChanged;
            try { _notifyIcon.Visible = false; } catch { }
            try { _notifyIcon.ContextMenuStrip = null; } catch { }
            try { _notifyIcon.Dispose(); } catch { }
            try { _menu.Dispose(); } catch { }
            try { _menuFont.Dispose(); } catch { }
            try { _icon?.Dispose(); } catch { }
            _icon = null;
        }
    }
}
