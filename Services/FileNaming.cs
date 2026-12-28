using System.IO;
using System.Text;

namespace SwiftGrab.Services;

/// <summary>Chooses safe, meaningful and unused file names for downloads.</summary>
internal static class FileNaming
{
    private static readonly string[] MediaExtensions = [".mp4", ".mkv", ".webm", ".mp3", ".m4a", ".opus", ".mov", ".aac", ".ogg"];

    // Names that come from a web script say nothing about the file behind them.
    private static readonly string[] ScriptExtensions = [".php", ".asp", ".aspx", ".ashx", ".jsp", ".do", ".cgi", ".html", ".htm"];

    private static readonly HashSet<string> Reserved = new(
        Enumerable.Range(1, 9).SelectMany(n => new[] { "COM" + n, "LPT" + n }).Concat(["CON", "PRN", "AUX", "NUL"]),
        StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["video/mp4"] = ".mp4", ["video/webm"] = ".webm", ["video/x-matroska"] = ".mkv", ["video/quicktime"] = ".mov",
        ["audio/mpeg"] = ".mp3", ["audio/mp4"] = ".m4a", ["audio/x-m4a"] = ".m4a", ["audio/ogg"] = ".ogg",
        ["audio/wav"] = ".wav", ["audio/flac"] = ".flac",
        ["image/jpeg"] = ".jpg", ["image/png"] = ".png", ["image/gif"] = ".gif", ["image/webp"] = ".webp",
        ["application/pdf"] = ".pdf", ["application/zip"] = ".zip", ["application/x-zip-compressed"] = ".zip",
        ["application/x-7z-compressed"] = ".7z", ["application/vnd.rar"] = ".rar", ["application/x-rar-compressed"] = ".rar",
        ["application/gzip"] = ".gz", ["application/x-bittorrent"] = ".torrent", ["application/json"] = ".json",
        ["application/x-msi"] = ".msi", ["text/plain"] = ".txt", ["text/csv"] = ".csv", ["application/epub+zip"] = ".epub",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
        ["application/vnd.android.package-archive"] = ".apk"
    };

    public static string FromUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && Path.GetFileName(uri.LocalPath) is { Length: > 0 } name)
            return MakeSafe(name);
        return $"download_{DateTime.Now:yyyyMMdd_HHmmss}";
    }

    /// <summary>Improves an automatic name with what the server reported.</summary>
    public static string Improve(string current, string? disposition, Uri? finalUri, string? mediaType)
    {
        if (!string.IsNullOrWhiteSpace(disposition))
        {
            // Some servers send a full path. Only the last part is a name.
            var name = DecodeHeader(disposition).Trim().Trim('"').Replace('\\', '/').Split('/')[^1];
            if (name.Length > 0) return MakeSafe(name);
        }
        if (IsDescriptive(current)) return current;
        if (finalUri != null && FromUrl(finalUri.AbsoluteUri) is var final && IsDescriptive(final)) return final;
        if (mediaType == null || !Extensions.TryGetValue(mediaType, out var extension)) return current;
        var known = ScriptExtensions.Contains(Path.GetExtension(current).ToLowerInvariant());
        return (known ? Path.GetFileNameWithoutExtension(current) : current) + extension;
    }

    private static bool IsDescriptive(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is { Length: > 1 and <= 11 } extension && !ScriptExtensions.Contains(extension);

    // HTTP headers arrive as Latin-1, but many servers put raw UTF-8 in them.
    private static string DecodeHeader(string value)
    {
        if (value.All(char.IsAscii) || value.Any(c => c > 0xFF)) return value;
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Encoding.Latin1.GetBytes(value)); }
        catch (DecoderFallbackException) { return value; }
    }

    public static string MakeSafe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.');
        if (safe.Length > 140)
        {
            var extension = Path.GetExtension(safe) is { Length: <= 11 } e ? e : "";
            var stem = safe[..(140 - extension.Length)];
            if (char.IsHighSurrogate(stem[^1])) stem = stem[..^1];
            safe = stem.TrimEnd(' ', '.') + extension;
        }
        if (string.IsNullOrWhiteSpace(safe)) return "download";
        return Reserved.Contains(safe.Split('.')[0].TrimEnd()) ? "_" + safe : safe;
    }

    /// <summary>Returns the path, or "name (1).ext" and so on when it is taken.</summary>
    /// <param name="media">Also treat the same name with another media extension as taken, because the final container can differ.</param>
    public static string Unique(string path, bool media = false, Func<string, bool>? isReserved = null)
    {
        var stem = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
        var extension = Path.GetExtension(path);
        bool Taken(string candidate) => (media ? MediaExtensions.Append(extension).Distinct() : [extension])
            .Any(e => File.Exists(candidate + e) || Directory.Exists(candidate + e) || isReserved?.Invoke(candidate + e) == true);
        var result = stem;
        for (var i = 1; Taken(result); i++) result = $"{stem} ({i})";
        return result + extension;
    }
}
