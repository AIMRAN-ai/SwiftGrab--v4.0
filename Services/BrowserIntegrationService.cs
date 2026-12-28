using Microsoft.Win32;
using SwiftGrab.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services;

/// <summary>
/// Exports the browser extension and opens the browser pages that install it.
/// </summary>
public class BrowserIntegrationService
{
        /// <summary>
        /// Exports the browser extension files to a directory by extracting from embedded resources.
        /// </summary>
        public static void ExportExtensionFiles(string directory)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourcePrefix = "SwiftGrab.BrowserExtension.";

            var allResources = assembly.GetManifestResourceNames()
                .Where(r => r.StartsWith(resourcePrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (allResources.Count == 0)
            {
                // Fallback: try to copy from output directory
                var sourceDir = Path.Combine(AppContext.BaseDirectory, "BrowserExtension");
                if (Directory.Exists(sourceDir))
                {
                    CopyFromDirectory(sourceDir, directory);
                    return;
                }
                throw new InvalidOperationException($"No embedded browser extension resources found. Expected prefix: {resourcePrefix}");
            }

            foreach (var resource in allResources)
            {
                var relativePath = resource.Substring(resourcePrefix.Length);
                var targetPath = Path.Combine(directory, relativePath);

                var targetDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(targetDir))
                {
                    Directory.CreateDirectory(targetDir);
                }

                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream != null)
                {
                    using var fileStream = File.Create(targetPath);
                    stream.CopyTo(fileStream);
                }
            }
        }

        private static void CopyFromDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            }
            foreach (var subDir in Directory.GetDirectories(source))
            {
                CopyFromDirectory(subDir, Path.Combine(target, Path.GetFileName(subDir)));
            }
        }

        /// <summary>
        /// Opens Chrome with the extensions page to install the SwiftGrab extension.
        /// </summary>
        public static bool OpenChromeExtensionsPage()
        {
            return OpenBrowserExtensionsPage("chrome");
        }

        /// <summary>
        /// Opens Edge with the extensions page to install the SwiftGrab extension.
        /// </summary>
        public static bool OpenEdgeExtensionsPage()
        {
            return OpenBrowserExtensionsPage("edge");
        }

        /// <summary>
        /// Opens the specified browser's extensions page.
        /// </summary>
        private static bool OpenBrowserExtensionsPage(string browser)
        {
            ArgumentNullException.ThrowIfNull(browser);

            try
            {
                string extensionsUrl = browser.ToLowerInvariant() switch
                {
                    "chrome" => "chrome://extensions/",
                    "edge" => "edge://extensions/",
                    "firefox" => "about:addons",
                    _ => throw new ArgumentException($"Unsupported browser: {browser}")
                };

                var browserPath = FindBrowserExecutable(browser);

                if (browserPath is not null && File.Exists(browserPath))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = browserPath,
                            Arguments = extensionsUrl,
                            UseShellExecute = true
                        });
                        return true;
                    }
                    catch (Exception ex)
                    {
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException($"BrowserIntegrationService: Failed to start {browser}", ex);
                    }
                }

                // Fallback: try to open with shell
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = extensionsUrl,
                        UseShellExecute = true
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Failed to open extensions URL", ex);
                    return false;
                }
            }
            catch (ArgumentException ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Invalid browser argument", ex);
                return false;
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Unexpected error opening browser extensions page", ex);
                return false;
            }
        }

        /// <summary>
        /// Finds the browser executable path with multiple fallback locations.
        /// </summary>
        private static string? FindBrowserExecutable(string browser)
        {
            ArgumentNullException.ThrowIfNull(browser);

            string[] possiblePaths = browser.ToLowerInvariant() switch
            {
                "chrome" =>
                [
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
                ],
                "edge" =>
                [
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe")
                ],
                _ => []
            };

            foreach (var path in possiblePaths)
            {
                try
                {
                    if (File.Exists(path))
                        return path;
                }
                catch
                {
                    // Continue to next path
                }
            }

            return null;
        }

    /// <summary>
    /// Gets the path to the extension directory after refreshing its files from this version of SwiftGrab.
    /// </summary>
    public static string GetExtensionDirectory()
    {
        var extractDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SwiftGrab", "BrowserExtension");

        ExportExtensionFiles(extractDir);
        return extractDir;
    }
}