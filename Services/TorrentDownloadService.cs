using SwiftGrab.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// High-level service for managing torrent downloads with user-friendly operations.
    /// </summary>
    public class TorrentDownloadService : IAsyncDisposable
    {
        private readonly TorrentEngine _engine;
        private readonly SwiftGrab.Models.TorrentSettings _settings;
    private readonly ResumeStore _resumeStore = new();

        /// <summary>
        /// Event raised when a new torrent is added.
        /// </summary>
        public event EventHandler<TorrentDownloadItem>? TorrentAdded;

        /// <summary>
        /// Event raised when a torrent is removed.
        /// </summary>
        public event EventHandler<string>? TorrentRemoved;

        /// <summary>
        /// Event raised when torrent stats update.
        /// </summary>
        public event EventHandler<TorrentDownloadItem>? StatsUpdated;

        /// <summary>
        /// Event raised when a torrent completes.
        /// </summary>
        public event EventHandler<TorrentDownloadItem>? TorrentCompleted;

        /// <summary>
        /// Event raised for status messages.
        /// </summary>
        public event EventHandler<string>? StatusMessage;

        public TorrentDownloadService() : this(new SwiftGrab.Models.TorrentSettings())
        {
        }

        public TorrentDownloadService(SwiftGrab.Models.TorrentSettings settings)
        {
            _settings = settings;
            _engine = new TorrentEngine(settings);

            _engine.StatsUpdated += (s, e) => StatsUpdated?.Invoke(this, e);
            _engine.TorrentCompleted += (s, e) => TorrentCompleted?.Invoke(this, e);
        }

        /// <summary>
        /// Gets all active torrents.
        /// </summary>
        public IEnumerable<TorrentDownloadItem> GetAllTorrents() => _engine.Items;

        /// <summary>
        /// Adds a torrent from a file path or magnet link.
        /// </summary>
        public async Task<TorrentDownloadItem> AddAsync(
            string source,
            string? savePath = null,
            CancellationToken cancellationToken = default)
        {
            source = source.Trim();
            savePath ??= _settings.DefaultSavePath;

            TorrentDownloadItem item;

            if (MagnetLinkParser.IsMagnetLink(source))
            {
                StatusMessage?.Invoke(this, "Adding magnet link...");
                item = await _engine.AddMagnetLinkAsync(source, savePath, cancellationToken).ConfigureAwait(false);
            }
            else if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage?.Invoke(this, "Downloading torrent file...");
                var torrentData = await DownloadTorrentFileAsync(source, cancellationToken).ConfigureAwait(false);
                item = await _engine.AddTorrentAsync(torrentData, savePath, cancellationToken).ConfigureAwait(false);
            }
            else if (System.IO.File.Exists(source))
            {
                StatusMessage?.Invoke(this, "Loading torrent file...");
                item = await _engine.AddTorrentFileAsync(source, savePath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                throw new ArgumentException($"Invalid torrent source: {source}");
            }

            StatusMessage?.Invoke(this, $"Added: {item.Name}");
            TorrentAdded?.Invoke(this, item);
            await _resumeStore.SaveTorrentsAsync(_engine.Items).ConfigureAwait(false);

            return item;
        }

        /// <summary>
        /// Adds a torrent from raw bytes.
        /// </summary>
        public async Task<TorrentDownloadItem> AddFromDataAsync(
            byte[] torrentData,
            string? savePath = null,
            CancellationToken cancellationToken = default)
        {
            savePath ??= _settings.DefaultSavePath;
            var item = await _engine.AddTorrentAsync(torrentData, savePath, cancellationToken).ConfigureAwait(false);
            
            TorrentAdded?.Invoke(this, item);
            await _resumeStore.SaveTorrentsAsync(_engine.Items).ConfigureAwait(false);
            return item;
        }

        /// <summary>
        /// Starts a torrent.
        /// </summary>
        public async Task StartAsync(string infoHash)
        {
            await _engine.StartAsync(infoHash).ConfigureAwait(false);
            StatusMessage?.Invoke(this, "Started download");
        }

        /// <summary>
        /// Pauses a torrent.
        /// </summary>
        public async Task PauseAsync(string infoHash)
        {
            await _engine.PauseAsync(infoHash).ConfigureAwait(false);
            StatusMessage?.Invoke(this, "Paused download");
        }

        /// <summary>
        /// Stops a torrent.
        /// </summary>
        public async Task StopAsync(string infoHash)
        {
            await _engine.StopAsync(infoHash).ConfigureAwait(false);
            StatusMessage?.Invoke(this, "Stopped download");
        }

        /// <summary>
        /// Removes a torrent.
        /// </summary>
        public async Task RemoveAsync(string infoHash, bool deleteFiles = false)
        {
            await _engine.RemoveAsync(infoHash, deleteFiles).ConfigureAwait(false);
            TorrentRemoved?.Invoke(this, infoHash);
            StatusMessage?.Invoke(this, deleteFiles ? "Removed torrent and files" : "Removed torrent");
            await _resumeStore.SaveTorrentsAsync(_engine.Items).ConfigureAwait(false);
        }

        /// <summary>
        /// Restores previous session torrents from the resume store.
        /// </summary>
        public async Task<IReadOnlyList<TorrentDownloadItem>> RestoreAsync()
        {
            var items = await _resumeStore.LoadTorrentsAsync().ConfigureAwait(false);
            foreach (var item in items)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(item.TorrentFilePath) && System.IO.File.Exists(item.TorrentFilePath))
                    {
                        await _engine.AddTorrentFileAsync(item.TorrentFilePath, item.SavePath).ConfigureAwait(false);
                    }
                    else if (!string.IsNullOrWhiteSpace(item.MagnetLink))
                    {
                        await _engine.AddMagnetLinkAsync(item.MagnetLink, item.SavePath).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Ignore individual restore failures
                }
            }
            return items;
        }

        /// <summary>
        /// Starts all torrents.
        /// </summary>
        public async Task StartAllAsync()
        {
            foreach (var item in _engine.Items.Where(i => i.CanStart))
            {
                await _engine.StartAsync(item.InfoHash).ConfigureAwait(false);
            }
            StatusMessage?.Invoke(this, "Started all torrents");
        }

        /// <summary>
        /// Pauses all torrents.
        /// </summary>
        public async Task PauseAllAsync()
        {
            foreach (var item in _engine.Items.Where(i => i.CanPause))
            {
                await _engine.PauseAsync(item.InfoHash).ConfigureAwait(false);
            }
            StatusMessage?.Invoke(this, "Paused all torrents");
        }

        /// <summary>
        /// Sets file selection for download.
        /// </summary>
        public async Task SetFileSelectionAsync(string infoHash, int fileIndex, bool selected)
        {
            var priority = selected ? TorrentFilePriority.Normal : TorrentFilePriority.DoNotDownload;
            await _engine.SetFilePriorityAsync(infoHash, fileIndex, priority).ConfigureAwait(false);

            var item = _engine.GetItem(infoHash);
            if (item != null && fileIndex < item.Files.Count)
            {
                item.Files[fileIndex].IsSelected = selected;
            }
        }

        /// <summary>
        /// Sets file priority.
        /// </summary>
        public async Task SetFilePriorityAsync(string infoHash, int fileIndex, TorrentFilePriority priority)
        {
            await _engine.SetFilePriorityAsync(infoHash, fileIndex, priority).ConfigureAwait(false);

            var item = _engine.GetItem(infoHash);
            if (item != null && fileIndex < item.Files.Count)
            {
                item.Files[fileIndex].Priority = priority;
            }
        }

        /// <summary>
        /// Enables sequential download for streaming.
        /// </summary>
        public void SetSequentialDownload(string infoHash, bool sequential)
        {
            _engine.SetSequentialDownload(infoHash, sequential);
        }

        /// <summary>
        /// Forces tracker announce.
        /// </summary>
        public async Task ForceAnnounceAsync(string infoHash)
        {
            await _engine.AnnounceAsync(infoHash).ConfigureAwait(false);
            StatusMessage?.Invoke(this, "Announced to trackers");
        }

        /// <summary>
        /// Gets peer list for a torrent.
        /// </summary>
        public IEnumerable<PeerInfo> GetPeers(string infoHash)
        {
            return _engine.GetPeers(infoHash);
        }

        /// <summary>
        /// Parses torrent info from a source without adding it.
        /// </summary>
        public async Task<TorrentInfo> GetTorrentInfoAsync(string source, CancellationToken cancellationToken = default)
        {
            if (MagnetLinkParser.IsMagnetLink(source))
            {
                return MagnetLinkParser.Parse(source);
            }

            byte[] data;
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                data = await DownloadTorrentFileAsync(source, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                data = await System.IO.File.ReadAllBytesAsync(source, cancellationToken).ConfigureAwait(false);
            }

            return await ParseTorrentDataAsync(data).ConfigureAwait(false);
        }

        private async Task<byte[]> DownloadTorrentFileAsync(string url, CancellationToken cancellationToken)
        {
            using var response = await Helpers.HttpHelper.SharedClient.GetAsync(url,
                System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            MediaGuard.CheckType(response.Content.Headers.ContentType?.MediaType);
            const int limit = 32 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > limit)
                throw new System.IO.InvalidDataException("Torrent metadata exceeds 32 MB.");
            await response.Content.LoadIntoBufferAsync(limit, cancellationToken).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<TorrentInfo> ParseTorrentDataAsync(byte[] data)
        {
            var torrent = await MonoTorrent.Torrent.LoadAsync(data).ConfigureAwait(false);
            
            var info = new TorrentInfo
            {
                InfoHash = torrent.InfoHashes.V1?.ToHex() ?? torrent.InfoHashes.V2?.ToHex() ?? "",
                Name = torrent.Name,
                Comment = torrent.Comment,
                CreatedBy = torrent.CreatedBy,
                CreationDate = torrent.CreationDate,
                TotalSize = torrent.Size,
                PieceCount = torrent.PieceCount,
                PieceSize = torrent.PieceLength,
                IsPrivate = torrent.IsPrivate
            };

            for (int i = 0; i < torrent.Files.Count; i++)
            {
                var file = torrent.Files[i];
                info.Files.Add(new TorrentFileInfo
                {
                    Index = i,
                    Path = file.Path,
                    Size = file.Length
                });
            }

            foreach (var tier in torrent.AnnounceUrls)
            {
                info.Trackers.AddRange(tier);
            }

            return info;
        }

        public async ValueTask DisposeAsync()
        {
            await _engine.DisposeAsync().ConfigureAwait(false);
        }
    }
}
