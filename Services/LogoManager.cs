using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Dynamic Logo Manager - manages logo selection and propagates changes to all windows in real-time.
    /// Allows users to change the application logo from Settings and see it update immediately on all title bars.
    /// </summary>
    public interface ILogoManager
    {
        /// <summary>
        /// Gets the current logo URI.
        /// </summary>
        Uri CurrentLogoUri { get; }

        /// <summary>
        /// Gets the current logo style/selection.
        /// </summary>
        string CurrentLogoStyle { get; }

        /// <summary>
        /// Fired when the logo changes.
        /// </summary>
        event EventHandler<LogoChangedEventArgs>? LogoChanged;

        /// <summary>
        /// Change the logo to a new URI.
        /// </summary>
        void ChangeLogoUri(Uri newLogoUri, string styleIdentifier);

        /// <summary>
        /// Load logo from a file path.
        /// </summary>
        void LoadLogoFromFile(string filePath, string styleIdentifier = "Custom");

        /// <summary>
        /// Get logo by style name (e.g., "Aqua", "Sunset", "Dark").
        /// </summary>
        Uri GetLogoByStyle(string styleName);

        /// <summary>
        /// Reset to default logo.
        /// </summary>
        void ResetToDefaultLogo();

        /// <summary>
        /// Get cached bitmap image for the current logo.
        /// </summary>
        BitmapImage? GetCurrentLogoBitmap();
    }

    /// <summary>
    /// Event args for logo change notifications.
    /// </summary>
    public class LogoChangedEventArgs : EventArgs
    {
        public Uri NewLogoUri { get; set; } = null!;
        public string StyleIdentifier { get; set; } = string.Empty;
        public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Implementation of the dynamic logo manager.
    /// </summary>
    public class LogoManager : ILogoManager
    {
        private Uri _currentLogoUri;
        private string _currentLogoStyle = "Default";
        private BitmapImage? _cachedBitmap;
        private readonly Dictionary<string, Uri> _logoStyles = new();
        private readonly object _syncLock = new object();

        public Uri CurrentLogoUri
        {
            get
            {
                lock (_syncLock)
                {
                    return _currentLogoUri;
                }
            }
        }

        public string CurrentLogoStyle
        {
            get
            {
                lock (_syncLock)
                {
                    return _currentLogoStyle;
                }
            }
        }

        public event EventHandler<LogoChangedEventArgs>? LogoChanged;

        public LogoManager()
        {
            // Initialize default logo
            _currentLogoUri = new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute);

            // Register predefined logo styles (can be extended)
            _logoStyles["Default"] = new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute);
            _logoStyles["Aqua"] = new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute); // Same for now
            _logoStyles["Sunset"] = new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute);
            _logoStyles["Dark"] = new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute);

            Debug.WriteLine("[LogoManager] Initialized with default logo");
        }

        /// <summary>
        /// Change the logo to a new URI and notify all listeners.
        /// </summary>
        public void ChangeLogoUri(Uri newLogoUri, string styleIdentifier)
        {
            if (newLogoUri == null)
                return;

            try
            {
                lock (_syncLock)
                {
                    _currentLogoUri = newLogoUri;
                    _currentLogoStyle = styleIdentifier;
                    _cachedBitmap = null; // Invalidate cache
                }

                Debug.WriteLine($"[LogoManager] Logo changed to: {styleIdentifier} ({newLogoUri})");

                // Notify all listeners on UI thread
                System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                {
                    LogoChanged?.Invoke(this, new LogoChangedEventArgs
                    {
                        NewLogoUri = newLogoUri,
                        StyleIdentifier = styleIdentifier,
                        ChangedAt = DateTime.UtcNow
                    });
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LogoManager] Error changing logo: {ex.Message}");
            }
        }

        /// <summary>
        /// Load a logo from a file path.
        /// </summary>
        public void LoadLogoFromFile(string filePath, string styleIdentifier = "Custom")
        {
            try
            {
                if (!System.IO.File.Exists(filePath))
                {
                    Debug.WriteLine($"[LogoManager] File not found: {filePath}");
                    return;
                }

                var fileUri = new Uri(filePath, UriKind.Absolute);
                ChangeLogoUri(fileUri, styleIdentifier);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LogoManager] Error loading logo from file: {ex.Message}");
            }
        }

        /// <summary>
        /// Get a logo URI by style name.
        /// </summary>
        public Uri GetLogoByStyle(string styleName)
        {
            lock (_syncLock)
            {
                return _logoStyles.TryGetValue(styleName, out var uri) 
                    ? uri 
                    : _currentLogoUri;
            }
        }

        /// <summary>
        /// Reset to the default logo.
        /// </summary>
        public void ResetToDefaultLogo()
        {
            var defaultUri = new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute);
            ChangeLogoUri(defaultUri, "Default");
        }

        /// <summary>
        /// Get a cached bitmap image for the current logo.
        /// </summary>
        public BitmapImage? GetCurrentLogoBitmap()
        {
            try
            {
                lock (_syncLock)
                {
                    if (_cachedBitmap != null)
                        return _cachedBitmap;

                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = _currentLogoUri;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();

                    _cachedBitmap = bitmap;
                    return _cachedBitmap;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LogoManager] Error getting bitmap: {ex.Message}");
                return null;
            }
        }
    }
}
