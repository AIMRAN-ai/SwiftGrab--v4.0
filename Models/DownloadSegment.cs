using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Represents a download segment with rolling speed tracking, stall detection,
    /// and live telemetry for dynamic rebalancing and UI display.
    /// </summary>
    public class DownloadSegment : ObservableObject
    {
        private readonly Stopwatch _speedWatch = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<(DateTime Time, long Bytes)> _speedWindow = new();
        private const int SpeedWindowSeconds = 3;

        private long _start;
        private long _end;
        private long _downloaded;
        private DateTime _lastProgressUtc = DateTime.MinValue;
        private int _currentBufferSize = 512 * 1024;

        public int Index { get; set; }

        public long Start
        {
            get => _start;
            set => SetProperty(ref _start, value);
        }

        public long End
        {
            get => _end;
            set => SetProperty(ref _end, value);
        }

        public long Downloaded
        {
            get => _downloaded;
            set
            {
                if (!_speedWatch.IsRunning && value > 0)
                {
                    _speedWatch.Start();
                }

                var now = DateTime.UtcNow;
                var delta = value - _downloaded;

                if (delta > 0)
                {
                    _lastProgressUtc = now;
                    _speedWindow.Enqueue((now, delta));
                }

                // Trim samples older than the rolling window
                var cutoff = now.AddSeconds(-SpeedWindowSeconds);
                while (_speedWindow.TryPeek(out var sample) && sample.Time < cutoff)
                    _speedWindow.TryDequeue(out _);

                SetProperty(ref _downloaded, value);
                OnPropertyChanged(nameof(Remaining));
                OnPropertyChanged(nameof(SpeedBytesPerSec));
                OnPropertyChanged(nameof(InstantSpeedBytesPerSec));
                OnPropertyChanged(nameof(IsCompleted));
                OnPropertyChanged(nameof(IsStalled));
            }
        }

        /// <summary>
        /// Lifetime average download speed in bytes per second.
        /// </summary>
        public double SpeedBytesPerSec
        {
            get
            {
                var elapsed = _speedWatch.Elapsed.TotalSeconds;
                return elapsed <= 0 ? 0 : Downloaded / elapsed;
            }
        }

        /// <summary>
        /// Instantaneous speed based on a rolling 3-second window in bytes per second.
        /// Provides more responsive speed display than lifetime average.
        /// </summary>
        public double InstantSpeedBytesPerSec
        {
            get
            {
                if (_speedWindow.Count == 0) return 0;

                var now = DateTime.UtcNow;
                var cutoff = now.AddSeconds(-SpeedWindowSeconds);
                var recentBytes = _speedWindow
                    .Where(s => s.Time >= cutoff)
                    .Sum(s => s.Bytes);

                var windowSpan = _speedWindow.TryPeek(out var oldest)
                    ? (now - oldest.Time).TotalSeconds
                    : SpeedWindowSeconds;

                return windowSpan > 0 ? recentBytes / Math.Min(windowSpan, SpeedWindowSeconds) : 0;
            }
        }

        /// <summary>
        /// Current adaptive buffer size used for this segment's network reads.
        /// </summary>
        public int CurrentBufferSize
        {
            get => _currentBufferSize;
            set => SetProperty(ref _currentBufferSize, value);
        }

        /// <summary>
        /// Remaining bytes to download for this segment.
        /// Returns -1 for unknown-size segments (End == -1).
        /// </summary>
        public long Remaining => End < 0 ? -1 : (End - Start + 1) - Downloaded;

        /// <summary>
        /// Whether this segment has completed downloading.
        /// For unknown-size segments, completion is detected when the network stream ends
        /// (the SegmentDownloader marks Downloaded appropriately).
        /// </summary>
        public bool IsCompleted => End >= 0 && Remaining <= 0;

        /// <summary>
        /// Whether this segment appears stalled (no progress for over 10 seconds).
        /// Unknown-size segments (End == -1) can still stall.
        /// </summary>
        public bool IsStalled =>
            _lastProgressUtc != DateTime.MinValue
            && (End < 0 || !IsCompleted)
            && (DateTime.UtcNow - _lastProgressUtc).TotalSeconds > 10;

        /// <summary>
        /// Total size of this segment in bytes. Returns -1 for unknown-size segments.
        /// </summary>
        public long SegmentSize => End < 0 ? -1 : End - Start + 1;

        /// <summary>
        /// Resets the speed tracking stopwatch and rolling window.
        /// </summary>
        public void ResetSpeedTracking()
        {
            _speedWatch.Restart();
            _speedWindow.Clear();
            _lastProgressUtc = DateTime.UtcNow;
        }
    }
}
