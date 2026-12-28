using System.IO;
using System.Text;

namespace SwiftGrab.Services;

internal static class MediaGuard
{
    internal const string PageError = "The server returned a web page. Use Video with the original page URL or provide a direct file link.";

    public static void CheckType(string? mediaType)
    {
        if (mediaType?.ToLowerInvariant() is "text/html" or "application/xhtml+xml")
            throw new Engines.WebPageException(PageError);
    }

    public static void Validate(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> bytes = stackalloc byte[1024];
        var prefix = Encoding.UTF8.GetString(bytes[..stream.ReadAtLeast(bytes, bytes.Length, false)])
            .TrimStart('\uFEFF', ' ', '\r', '\n', '\t').ToLowerInvariant();
        if (prefix.StartsWith("<!doctype html") || prefix.StartsWith("<html") ||
            prefix.StartsWith("<head>") || prefix.StartsWith("<body") ||
            prefix.StartsWith("<!--") && prefix.Contains("<html"))
            throw new Engines.WebPageException(PageError);
    }
}
