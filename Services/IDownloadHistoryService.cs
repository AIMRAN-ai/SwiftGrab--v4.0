using SwiftGrab.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Service interface for managing download history and persistence.
    /// </summary>
    public interface IDownloadHistoryService
    {
        /// <summary>
        /// Records a completed download to the history.
        /// </summary>
        /// <param name="title">Download title/name.</param>
        /// <param name="outputPath">Path where the file was saved.</param>
        /// <param name="bytesDownloaded">Total bytes downloaded.</param>
        Task RecordCompletedDownloadAsync(string title, string outputPath, long bytesDownloaded);

        /// <summary>
        /// Saves the current download list to disk.
        /// </summary>
        void Save(IEnumerable<DownloadItem> downloads);

        /// <summary>
        /// Loads download history from disk.
        /// </summary>
        IEnumerable<DownloadHistoryEntry> Load();
    }

    /// <summary>
    /// Represents a download history entry.
    /// </summary>
    public class DownloadHistoryEntry
    {
        public Guid Id { get; set; }
        public string? Url { get; set; }
        public string? Title { get; set; }
        public string? OutputPath { get; set; }
        public DateTime CompletedAt { get; set; }
        public long BytesDownloaded { get; set; }
        public string? Status { get; set; }
    }
}
