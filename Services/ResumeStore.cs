using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    internal sealed class ResumeStore
    {
        private readonly string _torrentStorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SwiftGrab", "resume_torrent.json");

        private readonly string _httpStorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SwiftGrab", "resume_http.json");

        public async Task SaveTorrentsAsync(IEnumerable<TorrentDownloadItem> items)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_torrentStorePath)!);
                var options = new JsonSerializerOptions { WriteIndented = true };
                await using var fs = new FileStream(_torrentStorePath, FileMode.Create, FileAccess.Write, FileShare.None);
                await JsonSerializer.SerializeAsync(fs, items, options).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        public async Task<IReadOnlyList<TorrentDownloadItem>> LoadTorrentsAsync()
        {
            try
            {
                if (!File.Exists(_torrentStorePath)) return Array.Empty<TorrentDownloadItem>();
                await using var fs = new FileStream(_torrentStorePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var items = await JsonSerializer.DeserializeAsync<List<TorrentDownloadItem>>(fs).ConfigureAwait(false);
                return items ?? new List<TorrentDownloadItem>();
            }
            catch
            {
                return Array.Empty<TorrentDownloadItem>();
            }
        }

        public async Task SaveHttpAsync(IEnumerable<DownloadItem> items)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_httpStorePath)!);
                var snapshot = items.Where(i => i.Status == DownloadStatus.Downloading || i.Status == DownloadStatus.Paused)
                    .Select(i => new HttpResumeSnapshot
                    {
                        Id = i.Id,
                        Url = i.Url,
                        FileName = i.FileName,
                        SaveDirectory = Path.GetDirectoryName(i.FilePath) ?? string.Empty,
                        TotalBytes = i.TotalBytes,
                        DownloadedBytes = i.DownloadedBytes,
                        Segments = i.Segments?.Select(s => new SegmentSnapshot
                        {
                            Index = s.Index,
                            Start = s.Start,
                            End = s.End,
                            Downloaded = s.Downloaded
                        }).ToList()
                    }).ToList();

                var options = new JsonSerializerOptions { WriteIndented = true };
                await using var fs = new FileStream(_httpStorePath, FileMode.Create, FileAccess.Write, FileShare.None);
                await JsonSerializer.SerializeAsync(fs, snapshot, options).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        public async Task<IReadOnlyList<HttpResumeSnapshot>> LoadHttpAsync()
        {
            try
            {
                if (!File.Exists(_httpStorePath)) return Array.Empty<HttpResumeSnapshot>();
                await using var fs = new FileStream(_httpStorePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var items = await JsonSerializer.DeserializeAsync<List<HttpResumeSnapshot>>(fs).ConfigureAwait(false);
                return items ?? new List<HttpResumeSnapshot>();
            }
            catch
            {
                return Array.Empty<HttpResumeSnapshot>();
            }
        }
    }
}