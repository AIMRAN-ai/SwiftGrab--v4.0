namespace SwiftGrab.Models
{
    /// <summary>
    /// Settings for the torrent engine.
    /// </summary>
    public class TorrentSettings
    {
        /// <summary>
        /// Default download directory.
        /// </summary>
        public string DefaultSavePath { get; set; } = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SwiftGrab");

        /// <summary>
        /// Maximum download speed in bytes per second (0 = unlimited).
        /// </summary>
        public long MaxDownloadSpeed { get; set; } = 0;

        /// <summary>
        /// Maximum upload speed in bytes per second (0 = unlimited).
        /// </summary>
        public long MaxUploadSpeed { get; set; } = 0;

        /// <summary>
        /// Maximum number of active downloads.
        /// </summary>
        public int MaxActiveDownloads { get; set; } = 5;

        /// <summary>
        /// Maximum number of active seeds.
        /// </summary>
        public int MaxActiveSeeds { get; set; } = 5;

        /// <summary>
        /// Maximum total connections.
        /// </summary>
        public int MaxConnections { get; set; } = 200;

        /// <summary>
        /// Maximum connections per torrent.
        /// </summary>
        public int MaxConnectionsPerTorrent { get; set; } = 50;

        /// <summary>
        /// Maximum upload slots per torrent.
        /// </summary>
        public int MaxUploadSlotsPerTorrent { get; set; } = 4;

        /// <summary>
        /// Listening port for incoming connections.
        /// </summary>
        public int ListenPort { get; set; } = 6881;

        /// <summary>
        /// Whether to enable DHT (Distributed Hash Table).
        /// </summary>
        public bool EnableDht { get; set; } = true;

        /// <summary>
        /// Whether to enable Local Peer Discovery.
        /// </summary>
        public bool EnableLocalPeerDiscovery { get; set; } = true;

        /// <summary>
        /// Whether to enable Peer Exchange (PEX).
        /// </summary>
        public bool EnablePeerExchange { get; set; } = true;

        /// <summary>
        /// Whether to enable UPnP port forwarding.
        /// </summary>
        public bool EnableUpnp { get; set; } = true;

        /// <summary>
        /// Whether to enable NAT-PMP port forwarding.
        /// </summary>
        public bool EnableNatPmp { get; set; } = true;

        /// <summary>
        /// Whether to enable protocol encryption.
        /// </summary>
        public bool EnableEncryption { get; set; } = true;

        /// <summary>
        /// Encryption mode.
        /// </summary>
        public EncryptionMode Encryption { get; set; } = EncryptionMode.PreferEncrypted;

        /// <summary>
        /// Seed ratio goal (stop seeding when reached).
        /// </summary>
        public double SeedRatioLimit { get; set; } = 2.0;

        /// <summary>
        /// Seed time limit in minutes (0 = unlimited).
        /// </summary>
        public int SeedTimeLimitMinutes { get; set; } = 0;

        /// <summary>
        /// Whether to pre-allocate disk space.
        /// </summary>
        public bool PreAllocateFiles { get; set; } = true;

        /// <summary>
        /// Whether to add .!sg extension to incomplete files.
        /// </summary>
        public bool AppendIncompleteExtension { get; set; } = true;

        /// <summary>
        /// Cache size in MB.
        /// </summary>
        public int CacheSizeMb { get; set; } = 64;

        /// <summary>
        /// Whether to start downloads automatically when added.
        /// </summary>
        public bool AutoStartDownloads { get; set; } = true;

        /// <summary>
        /// Whether to move completed downloads to a separate folder.
        /// </summary>
        public bool MoveCompletedDownloads { get; set; } = false;

        /// <summary>
        /// Folder for completed downloads.
        /// </summary>
        public string? CompletedDownloadsPath { get; set; }

        /// <summary>
        /// User agent string for tracker requests.
        /// </summary>
        public string UserAgent { get; set; } = "SwiftGrab/1.0";

        /// <summary>
        /// Peer ID prefix.
        /// </summary>
        public string PeerIdPrefix { get; set; } = "-SG1000-";

        /// <summary>
        /// List of blocked IP ranges.
        /// </summary>
        public List<string> BlockedIpRanges { get; set; } = new();

        /// <summary>
        /// Additional tracker URLs to add to all torrents.
        /// </summary>
        public List<string> AdditionalTrackers { get; set; } = new()
        {
            "udp://tracker.opentrackr.org:1337/announce",
            "udp://open.stealth.si:80/announce",
            "udp://tracker.torrent.eu.org:451/announce",
            "udp://tracker.bittor.pw:1337/announce",
            "udp://public.popcorn-tracker.org:6969/announce",
            "udp://tracker.dler.org:6969/announce",
            "udp://exodus.desync.com:6969/announce"
        };
    }

    /// <summary>
    /// Protocol encryption mode.
    /// </summary>
    public enum EncryptionMode
    {
        /// <summary>
        /// No encryption.
        /// </summary>
        None,

        /// <summary>
        /// Prefer encrypted connections but allow unencrypted.
        /// </summary>
        PreferEncrypted,

        /// <summary>
        /// Require encryption for all connections.
        /// </summary>
        RequireEncrypted
    }
}
