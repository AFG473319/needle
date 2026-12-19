using System;
using Needle.Models;

namespace Needle.Services
{
    public sealed class SleepTimerService
    {
        private SleepTimerOption _option = SleepTimerOption.Off;
        private DateTime? _endsAtUtc;

        public event EventHandler? TimerExpired;

        public SleepTimerOption Option => _option;

        public bool IsActive => _option != SleepTimerOption.Off;

        public bool IsEndOfTrack => _option == SleepTimerOption.EndOfTrack;

        public string StatusLabel
        {
            get
            {
                if (_option == SleepTimerOption.Off)
                    return string.Empty;
                if (_option == SleepTimerOption.EndOfTrack)
                    return "Sleep: End of track";
                if (!_endsAtUtc.HasValue)
                    return string.Empty;

                var remaining = _endsAtUtc.Value - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    return "Sleep: 0:00";

                return remaining.TotalHours >= 1
                    ? $"Sleep: {remaining:h\\:mm\\:ss}"
                    : $"Sleep: {remaining:m\\:ss}";
            }
        }

        public void Set(SleepTimerOption option)
        {
            _option = option;
            if ((int)option > 0)
            {
                _endsAtUtc = DateTime.UtcNow.AddMinutes((int)option);
            }
            else
            {
                _endsAtUtc = null;
            }
        }

        public void Tick()
        {
            if (!_endsAtUtc.HasValue) return;
            if (DateTime.UtcNow >= _endsAtUtc.Value)
            {
                _option = SleepTimerOption.Off;
                _endsAtUtc = null;
                TimerExpired?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool ConsumeEndOfTrack()
        {
            if (_option == SleepTimerOption.EndOfTrack)
            {
                _option = SleepTimerOption.Off;
                _endsAtUtc = null;
                return true;
            }
            return false;
        }
    }
}
