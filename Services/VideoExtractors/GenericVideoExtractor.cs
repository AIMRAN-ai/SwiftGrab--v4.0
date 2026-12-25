using SwiftGrab.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services.VideoExtractors
{
    /// <summary>
    /// Generic video extractor that can detect videos from any website.
    /// Supports: Direct video URLs, HLS/M3U8, DASH/MPD, Open Graph, JSON-LD.
    /// </summary>
    public class GenericVideoExtractor : VideoExtractorBase
    {
        public override string Name => "Generic";
        public override string Id => "generic";

        public override IEnumerable<Regex> UrlPatterns => new[]
        {
            new Regex(@"^https?://", RegexOptions.IgnoreCase)
        };

        public override async Task<VideoInfo> ExtractAsync(string url, CancellationToken cancellationToken = default)
        {
            var info = new VideoInfo
            {
                PageUrl = url,
                Platform = "generic"
            };

            try
            {
                // Check if URL is a direct video file
                if (IsDirectVideoUrl(url))
                {
                    return await ExtractDirectVideoAsync(url, info, cancellationToken).ConfigureAwait(false);
                }

                // Check if URL is an M3U8 playlist
                if (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    return await ExtractHlsAsync(url, info, cancellationToken).ConfigureAwait(false);
                }

                // Check if URL is a DASH manifest
                if (url.Contains(".mpd", StringComparison.OrdinalIgnoreCase))
                {
                    return await ExtractDashAsync(url, info, cancellationToken).ConfigureAwait(false);
                }

                // Fetch and parse the page
                var pageContent = await FetchPageAsync(url, cancellationToken).ConfigureAwait(false);
                
                // Extract title
                info.Title = ExtractTitle(pageContent) ?? "Unknown Video";
                
                // Extract thumbnail
                info.ThumbnailUrl = ExtractThumbnail(pageContent);

                // Try JSON-LD structured data
                ExtractJsonLd(pageContent, info);

                // Try Open Graph meta tags
                ExtractOpenGraph(pageContent, info);

                // Find video sources in page
                await ExtractVideoSourcesAsync(pageContent, url, info, cancellationToken).ConfigureAwait(false);

                // Find HLS/DASH manifests
                await ExtractStreamingManifestsAsync(pageContent, url, info, cancellationToken).ConfigureAwait(false);

                // Categorize formats
                CategorizeFormats(info);

                if (info.Formats.Count == 0)
                {
                    info.ErrorMessage = "No video sources found on this page";
                }
            }
            catch (Exception ex)
            {
                info.ErrorMessage = $"Extraction failed: {ex.Message}";
            }

            return info;
        }

        private static bool IsDirectVideoUrl(string url)
        {
            var videoExtensions = new[] { ".mp4", ".webm", ".mkv", ".avi", ".mov", ".flv", ".m4v" };
            return videoExtensions.Any(ext => url.Contains(ext, StringComparison.OrdinalIgnoreCase));
        }

        private async Task<VideoInfo> ExtractDirectVideoAsync(string url, VideoInfo info, CancellationToken cancellationToken)
        {
            info.Title = System.IO.Path.GetFileName(new Uri(url).LocalPath);
            
            // Try to get file size with HEAD request
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                using var response = await HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                
                var format = new VideoFormat
                {
                    FormatId = "direct",
                    Url = url,
                    Extension = System.IO.Path.GetExtension(url).TrimStart('.'),
                    FileSize = response.Content.Headers.ContentLength,
                    VideoCodec = "unknown",
                    AudioCodec = "unknown"
                };
                
                info.Formats.Add(format);
                info.CombinedFormats.Add(format);
            }
            catch
            {
                info.Formats.Add(new VideoFormat
                {
                    FormatId = "direct",
                    Url = url,
                    Extension = System.IO.Path.GetExtension(url).TrimStart('.'),
                    VideoCodec = "unknown",
                    AudioCodec = "unknown"
                });
            }

            return info;
        }

        private async Task<VideoInfo> ExtractHlsAsync(string manifestUrl, VideoInfo info, CancellationToken cancellationToken)
        {
            info.HlsManifestUrl = manifestUrl;
            
            try
            {
                var manifest = await FetchPageAsync(manifestUrl, cancellationToken).ConfigureAwait(false);
                var baseUrl = manifestUrl.Substring(0, manifestUrl.LastIndexOf('/') + 1);

                // Parse master playlist
                var lines = manifest.Split('\n');
                VideoFormat? currentFormat = null;

                foreach (var line in lines)
                {
                    var trimmedLine = line.Trim();

                    if (trimmedLine.StartsWith("#EXT-X-STREAM-INF:"))
                    {
                        currentFormat = ParseHlsStreamInfo(trimmedLine);
                    }
                    else if (!trimmedLine.StartsWith("#") && !string.IsNullOrEmpty(trimmedLine) && currentFormat != null)
                    {
                        currentFormat.Url = trimmedLine.StartsWith("http") ? trimmedLine : baseUrl + trimmedLine;
                        currentFormat.Extension = "m3u8";
                        currentFormat.Container = "hls";
                        info.Formats.Add(currentFormat);
                        currentFormat = null;
                    }
                }

                // If no variants found, it might be a media playlist directly
                if (info.Formats.Count == 0)
                {
                    info.Formats.Add(new VideoFormat
                    {
                        FormatId = "hls",
                        Url = manifestUrl,
                        Extension = "m3u8",
                        Container = "hls",
                        VideoCodec = "h264",
                        AudioCodec = "aac"
                    });
                }

                CategorizeFormats(info);
            }
            catch (Exception ex)
            {
                info.ErrorMessage = $"Failed to parse HLS manifest: {ex.Message}";
            }

            return info;
        }

        private VideoFormat ParseHlsStreamInfo(string line)
        {
            var format = new VideoFormat { FormatId = "hls" };

            // Parse BANDWIDTH
            var bandwidthMatch = Regex.Match(line, @"BANDWIDTH=(\d+)");
            if (bandwidthMatch.Success)
                format.Bitrate = long.Parse(bandwidthMatch.Groups[1].Value);

            // Parse RESOLUTION
            var resolutionMatch = Regex.Match(line, @"RESOLUTION=(\d+)x(\d+)");
            if (resolutionMatch.Success)
            {
                format.Width = int.Parse(resolutionMatch.Groups[1].Value);
                format.Height = int.Parse(resolutionMatch.Groups[2].Value);
            }

            // Parse CODECS
            var codecsMatch = Regex.Match(line, @"CODECS=""([^""]+)""");
            if (codecsMatch.Success)
            {
                var codecs = codecsMatch.Groups[1].Value;
                if (codecs.Contains("avc1")) format.VideoCodec = "h264";
                else if (codecs.Contains("hvc1") || codecs.Contains("hev1")) format.VideoCodec = "h265";
                else if (codecs.Contains("av01")) format.VideoCodec = "av1";
                else if (codecs.Contains("vp9")) format.VideoCodec = "vp9";

                if (codecs.Contains("mp4a")) format.AudioCodec = "aac";
                else if (codecs.Contains("ac-3")) format.AudioCodec = "ac3";
                else if (codecs.Contains("ec-3")) format.AudioCodec = "eac3";
            }

            // Parse FRAME-RATE
            var fpsMatch = Regex.Match(line, @"FRAME-RATE=([\d.]+)");
            if (fpsMatch.Success)
                format.Fps = double.Parse(fpsMatch.Groups[1].Value);

            format.FormatId = $"hls-{format.Height ?? 0}p";
            return format;
        }

        private async Task<VideoInfo> ExtractDashAsync(string manifestUrl, VideoInfo info, CancellationToken cancellationToken)
        {
            info.DashManifestUrl = manifestUrl;
            
            try
            {
                var manifest = await FetchPageAsync(manifestUrl, cancellationToken).ConfigureAwait(false);
                
                // Basic DASH parsing - extract Representation elements
                var representationMatches = Regex.Matches(manifest, 
                    @"<Representation[^>]*id=""([^""]+)""[^>]*(?:width=""(\d+)"")?[^>]*(?:height=""(\d+)"")?[^>]*(?:bandwidth=""(\d+)"")?[^>]*>");

                foreach (Match match in representationMatches)
                {
                    var format = new VideoFormat
                    {
                        FormatId = match.Groups[1].Value,
                        Container = "dash",
                        Extension = "mp4"
                    };

                    if (match.Groups[2].Success) format.Width = int.Parse(match.Groups[2].Value);
                    if (match.Groups[3].Success) format.Height = int.Parse(match.Groups[3].Value);
                    if (match.Groups[4].Success) format.Bitrate = long.Parse(match.Groups[4].Value);

                    // Determine if video or audio based on height
                    if (format.Height > 0)
                    {
                        format.VideoCodec = "h264";
                        info.VideoOnlyFormats.Add(format);
                    }
                    else
                    {
                        format.AudioCodec = "aac";
                        format.AudioBitrate = format.Bitrate;
                        info.AudioFormats.Add(format);
                    }

                    info.Formats.Add(format);
                }
            }
            catch (Exception ex)
            {
                info.ErrorMessage = $"Failed to parse DASH manifest: {ex.Message}";
            }

            return info;
        }

        private static string? ExtractTitle(string html)
        {
            // Try og:title
            var ogTitle = ExtractValue(html, @"<meta[^>]*property=""og:title""[^>]*content=""([^""]+)""");
            if (!string.IsNullOrEmpty(ogTitle)) return UnescapeHtml(ogTitle);

            // Try title tag
            var title = ExtractValue(html, @"<title[^>]*>([^<]+)</title>");
            if (!string.IsNullOrEmpty(title)) return UnescapeHtml(title);

            return null;
        }

        private static string? ExtractThumbnail(string html)
        {
            // Try og:image
            var ogImage = ExtractValue(html, @"<meta[^>]*property=""og:image""[^>]*content=""([^""]+)""");
            if (!string.IsNullOrEmpty(ogImage)) return ogImage;

            // Try twitter:image
            var twitterImage = ExtractValue(html, @"<meta[^>]*name=""twitter:image""[^>]*content=""([^""]+)""");
            if (!string.IsNullOrEmpty(twitterImage)) return twitterImage;

            return null;
        }

        private void ExtractJsonLd(string html, VideoInfo info)
        {
            try
            {
                var jsonLdMatches = Regex.Matches(html, @"<script[^>]*type=""application/ld\+json""[^>]*>(.*?)</script>", 
                    RegexOptions.Singleline);

                foreach (Match match in jsonLdMatches)
                {
                    var jsonContent = match.Groups[1].Value.Trim();
                    using var doc = JsonDocument.Parse(jsonContent);
                    var root = doc.RootElement;

                    var type = root.TryGetProperty("@type", out var typeEl) ? typeEl.GetString() : null;
                    if (type == "VideoObject")
                    {
                        if (root.TryGetProperty("name", out var nameEl))
                            info.Title = nameEl.GetString() ?? info.Title;
                        if (root.TryGetProperty("description", out var descEl))
                            info.Description = descEl.GetString();
                        if (root.TryGetProperty("thumbnailUrl", out var thumbEl))
                            info.ThumbnailUrl = thumbEl.GetString();
                        if (root.TryGetProperty("duration", out var durEl))
                            info.DurationSeconds = ParseDuration(durEl.GetString());
                        if (root.TryGetProperty("contentUrl", out var urlEl))
                        {
                            var contentUrl = urlEl.GetString();
                            if (!string.IsNullOrEmpty(contentUrl))
                            {
                                info.Formats.Add(new VideoFormat
                                {
                                    FormatId = "jsonld",
                                    Url = contentUrl,
                                    VideoCodec = "unknown",
                                    AudioCodec = "unknown"
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore JSON-LD parsing errors
            }
        }

        private void ExtractOpenGraph(string html, VideoInfo info)
        {
            // og:video
            var ogVideo = ExtractValue(html, @"<meta[^>]*property=""og:video(?::url)?""[^>]*content=""([^""]+)""");
            if (!string.IsNullOrEmpty(ogVideo) && !info.Formats.Any(f => f.Url == ogVideo))
            {
                info.Formats.Add(new VideoFormat
                {
                    FormatId = "og-video",
                    Url = ogVideo,
                    VideoCodec = "unknown",
                    AudioCodec = "unknown"
                });
            }

            // og:video:secure_url
            var ogSecureVideo = ExtractValue(html, @"<meta[^>]*property=""og:video:secure_url""[^>]*content=""([^""]+)""");
            if (!string.IsNullOrEmpty(ogSecureVideo) && !info.Formats.Any(f => f.Url == ogSecureVideo))
            {
                info.Formats.Add(new VideoFormat
                {
                    FormatId = "og-video-secure",
                    Url = ogSecureVideo,
                    VideoCodec = "unknown",
                    AudioCodec = "unknown"
                });
            }

            // og:video:width/height
            var ogWidth = ExtractValue(html, @"<meta[^>]*property=""og:video:width""[^>]*content=""(\d+)""");
            var ogHeight = ExtractValue(html, @"<meta[^>]*property=""og:video:height""[^>]*content=""(\d+)""");
            
            if (!string.IsNullOrEmpty(ogWidth) && !string.IsNullOrEmpty(ogHeight))
            {
                var lastFormat = info.Formats.LastOrDefault();
                if (lastFormat != null)
                {
                    lastFormat.Width = int.Parse(ogWidth);
                    lastFormat.Height = int.Parse(ogHeight);
                }
            }

            // og:duration
            var ogDuration = ExtractValue(html, @"<meta[^>]*property=""(?:og:)?video:duration""[^>]*content=""(\d+)""");
            if (!string.IsNullOrEmpty(ogDuration) && info.DurationSeconds == 0)
            {
                info.DurationSeconds = double.Parse(ogDuration);
            }
        }

        private async Task ExtractVideoSourcesAsync(string html, string baseUrl, VideoInfo info, CancellationToken cancellationToken)
        {
            // Find <video> source tags
            var sourceMatches = Regex.Matches(html, @"<source[^>]*src=""([^""]+)""[^>]*(?:type=""([^""]+)"")?");
            foreach (Match match in sourceMatches)
            {
                var src = match.Groups[1].Value;
                if (!src.StartsWith("http"))
                    src = new Uri(new Uri(baseUrl), src).ToString();

                var type = match.Groups[2].Success ? match.Groups[2].Value : "";
                var ext = System.IO.Path.GetExtension(new Uri(src).LocalPath).TrimStart('.');

                if (!info.Formats.Any(f => f.Url == src))
                {
                    info.Formats.Add(new VideoFormat
                    {
                        FormatId = $"source-{info.Formats.Count}",
                        Url = src,
                        Extension = string.IsNullOrEmpty(ext) ? "mp4" : ext,
                        VideoCodec = type.Contains("webm") ? "vp9" : "h264",
                        AudioCodec = type.Contains("webm") ? "opus" : "aac"
                    });
                }
            }

            // Find video URLs in JavaScript
            var jsVideoUrls = Regex.Matches(html, @"[""']([^""']*\.(?:mp4|webm|m3u8|mpd)[^""']*)[""']");
            foreach (Match match in jsVideoUrls)
            {
                var src = match.Groups[1].Value;
                if (!src.StartsWith("http") && !src.StartsWith("//"))
                    continue;
                if (src.StartsWith("//"))
                    src = "https:" + src;

                if (!info.Formats.Any(f => f.Url == src))
                {
                    var ext = System.IO.Path.GetExtension(new Uri(src).LocalPath).TrimStart('.');
                    info.Formats.Add(new VideoFormat
                    {
                        FormatId = $"js-{info.Formats.Count}",
                        Url = src,
                        Extension = ext,
                        VideoCodec = "unknown",
                        AudioCodec = "unknown"
                    });
                }
            }
        }

        private async Task ExtractStreamingManifestsAsync(string html, string baseUrl, VideoInfo info, CancellationToken cancellationToken)
        {
            // Find M3U8 URLs
            var m3u8Matches = Regex.Matches(html, @"[""']([^""']*\.m3u8[^""']*)[""']");
            foreach (Match match in m3u8Matches)
            {
                var url = match.Groups[1].Value;
                if (!url.StartsWith("http"))
                {
                    if (url.StartsWith("//")) url = "https:" + url;
                    else url = new Uri(new Uri(baseUrl), url).ToString();
                }

                if (string.IsNullOrEmpty(info.HlsManifestUrl))
                {
                    info.HlsManifestUrl = url;
                    await ExtractHlsAsync(url, info, cancellationToken).ConfigureAwait(false);
                }
            }

            // Find MPD URLs
            var mpdMatches = Regex.Matches(html, @"[""']([^""']*\.mpd[^""']*)[""']");
            foreach (Match match in mpdMatches)
            {
                var url = match.Groups[1].Value;
                if (!url.StartsWith("http"))
                {
                    if (url.StartsWith("//")) url = "https:" + url;
                    else url = new Uri(new Uri(baseUrl), url).ToString();
                }

                if (string.IsNullOrEmpty(info.DashManifestUrl))
                {
                    info.DashManifestUrl = url;
                    await ExtractDashAsync(url, info, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private void CategorizeFormats(VideoInfo info)
        {
            foreach (var format in info.Formats.ToList())
            {
                if (format.IsCombined && !info.CombinedFormats.Contains(format))
                    info.CombinedFormats.Add(format);
                else if (format.IsVideoOnly && !info.VideoOnlyFormats.Contains(format))
                    info.VideoOnlyFormats.Add(format);
                else if (format.IsAudioOnly && !info.AudioFormats.Contains(format))
                    info.AudioFormats.Add(format);
            }

            // Sort by quality
            info.CombinedFormats = info.CombinedFormats.OrderByDescending(f => f.Height ?? 0).ToList();
            info.VideoOnlyFormats = info.VideoOnlyFormats.OrderByDescending(f => f.Height ?? 0).ToList();
            info.AudioFormats = info.AudioFormats.OrderByDescending(f => f.AudioBitrate ?? 0).ToList();
        }
    }
}
