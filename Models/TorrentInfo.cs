using System;
using System.Collections.Generic;
using System.Linq;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Contains complete information about a torrent.
    /// </summary>
    public class TorrentInfo
    {
        /// <summary>
        /// Unique info hash identifying this torrent (hex string).
        /// </summary>
        public string InfoHash { get; set; } = string.Empty;

        /// <summary>
        /// Torrent name.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Optional comment from torrent creator.
        /// </summary>
        public string? Comment { get; set; }

        /// <summary>
        /// Torrent creator application.
        /// </summary>
        public string? CreatedBy { get; set; }

        /// <summary>
        /// Creation date of torrent.
        /// </summary>
        public DateTime? CreationDate { get; set; }

        /// <summary>
        /// Total size of all files in bytes.
        /// </summary>
        public long TotalSize { get; set; }

        /// <summary>
        /// Formatted total size.
        /// </summary>
        public string TotalSizeFormatted => FormatFileSize(TotalSize);

        /// <summary>
        /// Number of pieces.
        /// </summary>
        public int PieceCount { get; set; }

        /// <summary>
        /// Size of each piece in bytes.
        /// </summary>
        public long PieceSize { get; set; }

        /// <summary>
        /// Whether this is a private torrent.
        /// </summary>
        public bool IsPrivate { get; set; }

        /// <summary>
        /// List of tracker URLs.
        /// </summary>
        public List<string> Trackers { get; set; } = new();

        /// <summary>
        /// List of web seed URLs.
        /// </summary>
        public List<string> WebSeeds { get; set; } = new();

        /// <summary>
        /// List of files in this torrent.
        /// </summary>
        public List<TorrentFileInfo> Files { get; set; } = new();

        /// <summary>
        /// Whether this is a single-file torrent.
        /// </summary>
        public bool IsSingleFile => Files.Count == 1;

        /// <summary>
        /// Whether this was loaded from a magnet link.
        /// </summary>
        public bool FromMagnet { get; set; }

        /// <summary>
        /// Original magnet link (if applicable).
        /// </summary>
        public string? MagnetLink { get; set; }

        /// <summary>
        /// Path to the .torrent file (if loaded from file).
        /// </summary>
        public string? TorrentFilePath { get; set; }

        /// <summary>
        /// Gets total selected size for download.
        /// </summary>
        public long SelectedSize => Files.Where(f => f.IsSelected).Sum(f => f.Size);

        /// <summary>
        /// Gets the number of selected files.
        /// </summary>
        public int SelectedFileCount => Files.Count(f => f.IsSelected);

        /// <summary>
        /// Error message if loading failed.
        /// </summary>
        public string? ErrorMessage { get; set; }

        /// <summary>
        /// Whether torrent info is valid.
        /// </summary>
        public bool IsValid => string.IsNullOrEmpty(ErrorMessage) && !string.IsNullOrEmpty(InfoHash);

        /// <summary>
        /// Selects all files for download.
        /// </summary>
        public void SelectAll()
        {
            foreach (var file in Files)
                file.IsSelected = true;
        }

        /// <summary>
        /// Deselects all files.
        /// </summary>
        public void DeselectAll()
        {
            foreach (var file in Files)
                file.IsSelected = false;
        }

        /// <summary>
        /// Selects files by extension.
        /// </summary>
        public void SelectByExtension(params string[] extensions)
        {
            var extSet = new HashSet<string>(extensions.Select(e => e.TrimStart('.').ToLowerInvariant()));
            foreach (var file in Files)
            {
                var ext = System.IO.Path.GetExtension(file.Path).TrimStart('.').ToLowerInvariant();
                file.IsSelected = extSet.Contains(ext);
            }
        }

        /// <summary>
        /// Generates a magnet link for this torrent.
        /// </summary>
        public string ToMagnetLink()
        {
            var magnet = $"magnet:?xt=urn:btih:{InfoHash}";
            
            if (!string.IsNullOrEmpty(Name))
                magnet += $"&dn={Uri.EscapeDataString(Name)}";
            
            foreach (var tracker in Trackers.Take(5))
                magnet += $"&tr={Uri.EscapeDataString(tracker)}";
            
            return magnet;
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes;
            int order = 0;
            while (size >= 1024 && order < sizes.Length - 1)
            {
                order++;
                size /= 1024;
            }
            return $"{size:0.##} {sizes[order]}";
        }
    }
}
