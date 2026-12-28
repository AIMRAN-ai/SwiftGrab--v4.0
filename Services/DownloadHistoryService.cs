using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Persists download state to disk so active/pending downloads survive application restarts.
    /// Saves download history including completed, failed, and in-progress items.
    /// </summary>
    public class DownloadHistoryService : IDownloadHistoryService
    {
        private static readonly Lazy<DownloadHistoryService> _instance = new(() => new DownloadHistoryService());
        public static DownloadHistoryService Instance => _instance.Value;

        private readonly string _historyPath;
        private readonly JsonSerializerOptions _jsonOptions;

        private DownloadHistoryService() : this(App.AppDataDirectory) { }

        internal DownloadHistoryService(string appDataPath)
        {
            Directory.CreateDirectory(appDataPath);
            _historyPath = Path.Combine(appDataPath, "download_history.json");

            _jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Converters = { new JsonStringEnumConverter() }
            };
        }

        /// <summary>
        /// Saves the current download list to disk.
        /// </summary>
        public void Save(IEnumerable<DownloadItem> downloads)
        {
            try
            {
                var entries = new List<PersistedDownloadHistoryEntry>();

                foreach (var item in downloads)
                {
                    entries.Add(new PersistedDownloadHistoryEntry
                    {
                        Id = item.Id,
                        Url = item.Url,
                        FileName = item.FileName,
                        FilePath = item.FilePath,
                        Category = item.Category,
                        Kind = item.Kind,
                        FormatSelector = item.FormatSelector,
                        AudioOnly = item.AudioOnly,
                        NeedsVideoMetadata = item.NeedsVideoMetadata,
                        TorrentDirectory = item.TorrentDirectory,
                        Validator = item.Validator,
                        Referrer = item.Referrer,
                        UserAgent = item.UserAgent,
                        MediaUrl = item.MediaUrl,
                        FormatSort = item.FormatSort,
                        AudioFormat = item.AudioFormat,
                        ExpectAudio = item.ExpectAudio,
                        AutoName = item.AutoName,
                        ActiveEngine = item.ActiveEngine,
                        Note = item.Note,
                        Offsets = item.Segments?.Select(s => new SegmentSnapshot
                        {
                            Index = s.Index, Start = s.Start, End = s.End, Downloaded = s.Downloaded
                        }).ToList(),
                        Description = item.Description,
                        DateAdded = item.DateAdded,
                        TotalBytes = item.TotalBytes,
                        DownloadedBytes = item.DownloadedBytes,
                        Status = item.Status,
                        SegmentCount = item.SegmentCount,
                        SupportsResume = item.SupportsResume,
                        ErrorMessage = item.ErrorMessage
                    });
                }

                var json = JsonSerializer.Serialize(entries, _jsonOptions);
                
                // Write atomically using temp file
                var tempPath = _historyPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _historyPath, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save download history: {ex.Message}");
            }
        }

        /// <summary>
        /// Loads download history from disk.
        /// </summary>
        public IEnumerable<DownloadHistoryEntry> Load()
        {
            var entries = new List<DownloadHistoryEntry>();

            try
            {
                if (!File.Exists(_historyPath))
                    return entries;

                var json = File.ReadAllText(_historyPath);
                var loadedEntries = JsonSerializer.Deserialize<List<PersistedDownloadHistoryEntry>>(json, _jsonOptions);

                if (loadedEntries != null)
                {
                    foreach (var loaded in loadedEntries)
                    {
                        entries.Add(new DownloadHistoryEntry
                        {
                            Id = Guid.TryParse(loaded.Id, out var parsedId) ? parsedId : Guid.NewGuid(),
                            Url = loaded.Url,
                            Title = !string.IsNullOrWhiteSpace(loaded.Title) ? loaded.Title : loaded.FileName,
                            OutputPath = !string.IsNullOrWhiteSpace(loaded.OutputPath) ? loaded.OutputPath : loaded.FilePath,
                            CompletedAt = loaded.CompletedAt != default ? loaded.CompletedAt : loaded.DateAdded,
                            BytesDownloaded = loaded.BytesDownloaded > 0 ? loaded.BytesDownloaded : loaded.DownloadedBytes,
                            Status = !string.IsNullOrWhiteSpace(loaded.Status_StreamCapture)
                                ? loaded.Status_StreamCapture
                                : loaded.Status.ToString()
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load download history: {ex.Message}");
            }

            return entries;
        }

        /// <summary>
        /// Loads download history as DownloadItems for internal application use.
        /// </summary>
        public List<DownloadItem> LoadAsDownloadItems()
        {
            var items = new List<DownloadItem>();

            try
            {
                if (!File.Exists(_historyPath)) return items;
                var entries = JsonSerializer.Deserialize<List<PersistedDownloadHistoryEntry>>(
                    File.ReadAllText(_historyPath), _jsonOptions);
                if (entries == null) return items;

                foreach (var entry in entries)
                {
                    bool capture = !string.IsNullOrWhiteSpace(entry.OutputPath);
                    var source = entry.Url ?? string.Empty;
                    var kind = entry.Kind ?? (DownloadManager.IsTorrentSource(source)
                        ? DownloadKind.Torrent : entry.Category == "Video" ? DownloadKind.Video : DownloadKind.Http);
                    var status = capture ? DownloadStatus.Completed : entry.Status;
                    if (status == DownloadStatus.Downloading) status = DownloadStatus.Paused;
                    var item = new DownloadItem
                    {
                        Id = string.IsNullOrEmpty(entry.Id) ? Guid.NewGuid().ToString() : entry.Id,
                        Url = source,
                        FileName = entry.Title ?? entry.FileName ?? "Unknown",
                        FilePath = entry.OutputPath ?? entry.FilePath ?? string.Empty,
                        Category = entry.Category,
                        Description = entry.Description ?? string.Empty,
                        DateAdded = capture ? entry.CompletedAt : entry.DateAdded,
                        TotalBytes = capture ? entry.BytesDownloaded : entry.TotalBytes,
                        DownloadedBytes = capture ? entry.BytesDownloaded : entry.DownloadedBytes,
                        SegmentCount = Math.Max(1, entry.SegmentCount),
                        SupportsResume = entry.SupportsResume,
                        ErrorMessage = entry.ErrorMessage ?? string.Empty,
                        Status = status,
                        StatusDetail = status.ToString(),
                        Kind = kind,
                        FormatSelector = entry.FormatSelector,
                        AudioOnly = entry.AudioOnly,
                        NeedsVideoMetadata = entry.NeedsVideoMetadata,
                        TorrentDirectory = entry.TorrentDirectory,
                        Validator = entry.Validator,
                        Referrer = entry.Referrer,
                        UserAgent = entry.UserAgent,
                        MediaUrl = entry.MediaUrl,
                        FormatSort = entry.FormatSort,
                        AudioFormat = entry.AudioFormat ?? "mp3",
                        ExpectAudio = entry.ExpectAudio ?? true,
                        AutoName = entry.AutoName,
                        ActiveEngine = entry.ActiveEngine,
                        Note = entry.Note,
                        Segments = entry.Offsets?.Select(s => new DownloadSegment
                        {
                            Index = s.Index, Start = s.Start, End = s.End, Downloaded = s.Downloaded
                        }).ToList()
                    };

                    items.Add(item);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load download items: {ex.Message}");
            }

            return items;
        }

        /// <summary>
        /// Clears the download history file.
        /// </summary>
        public void Clear()
        {
            try
            {
                if (File.Exists(_historyPath))
                    File.Delete(_historyPath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to clear download history: {ex.Message}");
            }
        }

        /// <summary>
        /// Records a completed stream download to the history.
        /// </summary>
        public async Task RecordCompletedDownloadAsync(string title, string outputPath, long bytesDownloaded)
        {
            await Task.Run(() =>
            {
                try
                {
                    var entries = new List<PersistedDownloadHistoryEntry>();

                    // Load existing history
                    if (File.Exists(_historyPath))
                    {
                        var json = File.ReadAllText(_historyPath);
                        var existing = JsonSerializer.Deserialize<List<PersistedDownloadHistoryEntry>>(json, _jsonOptions);
                        if (existing != null)
                            entries.AddRange(existing);
                    }

                    // Add new entry
                    entries.Add(new PersistedDownloadHistoryEntry
                    {
                        Id = Guid.NewGuid().ToString(),
                        Title = title,
                        OutputPath = outputPath,
                        BytesDownloaded = bytesDownloaded,
                        CompletedAt = DateTime.Now,
                        Status = DownloadStatus.Completed
                    });

                    // Save updated history
                    var json_data = JsonSerializer.Serialize(entries, _jsonOptions);
                    var tempPath = _historyPath + ".tmp";
                    File.WriteAllText(tempPath, json_data);
                    File.Move(tempPath, _historyPath, overwrite: true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to record download completion: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Serializable entry for download history persistence.
        /// </summary>
        public class PersistedDownloadHistoryEntry
        {
            public string Id { get; set; } = string.Empty;
            public string? Url { get; set; }
            public string? FileName { get; set; }
            public string? FilePath { get; set; }
            public string Category { get; set; } = "General";
            public DownloadKind? Kind { get; set; }
            public string? FormatSelector { get; set; }
            public bool AudioOnly { get; set; }
            public bool NeedsVideoMetadata { get; set; }
            public string? TorrentDirectory { get; set; }
            public string? Validator { get; set; }
            public string? Referrer { get; set; }
            public string? UserAgent { get; set; }
            public string? MediaUrl { get; set; }
            public string? FormatSort { get; set; }
            public string? AudioFormat { get; set; }
            public bool? ExpectAudio { get; set; }
            public bool AutoName { get; set; }
            public string? ActiveEngine { get; set; }
            public string? Note { get; set; }
            public List<SegmentSnapshot>? Offsets { get; set; }
            public string? Description { get; set; }
            public DateTime DateAdded { get; set; }
            public long TotalBytes { get; set; }
            public long DownloadedBytes { get; set; }
            public DownloadStatus Status { get; set; }
            public int SegmentCount { get; set; }
            public bool SupportsResume { get; set; }
            public string? ErrorMessage { get; set; }

            // Stream capture specific fields
            public string? Title { get; set; }
            public string? OutputPath { get; set; }
            public long BytesDownloaded { get; set; }
            public DateTime CompletedAt { get; set; }
            public string? Status_StreamCapture { get; set; }
        }
    }
}
