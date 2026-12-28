using System.Text.Json;
using SwiftGrab.Models;

namespace SwiftGrab.Services;

internal sealed record BrowserJob(string Url, DownloadKind Kind, string? Quality)
{
    /// <summary>Page the request came from.</summary>
    public string? Referrer { get; init; }

    /// <summary>Media address the browser saw, for pages that cannot be read directly.</summary>
    public string? MediaUrl { get; init; }
    public string? Title { get; init; }
    public string? UserAgent { get; init; }

    /// <summary>Reads <c>swiftgrab://download?url=...</c>, which the extension uses when it cannot reach SwiftGrab.</summary>
    public static bool TryParseProtocol(string source, out BrowserJob job)
    {
        job = null!;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme != ProtocolHandler.ProtocolName ||
            uri.Host != "download") return false;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var fields = query.AllKeys.OfType<string>().ToDictionary(key => key, key => query[key], StringComparer.Ordinal);
        return TryParse(JsonSerializer.Serialize(fields), fields.GetValueOrDefault("kind") == "video", out job);
    }

    public static bool TryParse(string body, bool video, out BrowserJob job)
    {
        job = null!;
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        string? Read(string key) => root.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString()?.Trim() : null;
        static bool IsWeb(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0;
        var url = new[] { Read("url"), Read("pageUrl"), Read("directUrl"), Read("hlsUrl"), Read("dashUrl") }
            .FirstOrDefault(value => Uri.TryCreate(value, UriKind.Absolute, out var uri)
                && uri.Scheme is "http" or "https" or "magnet" && uri.UserInfo.Length == 0);
        if (url == null) return false;
        var kind = DownloadManager.IsTorrentSource(url) || Read("mime") == "application/x-bittorrent"
            ? DownloadKind.Torrent
            : video || Views.AddUrlDialog.IsVideoLink(url) ? DownloadKind.Video : default;
        job = new(url, kind, Read("quality"))
        {
            Referrer = Read("referrer") is { } referrer && IsWeb(referrer) ? referrer : null,
            MediaUrl = Read("mediaUrl") is { } media && IsWeb(media) ? media : null,
            Title = Read("title") is { Length: > 0 } title ? title[..Math.Min(title.Length, 200)] : null,
            UserAgent = Read("userAgent") is { Length: > 0 and < 512 } agent ? agent : null
        };
        return true;
    }
}
