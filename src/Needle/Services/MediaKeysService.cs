using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Needle.Models;

namespace Needle.Services
{
    public sealed class MediaKeysService : IDisposable
    {
        private const int WM_APPCOMMAND = 0x0319;
        private const int APPCOMMAND_MEDIA_NEXTTRACK = 11;
        private const int APPCOMMAND_MEDIA_PREVIOUSTRACK = 12;
        private const int APPCOMMAND_MEDIA_STOP = 13;
        private const int APPCOMMAND_MEDIA_PLAY_PAUSE = 14;
        private const int APPCOMMAND_MEDIA_PLAY = 46;
        private const int APPCOMMAND_MEDIA_PAUSE = 47;

        private HwndSource? _hwndSource;
        private MediaPlayer? _smtcPlayer;
        private SystemMediaTransportControls? _smtc;
        private volatile int _metadataGeneration;

        public event EventHandler? PlayPauseRequested;
        public event EventHandler? PlayRequested;
        public event EventHandler? PauseRequested;
        public event EventHandler? NextRequested;
        public event EventHandler? PreviousRequested;
        public event EventHandler? StopRequested;

        public void Attach(Window window)
        {
            try
            {
                var helper = new WindowInteropHelper(window);
                _hwndSource = HwndSource.FromHwnd(helper.Handle);
                _hwndSource?.AddHook(WndProc);
            }
            catch
            {
                // Non-fatal if window hook fails.
            }

            try
            {
                _smtcPlayer = new MediaPlayer();
                _smtcPlayer.CommandManager.IsEnabled = false;
                _smtc = _smtcPlayer.SystemMediaTransportControls;
                _smtc.IsEnabled = true;
                _smtc.IsPlayEnabled = true;
                _smtc.IsPauseEnabled = true;
                _smtc.IsNextEnabled = true;
                _smtc.IsPreviousEnabled = true;
                _smtc.IsStopEnabled = true;
                _smtc.ButtonPressed += OnSmtcButtonPressed;
            }
            catch
            {
                _smtc = null;
                try { _smtcPlayer?.Dispose(); } catch { }
                _smtcPlayer = null;
            }
        }

        public void UpdateMetadata(Track? track, bool isPlaying)
        {
            if (_smtc == null) return;
            var generation = unchecked(++_metadataGeneration);
            try
            {
                _smtc.PlaybackStatus = isPlaying
                    ? MediaPlaybackStatus.Playing
                    : (track == null ? MediaPlaybackStatus.Closed : MediaPlaybackStatus.Paused);

                var updater = _smtc.DisplayUpdater;
                if (track == null)
                {
                    updater.ClearAll();
                    updater.Update();
                    return;
                }

                updater.Type = MediaPlaybackType.Music;
                updater.MusicProperties.Title = track.Title;
                updater.MusicProperties.Artist = track.Artist;
                updater.MusicProperties.AlbumTitle = track.Album;

                if (!string.IsNullOrEmpty(track.ArtworkPath) && File.Exists(track.ArtworkPath))
                {
                    try
                    {
                        var fileTask = StorageFile.GetFileFromPathAsync(track.ArtworkPath).AsTask();
                        fileTask.ContinueWith(t =>
                        {
                            if (t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && _smtc != null && generation == _metadataGeneration)
                            {
                                try
                                {
                                    var u = _smtc.DisplayUpdater;
                                    u.Thumbnail = RandomAccessStreamReference.CreateFromFile(t.Result);
                                    u.Update();
                                }
                                catch { }
                            }
                        });
                    }
                    catch { }
                }
                else
                {
                    updater.Thumbnail = null;
                }

                updater.Update();
            }
            catch
            {
                // Ignore SMTC projection errors.
            }
        }

        public void UpdatePlaybackStatus(bool isPlaying, bool hasTrack)
        {
            if (_smtc == null) return;
            try
            {
                _smtc.PlaybackStatus = !hasTrack
                    ? MediaPlaybackStatus.Closed
                    : (isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused);
            }
            catch { }
        }

        private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            try
            {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                switch (args.Button)
                {
                    case SystemMediaTransportControlsButton.Play:
                        PlayRequested?.Invoke(this, EventArgs.Empty);
                        break;
                    case SystemMediaTransportControlsButton.Pause:
                        PauseRequested?.Invoke(this, EventArgs.Empty);
                        break;
                    case SystemMediaTransportControlsButton.Next:
                        NextRequested?.Invoke(this, EventArgs.Empty);
                        break;
                    case SystemMediaTransportControlsButton.Previous:
                        PreviousRequested?.Invoke(this, EventArgs.Empty);
                        break;
                    case SystemMediaTransportControlsButton.Stop:
                        StopRequested?.Invoke(this, EventArgs.Empty);
                        break;
                }
            }));
            }
            catch { }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_APPCOMMAND)
            {
                int cmd = (int)((lParam.ToInt64() >> 16) & 0x0FFF);
                switch (cmd)
                {
                    case APPCOMMAND_MEDIA_PLAY_PAUSE:
                        PlayPauseRequested?.Invoke(this, EventArgs.Empty);
                        handled = true;
                        break;
                    case APPCOMMAND_MEDIA_PLAY:
                        PlayRequested?.Invoke(this, EventArgs.Empty);
                        handled = true;
                        break;
                    case APPCOMMAND_MEDIA_PAUSE:
                        PauseRequested?.Invoke(this, EventArgs.Empty);
                        handled = true;
                        break;
                    case APPCOMMAND_MEDIA_NEXTTRACK:
                        NextRequested?.Invoke(this, EventArgs.Empty);
                        handled = true;
                        break;
                    case APPCOMMAND_MEDIA_PREVIOUSTRACK:
                        PreviousRequested?.Invoke(this, EventArgs.Empty);
                        handled = true;
                        break;
                    case APPCOMMAND_MEDIA_STOP:
                        StopRequested?.Invoke(this, EventArgs.Empty);
                        handled = true;
                        break;
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }

            if (_smtc != null)
            {
                _smtc.ButtonPressed -= OnSmtcButtonPressed;
                _smtc = null;
            }

            _smtcPlayer?.Dispose();
            _smtcPlayer = null;
        }
    }
}
