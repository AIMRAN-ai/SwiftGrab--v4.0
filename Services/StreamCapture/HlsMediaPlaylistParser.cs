using System;
using System.Collections.Generic;
using SwiftGrab.Models.StreamCapture;

namespace SwiftGrab.Services.StreamCapture;

public static class HlsMediaPlaylistParser
{
    public static List<StreamSegment> Parse(string playlistText, string playlistUrl)
    {
        var segments = new List<StreamSegment>();
        var lines    = playlistText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var baseUrl  = GetBaseUrl(playlistUrl);

        EncryptionKey? currentKey  = null;
        ByteRange?     pendingByteRange = null;
        string?        lastUri     = null;
        int            sequence    = 0;
        bool           hasSequence = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal))
            {
                if (int.TryParse(line.AsSpan(22), out var seq))
                {
                    sequence    = seq;
                    hasSequence = true;
                }
                continue;
            }

            if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
            {
                currentKey = ParseKey(line[11..], baseUrl, playlistUrl);
                continue;
            }

            if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                var attrs = ParseAttributes(line[10..]);
                attrs.TryGetValue("URI", out var mapUri);
                if (mapUri is not null)
                {
                    attrs.TryGetValue("BYTERANGE", out var mapBr);
                    ByteRange? initBr = mapBr is not null ? ParseByteRange(mapBr) : null;
                    segments.Add(new StreamSegment
                    {
                        Index     = -1,
                        Uri       = ResolveUri(mapUri.Trim('"'), baseUrl, playlistUrl),
                        Duration  = 0,
                        IsInit    = true,
                        Key       = null,
                        ByteRange = initBr,
                    });
                }
                continue;
            }

            if (line.StartsWith("#EXT-X-BYTERANGE:", StringComparison.Ordinal))
            {
                pendingByteRange = ParseByteRange(line[17..]);
                continue;
            }

            if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                var colonIdx = line.IndexOf(':');
                var commaIdx = line.IndexOf(',');
                var durStr   = commaIdx > 0 ? line[(colonIdx + 1)..commaIdx] : line[(colonIdx + 1)..];

                double.TryParse(durStr, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var duration);

                // Scan forward past any tag lines to find the segment URI.
                // This handles patterns like:
                //   #EXTINF:10.0,\n#EXT-X-BYTERANGE:1234@0\nvideo.ts
                //   #EXTINF:10.0,\nvideo.ts
                //   #EXTINF:10.0,\n#EXT-X-KEY:...\nvideo.ts
                string? uri = null;
                int j = i + 1;
                while (j < lines.Length && lines[j].StartsWith('#'))
                {
                    if (lines[j].StartsWith("#EXT-X-BYTERANGE:", StringComparison.Ordinal))
                    {
                        pendingByteRange = ParseByteRange(lines[j][17..]);
                    }
                    j++;
                }
                if (j < lines.Length && !lines[j].StartsWith('#'))
                {
                    uri = lines[j];
                    i = j;
                }

                // Implied URI: byte range on same resource as previous segment
                if (uri is null && pendingByteRange is not null && lastUri is not null)
                {
                    uri = lastUri;
                }

                if (uri is not null)
                {
                    lastUri = ResolveUri(uri, baseUrl, playlistUrl);
                    var segBr = pendingByteRange;
                    pendingByteRange = null;
                    segments.Add(new StreamSegment
                    {
                        Index     = hasSequence ? sequence + segments.Count : segments.Count,
                        Uri       = lastUri,
                        Duration  = duration,
                        IsInit    = false,
                        Key       = currentKey,
                        ByteRange = segBr,
                    });
                }

                continue;
            }
        }

        return segments;
    }

    private static EncryptionKey? ParseKey(string attrString, string baseUrl, string playlistUrl)
    {
        var attrs = ParseAttributes(attrString);
        attrs.TryGetValue("METHOD", out var method);
        if (method == "NONE") return null;

        attrs.TryGetValue("URI", out var uri);
        attrs.TryGetValue("IV", out var iv);

        return new EncryptionKey
        {
            Method = method ?? "AES-128",
            Uri    = uri is not null ? ResolveUri(uri.Trim('"'), baseUrl, playlistUrl) : null,
            Iv     = iv,
        };
    }

    private static ByteRange? ParseByteRange(string value)
    {
        var parts  = value.Split('@');
        if (!int.TryParse(parts[0], out var length)) return null;
        int? offset = parts.Length > 1 && int.TryParse(parts[1], out var o) ? o : null;
        return new ByteRange(length, offset);
    }

    private static Dictionary<string, string> ParseAttributes(string attrString)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var span   = attrString.AsSpan();
        int pos    = 0;

        while (pos < span.Length)
        {
            int eq = span[pos..].IndexOf('=');
            if (eq < 0) break;
            eq += pos;

            var key = span[pos..eq].Trim().ToString();
            pos = eq + 1;

            string value;
            if (pos < span.Length && span[pos] == '"')
            {
                var end = span[(pos + 1)..].IndexOf('"');
                if (end < 0) break;
                value = span[(pos + 1)..(pos + 1 + end)].ToString();
                pos   = pos + 1 + end + 1;
            }
            else
            {
                var comma = span[pos..].IndexOf(',');
                if (comma < 0)
                {
                    value = span[pos..].Trim().ToString();
                    pos   = span.Length;
                }
                else
                {
                    value = span[pos..(pos + comma)].Trim().ToString();
                    pos  += comma + 1;
                }
            }

            result[key] = value;
        }

        return result;
    }

    private static string GetBaseUrl(string url)
    {
        try
        {
            var u    = new Uri(url);
            var path = u.AbsolutePath;
            var last = path.LastIndexOf('/');
            return $"{u.Scheme}://{u.Authority}{(last >= 0 ? path[..(last + 1)] : "/")}";
        }
        catch { return string.Empty; }
    }

    private static string ResolveUri(string uri, string baseUrl, string manifestUrl)
    {
        if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return uri;

        if (uri.StartsWith("//", StringComparison.Ordinal))
            return "https:" + uri;

        if (uri.StartsWith("/", StringComparison.Ordinal))
        {
            try
            {
                var u = new Uri(manifestUrl);
                return $"{u.Scheme}://{u.Authority}{uri}";
            }
            catch { return uri; }
        }

        return baseUrl + uri;
    }
}