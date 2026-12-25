using MonoTorrent;
using MonoTorrent.Client;
using SwiftGrab.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Core torrent engine that wraps MonoTorrent for BitTorrent protocol support.
    /// </summary>
    public class TorrentEngine : IAsyncDisposable
    {
        private readonly ClientEngine _engine;
        private readonly SwiftGrab.Models.TorrentSettings _settings;
        private readonly ConcurrentDictionary<string, TorrentManager> _managers = new();
        private readonly ConcurrentDictionary<string, TorrentDownloadItem> _items = new();
        private readonly System.Threading.Timer _statsTimer;
        private bool _isDisposed;

        /// <summary>
        /// Event raised when torrent stats are updated.
        /// </summary>
        public event EventHandler<TorrentDownloadItem>? StatsUpdated;

        /// <summary>
        /// Event raised when a torrent state changes.
        /// </summary>
        public event EventHandler<TorrentStateChangedEventArgs>? StateChanged;

        /// <summary>
        /// Event raised when a torrent completes.
        /// </summary>
        public event EventHandler<TorrentDownloadItem>? TorrentCompleted;

        /// <summary>
        /// Creates a new TorrentEngine with default settings.
        /// </summary>
        public TorrentEngine() : this(new SwiftGrab.Models.TorrentSettings())
        {
        }

        /// <summary>
        /// Creates a new TorrentEngine with specified settings.
        /// </summary>
        public TorrentEngine(SwiftGrab.Models.TorrentSettings settings)
            : this(settings, Path.Combine(App.AppDataDirectory, "TorrentCache")) { }

        internal TorrentEngine(SwiftGrab.Models.TorrentSettings settings, string cacheDir)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));

            var engineSettings = new EngineSettingsBuilder
            {
                AllowPortForwarding = settings.EnableUpnp || settings.EnableNatPmp,
                AllowLocalPeerDiscovery = settings.EnableLocalPeerDiscovery,
                MaximumConnections = settings.MaxConnections,
                MaximumDownloadRate = settings.MaxDownloadSpeed > 0 ? (int)settings.MaxDownloadSpeed : 0,
                MaximumUploadRate = settings.MaxUploadSpeed > 0 ? (int)settings.MaxUploadSpeed : 0,
            };

            // Use IPAddress.Any for proper IPv4 binding (deprecated long-based constructor causes binding failures)
            var listenEndpoint = new System.Net.IPEndPoint(System.Net.IPAddress.Any, settings.ListenPort);
            engineSettings.ListenEndPoints = new Dictionary<string, System.Net.IPEndPoint>
            {
                { "ipv4", listenEndpoint }
            };

            engineSettings.DhtEndPoint = settings.EnableDht ? listenEndpoint : null;
            Directory.CreateDirectory(cacheDir);

            engineSettings.CacheDirectory = cacheDir;
            _engine = new ClientEngine(engineSettings.ToSettings());

            // Start stats update timer (every 500ms)
            _statsTimer = new System.Threading.Timer(UpdateStats, null, 500, 500);
        }

        /// <summary>
        /// Gets all active torrent items.
        /// </summary>
        public IEnumerable<TorrentDownloadItem> Items => _items.Values;

        /// <summary>
        /// Gets a torrent item by info hash.
        /// </summary>
        public TorrentDownloadItem? GetItem(string infoHash)
        {
            return _items.TryGetValue(infoHash.ToUpperInvariant(), out var item) ? item : null;
        }

        /// <summary>
        /// Adds a torrent from a .torrent file.
        /// </summary>
        public async Task<TorrentDownloadItem> AddTorrentFileAsync(
            string torrentFilePath,
            string? savePath = null,
            CancellationToken cancellationToken = default)
        {
            var torrent = await Torrent.LoadAsync(torrentFilePath).ConfigureAwait(false);
            return await AddTorrentAsync(torrent, savePath, torrentFilePath, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Adds a torrent from a magnet link.
        /// </summary>
        public async Task<TorrentDownloadItem> AddMagnetLinkAsync(
            string magnetLink,
            string? savePath = null,
            CancellationToken cancellationToken = default)
        {
            var magnet = MagnetLink.Parse(magnetLink);
            savePath ??= _settings.DefaultSavePath;
            Directory.CreateDirectory(savePath);

            cancellationToken.ThrowIfCancellationRequested();
            var manager = await _engine.AddAsync(magnet, savePath).ConfigureAwait(false);
            
            var infoHash = magnet.InfoHashes.V1?.ToHex() ?? magnet.InfoHashes.V2?.ToHex() ?? "";
            
            var item = new TorrentDownloadItem
            {
                InfoHash = infoHash,
                Name = magnet.Name ?? "Downloading metadata...",
                SavePath = savePath,
                Status = TorrentDownloadStatus.Metadata
            };

            // Store original magnet for resume
            item.MagnetLink = magnetLink;

            _managers[infoHash] = manager;
            _items[infoHash] = item;

            // Subscribe to events
            SubscribeToManagerEvents(manager, item);

            if (_settings.AutoStartDownloads)
            {
                await manager.StartAsync().ConfigureAwait(false);
            }

            return item;
        }

        /// <summary>
        /// Adds a torrent from raw torrent data.
        /// </summary>
        public async Task<TorrentDownloadItem> AddTorrentAsync(
            byte[] torrentData,
            string? savePath = null,
            CancellationToken cancellationToken = default)
        {
            var torrent = await Torrent.LoadAsync(torrentData).ConfigureAwait(false);
            return await AddTorrentAsync(torrent, savePath, null, cancellationToken).ConfigureAwait(false);
        }

        private async Task<TorrentDownloadItem> AddTorrentAsync(
            Torrent torrent,
            string? savePath,
            string? torrentFilePath,
            CancellationToken cancellationToken)
        {
            savePath ??= _settings.DefaultSavePath;
            Directory.CreateDirectory(savePath);

            cancellationToken.ThrowIfCancellationRequested();
            var manager = await _engine.AddAsync(torrent, savePath).ConfigureAwait(false);
            var infoHash = torrent.InfoHashes.V1?.ToHex() ?? torrent.InfoHashes.V2?.ToHex() ?? "";

            // Create torrent info
            var torrentInfo = new TorrentInfo
            {
                InfoHash = infoHash,
                Name = torrent.Name,
                Comment = torrent.Comment,
                CreatedBy = torrent.CreatedBy,
                CreationDate = torrent.CreationDate,
                TotalSize = torrent.Size,
                PieceCount = torrent.PieceCount,
                PieceSize = torrent.PieceLength,
                IsPrivate = torrent.IsPrivate,
                TorrentFilePath = torrentFilePath
            };

            // Add files
            for (int i = 0; i < torrent.Files.Count; i++)
            {
                var file = torrent.Files[i];
                torrentInfo.Files.Add(new TorrentFileInfo
                {
                    Index = i,
                    Path = file.Path,
                    Size = file.Length,
                    StartPieceIndex = file.StartPieceIndex,
                    EndPieceIndex = file.EndPieceIndex
                });
            }

            // Add trackers
            foreach (var tier in torrent.AnnounceUrls)
            {
                torrentInfo.Trackers.AddRange(tier);
            }

            // Add additional trackers from settings
            foreach (var tracker in _settings.AdditionalTrackers.Where(_ => !torrent.IsPrivate))
            {
                if (!torrentInfo.Trackers.Contains(tracker))
                {
                    await manager.TrackerManager.AddTrackerAsync(new Uri(tracker)).ConfigureAwait(false);
                }
            }

            var item = TorrentDownloadItem.FromTorrentInfo(torrentInfo, savePath);
            // Store original torrent file path for resume
            item.TorrentFilePath = torrentFilePath;
            item.Status = TorrentDownloadStatus.Stopped;

            _managers[infoHash] = manager;
            _items[infoHash] = item;

            SubscribeToManagerEvents(manager, item);

            if (_settings.AutoStartDownloads)
            {
                await manager.StartAsync().ConfigureAwait(false);
            }

            return item;
        }

        /// <summary>
        /// Starts a torrent download.
        /// </summary>
        public async Task StartAsync(string infoHash)
        {
            if (_managers.TryGetValue(infoHash.ToUpperInvariant(), out var manager))
            {
                await manager.StartAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Pauses a torrent download.
        /// </summary>
        public async Task PauseAsync(string infoHash)
        {
            if (_managers.TryGetValue(infoHash.ToUpperInvariant(), out var manager))
            {
                await manager.PauseAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Stops a torrent download.
        /// </summary>
        public async Task StopAsync(string infoHash)
        {
            if (_managers.TryGetValue(infoHash.ToUpperInvariant(), out var manager))
            {
                await manager.StopAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Removes a torrent.
        /// </summary>
        public async Task RemoveAsync(string infoHash, bool deleteFiles = false)
        {
            infoHash = infoHash.ToUpperInvariant();
            
            if (_managers.TryRemove(infoHash, out var manager))
            {
                await manager.StopAsync().ConfigureAwait(false);
                await _engine.RemoveAsync(manager).ConfigureAwait(false);

                if (deleteFiles && _items.TryGetValue(infoHash, out var item))
                {
                    try
                    {
                        var path = Path.Combine(item.SavePath, item.Name);
                        if (Directory.Exists(path))
                            Directory.Delete(path, true);
                        else if (File.Exists(path))
                            File.Delete(path);
                    }
                    catch { }
                }

                _items.TryRemove(infoHash, out _);
            }
        }

        /// <summary>
        /// Sets file priority.
        /// </summary>
        public async Task SetFilePriorityAsync(string infoHash, int fileIndex, TorrentFilePriority priority)
        {
            if (_managers.TryGetValue(infoHash.ToUpperInvariant(), out var manager))
            {
                var file = manager.Files[fileIndex];
                var monoPriority = priority switch
                {
                    TorrentFilePriority.DoNotDownload => Priority.DoNotDownload,
                    TorrentFilePriority.Low => Priority.Low,
                    TorrentFilePriority.Normal => Priority.Normal,
                    TorrentFilePriority.High => Priority.High,
                    _ => Priority.Normal
                };
                await manager.SetFilePriorityAsync(file, monoPriority).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Enables sequential downloading (useful for video streaming).
        /// </summary>
        public void SetSequentialDownload(string infoHash, bool sequential)
        {
            if (_items.TryGetValue(infoHash.ToUpperInvariant(), out var item))
            {
                item.IsSequential = sequential;
                // MonoTorrent handles this through piece picker strategies
            }
        }

        /// <summary>
        /// Forces a tracker announce.
        /// </summary>
        public async Task AnnounceAsync(string infoHash)
        {
            if (_managers.TryGetValue(infoHash.ToUpperInvariant(), out var manager))
            {
                await manager.TrackerManager.AnnounceAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Gets detailed peer information.
        /// </summary>
        public IEnumerable<PeerInfo> GetPeers(string infoHash)
        {
            if (_managers.TryGetValue(infoHash.ToUpperInvariant(), out var manager))
            {
                // Detailed peer list not available in current MonoTorrent API.
                // Return an empty list; counts are exposed via manager.Peers.
                return Enumerable.Empty<PeerInfo>();
            }
            return Enumerable.Empty<PeerInfo>();
        }

        private void SubscribeToManagerEvents(TorrentManager manager, TorrentDownloadItem item)
        {
            manager.TorrentStateChanged += (sender, args) =>
            {
                item.Status = ConvertState(args.NewState);
                item.StatusMessage = args.NewState == TorrentState.Error
                    ? manager.Error?.Exception.Message ?? "Torrent engine error"
                    : args.NewState.ToString();
                
                StateChanged?.Invoke(this, new TorrentStateChangedEventArgs(item, args.OldState.ToString(), args.NewState.ToString()));

                if (args.NewState == TorrentState.Seeding && item.CompletedDate == null)
                {
                    if (manager.Torrent != null)
                    {
                        item.Name = manager.Torrent.Name;
                        item.TotalBytes = manager.Torrent.Size;
                    }
                    item.Progress = 100;
                    item.CompletedDate = DateTime.Now;
                    TorrentCompleted?.Invoke(this, item);
                }
            };

            manager.PieceHashed += (sender, args) =>
            {
                // Update file progress
                UpdateFileProgress(manager, item);
            };
        }

        private void UpdateStats(object? state)
        {
            if (_isDisposed) return;

            var aiTorrentStrategy = AITorrentStrategy.Instance;

            foreach (var kvp in _managers)
            {
                var manager = kvp.Value;
                if (_items.TryGetValue(kvp.Key, out var item))
                {
                    item.DownloadedBytes = manager.Monitor.DataBytesReceived;
                    item.UploadedBytes = manager.Monitor.DataBytesSent;
                    item.DownloadSpeed = manager.Monitor.DownloadRate;
                    item.UploadSpeed = manager.Monitor.UploadRate;
                    item.Progress = manager.Progress;
                    item.ConnectedPeers = manager.OpenConnections;
                    item.Seeds = manager.Peers.Seeds;
                    item.Peers = manager.Peers.Leechs;

                    // Update metadata name if received
                    if (item.TotalBytes == 0 && manager.Torrent != null)
                    {
                        item.Name = manager.Torrent.Name;
                        item.TotalBytes = manager.Torrent.Size;
                    }

                    // AI: Monitor torrent health and detect stalls
                    if (item.Status == TorrentDownloadStatus.Downloading && item.DownloadSpeed < 1024 && item.Progress > 0)
                    {
                        var recovery = aiTorrentStrategy.AnalyzeStall(item);
                        if (recovery.Severity == TorrentStallSeverity.Critical)
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[AITorrent] Stall detected: {item.Name} — {recovery.Reason}");

                            // Auto-recovery: force re-announce for critical stalls
                            if (recovery.Actions.Contains(TorrentRecoveryAction.ForceReannounce))
                            {
                                _ = Task.Run(async () =>
                                {
                                    try { await manager.TrackerManager.AnnounceAsync(CancellationToken.None).ConfigureAwait(false); }
                                    catch { /* best effort */ }
                                });
                            }
                        }
                    }

                    // AI: Smart seeding management for completed torrents
                    if (item.Status == TorrentDownloadStatus.Seeding)
                    {
                        var seedDecision = aiTorrentStrategy.ShouldContinueSeeding(item);
                        if (!seedDecision.ShouldSeed)
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[AITorrent] Stopping seed: {item.Name} — {seedDecision.Reason}");
                            _ = Task.Run(async () =>
                            {
                                try { await manager.StopAsync().ConfigureAwait(false); }
                                catch { }
                            });
                        }
                    }

                    StatsUpdated?.Invoke(this, item);
                }
            }
        }

        private void UpdateFileProgress(TorrentManager manager, TorrentDownloadItem item)
        {
            for (int i = 0; i < manager.Files.Count && i < item.Files.Count; i++)
            {
                var file = manager.Files[i];
                // MonoTorrent exposes BytesDownloaded as a method in some versions
                item.Files[i].DownloadedBytes = file.BytesDownloaded();
            }
        }

        private static TorrentDownloadStatus ConvertState(TorrentState state)
        {
            return state switch
            {
                TorrentState.Stopped => TorrentDownloadStatus.Stopped,
                TorrentState.Paused => TorrentDownloadStatus.Paused,
                TorrentState.Downloading => TorrentDownloadStatus.Downloading,
                TorrentState.Seeding => TorrentDownloadStatus.Seeding,
                TorrentState.Hashing => TorrentDownloadStatus.Checking,
                TorrentState.HashingPaused => TorrentDownloadStatus.Paused,
                TorrentState.Stopping => TorrentDownloadStatus.Stopped,
                TorrentState.Error => TorrentDownloadStatus.Error,
                TorrentState.Metadata => TorrentDownloadStatus.Metadata,
                _ => TorrentDownloadStatus.Stopped
            };
        }

        public async ValueTask DisposeAsync()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _statsTimer.Dispose();

            foreach (var manager in _managers.Values)
            {
                await manager.StopAsync().ConfigureAwait(false);
            }

            await _engine.StopAllAsync().ConfigureAwait(false);
            _engine.Dispose();
        }
    }

    /// <summary>
    /// Event arguments for torrent state changes.
    /// </summary>
    public class TorrentStateChangedEventArgs : EventArgs
    {
        public TorrentDownloadItem Item { get; }
        public string OldState { get; }
        public string NewState { get; }

        public TorrentStateChangedEventArgs(TorrentDownloadItem item, string oldState, string newState)
        {
            Item = item;
            OldState = oldState;
            NewState = newState;
        }
    }

    /// <summary>
    /// Peer connection information.
    /// </summary>
    public class PeerInfo
    {
        public string Address { get; set; } = string.Empty;
        public string Client { get; set; } = string.Empty;
        public double DownloadSpeed { get; set; }
        public double UploadSpeed { get; set; }
        public double Progress { get; set; }
        public bool IsSeeder { get; set; }
        public bool IsEncrypted { get; set; }
    }
}
