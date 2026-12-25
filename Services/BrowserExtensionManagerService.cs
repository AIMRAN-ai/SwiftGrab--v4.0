using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Manages browser extension installation, packaging, and auto-installation features.
    /// Supports Chrome, Edge, Firefox, Opera, and Brave browsers.
    /// </summary>
    public class BrowserExtensionManagerService
    {
        private readonly string _extensionSourcePath;
        private readonly string _packagedExtensionPath;
        private readonly string _appDirectory;

        /// <summary>
        /// Represents a detected browser on the system.
        /// </summary>
        public class BrowserInfo
        {
            public string Name { get; set; } = string.Empty;
            public string ExecutablePath { get; set; } = string.Empty;
            public string IconEmoji { get; set; } = "🌐";
            public string ExtensionPageUrl { get; set; } = string.Empty;
            public bool IsInstalled { get; set; }
            public BrowserType Type { get; set; }
        }

        public enum BrowserType
        {
            Chrome,
            Edge,
            Firefox,
            Opera,
            Brave,
            Vivaldi,
            Unknown
        }

        /// <summary>
        /// Event raised when extension installation status changes.
        /// </summary>
        public event EventHandler<string>? StatusChanged;

        public BrowserExtensionManagerService()
        {
            _appDirectory = AppContext.BaseDirectory;
            _extensionSourcePath = Path.Combine(_appDirectory, "BrowserExtension");

            // Use a user-writable location for packaged output — the install directory
            // (e.g. C:\Program Files) is read-only for non-elevated processes.
            var appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SwiftGrab");
            _packagedExtensionPath = Path.Combine(appDataDir, "ExtensionPackage");

            // Ensure package directory exists
            Directory.CreateDirectory(_packagedExtensionPath);
        }

        /// <summary>
        /// Gets the path to the packaged extension ZIP file.
        /// </summary>
        public string PackagedExtensionZipPath => Path.Combine(_packagedExtensionPath, "SwiftGrab-Extension.zip");

        /// <summary>
        /// Gets the path to the unpacked extension folder for drag-drop.
        /// </summary>
        public string UnpackedExtensionPath => Path.Combine(_packagedExtensionPath, "SwiftGrab-Extension");

        /// <summary>
        /// Detects all installed browsers on the system.
        /// </summary>
        public List<BrowserInfo> DetectInstalledBrowsers()
        {
            var browsers = new List<BrowserInfo>();

            // Chrome
            var chromePath = FindBrowserPath(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe");
            if (!string.IsNullOrEmpty(chromePath))
            {
                browsers.Add(new BrowserInfo
                {
                    Name = "Google Chrome",
                    ExecutablePath = chromePath,
                    IconEmoji = "🔵",
                    ExtensionPageUrl = "chrome://extensions/",
                    IsInstalled = true,
                    Type = BrowserType.Chrome
                });
            }

            // Microsoft Edge
            var edgePath = FindBrowserPath(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe",
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe");
            if (!string.IsNullOrEmpty(edgePath))
            {
                browsers.Add(new BrowserInfo
                {
                    Name = "Microsoft Edge",
                    ExecutablePath = edgePath,
                    IconEmoji = "🔷",
                    ExtensionPageUrl = "edge://extensions/",
                    IsInstalled = true,
                    Type = BrowserType.Edge
                });
            }

            // Firefox
            var firefoxPath = FindBrowserPath(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\firefox.exe",
                @"C:\Program Files\Mozilla Firefox\firefox.exe",
                @"C:\Program Files (x86)\Mozilla Firefox\firefox.exe");
            if (!string.IsNullOrEmpty(firefoxPath))
            {
                browsers.Add(new BrowserInfo
                {
                    Name = "Mozilla Firefox",
                    ExecutablePath = firefoxPath,
                    IconEmoji = "🦊",
                    ExtensionPageUrl = "about:addons",
                    IsInstalled = true,
                    Type = BrowserType.Firefox
                });
            }

            // Brave
            var bravePath = FindBrowserPath(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\brave.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), 
                    @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe");
            if (!string.IsNullOrEmpty(bravePath))
            {
                browsers.Add(new BrowserInfo
                {
                    Name = "Brave Browser",
                    ExecutablePath = bravePath,
                    IconEmoji = "🦁",
                    ExtensionPageUrl = "brave://extensions/",
                    IsInstalled = true,
                    Type = BrowserType.Brave
                });
            }

            // Opera
            var operaPath = FindBrowserPath(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\opera.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), 
                    @"Programs\Opera\opera.exe"),
                @"C:\Program Files\Opera\opera.exe");
            if (!string.IsNullOrEmpty(operaPath))
            {
                browsers.Add(new BrowserInfo
                {
                    Name = "Opera",
                    ExecutablePath = operaPath,
                    IconEmoji = "🔴",
                    ExtensionPageUrl = "opera://extensions/",
                    IsInstalled = true,
                    Type = BrowserType.Opera
                });
            }

            // Vivaldi
            var vivaldiPath = FindBrowserPath(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\vivaldi.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), 
                    @"Vivaldi\Application\vivaldi.exe"),
                @"C:\Program Files\Vivaldi\Application\vivaldi.exe");
            if (!string.IsNullOrEmpty(vivaldiPath))
            {
                browsers.Add(new BrowserInfo
                {
                    Name = "Vivaldi",
                    ExecutablePath = vivaldiPath,
                    IconEmoji = "🟣",
                    ExtensionPageUrl = "vivaldi://extensions/",
                    IsInstalled = true,
                    Type = BrowserType.Vivaldi
                });
            }

            return browsers;
        }

        /// <summary>
        /// Finds browser executable path from registry or common locations.
        /// </summary>
        private string? FindBrowserPath(string registryPath, params string[] fallbackPaths)
        {
            try
            {
                // Try registry first
                using var key = Registry.LocalMachine.OpenSubKey(registryPath);
                var path = key?.GetValue("")?.ToString();
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return path;

                // Try current user registry
                using var userKey = Registry.CurrentUser.OpenSubKey(registryPath);
                path = userKey?.GetValue("")?.ToString();
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return path;
            }
            catch { }

            // Try fallback paths
            foreach (var fallbackPath in fallbackPaths)
            {
                if (File.Exists(fallbackPath))
                    return fallbackPath;
            }

            return null;
        }

        /// <summary>
        /// Opens extension page in all detected browsers with a popup notification.
        /// </summary>
        public async Task<int> OpenExtensionInAllBrowsersAsync()
        {
            var browsers = DetectInstalledBrowsers();
            int successCount = 0;

            foreach (var browser in browsers)
            {
                try
                {
                    StatusChanged?.Invoke(this, $"Opening {browser.Name}...");

                    // For Chromium-based browsers, we can open with developer mode enabled
                    var args = browser.Type switch
                    {
                        BrowserType.Chrome => $"--new-window \"{browser.ExtensionPageUrl}\"",
                        BrowserType.Edge => $"--new-window \"{browser.ExtensionPageUrl}\"",
                        BrowserType.Brave => $"--new-window \"{browser.ExtensionPageUrl}\"",
                        BrowserType.Opera => $"--new-window \"{browser.ExtensionPageUrl}\"",
                        BrowserType.Vivaldi => $"--new-window \"{browser.ExtensionPageUrl}\"",
                        BrowserType.Firefox => $"-new-window \"{browser.ExtensionPageUrl}\"",
                        _ => browser.ExtensionPageUrl
                    };

                    Process.Start(new ProcessStartInfo
                    {
                        FileName = browser.ExecutablePath,
                        Arguments = args,
                        UseShellExecute = true
                    });

                    successCount++;

                    // Small delay between browser launches
                    await Task.Delay(800);
                }
                catch (Exception ex)
                {
                    StatusChanged?.Invoke(this, $"Failed to open {browser.Name}: {ex.Message}");
                }
            }

            return successCount;
        }

        /// <summary>
        /// Opens extension page in a specific browser.
        /// </summary>
        public bool OpenExtensionInBrowser(BrowserInfo browser)
        {
            try
            {
                var args = browser.Type switch
                {
                    BrowserType.Chrome => $"--new-window \"{browser.ExtensionPageUrl}\"",
                    BrowserType.Edge => $"--new-window \"{browser.ExtensionPageUrl}\"",
                    BrowserType.Brave => $"--new-window \"{browser.ExtensionPageUrl}\"",
                    BrowserType.Opera => $"--new-window \"{browser.ExtensionPageUrl}\"",
                    BrowserType.Vivaldi => $"--new-window \"{browser.ExtensionPageUrl}\"",
                    BrowserType.Firefox => $"-new-window \"{browser.ExtensionPageUrl}\"",
                    _ => browser.ExtensionPageUrl
                };

                Process.Start(new ProcessStartInfo
                {
                    FileName = browser.ExecutablePath,
                    Arguments = args,
                    UseShellExecute = true
                });

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Creates a packaged extension ZIP file for drag-and-drop installation.
        /// </summary>
        public async Task<string> CreateExtensionPackageAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    StatusChanged?.Invoke(this, "Creating extension package...");

                    // Ensure unpacked folder exists and is clean
                    if (Directory.Exists(UnpackedExtensionPath))
                        Directory.Delete(UnpackedExtensionPath, true);
                    Directory.CreateDirectory(UnpackedExtensionPath);

                    // Copy extension files
                    if (Directory.Exists(_extensionSourcePath))
                    {
                        CopyDirectory(_extensionSourcePath, UnpackedExtensionPath);

                        // Ensure PNG icons exist (manifest.json requires .png, source may only have .svg)
                        var iconsDir = Path.Combine(UnpackedExtensionPath, "icons");
                        Directory.CreateDirectory(iconsDir);
                        if (!File.Exists(Path.Combine(iconsDir, "icon128.png")))
                        {
                            GeneratePngIcons(iconsDir);
                        }
                    }
                    else
                    {
                        ExtractEmbeddedExtension(UnpackedExtensionPath);
                    }

                    // Create ZIP package
                    if (File.Exists(PackagedExtensionZipPath))
                        File.Delete(PackagedExtensionZipPath);

                    ZipFile.CreateFromDirectory(UnpackedExtensionPath, PackagedExtensionZipPath);

                    StatusChanged?.Invoke(this, "Extension package created successfully!");
                    return PackagedExtensionZipPath;
                }
                catch (Exception ex)
                {
                    StatusChanged?.Invoke(this, $"Failed to create package: {ex.Message}");
                    throw;
                }
            });
        }

        internal static void ExtractEmbeddedExtension(string targetPath)
        {
            const string prefix = "SwiftGrab.BrowserExtension.";
            var assembly = typeof(BrowserExtensionManagerService).Assembly;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath)) + Path.DirectorySeparatorChar;
            foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
            {
                var relative = name[prefix.Length..].Replace('\\', Path.DirectorySeparatorChar);
                var target = Path.GetFullPath(Path.Combine(root, relative));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unexpected browser extension resource path.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = assembly.GetManifestResourceStream(name)!;
                using var output = File.Create(target);
                input.CopyTo(output);
            }
            if (!File.Exists(Path.Combine(root, "manifest.json")))
                throw new InvalidDataException("The browser extension manifest is missing from this build.");
        }

        /// <summary>
        /// Copies a directory recursively.
        /// </summary>
        private void CopyDirectory(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);

            foreach (var file in Directory.GetFiles(sourceDir))
            {
                var fileName = Path.GetFileName(file);
                File.Copy(file, Path.Combine(targetDir, fileName), true);
            }

            foreach (var dir in Directory.GetDirectories(sourceDir))
            {
                var dirName = Path.GetFileName(dir);
                CopyDirectory(dir, Path.Combine(targetDir, dirName));
            }
        }

        /// <summary>
        /// Opens the folder containing the packaged extension.
        /// Runs extension creation in background to avoid UI-thread deadlock.
        /// </summary>
        public void OpenExtensionFolder()
        {
            // Run on thread pool so StatusChanged → Dispatcher.Invoke doesn't deadlock the UI thread.
            Task.Run(async () =>
            {
                try
                {
                    if (!Directory.Exists(UnpackedExtensionPath))
                        await CreateExtensionPackageAsync().ConfigureAwait(false);

                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{UnpackedExtensionPath}\"",
                        UseShellExecute = true
                    });
                }
                catch { }
            });
        }

        /// <summary>
        /// Gets installation instructions for a specific browser.
        /// </summary>
        public string GetInstallationInstructions(BrowserType browserType)
        {
            return browserType switch
            {
                BrowserType.Chrome => @"Chrome Installation:
1. Open chrome://extensions/
2. Enable 'Developer mode' (top right)
3. Drag the extension folder onto the page
   OR click 'Load unpacked' and select the folder",

                BrowserType.Edge => @"Edge Installation:
1. Open edge://extensions/
2. Enable 'Developer mode' (bottom left)
3. Drag the extension folder onto the page
   OR click 'Load unpacked' and select the folder",

                BrowserType.Firefox => @"Firefox Installation:
1. Open about:debugging#/runtime/this-firefox
2. Click 'Load Temporary Add-on'
3. Select the manifest.json file from the extension folder
Note: Firefox requires signed extensions for permanent install",

                BrowserType.Brave => @"Brave Installation:
1. Open brave://extensions/
2. Enable 'Developer mode' (top right)
3. Drag the extension folder onto the page
   OR click 'Load unpacked' and select the folder",

                BrowserType.Opera => @"Opera Installation:
1. Open opera://extensions/
2. Enable 'Developer mode'
3. Click 'Load unpacked' and select the folder",

                BrowserType.Vivaldi => @"Vivaldi Installation:
1. Open vivaldi://extensions/
2. Enable 'Developer mode'
3. Drag the extension folder onto the page
   OR click 'Load unpacked' and select the folder",

                _ => "Please refer to your browser's documentation for extension installation."
            };
        }

        /// <summary>
        /// Registers native messaging host for all Chromium browsers.
        /// </summary>
        public async Task<bool> RegisterNativeHostForAllBrowsersAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    var integrationService = new BrowserIntegrationService();
                    var browsers = DetectInstalledBrowsers();
                    bool anySuccess = false;

                    foreach (var browser in browsers.Where(b => b.Type != BrowserType.Firefox))
                    {
                        StatusChanged?.Invoke(this, $"Registering native host for {browser.Name}...");

                        bool success = browser.Type switch
                        {
                            BrowserType.Chrome => integrationService.RegisterNativeHostForChrome("*"),
                            BrowserType.Edge => integrationService.RegisterNativeHostForEdge("*"),
                            // Other Chromium browsers use similar registry paths
                            _ => false
                        };

                        if (success) anySuccess = true;
                    }

                    return anySuccess;
                }
                catch
                {
                    return false;
                }
            });
        }

        /// <summary>
        /// Generates valid PNG icon files required by Chrome extension manifest.
        /// Creates icons at 16, 32, 48, and 128 pixel sizes with the SwiftGrab branding.
        /// </summary>
        private static void GeneratePngIcons(string iconsDirectory)
        {
            int[] sizes = [16, 32, 48, 128];

            foreach (int size in sizes)
            {
                using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using var graphics = Graphics.FromImage(bitmap);

                graphics.SmoothingMode = SmoothingMode.HighQuality;
                graphics.Clear(Color.Transparent);

                // Rounded rectangle background with gradient
                int radius = Math.Max(2, (int)(size * 0.19));
                var rect = new Rectangle(0, 0, size, size);

                using var path = new GraphicsPath();
                path.AddArc(rect.X, rect.Y, radius * 2, radius * 2, 180, 90);
                path.AddArc(rect.X + rect.Width - radius * 2, rect.Y, radius * 2, radius * 2, 270, 90);
                path.AddArc(rect.X + rect.Width - radius * 2, rect.Y + rect.Height - radius * 2, radius * 2, radius * 2, 0, 90);
                path.AddArc(rect.X, rect.Y + rect.Height - radius * 2, radius * 2, radius * 2, 90, 90);
                path.CloseFigure();

                using var gradientBrush = new LinearGradientBrush(
                    rect,
                    Color.FromArgb(0, 232, 187),  // #00E8BB
                    Color.FromArgb(0, 184, 144),   // #00B890
                    LinearGradientMode.ForwardDiagonal);
                graphics.FillPath(gradientBrush, path);

                // Draw download arrow in dark color
                var dark = Color.FromArgb(13, 13, 21); // #0D0D15
                float penWidth = Math.Max(1.5f, size * 0.06f);
                using var pen = new Pen(dark, penWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

                float cx = size / 2f;
                float cy = size / 2f;
                float arrowWidth = size * 0.25f;
                float arrowHeight = size * 0.3f;

                // Vertical shaft
                graphics.DrawLine(pen, cx, cy - arrowHeight, cx, cy + arrowHeight);

                // Arrow head
                PointF[] headPoints =
                [
                    new(cx - arrowWidth, cy + arrowHeight * 0.33f),
                    new(cx, cy + arrowHeight),
                    new(cx + arrowWidth, cy + arrowHeight * 0.33f)
                ];
                graphics.DrawLines(pen, headPoints);

                string outputPath = Path.Combine(iconsDirectory, $"icon{size}.png");
                bitmap.Save(outputPath, ImageFormat.Png);
            }
        }
    }
}
