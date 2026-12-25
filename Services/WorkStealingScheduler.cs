using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Handles work stealing by splitting slow segments and redistributing work to faster threads.
    /// </summary>
    public class WorkStealingScheduler
    {
        private const long MinimumSplitSize = 512 * 1024; // 512 KB minimum
        private int _dynamicIndexCounter = 1000;

        /// <summary>
        /// Attempts to steal work from a slow segment by splitting its remaining range.
        /// </summary>
        /// <param name="slowSegment">The slow segment to steal work from.</param>
        /// <param name="stolenSegment">The new segment created from the stolen work.</param>
        /// <returns>True if work was successfully stolen; otherwise, false.</returns>
        public bool TrySteal(DownloadSegment slowSegment, out DownloadSegment? stolenSegment)
        {
            stolenSegment = null;

            if (slowSegment == null || slowSegment.Remaining < MinimumSplitSize * 2)
            {
                return false;
            }

            var splitSize = slowSegment.Remaining / 2;
            var newStart = slowSegment.End - splitSize + 1;

            stolenSegment = new DownloadSegment
            {
                Index = Interlocked.Increment(ref _dynamicIndexCounter),
                Start = newStart,
                End = slowSegment.End,
                Downloaded = 0
            };

            // Shrink the slow segment's range
            slowSegment.End = newStart - 1;

            return true;
        }

        /// <summary>
        /// Calculates the optimal split point for a segment based on remaining work.
        /// </summary>
        /// <param name="segment">The segment to analyze.</param>
        /// <param name="splitRatio">Ratio of work to keep (0.0-1.0).</param>
        /// <returns>The byte position to split at.</returns>
        public long CalculateSplitPoint(DownloadSegment segment, double splitRatio = 0.5)
        {
            var currentPosition = segment.Start + segment.Downloaded;
            var remainingRange = segment.End - currentPosition;
            return currentPosition + (long)(remainingRange * splitRatio);
        }
    }
}
