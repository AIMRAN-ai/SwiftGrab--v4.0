using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Service interface for application settings management.
    /// </summary>
    public interface ISettingsService
    {
        /// <summary>
        /// Gets the current application settings.
        /// </summary>
        AppSettings Settings { get; }

        /// <summary>
        /// Gets the default directory for downloaded files.
        /// </summary>
        string DefaultDownloadPath { get; }

        /// <summary>
        /// Saves the current settings to disk.
        /// </summary>
        void Save();

        /// <summary>
        /// Loads settings from disk.
        /// </summary>
        AppSettings Load();

        /// <summary>
        /// Event raised when settings are changed.
        /// </summary>
        event System.EventHandler? SettingsChanged;
    }
}
