using Microsoft.Win32;
using SwiftGrab.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Web;
using System.Runtime.Versioning;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Handles custom URL protocol registration and parsing (swiftgrab://).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public class ProtocolHandler
    {
        public const string ProtocolName = "swiftgrab";
        private const string ClassesKey = @"Software\Classes\" + ProtocolName;
        public const string ProtocolDescription = "SwiftGrab Download Protocol";

        /// <summary>
        /// Registers the swiftgrab:// URL protocol handler.
        /// </summary>
        /// <param name="executablePath">Path to SwiftGrab executable. If null, uses current executable.</param>
        /// <returns>True if registration succeeded.</returns>
        public static bool RegisterProtocol(string? executablePath = null)
        {
            executablePath ??= Process.GetCurrentProcess().MainModule?.FileName
                ?? Path.Combine(AppContext.BaseDirectory, "SwiftGrab.exe");

            if (string.IsNullOrEmpty(executablePath))
            {
                return false;
            }

            try
            {
                using var protocolKey = Registry.CurrentUser.CreateSubKey(ClassesKey);
                if (protocolKey == null) return false;

                protocolKey.SetValue("", $"URL:{ProtocolDescription}");
                protocolKey.SetValue("URL Protocol", "");

                using var defaultIconKey = protocolKey.CreateSubKey("DefaultIcon");
                defaultIconKey?.SetValue("", $"\"{executablePath}\",0");

                using var shellKey = protocolKey.CreateSubKey(@"shell\open\command");
                shellKey?.SetValue("", $"\"{executablePath}\" \"%1\"");

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Unregisters the swiftgrab:// URL protocol handler.
        /// </summary>
        public static bool UnregisterProtocol()
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(ClassesKey, false);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Parses a swiftgrab:// URL into a download request.
        /// Format: swiftgrab://download?url=ENCODED_URL&filename=NAME&referrer=REF
        /// </summary>
        /// <param name="protocolUrl">The full swiftgrab:// URL.</param>
        /// <returns>Parsed download request, or null if invalid.</returns>
        public static BrowserDownloadRequest? ParseProtocolUrl(string protocolUrl)
        {
            if (string.IsNullOrWhiteSpace(protocolUrl))
            {
                return null;
            }

            try
            {
                // Handle both swiftgrab:// and swiftgrab: formats
                var url = protocolUrl
                    .Replace($"{ProtocolName}://", "")
                    .Replace($"{ProtocolName}:", "");

                // Simple format: swiftgrab://https://example.com/file.zip
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    return new BrowserDownloadRequest
                    {
                        Url = url,
                        AutoStart = true
                    };
                }

                // Advanced format: swiftgrab://download?url=...&filename=...
                if (url.StartsWith("download?", StringComparison.OrdinalIgnoreCase))
                {
                    var queryString = url.Substring("download?".Length);
                    var parameters = HttpUtility.ParseQueryString(queryString);

                    var downloadUrl = parameters["url"];
                    if (string.IsNullOrEmpty(downloadUrl))
                    {
                        return null;
                    }

                    return new BrowserDownloadRequest
                    {
                        Url = downloadUrl,
                        Filename = parameters["filename"],
                        Referrer = parameters["referrer"],
                        UserAgent = parameters["ua"],
                        Cookies = parameters["cookies"],
                        AutoStart = parameters["autostart"] != "false"
                    };
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Creates a swiftgrab:// URL for a download.
        /// </summary>
        public static string CreateProtocolUrl(string downloadUrl, string? filename = null, string? referrer = null)
        {
            var query = $"url={HttpUtility.UrlEncode(downloadUrl)}";
            
            if (!string.IsNullOrEmpty(filename))
            {
                query += $"&filename={HttpUtility.UrlEncode(filename)}";
            }
            
            if (!string.IsNullOrEmpty(referrer))
            {
                query += $"&referrer={HttpUtility.UrlEncode(referrer)}";
            }

            return $"{ProtocolName}://download?{query}";
        }
    }
}
