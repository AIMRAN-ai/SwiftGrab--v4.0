using System.Text.Json;
using SwiftGrab.Models;

namespace SwiftGrab.Services;

internal sealed record BrowserJob(string Url, DownloadKind Kind, string? Quality)
{
    public static bool TryParse(string body, bool video, out BrowserJob job)
    {
        job = null!;
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        string? Read(string key) => root.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString()?.Trim() : null;
        var url = new[] { Read("url"), Read("pageUrl"), Read("directUrl"), Read("hlsUrl"), Read("dashUrl") }
            .FirstOrDefault(value => Uri.TryCreate(value, UriKind.Absolute, out var uri)
                && uri.Scheme is "http" or "https" or "magnet" && uri.UserInfo.Length == 0);
        if (url == null) return false;
        var kind = DownloadManager.IsTorrentSource(url) || Read("mime") == "application/x-bittorrent"
            ? DownloadKind.Torrent
            : video || Views.AddUrlDialog.IsVideoLink(url) ? DownloadKind.Video : default;
        job = new(url, kind, Read("quality"));
        return true;
    }
}
