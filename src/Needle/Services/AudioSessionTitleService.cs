using System;
using NAudio.CoreAudioApi;

namespace Needle.Services
{
    /// <summary>Sets the Windows audio session display name to the playing song, so the
    /// system volume mixer and media flyout show the track instead of just "Needle".</summary>
    public static class AudioSessionTitleService
    {
        public static void SetTitle(string? title)
        {
            try
            {
                var pid = (uint)Environment.ProcessId;
                var name = string.IsNullOrWhiteSpace(title) ? string.Empty : title.Trim();
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                using var manager = device.AudioSessionManager;
                using var sessions = manager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    using var session = sessions[i];
                    if (session.GetProcessID == pid && !session.IsSystemSoundsSession)
                        session.DisplayName = name;
                }
            }
            catch
            {
                // Core Audio may be unavailable (no render device, restricted session): harmless.
            }
        }
    }
}
