using System;
using System.Diagnostics;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Theme Settings Manager - coordinates theme and styling preferences with the ThemeService.
    /// Provides a professional API for updating and persisting theme settings across the application.
    /// </summary>
    public class ThemeSettingsManager
    {
        private readonly IThemeService _themeService;
        private readonly SettingsService _settingsService;

        public ThemeSettingsManager(IThemeService themeService, SettingsService settingsService)
        {
            _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        }

        /// <summary>
        /// Apply theme change with automatic global propagation.
        /// </summary>
        public void ApplyTheme(ThemeMode theme)
        {
            try
            {
                _themeService.ApplyTheme(theme);
                Debug.WriteLine($"[ThemeSettingsManager] Theme applied: {theme}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeSettingsManager] Failed to apply theme: {ex.Message}");
            }
        }

        /// <summary>
        /// Apply theme style with optional acrylic backdrop toggle.
        /// </summary>
        public void ApplyThemeStyle(ThemeRenderStyle style, bool? enableAcrylic = null)
        {
            try
            {
                _themeService.ApplyThemeStyle(style, enableAcrylic);
                Debug.WriteLine($"[ThemeSettingsManager] Theme style applied: {style}, Acrylic: {enableAcrylic}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeSettingsManager] Failed to apply theme style: {ex.Message}");
            }
        }

        /// <summary>
        /// Apply accent color with automatic global refresh.
        /// </summary>
        public void ApplyAccent(AccentColor accent)
        {
            try
            {
                _themeService.ApplyAccent(accent);
                Debug.WriteLine($"[ThemeSettingsManager] Accent applied: {accent}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeSettingsManager] Failed to apply accent: {ex.Message}");
            }
        }

        /// <summary>
        /// Toggle between Light and Dark themes.
        /// </summary>
        public void ToggleTheme()
        {
            try
            {
                _themeService.ToggleTheme();
                Debug.WriteLine($"[ThemeSettingsManager] Theme toggled to: {_themeService.CurrentTheme}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeSettingsManager] Failed to toggle theme: {ex.Message}");
            }
        }

        /// <summary>
        /// Apply MahApps color theme.
        /// </summary>
        public void ApplyMahAppsTheme(MahAppsColorTheme theme)
        {
            try
            {
                _themeService.ApplyMahAppsColorTheme(theme);
                Debug.WriteLine($"[ThemeSettingsManager] MahApps theme applied: {theme}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeSettingsManager] Failed to apply MahApps theme: {ex.Message}");
            }
        }

        /// <summary>
        /// Get current theme configuration.
        /// </summary>
        public ThemeConfiguration GetCurrentConfiguration()
        {
            return new ThemeConfiguration
            {
                ThemeMode = _themeService.CurrentTheme,
                AccentColor = _themeService.CurrentAccent,
                ThemeStyle = _themeService.CurrentThemeStyle,
                MahAppsTheme = _themeService.CurrentMahAppsTheme,
                AcrylicEnabled = _themeService.AcrylicEnabled,
                EffectiveTheme = _themeService.GetEffectiveTheme()
            };
        }

        /// <summary>
        /// Refresh all open windows with current theme settings.
        /// </summary>
        public void RefreshAllWindows()
        {
            try
            {
                _themeService.RefreshAllOpenWindows();
                Debug.WriteLine("[ThemeSettingsManager] All windows refreshed with current theme");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeSettingsManager] Failed to refresh windows: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Configuration snapshot for current theme settings.
    /// </summary>
    public class ThemeConfiguration
    {
        public ThemeMode ThemeMode { get; set; }
        public AccentColor AccentColor { get; set; }
        public ThemeRenderStyle ThemeStyle { get; set; }
        public MahAppsColorTheme MahAppsTheme { get; set; }
        public bool AcrylicEnabled { get; set; }
        public ThemeMode EffectiveTheme { get; set; }
    }
}
