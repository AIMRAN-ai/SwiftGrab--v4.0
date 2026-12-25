using SwiftGrab.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SwiftGrab.Helpers;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Coordinates segmented downloads with dynamic rebalancing for optimal bandwidth utilization.
    /// Uses large buffers and optimized I/O for maximum throughput.
    /// </summary>
    public class SegmentedDownloadService
    {
        private readonly HttpClient _httpClient = HttpHelper.SharedClient;
        private readonly SegmentDownloader _segmentDownloader = new();
        private readonly DynamicRebalancer _rebalancer = new();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _downloadTokens = new();
        private readonly ConcurrentDictionary<string, List<CancellationTokenSource>> _segmentTokens = new();

        /// <summary>
        /// Buffer size for I/O operations (256 KB for high throughput).
        /// </summary>
        private const int BufferSize = 256 * 1024;

        /// <summary>
        /// Interval between rebalancing checks in milliseconds.
        /// </summary>
        public int RebalanceIntervalMs { get; set; } = 2000;

        /// <summary>
        /// Default number of segments to split a download into.
        /// </summary>
        public int DefaultSegmentCount { get; set; } = 8;

        /// <summary>
        /// Starts a segmented download with dynamic rebalancing.
        /// </summary>
        /// <param name="item">The download item.</param>
        /// <param name="settings">Download settings.</param>
        /// <returns>Task representing the download operation.</returns>
        public async Task StartAsync(DownloadItem item, DownloadSettings settings)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(settings);

            if (string.IsNullOrWhiteSpace(item.Url))
                throw new ArgumentException("Url is required", nameof(item));
            if (string.IsNullOrWhiteSpace(settings.SaveDirectory))
                throw new ArgumentException("SaveDirectory is required", nameof(settings));

            Directory.CreateDirectory(settings.SaveDirectory);

            var masterCts = new CancellationTokenSource();
            _downloadTokens[item.Id] = masterCts;
            _segmentTokens[item.Id] = new List<CancellationTokenSource>();

            item.Status = DownloadStatus.Downloading;

            try
            {
                // Get file size and check range support
                var fileInfo = await GetFileInfoAsync(item.Url, masterCts.Token).ConfigureAwait(false);
                item.TotalBytes = fileInfo.ContentLength;

                var filePath = Path.Combine(settings.SaveDirectory, item.FileName);

                if (!fileInfo.SupportsRanges || fileInfo.ContentLength <= 0)
                {
                    // Fall back to single-threaded download
                    await DownloadSingleThreadedAsync(item, filePath, masterCts.Token).ConfigureAwait(false);
                    return;
                }

                // Pre-allocate file
                await PreallocateFileAsync(filePath, fileInfo.ContentLength).ConfigureAwait(false);

                // Create initial segments
                var segments = CreateSegments(fileInfo.ContentLength, DefaultSegmentCount);
                item.Segments = segments;

                // Start segment downloads
                var downloadTasks = new List<Task>();
                foreach (var segment in segments)
                {
                    var segmentCts = CancellationTokenSource.CreateLinkedTokenSource(masterCts.Token);
                    _segmentTokens[item.Id].Add(segmentCts);

                    downloadTasks.Add(DownloadSegmentWithProgressAsync(
                        item.Url, filePath, segment, item, segmentCts.Token));
                }

                // Start rebalancing monitor
                var rebalanceTask = MonitorAndRebalanceAsync(
                    item, filePath, segments, masterCts.Token);

                // Wait for all downloads to complete
                await Task.WhenAll(downloadTasks).ConfigureAwait(false);
                masterCts.Cancel(); // Stop rebalancer

                try
                {
                    await rebalanceTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected when downloads complete
                }

                item.Status = DownloadStatus.Completed;
            }
            catch (OperationCanceledException)
            {
                item.Status = DownloadStatus.Canceled;
            }
            catch (Exception)
            {
                item.Status = DownloadStatus.Failed;
                throw;
            }
            finally
            {
                _downloadTokens.TryRemove(item.Id, out _);
                _segmentTokens.TryRemove(item.Id, out _);
            }
        }

        /// <summary>
        /// Cancels an active download.
        /// </summary>
        /// <param name="id">The download item ID.</param>
        public void Cancel(string id)
        {
            if (_downloadTokens.TryGetValue(id, out var cts))
            {
                cts.Cancel();
            }
        }

        private async Task<FileDownloadInfo> GetFileInfoAsync(string url, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await _httpClient.SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            return new FileDownloadInfo
            {
                ContentLength = response.Content.Headers.ContentLength ?? 0,
                SupportsRanges = response.Headers.AcceptRanges.Contains("bytes")
            };
        }

        private static List<DownloadSegment> CreateSegments(long totalBytes, int segmentCount)
        {
            var segments = new List<DownloadSegment>();
            var segmentSize = totalBytes / segmentCount;

            for (int i = 0; i < segmentCount; i++)
            {
                var start = i * segmentSize;
                var end = (i == segmentCount - 1) ? totalBytes - 1 : start + segmentSize - 1;

                segments.Add(new DownloadSegment
                {
                    Index = i,
                    Start = start,
                    End = end,
                    Downloaded = 0
                });
            }

            return segments;
        }

        private static async Task PreallocateFileAsync(string filePath, long size)
        {
            await using var fs = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            fs.SetLength(size);
        }

        private async Task DownloadSegmentWithProgressAsync(
            string url,
            string filePath,
            DownloadSegment segment,
            DownloadItem item,
            CancellationToken token)
        {
            try
            {
                await _segmentDownloader.DownloadAsync(url, filePath, segment, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Segment was cancelled (possibly for rebalancing or user cancel)
            }
        }

        private async Task MonitorAndRebalanceAsync(
            DownloadItem item,
            string filePath,
            List<DownloadSegment> segments,
            CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(RebalanceIntervalMs, token).ConfigureAwait(false);

                // Update total downloaded bytes
                item.DownloadedBytes = segments.Sum(s => s.Downloaded);

                // Check if all segments are complete
                if (segments.All(s => s.IsCompleted))
                {
                    break;
                }

                // Try to rebalance
                var newSegment = _rebalancer.Rebalance(segments);
                if (newSegment != null)
                {
                    var segmentCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    if (_segmentTokens.TryGetValue(item.Id, out var tokenList))
                    {
                        tokenList.Add(segmentCts);
                    }

                    // Start new segment download (fire and forget with proper cancellation)
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await DownloadSegmentWithProgressAsync(
                                item.Url, filePath, newSegment, item, segmentCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            // Expected
                        }
                    }, token);
                }
            }
        }

        private async Task DownloadSingleThreadedAsync(
            DownloadItem item,
            string filePath,
            CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, item.Url);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var netStream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var fileStream = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);

            var buffer = new byte[BufferSize];
            int read;
            while ((read = await netStream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                item.DownloadedBytes += read;
            }

            item.Status = DownloadStatus.Completed;
        }

        private readonly record struct FileDownloadInfo(long ContentLength, bool SupportsRanges);
    }
}
