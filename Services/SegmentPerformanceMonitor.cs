using SwiftGrab.Models;
using System.Collections.Generic;
using System.Linq;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Monitors segment performance to identify slowest and fastest segments for rebalancing.
    /// </summary>
    public class SegmentPerformanceMonitor
    {
        /// <summary>
        /// Gets the slowest active segment based on download speed.
        /// </summary>
        /// <param name="segments">Collection of segments to evaluate.</param>
        /// <returns>The slowest segment, or null if none are active.</returns>
        public DownloadSegment? GetSlowest(IEnumerable<DownloadSegment> segments)
        {
            return segments
                .Where(s => !s.IsCompleted && s.Remaining > 0)
                .OrderBy(s => s.SpeedBytesPerSec)
                .FirstOrDefault();
        }

        /// <summary>
        /// Gets the fastest active segment based on download speed.
        /// </summary>
        /// <param name="segments">Collection of segments to evaluate.</param>
        /// <returns>The fastest segment, or null if none are active.</returns>
        public DownloadSegment? GetFastest(IEnumerable<DownloadSegment> segments)
        {
            return segments
                .Where(s => !s.IsCompleted)
                .OrderByDescending(s => s.SpeedBytesPerSec)
                .FirstOrDefault();
        }

        /// <summary>
        /// Gets segments that are eligible for splitting (have significant remaining work).
        /// </summary>
        /// <param name="segments">Collection of segments to evaluate.</param>
        /// <param name="minRemainingBytes">Minimum remaining bytes to be eligible.</param>
        /// <returns>Segments that can be split.</returns>
        public IEnumerable<DownloadSegment> GetSplittableSegments(
            IEnumerable<DownloadSegment> segments,
            long minRemainingBytes = 512 * 1024)
        {
            return segments
                .Where(s => !s.IsCompleted && s.Remaining >= minRemainingBytes)
                .OrderBy(s => s.SpeedBytesPerSec);
        }
    }
}
