using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using System.Text.Json;
using SwiftGrab.Models;

namespace SwiftGrab.Services;

/// <summary>
/// Service for loading and saving application settings.
/// Provides resilient persistence with fallback to defaults on errors.
/// </summary>
public class SettingsService : ISettingsService
{
    /// <summary>
    /// The DI-registered settings service, or null when the container is not ready.
    /// </summary>
    /// <remarks>
    /// Returns null rather than throwing when <see cref="App.Services"/> has not been built
    /// yet. Many call sites already write <c>SettingsService.Instance?.Settings</c>, which was
    /// pointless while this getter threw ArgumentNullException instead of returning null -
    /// the null-conditional silently could not help.
    /// </remarks>
    public static SettingsService? Instance =>
        App.Services?.GetService(typeof(SettingsService)) as SettingsService;

    // Background components can also run before WPF starts, for example in headless tests.
    public static AppSettings CurrentSettings => Instance?.Settings ?? new AppSettings();

    public static SettingsService Required => Instance ??
        throw new InvalidOperationException("SwiftGrab settings have not been initialized.");

    private readonly string _settingsPath;
    private AppSettings _settings;

    public AppSettings Settings => _settings;

    public string DefaultDownloadPath => _settings.DefaultDownloadFolder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads");

    public event EventHandler? SettingsChanged;

    public SettingsService()
    {
        var appDataPath = GetAppDataPath();

        try
        {
            Directory.CreateDirectory(appDataPath);
        }
        catch (Exception ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Failed to create app data directory", ex);
        }

        _settingsPath = Path.Combine(appDataPath, "settings.json");

        _settings = Load();
    }

    /// <summary>
    /// Gets the application data path, handling MSIX packaged scenarios.
    /// </summary>
    private static string GetAppDataPath()
    {
        // Use App.AppDataDirectory if available (after App constructor runs)
        // Otherwise fall back to standard path
        try
        {
            if (!string.IsNullOrEmpty(App.AppDataDirectory))
            {
                return App.AppDataDirectory;
            }
        }
        catch (InvalidOperationException)
        {
            // App class may not be initialized yet during early startup
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SwiftGrab");
    }

    /// <summary>
    /// Loads settings from disk or returns defaults.
    /// Handles file I/O errors gracefully with specific exception types.
    /// </summary>
    public AppSettings Load()
    {
        AppSettings loaded;

        try
        {
            if (!File.Exists(_settingsPath))
            {
                loaded = CreateDefaults();
                ApplyNetworkSettings(loaded);
                return loaded;
            }

            var json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json);
            if (settings is not null)
            {
                settings.Normalize();
                _settings = settings;
                ApplyNetworkSettings(settings);
                return settings;
            }
        }
        catch (FileNotFoundException ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Settings file not found", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Access denied reading settings", ex);
        }
        catch (IOException ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: I/O error reading settings", ex);
        }
        catch (JsonException ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Settings file is corrupted or invalid JSON", ex);
        }
        catch (Exception ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Unexpected error loading settings", ex);
        }

        loaded = CreateDefaults();
        ApplyNetworkSettings(loaded);
        return loaded;
    }

    /// <summary>
    /// Pushes network-relevant settings into the shared HTTP client.
    /// </summary>
    /// <remarks>
    /// UseSystemProxy / ProxyAddress / ProxyPort were added to AppSettings but never read
    /// anywhere, so users behind a proxy could not download tools or use any HTTP feature.
    /// </remarks>
    private static void ApplyNetworkSettings(AppSettings settings) =>
        Helpers.HttpHelper.ConfigureProxy(
            settings.UseSystemProxy,
            settings.ProxyAddress,
            settings.ProxyPort);

    /// <summary>
    /// Creates default settings and normalizes them.
    /// </summary>
    private AppSettings CreateDefaults()
    {
        _settings = new AppSettings();
        _settings.Normalize();
        return _settings;
    }

            /// <summary>
            /// Saves current settings to disk with resilient error handling.
            /// </summary>
            public void Save()
            {
                try
                {
                    _settings.Normalize();

                    var options = new JsonSerializerOptions { WriteIndented = true };
                    var json = JsonSerializer.Serialize(_settings, options);
                    File.WriteAllText(_settingsPath, json);

                    SettingsChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (UnauthorizedAccessException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Access denied saving settings", ex);
                }
                catch (IOException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: I/O error saving settings", ex);
                }
                catch (JsonException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Failed to serialize settings", ex);
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Unexpected error saving settings", ex);
                }
            }

            /// <summary>
            /// Updates settings and saves to disk.
            /// </summary>
            public void Update(Action<AppSettings> updateAction)
            {
                ArgumentNullException.ThrowIfNull(updateAction);
                updateAction(_settings);
                _settings.Normalize();
                Save();
            }

            /// <summary>
            /// Resets settings to defaults.
            /// </summary>
            public void Reset()
            {
                _settings = new AppSettings();
                _settings.Normalize();
                Save();
            }

            /// <summary>
            /// Exports settings to a file with error resilience.
            /// </summary>
            public void ExportTo(string filePath)
            {
                ArgumentNullException.ThrowIfNull(filePath);

                try
                {
                    var options = new JsonSerializerOptions { WriteIndented = true };
                    var json = JsonSerializer.Serialize(_settings, options);
                    File.WriteAllText(filePath, json);
                }
                catch (UnauthorizedAccessException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Access denied exporting settings", ex);
                    throw;
                }
                catch (IOException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: I/O error exporting settings", ex);
                    throw;
                }
                catch (JsonException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Failed to serialize settings for export", ex);
                    throw;
                }
            }

            /// <summary>
            /// Imports settings from a file with resilient error handling.
            /// </summary>
            public bool ImportFrom(string filePath)
            {
                ArgumentNullException.ThrowIfNull(filePath);

                try
                {
                    if (!File.Exists(filePath))
                    {
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportWarning("SettingsService: Import file not found", filePath);
                        return false;
                    }

                    var json = File.ReadAllText(filePath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json);
                    if (settings is not null)
                    {
                        settings.Normalize();
                        _settings = settings;
                        Save();
                        return true;
                    }

                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportWarning("SettingsService: Deserialized settings were null", filePath);
                    return false;
                }
                catch (FileNotFoundException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Import file not found", ex);
                }
                catch (UnauthorizedAccessException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Access denied reading import file", ex);
                }
                catch (IOException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: I/O error reading import file", ex);
                }
                catch (JsonException ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Import file is corrupted or invalid JSON", ex);
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("SettingsService: Unexpected error importing settings", ex);
                }

                return false;
            }
        }
