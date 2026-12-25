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
/// Coordinates browser integration including native messaging and protocol handling.
/// Provides Chrome, Edge, and Firefox extension support with resilient error handling.
/// </summary>
public class BrowserIntegrationService
{
    private const string NativeHostName = "com.swiftgrab.downloader";
    private readonly NativeMessagingHost _nativeHost;
    private CancellationTokenSource? _listenerCts;

    /// <summary>
    /// Event raised when a download request is received from a browser.
    /// </summary>
    public event EventHandler<BrowserDownloadRequest>? DownloadRequested;

    public BrowserIntegrationService()
    {
        _nativeHost = new NativeMessagingHost();
        _nativeHost.DownloadRequestReceived += (s, request) => DownloadRequested?.Invoke(this, request);
    }

    /// <summary>
    /// Registers the swiftgrab:// URL protocol.
    /// </summary>
    public bool RegisterProtocol()
    {
        return ProtocolHandler.RegisterProtocol();
    }

    /// <summary>
    /// Registers the protocol with elevated privileges if needed.
    /// </summary>
    public bool RegisterProtocolElevated()
    {
        return ProtocolHandler.RegisterProtocolElevated();
    }

    /// <summary>
    /// Checks if the protocol is registered.
    /// </summary>
    public bool IsProtocolRegistered()
    {
        return ProtocolHandler.IsProtocolRegistered();
    }

    /// <summary>
    /// Registers the native messaging host for Chrome.
    /// </summary>
    /// <param name="extensionId">The Chrome extension ID.</param>
    public bool RegisterNativeHostForChrome(string extensionId)
    {
        ArgumentNullException.ThrowIfNull(extensionId);
        return RegisterNativeHost(
            @"SOFTWARE\Google\Chrome\NativeMessagingHosts",
            extensionId);
    }

    /// <summary>
    /// Registers the native messaging host for Edge.
    /// </summary>
    /// <param name="extensionId">The Edge extension ID.</param>
    public bool RegisterNativeHostForEdge(string extensionId)
    {
        ArgumentNullException.ThrowIfNull(extensionId);
        return RegisterNativeHost(
            @"SOFTWARE\Microsoft\Edge\NativeMessagingHosts",
            extensionId);
    }

    private bool RegisterNativeHost(string registryPath, string extensionId)
    {
        ArgumentNullException.ThrowIfNull(registryPath);
        ArgumentNullException.ThrowIfNull(extensionId);

        try
        {
            // Use the main SwiftGrab.exe with --native-host argument
            var mainExePath = Process.GetCurrentProcess().MainModule?.FileName
                ?? Path.Combine(AppContext.BaseDirectory, "SwiftGrab.exe");

            // MSIX install directory is read-only; write manifest to a user-writable location
            var manifestDir = IsRunningAsMsixPackage()
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SwiftGrab")
                : AppContext.BaseDirectory;

            try
            {
                Directory.CreateDirectory(manifestDir);
            }
            catch (UnauthorizedAccessException ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Access denied creating manifest directory", ex);
                return false;
            }
            catch (IOException ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: I/O error creating manifest directory", ex);
                return false;
            }

            var manifestPath = Path.Combine(manifestDir, $"{NativeHostName}.json");

            // Generate and save the native host manifest
            try
            {
                var manifest = GenerateNativeHostManifest(mainExePath, extensionId);
                File.WriteAllText(manifestPath, manifest);
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Failed to write manifest file", ex);
                return false;
            }

            // Register in Windows Registry (current user - no admin needed)
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"{registryPath}\{NativeHostName}");
                key?.SetValue("", manifestPath);
                return true;
            }
            catch (UnauthorizedAccessException ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Registry access denied", ex);
                return false;
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Failed to register native host in registry", ex);
                return false;
            }
        }
        catch (Exception ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Unexpected error during native host registration", ex);
            return false;
        }
    }

    /// <summary>
    /// Detects whether the app is running as an MSIX/packaged application.
    /// </summary>
    private static bool IsRunningAsMsixPackage()
    {
        try
        {
            int length = 0;
            int result = GetCurrentPackageFullName(ref length, null);
            return result != AppmodelErrorNoPackage;
        }
        catch
        {
            return false;
        }
    }

    private const int AppmodelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);

    /// <summary>
    /// Generates the native host manifest JSON with error handling.
    /// </summary>
    private static string GenerateNativeHostManifest(string hostExePath, string extensionId)
    {
        ArgumentNullException.ThrowIfNull(hostExePath);
        ArgumentNullException.ThrowIfNull(extensionId);

        try
        {
            var manifest = new
            {
                name = NativeHostName,
                description = "SwiftGrab Download Manager Native Host",
                path = hostExePath,
                type = "stdio",
                allowed_origins = new[] { $"chrome-extension://{extensionId}/" }
            };

            return JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Failed to generate native host manifest", ex);
            throw;
        }
    }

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
        /// Starts listening for native messages (used by native host process).
        /// </summary>
        public async Task StartNativeHostListenerAsync(CancellationToken cancellationToken = default)
        {
            _listenerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                await _nativeHost.StartListeningAsync(_listenerCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Failed to start native host listener", ex);
                throw;
            }
        }

        /// <summary>
        /// Stops listening for native messages.
        /// </summary>
        public void StopNativeHostListener()
        {
            try
            {
                _listenerCts?.Cancel();
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("BrowserIntegrationService: Error stopping native host listener", ex);
            }
        }

        /// <summary>
        /// Parses a swiftgrab:// protocol URL.
        /// </summary>
        public static BrowserDownloadRequest? ParseProtocolUrl(string url)
        {
            ArgumentNullException.ThrowIfNull(url);
            return ProtocolHandler.ParseProtocolUrl(url);
        }

    /// <summary>
    /// Gets the path to the extension directory. Extracts from embedded resources if needed.
    /// </summary>
    public static string GetExtensionDirectory()
    {
        var extractDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SwiftGrab", "BrowserExtension");

        if (!Directory.Exists(extractDir))
        {
            ExportExtensionFiles(extractDir);
        }

        return extractDir;
    }
}