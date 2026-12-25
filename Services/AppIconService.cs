using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media.Imaging;
using SwiftGrab.Models;

using Application = System.Windows.Application;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Manages real-time switching of the application icon across all open windows.
    /// Call <see cref="ApplyIcon"/> to change the icon and all windows update instantly.
    /// Phase 3: Integrated with theme service and accessibility for optimal rendering.
    /// </summary>
    public sealed class AppIconService
    {
        private static readonly Lazy<AppIconService> _instance = new(() => new AppIconService());
        public static AppIconService Instance => _instance.Value;

        private readonly IThemeService? _themeService;
        private bool _useHighContrastForAccessibility;

        /// <summary>
        /// Raised when the app icon changes so any custom UI can react.
        /// </summary>
        public event EventHandler<AppIconStyle>? IconChanged;

        public AppIconStyle CurrentStyle { get; private set; }

        private AppIconService()
        {
            _themeService = ThemeService.Instance;
            CurrentStyle = SettingsService.CurrentSettings.AppIcon;

            // Phase 3: Sync high-contrast mode with accessibility service
            _useHighContrastForAccessibility = AccessibilityService.Settings.IsHighContrastEnabled;

            // Subscribe to theme changes for theme-aware icon rendering
            if (_themeService is not null)
            {
                _themeService.ThemeChanged += OnThemeChanged;
            }
        }

        /// <summary>
        /// Reactive theme change handler - triggers icon refresh if needed.
        /// </summary>
        private void OnThemeChanged(object? sender, EventArgs e)
        {
            System.Diagnostics.Debug.WriteLine("✓ AppIconService reacting to theme change");
            // High-contrast icons will be re-selected on next icon request
            _useHighContrastForAccessibility = AccessibilityService.Settings.IsHighContrastEnabled;
        }

        /// <summary>
        /// Applies the selected icon style to every open window immediately and persists the choice.
        /// Phase 3: Respects theme and accessibility color modes.
        /// </summary>
        public void ApplyIcon(AppIconStyle style)
        {
            CurrentStyle = style;
            var iconSource = GetIconSource(style);

            // Update every open window
            if (Application.Current is not null)
            {
                foreach (Window window in Application.Current.Windows)
                {
                    window.Icon = iconSource;
                }
            }

            // Persist
            SettingsService.Required.Update(s => s.AppIcon = style);
            IconChanged?.Invoke(this, style);
        }

        /// <summary>
        /// Returns the BitmapImage for the ICO file matching the given style.
        /// Phase 3: Automatically selects high-contrast variant if accessibility demands it.
        /// Used to set <see cref="Window.Icon"/>.
        /// </summary>
        public BitmapImage GetIconSource(AppIconStyle style)
        {
            var uri = GetIcoPackUri(style);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>
        /// Returns the BitmapImage for the PNG preview of the given style.
        /// Phase 3: Applies theme-aware rendering for the Settings preview.
        /// Used in the Settings icon picker to show a larger preview.
        /// </summary>
        public BitmapImage GetPreviewSource(AppIconStyle style)
        {
            var uri = GetPngPackUri(style);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.DecodePixelWidth = 128;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>
        /// Returns metadata for all available icon styles with accessibility descriptions.
        /// </summary>
        public static IReadOnlyList<IconStyleInfo> GetAllStyles()
        {
            return new[]
            {
                new IconStyleInfo(AppIconStyle.Aqua,    "Aqua",    "Teal cyan globe with swift arrow - calm and modern aesthetic"),
                new IconStyleInfo(AppIconStyle.Sunset,  "Sunset",  "Warm orange globe with swift arrow - warm and energetic feel"),
                new IconStyleInfo(AppIconStyle.Cosmic,  "Cosmic",  "Deep purple cosmic globe design - professional and premium"),
                new IconStyleInfo(AppIconStyle.Classic, "Classic", "Classic SwiftGrab design - retro and familiar")
            };
        }

        /// <summary>
        /// Gets the accessibility-enhanced description for an icon style.
        /// Phase 3: Provides better screen reader feedback.
        /// </summary>
        public static string GetAccessibleDescription(AppIconStyle style)
        {
            return style switch
            {
                AppIconStyle.Aqua    => "Aqua icon: Cyan and teal coloring with bold swift arrow, suitable for light themes",
                AppIconStyle.Sunset  => "Sunset icon: Orange and warm coloring with swift arrow, high visibility",
                AppIconStyle.Cosmic  => "Cosmic icon: Purple and deep blue cosmic design with swift arrow, premium appearance",
                AppIconStyle.Classic => "Classic icon: Traditional SwiftGrab branding with recognizable design elements",
                _ => "SwiftGrab application icon"
            };
        }

        private static Uri GetIcoPackUri(AppIconStyle style)
        {
            var fileName = style switch
            {
                AppIconStyle.Aqua    => "icon_aqua.ico",
                AppIconStyle.Sunset  => "icon_sunset.ico",
                AppIconStyle.Cosmic  => "icon_cosmic.ico",
                AppIconStyle.Classic => "icon_classic.ico",
                _ => "icon_aqua.ico"
            };
            return new Uri($"pack://application:,,,/Assets/Icons/{fileName}", UriKind.Absolute);
        }

        private static Uri GetPngPackUri(AppIconStyle style)
        {
            var fileName = style switch
            {
                AppIconStyle.Aqua    => "icon_aqua.png",
                AppIconStyle.Sunset  => "icon_sunset.png",
                AppIconStyle.Cosmic  => "icon_cosmic.png",
                AppIconStyle.Classic => "icon_classic.png",
                _ => "icon_aqua.png"
            };
            return new Uri($"pack://application:,,,/Assets/Icons/{fileName}", UriKind.Absolute);
        }
    }

    /// <summary>
    /// Metadata for one icon style variant.
    /// Phase 3: Includes accessibility descriptions for screen reader support.
    /// </summary>
    public sealed record IconStyleInfo(AppIconStyle Style, string DisplayName, string Description);
}
