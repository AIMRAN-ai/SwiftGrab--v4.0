using SwiftGrab.Models;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services.VideoExtractors
{
    /// <summary>
    /// Base class for video extractors. Each platform has its own extractor.
    /// </summary>
    public abstract class VideoExtractorBase
    {
        protected readonly HttpClient HttpClient;

        protected VideoExtractorBase(HttpClient? httpClient = null)
        {
            HttpClient = httpClient ?? new HttpClient();
            HttpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        }

        /// <summary>
        /// Display name of this extractor.
        /// </summary>
        public abstract string Name { get; }

        /// <summary>
        /// Unique identifier for this extractor.
        /// </summary>
        public abstract string Id { get; }

        /// <summary>
        /// URL patterns this extractor can handle.
        /// </summary>
        public abstract IEnumerable<Regex> UrlPatterns { get; }

        /// <summary>
        /// Checks if this extractor can handle the given URL.
        /// </summary>
        public virtual bool CanExtract(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;

            foreach (var pattern in UrlPatterns)
            {
                if (pattern.IsMatch(url))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Extracts video information from the given URL.
        /// </summary>
        public abstract Task<VideoInfo> ExtractAsync(string url, CancellationToken cancellationToken = default);

        /// <summary>
        /// Extracts the video ID from a URL.
        /// </summary>
        public virtual string? ExtractVideoId(string url)
        {
            foreach (var pattern in UrlPatterns)
            {
                var match = pattern.Match(url);
                if (match.Success && match.Groups.Count > 1)
                {
                    return match.Groups[1].Value;
                }
            }
            return null;
        }

        /// <summary>
        /// Helper to create an error VideoInfo.
        /// </summary>
        protected static VideoInfo CreateError(string url, string error)
        {
            return new VideoInfo
            {
                PageUrl = url,
                ErrorMessage = error
            };
        }

        /// <summary>
        /// Helper to fetch page content.
        /// </summary>
        protected async Task<string> FetchPageAsync(string url, CancellationToken cancellationToken)
        {
            var response = await HttpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Helper to extract value using regex.
        /// </summary>
        protected static string? ExtractValue(string content, string pattern, int group = 1)
        {
            var match = Regex.Match(content, pattern);
            return match.Success && match.Groups.Count > group ? match.Groups[group].Value : null;
        }

        /// <summary>
        /// Helper to extract all matches using regex.
        /// </summary>
        protected static IEnumerable<string> ExtractAllValues(string content, string pattern, int group = 1)
        {
            var matches = Regex.Matches(content, pattern);
            foreach (Match match in matches)
            {
                if (match.Groups.Count > group)
                    yield return match.Groups[group].Value;
            }
        }

        /// <summary>
        /// Helper to parse duration from various formats.
        /// </summary>
        protected static double ParseDuration(string? duration)
        {
            if (string.IsNullOrWhiteSpace(duration)) return 0;

            // Try ISO 8601 format (PT1H2M3S)
            var isoMatch = Regex.Match(duration, @"PT(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?");
            if (isoMatch.Success)
            {
                var hours = isoMatch.Groups[1].Success ? int.Parse(isoMatch.Groups[1].Value) : 0;
                var minutes = isoMatch.Groups[2].Success ? int.Parse(isoMatch.Groups[2].Value) : 0;
                var seconds = isoMatch.Groups[3].Success ? int.Parse(isoMatch.Groups[3].Value) : 0;
                return hours * 3600 + minutes * 60 + seconds;
            }

            // Try HH:MM:SS or MM:SS format
            var parts = duration.Split(':');
            if (parts.Length == 3 && 
                int.TryParse(parts[0], out var h) &&
                int.TryParse(parts[1], out var m) &&
                int.TryParse(parts[2], out var s))
            {
                return h * 3600 + m * 60 + s;
            }
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out m) &&
                int.TryParse(parts[1], out s))
            {
                return m * 60 + s;
            }

            // Try plain seconds
            if (double.TryParse(duration, out var totalSeconds))
            {
                return totalSeconds;
            }

            return 0;
        }

        /// <summary>
        /// Helper to unescape HTML entities.
        /// </summary>
        protected static string UnescapeHtml(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return System.Net.WebUtility.HtmlDecode(text);
        }
    }
}
