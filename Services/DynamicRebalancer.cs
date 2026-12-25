using SwiftGrab.Models;
using System.Collections.Generic;
using System.Linq;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Coordinates segment performance monitoring and work stealing for optimal bandwidth utilization.
    /// </summary>
    public class DynamicRebalancer
    {
        private readonly SegmentPerformanceMonitor _monitor = new();
        private readonly WorkStealingScheduler _scheduler = new();

        /// <summary>
        /// Minimum speed difference ratio to trigger rebalancing (e.g., 0.3 = 30% faster).
        /// </summary>
        public double SpeedDifferenceThreshold { get; set; } = 0.3;

        /// <summary>
        /// Minimum remaining bytes for a segment to be eligible for splitting.
        /// </summary>
        public long MinSplitSize { get; set; } = 512 * 1024;

        /// <summary>
        /// Analyzes segments and rebalances work from slow to fast segments.
        /// </summary>
        /// <param name="segments">The list of active segments.</param>
        /// <returns>A new segment if work was stolen, otherwise null.</returns>
        public DownloadSegment? Rebalance(IList<DownloadSegment> segments)
        {
            if (segments == null || segments.Count < 2)
            {
                return null;
            }

            var activeSegments = segments.Where(s => !s.IsCompleted).ToList();
            if (activeSegments.Count < 1)
            {
                return null;
            }

            var slowest = _monitor.GetSlowest(activeSegments);
            var fastest = _monitor.GetFastest(activeSegments);

            if (slowest == null || fastest == null || slowest == fastest)
            {
                return null;
            }

            // Only rebalance if fastest is significantly faster than slowest
            if (fastest.SpeedBytesPerSec <= 0 || slowest.SpeedBytesPerSec <= 0)
            {
                return null;
            }

            var speedRatio = (fastest.SpeedBytesPerSec - slowest.SpeedBytesPerSec) / fastest.SpeedBytesPerSec;
            if (speedRatio < SpeedDifferenceThreshold)
            {
                return null;
            }

            // Check if slowest has enough work to steal
            if (slowest.Remaining < MinSplitSize * 2)
            {
                return null;
            }

            if (_scheduler.TrySteal(slowest, out var stolenSegment))
            {
                segments.Add(stolenSegment!);
                return stolenSegment;
            }

            return null;
        }

        /// <summary>
        /// Gets performance statistics for all segments.
        /// </summary>
        /// <param name="segments">The segments to analyze.</param>
        /// <returns>Performance summary.</returns>
        public SegmentPerformanceStats GetStats(IEnumerable<DownloadSegment> segments)
        {
            var active = segments.Where(s => !s.IsCompleted).ToList();
            return new SegmentPerformanceStats
            {
                ActiveSegments = active.Count,
                CompletedSegments = segments.Count() - active.Count,
                TotalSpeedBytesPerSec = active.Sum(s => s.SpeedBytesPerSec),
                SlowestSpeedBytesPerSec = active.Any() ? active.Min(s => s.SpeedBytesPerSec) : 0,
                FastestSpeedBytesPerSec = active.Any() ? active.Max(s => s.SpeedBytesPerSec) : 0
            };
        }
    }

    /// <summary>
    /// Statistics about segment performance.
    /// </summary>
    public class SegmentPerformanceStats
    {
        public int ActiveSegments { get; init; }
        public int CompletedSegments { get; init; }
        public double TotalSpeedBytesPerSec { get; init; }
        public double SlowestSpeedBytesPerSec { get; init; }
        public double FastestSpeedBytesPerSec { get; init; }
    }
}
