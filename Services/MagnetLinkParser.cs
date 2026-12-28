using SwiftGrab.Models;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Utility for parsing and creating magnet links.
    /// </summary>
    public static class MagnetLinkParser
    {
        /// <summary>
        /// Adds public trackers to a magnet link that names none, so peers can be found without DHT.
        /// A link with its own trackers may belong to a private torrent and stays as it is.
        /// </summary>
        internal static string WithTrackers(string source, IEnumerable<string> trackers) =>
            IsMagnetLink(source) && !Regex.IsMatch(source, @"[?&]tr(?:\.\d+)?=", RegexOptions.IgnoreCase)
                ? source + string.Concat(trackers.Select(tracker => "&tr=" + Uri.EscapeDataString(tracker))) : source;

        private static readonly Regex MagnetRegex = new(
            @"^magnet:\?(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InfoHashRegex = new(
            @"^[a-fA-F0-9]{40}$|^[a-fA-F0-9]{64}$",
            RegexOptions.Compiled);

        /// <summary>
        /// Checks if a string is a valid magnet link.
        /// </summary>
        public static bool IsMagnetLink(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return text.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Checks if a string is a valid info hash.
        /// </summary>
        public static bool IsInfoHash(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return InfoHashRegex.IsMatch(text.Trim());
        }

        /// <summary>
        /// Parses a magnet link into TorrentInfo.
        /// </summary>
        public static TorrentInfo Parse(string magnetLink)
        {
            var info = new TorrentInfo
            {
                FromMagnet = true,
                MagnetLink = magnetLink
            };

            if (!IsMagnetLink(magnetLink))
            {
                info.ErrorMessage = "Invalid magnet link format";
                return info;
            }

            try
            {
                var match = MagnetRegex.Match(magnetLink.Trim());
                if (!match.Success)
                {
                    info.ErrorMessage = "Could not parse magnet link";
                    return info;
                }

                var queryString = match.Groups[1].Value;
                var parameters = ParseQueryString(queryString);

                // Extract info hash (xt = exact topic)
                if (parameters.TryGetValue("xt", out var xtValues))
                {
                    foreach (var xt in xtValues)
                    {
                        if (xt.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase))
                        {
                            var hash = xt.Substring("urn:btih:".Length);
                            
                            // Handle base32 encoded hash
                            if (hash.Length == 32)
                            {
                                hash = Base32ToHex(hash);
                            }
                            
                            info.InfoHash = hash.ToUpperInvariant();
                            break;
                        }
                        else if (xt.StartsWith("urn:btmh:", StringComparison.OrdinalIgnoreCase))
                        {
                            // BitTorrent v2 multihash
                            info.InfoHash = xt.Substring("urn:btmh:".Length).ToUpperInvariant();
                            break;
                        }
                    }
                }

                // Extract display name (dn)
                if (parameters.TryGetValue("dn", out var dnValues) && dnValues.Count > 0)
                {
                    info.Name = HttpUtility.UrlDecode(dnValues[0]);
                }
                else
                {
                    info.Name = info.InfoHash.Length > 8 
                        ? $"Torrent_{info.InfoHash.Substring(0, 8)}" 
                        : "Unknown Torrent";
                }

                // Extract trackers (tr)
                if (parameters.TryGetValue("tr", out var trValues))
                {
                    foreach (var tr in trValues)
                    {
                        var tracker = HttpUtility.UrlDecode(tr);
                        if (!string.IsNullOrWhiteSpace(tracker))
                        {
                            info.Trackers.Add(tracker);
                        }
                    }
                }

                // Extract web seeds (ws)
                if (parameters.TryGetValue("ws", out var wsValues))
                {
                    foreach (var ws in wsValues)
                    {
                        var webSeed = HttpUtility.UrlDecode(ws);
                        if (!string.IsNullOrWhiteSpace(webSeed))
                        {
                            info.WebSeeds.Add(webSeed);
                        }
                    }
                }

                // Extract exact length (xl) - file size
                if (parameters.TryGetValue("xl", out var xlValues) && xlValues.Count > 0)
                {
                    if (long.TryParse(xlValues[0], out var size))
                    {
                        info.TotalSize = size;
                    }
                }

                // Extract keywords (kt)
                // (stored as part of name if present)

                if (string.IsNullOrEmpty(info.InfoHash))
                {
                    info.ErrorMessage = "No info hash found in magnet link";
                }
            }
            catch (Exception ex)
            {
                info.ErrorMessage = $"Failed to parse magnet link: {ex.Message}";
            }

            return info;
        }

        /// <summary>
        /// Creates a magnet link from torrent info.
        /// </summary>
        public static string Create(string infoHash, string? name = null, IEnumerable<string>? trackers = null)
        {
            if (string.IsNullOrWhiteSpace(infoHash))
                throw new ArgumentException("Info hash is required", nameof(infoHash));

            var magnet = $"magnet:?xt=urn:btih:{infoHash}";

            if (!string.IsNullOrWhiteSpace(name))
            {
                magnet += $"&dn={HttpUtility.UrlEncode(name)}";
            }

            if (trackers != null)
            {
                foreach (var tracker in trackers)
                {
                    if (!string.IsNullOrWhiteSpace(tracker))
                    {
                        magnet += $"&tr={HttpUtility.UrlEncode(tracker)}";
                    }
                }
            }

            return magnet;
        }

        /// <summary>
        /// Creates a magnet link from an info hash only.
        /// </summary>
        public static string CreateFromInfoHash(string infoHash)
        {
            return Create(infoHash);
        }

        /// <summary>
        /// Extracts the info hash from a magnet link.
        /// </summary>
        public static string? ExtractInfoHash(string magnetLink)
        {
            var info = Parse(magnetLink);
            return info.IsValid ? info.InfoHash : null;
        }

        /// <summary>
        /// Validates a magnet link.
        /// </summary>
        public static bool Validate(string magnetLink, out string? errorMessage)
        {
            var info = Parse(magnetLink);
            errorMessage = info.ErrorMessage;
            return info.IsValid;
        }

        /// <summary>
        /// Parses query string with support for multiple values per key.
        /// </summary>
        private static Dictionary<string, List<string>> ParseQueryString(string queryString)
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(queryString))
                return result;

            var pairs = queryString.Split('&');
            foreach (var pair in pairs)
            {
                var parts = pair.Split(new[] { '=' }, 2);
                if (parts.Length == 0 || string.IsNullOrEmpty(parts[0]))
                    continue;

                var key = parts[0];
                var value = parts.Length > 1 ? parts[1] : "";

                if (!result.ContainsKey(key))
                {
                    result[key] = new List<string>();
                }
                result[key].Add(value);
            }

            return result;
        }

        /// <summary>
        /// Converts base32 encoded string to hex.
        /// </summary>
        private static string Base32ToHex(string base32)
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
            
            base32 = base32.ToUpperInvariant().TrimEnd('=');
            
            var bits = new List<bool>();
            foreach (var c in base32)
            {
                var index = alphabet.IndexOf(c);
                if (index < 0) continue;
                
                for (int i = 4; i >= 0; i--)
                {
                    bits.Add((index & (1 << i)) != 0);
                }
            }

            var bytes = new byte[bits.Count / 8];
            for (int i = 0; i < bytes.Length; i++)
            {
                for (int j = 0; j < 8; j++)
                {
                    if (bits[i * 8 + j])
                    {
                        bytes[i] |= (byte)(1 << (7 - j));
                    }
                }
            }

            return BitConverter.ToString(bytes).Replace("-", "");
        }

        /// <summary>
        /// Default public trackers to add to magnet links.
        /// </summary>
        public static readonly string[] DefaultTrackers = new[]
        {
            "udp://tracker.opentrackr.org:1337/announce",
            "udp://open.stealth.si:80/announce",
            "udp://tracker.torrent.eu.org:451/announce",
            "udp://tracker.bittor.pw:1337/announce",
            "udp://public.popcorn-tracker.org:6969/announce",
            "udp://tracker.dler.org:6969/announce",
            "udp://exodus.desync.com:6969/announce",
            "udp://open.demonii.com:1337/announce",
            "udp://tracker.openbittorrent.com:6969/announce",
            "udp://tracker.moeking.me:6969/announce"
        };
    }
}
